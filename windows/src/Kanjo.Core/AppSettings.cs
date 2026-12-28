using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kanjo.Core;

/// <summary>
/// 应用设置存储：`%APPDATA%\Kanjo\settings.json`，键名与 Mac 版 <see cref="SettingsKeys"/> 一致。
/// `--defaults-suite &lt;name&gt;` / `KANJO_DEFAULTS_SUITE` 会改用同目录下的 `settings-&lt;name&gt;.json`（测试隔离用）。
/// 目录可注入，测试永远不碰用户真实设置。
/// </summary>
public sealed class AppSettings : ILanguageSettings
{
    public const string PreviewSuiteName = "kanjo-preview";

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    /// <summary>读文件遇到 IO 失败（比如别的进程以独占方式打开）时的重试间隔，总共约 0.1 秒。</summary>
    private static readonly int[] ReadRetryDelaysMs = [15, 30, 60];

    private readonly object _lock = new();
    private Dictionary<string, JsonNode?> _values = new(StringComparer.Ordinal);
    private readonly string? _path;

    /// <summary>
    /// 磁盘上的文件读不出来（IO 失败，不是内容损坏）。此时内存里的值不是完整的设置，保存前必须先从磁盘重读并合并，
    /// 否则会用这份残缺的值覆盖用户的整个 settings.json。
    /// </summary>
    private bool _unreadable;

    /// <summary>自上次成功写盘以来改过的键（<see cref="_unreadable"/> 合并时只覆盖这些键）。</summary>
    private readonly HashSet<string> _dirty = new(StringComparer.Ordinal);

    public string? FilePath => _path;

    /// <summary>不落盘的存储（测试 / 纯内存用）。</summary>
    public static AppSettings InMemory() => new(null, new Dictionary<string, JsonNode?>(StringComparer.Ordinal));

    public AppSettings(string? path)
    {
        _path = path;
        Load();
    }

    internal AppSettings(string? path, Dictionary<string, JsonNode?> seed)
    {
        _path = path;
        _values = seed;
    }

    /// <summary>
    /// 默认设置目录：Windows 是 `%APPDATA%\Kanjo`（见 <see cref="AppPaths.SettingsDirectoryName"/>）；
    /// 其它平台用 XDG 配置目录下的 `kanjo`（小写），和以前一样，免得开发机上已有的设置被孤立。
    /// </summary>
    public static string DefaultDirectory()
    {
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        if (!string.IsNullOrEmpty(appData)) return Path.Combine(appData, AppPaths.SettingsDirectoryName);
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrEmpty(xdg)) return Path.Combine(xdg, "kanjo");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "kanjo");
    }

    public static string FileNameForSuite(string? suite) =>
        string.IsNullOrEmpty(suite) ? "settings.json" : $"settings-{suite}.json";

    public static string FilePathFor(string directory, string? suite) =>
        Path.Combine(directory, FileNameForSuite(suite));

    /// <summary>按参数 / 环境变量算出应该用哪个 suite；和 Mac 版顺序一致。</summary>
    public static string? SuiteName(IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (arg == "--defaults-suite")
            {
                if (i + 1 < arguments.Count)
                {
                    var val = arguments[i + 1].Trim();
                    if (val.Length > 0) return val;
                }
            }
            else if (arg.StartsWith("--defaults-suite=", StringComparison.Ordinal))
            {
                var val = arg["--defaults-suite=".Length..].Trim();
                if (val.Length > 0) return val;
            }
        }
        if (environment.TryGetValue("KANJO_DEFAULTS_SUITE", out var env) && env.Trim() is { Length: > 0 } trimmed)
        {
            return trimmed;
        }
        if (arguments.Contains("--window") ||
            arguments.Contains("--welcome") ||
            arguments.Contains("--snapshot") ||
            arguments.Any(a => a.StartsWith("--snapshot=", StringComparison.Ordinal)) ||
            arguments.Contains("--share-image") ||
            arguments.Any(a => a.StartsWith("--share-image=", StringComparison.Ordinal)))
        {
            return PreviewSuiteName;
        }
        return null;
    }

    /// <summary>按参数 / 环境变量 / 目录创建存储。目录留空时用 <see cref="DefaultDirectory"/>。</summary>
    public static AppSettings ForLaunch(
        IReadOnlyList<string>? arguments = null,
        IReadOnlyDictionary<string, string>? environment = null,
        string? directory = null)
    {
        var args = arguments ?? Environment.GetCommandLineArgs();
        var env = environment ?? ReadEnvironment();
        var suite = SuiteName(args, env);
        var dir = directory ?? DefaultDirectory();
        return new AppSettings(FilePathFor(dir, suite));
    }

    public static Dictionary<string, string> ReadEnvironment()
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string k && e.Value is string v) dict[k] = v;
        }
        return dict;
    }

    private enum ReadOutcome
    {
        /// <summary>文件不存在。</summary>
        Missing,
        /// <summary>读到了一个 JSON 对象。</summary>
        Ok,
        /// <summary>内容不是 JSON 对象（损坏）。</summary>
        Corrupt,
        /// <summary>IO 失败（共享冲突、权限等），文件内容未知。</summary>
        Unreadable,
    }

    private readonly record struct FileRead(ReadOutcome Outcome, Dictionary<string, JsonNode?>? Values);

    /// <summary>读取并区分“不存在 / 损坏 / 暂时读不了”。IO 失败会短暂重试。</summary>
    private static FileRead ReadFile(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return new FileRead(ReadOutcome.Missing, null);
                var text = File.ReadAllText(path);
                if (JsonNode.Parse(text) is not JsonObject obj) return new FileRead(ReadOutcome.Corrupt, null);
                var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                foreach (var (key, value) in obj)
                {
                    values[key] = value?.DeepClone();
                }
                return new FileRead(ReadOutcome.Ok, values);
            }
            catch (IOException) when (attempt < ReadRetryDelaysMs.Length)
            {
                Thread.Sleep(ReadRetryDelaysMs[attempt]);
            }
            catch (IOException)
            {
                return new FileRead(ReadOutcome.Unreadable, null);
            }
            catch (UnauthorizedAccessException)
            {
                return new FileRead(ReadOutcome.Unreadable, null);
            }
            catch (Exception)
            {
                // JsonException 等：内容损坏。
                return new FileRead(ReadOutcome.Corrupt, null);
            }
        }
    }

    private void Load()
    {
        if (_path is null) return;
        var read = ReadFile(_path);
        switch (read.Outcome)
        {
            case ReadOutcome.Ok:
                _values = read.Values!;
                break;
            case ReadOutcome.Unreadable:
                // 文件还在、只是现在读不了：内存里先按空处理，并记住，下次保存前再从磁盘合并。
                _unreadable = true;
                break;
            default:
                // 不存在 / 损坏：按空处理（损坏的文件在下次保存时隔离到 .bad）。
                break;
        }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            lock (_lock)
            {
                var disk = ReadFile(_path);
                if (disk.Outcome == ReadOutcome.Unreadable)
                {
                    // 磁盘上的文件读不出来：不写，等下一次保存再试（内存里的值和改动记录都保留）。
                    _unreadable = true;
                    return;
                }
                if (disk.Outcome == ReadOutcome.Corrupt) Quarantine(_path);
                if (disk.Outcome == ReadOutcome.Ok && _unreadable)
                {
                    // 先前没读到，现在读到了：磁盘上的其它键保留，只用改过的键覆盖。
                    _values = MergeDirtyOnto(disk.Values!);
                }

                var obj = new JsonObject();
                foreach (var (key, value) in _values)
                {
                    obj[key] = value?.DeepClone();
                }
                AtomicFile.WriteAllText(_path, obj.ToJsonString(IndentedJsonOptions));
                _unreadable = false;
                _dirty.Clear();
            }
        }
        catch (Exception)
        {
            // 设置不可写不影响内存中的值；下一次成功保存会把它们一起写进去。
        }
    }

    /// <summary>把改过的键（值或删除）叠到磁盘上读到的那份上面；新改的值胜出。</summary>
    private Dictionary<string, JsonNode?> MergeDirtyOnto(Dictionary<string, JsonNode?> onDisk)
    {
        foreach (var key in _dirty)
        {
            if (_values.TryGetValue(key, out var node)) onDisk[key] = node?.DeepClone();
            else onDisk.Remove(key);
        }
        return onDisk;
    }

    /// <summary>把读不出来的设置文件留在旁边（<c>settings.json.bad</c>），不覆盖已有的那份。</summary>
    private static void Quarantine(string path)
    {
        var dest = path + ".bad";
        if (File.Exists(dest))
        {
            dest = path + ".bad-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        }
        File.Copy(path, dest);
    }

    // MARK: - 读取

    /// <summary>存过的键。</summary>
    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_lock) return [.. _values.Keys];
        }
    }

    public JsonNode? Raw(string key)
    {
        lock (_lock)
        {
            return _values.TryGetValue(key, out var value) ? value?.DeepClone() : null;
        }
    }

    public bool Has(string key)
    {
        lock (_lock)
        {
            return _values.ContainsKey(key);
        }
    }

    public string? GetString(string key)
    {
        lock (_lock)
        {
            if (!_values.TryGetValue(key, out var node) || node is null) return null;
            return node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString();
        }
    }

    public int? GetInt(string key)
    {
        lock (_lock)
        {
            if (!_values.TryGetValue(key, out var node) || node is null) return null;
            if (node is not JsonValue v) return null;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue) return (int)l;
            if (v.TryGetValue<double>(out var d) && Math.Abs(d - Math.Round(d)) < 1e-9) return (int)Math.Round(d);
            if (v.TryGetValue<string>(out var s) &&
                int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            return null;
        }
    }

    public double? GetDouble(string key)
    {
        lock (_lock)
        {
            if (!_values.TryGetValue(key, out var node) || node is null) return null;
            if (node is not JsonValue v) return null;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<string>(out var s) &&
                double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            return null;
        }
    }

    public bool GetBool(string key)
    {
        lock (_lock)
        {
            if (!_values.TryGetValue(key, out var node) || node is null) return false;
            if (node is not JsonValue v) return false;
            if (v.TryGetValue<bool>(out var b)) return b;
            if (v.TryGetValue<int>(out var i)) return i != 0;
            if (v.TryGetValue<string>(out var s)) return s is "true" or "1" or "yes";
            return false;
        }
    }

    /// <summary>带默认值的字符串读取。</summary>
    public string Str(string key, string fallback) => GetString(key) ?? fallback;

    public int Int(string key, int fallback) => GetInt(key) ?? fallback;

    public double Dbl(string key, double fallback) => GetDouble(key) ?? fallback;

    public bool Bool(string key, bool fallback) => Has(key) ? GetBool(key) : fallback;

    // MARK: - 写入

    public void Set(string key, string? value)
    {
        lock (_lock)
        {
            if (value is null) _values.Remove(key);
            else _values[key] = JsonValue.Create(value);
            _dirty.Add(key);
        }
        Save();
    }

    public void Set(string key, int value) => SetNode(key, JsonValue.Create(value));

    public void Set(string key, long value) => SetNode(key, JsonValue.Create(value));

    public void Set(string key, double value) => SetNode(key, JsonValue.Create(value));

    public void Set(string key, bool value) => SetNode(key, JsonValue.Create(value));

    private void SetNode(string key, JsonNode? node)
    {
        lock (_lock)
        {
            _values[key] = node;
            _dirty.Add(key);
        }
        Save();
    }

    public void Remove(string key)
    {
        lock (_lock)
        {
            _values.Remove(key);
            _dirty.Add(key);
        }
        Save();
    }

    /// <summary>写入时间戳（macOS 版存成 Date；JSON 里存 ISO 8601 字符串）。</summary>
    public void SetDate(string key, DateTimeOffset value) =>
        Set(key, value.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));

    public DateTimeOffset? GetDate(string key) => ReportDates.ParseTimestamp(GetString(key));

    /// <summary>面板主视图模式（projects / agents），默认 <see cref="PanelViewMode.Projects"/>。</summary>
    public PanelViewMode PanelViewMode
    {
        get => PanelViewModes.Parse(Str(SettingsKeys.PanelViewMode, SettingsDefaults.PanelViewMode))
               ?? PanelViewMode.Projects;
        set => Set(SettingsKeys.PanelViewMode, value.RawValue());
    }
}
