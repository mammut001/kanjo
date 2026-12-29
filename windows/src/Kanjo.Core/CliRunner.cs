using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Kanjo.Core;

/// <summary>一次 CLI 调用的结果。</summary>
public sealed record CliResult(int ExitCode, string Stdout, string Stderr, bool TimedOut, string FileName)
{
    /// <summary>按字节收的 stdout（<c>binaryStdout</c>，这时 <see cref="Stdout"/> 是空串）。</summary>
    public byte[]? RawStdout { get; init; }

    public byte[] StdoutBytes => RawStdout ?? Encoding.UTF8.GetBytes(Stdout);

    /// <summary>
    /// stdout 是否确定读全了。false = 管道在等待后仍没关（输出可能被截断）；此时 <see cref="ExitCode"/> 为 -1，
    /// <see cref="Stdout"/> / <see cref="RawStdout"/> 只是已经收到的那一部分。
    /// </summary>
    public bool OutputComplete { get; init; } = true;
}

/// <summary>
/// 直接运行进程（不经过 shell），与 Mac 版 `CLIDataSource.run` 的语义一致：
/// 两路输出并发读取、stdin 关闭、`PYTHONDONTWRITEBYTECODE=1`、超时后杀掉整个进程树。
/// Windows 上跑内置 Python：`&lt;python.exe&gt; -m kanjo export`。
/// </summary>
public static class ProcessRunner
{
    public static CliResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? extraEnvironment = null,
        string? stdinText = null,
        CancellationToken cancellationToken = default,
        string? commandLine = null,
        bool binaryStdout = false,
        bool background = false)
    {
        if (!string.IsNullOrEmpty(workingDirectory) && !Directory.Exists(workingDirectory))
        {
            throw DataSourceError.LaunchFailed($"working directory does not exist: {workingDirectory}");
        }

        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? string.Empty,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // commandLine：原样的命令行（cmd /c 要自己控制引号），这时忽略 arguments。
        if (commandLine is not null) psi.Arguments = commandLine;
        else foreach (var arg in arguments) psi.ArgumentList.Add(arg);

        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        if (extraEnvironment is not null)
        {
            foreach (var (k, v) in extraEnvironment) psi.Environment[k] = v;
        }

        // TZ is deliberately left alone: the Windows C runtime reads TZ only in POSIX form and
        // misreads an IANA name as UTC with US DST rules, shifting the CLI's local days. The CLI
        // finds the IANA zone itself from the registry.

        cancellationToken.ThrowIfCancellationRequested();
        Process process;
        try
        {
            process = Process.Start(psi) ?? throw DataSourceError.LaunchFailed($"could not start {fileName}");
        }
        catch (Exception e) when (e is not DataSourceError)
        {
            throw DataSourceError.LaunchFailed(e.Message);
        }

        // Windows：子进程放进 kill-on-close 作业，应用被强杀时它们（和它们再开的子进程）一起结束。
        // background：用户没在等这次结果，作业顺带把它们降到低于正常的优先级。
        if (OperatingSystem.IsWindows())
        {
            (background ? KillOnCloseJob.SharedBackground : KillOnCloseJob.Shared)?.TryAssign(process);
        }

        using (process)
        using (ProcessLifetime.Shared.Track(process))
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(300));
            using var registration = deadline.Token.Register(() => ProcessLifetime.Kill(process));
            // 边收边存：孙进程占着管道不放时，已经收到的内容还在，不会变成空串。
            // 二进制输出（手机快照的 gzip）不能过文本解码，所以两种都直接抄底层流，最后再决定怎么解码。
            var stdout = new CaptureStream();
            var stderr = new CaptureStream();
            var stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdout);
            var stderrTask = process.StandardError.BaseStream.CopyToAsync(stderr);
            var inputTask = Task.Run(async () =>
            {
                try
                {
                    if (stdinText is not null) await process.StandardInput.WriteAsync(stdinText);
                    process.StandardInput.Close();
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // The child can exit or be killed while input is being written.
                }
            });
            process.WaitForExit();
            try
            {
                Task.WaitAll([stdoutTask, stderrTask, inputTask], TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // 读流出错：下面按「输出不完整」处理。
            }
            cancellationToken.ThrowIfCancellationRequested();
            var timedOut = deadline.IsCancellationRequested;
            // stdout 管道 5 秒内没关（比如孙进程还占着）：读到的只是一部分，不能当成完整输出，退出码按失败报。
            var outputComplete = stdoutTask.IsCompletedSuccessfully;
            var exitCode = timedOut || !outputComplete ? -1 : process.ExitCode;
            var stdoutBytes = stdout.Snapshot();
            return new CliResult(exitCode,
                binaryStdout ? string.Empty : DecodeUtf8(stdoutBytes),
                DecodeUtf8(stderr.Snapshot()),
                timedOut, fileName)
            {
                RawStdout = binaryStdout ? stdoutBytes : null,
                OutputComplete = outputComplete,
            };
        }
    }

    private static string DecodeUtf8(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>边收边存的缓冲：后台拷贝往里写，主线程随时能拿到已经收到的那部分（线程安全）。</summary>
    private sealed class CaptureStream : Stream
    {
        private readonly MemoryStream _buffer = new();
        private readonly object _lock = new();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_lock) _buffer.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            lock (_lock) _buffer.Write(buffer);
        }

        public byte[] Snapshot()
        {
            lock (_lock) return _buffer.ToArray();
        }
    }
}

/// <summary>
/// CLI 运行器：Python 解释器 + `-m kanjo &lt;args&gt;`。
/// Python 查找顺序：内置 `&lt;appdir&gt;\python\python.exe` → `py -3` → PATH 上的 `python`。
/// CLI 目录查找顺序：内置 `&lt;appdir&gt;\cli` → 仓库 `cli/`（仅 Debug）→ `%LOCALAPPDATA%\KanjoFamily\cli`。
/// </summary>
public sealed class CliRunner : IReportCommandRunner
{
    public const string DefaultModule = "kanjo";

    /// <summary>
    /// 设置里命令留空时显示的默认导出命令。转发到 <see cref="DefaultPaths.DefaultCliCommand"/>：
    /// 有内置 Python 时是 `&lt;appdir&gt;\python\python.exe -m kanjo export`，和实际执行的一致。
    /// </summary>
    public static string DefaultCliCommand => DefaultPaths.DefaultCliCommand;

    public CancellationToken CancellationToken { get; init; }
    public string? PythonExecutable { get; init; }
    public IReadOnlyList<string> PythonPrefixArguments { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(300);

    /// <summary>
    /// 用户没在等结果的运行（定时刷新）：低优先级，不和前台程序抢 CPU（Mac 的 <c>qualityOfService: .background</c>）。
    /// 磁盘扫描、日志目录和手机快照不看这一项，和 Mac 一样总是低优先级（<see cref="AlwaysBackground"/>）。
    /// </summary>
    public bool Background { get; init; }

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// 设置里写的自定义导出命令（经 cmd /c 执行，其它子命令由它推导）；null = 内置 Python 直接执行。
    /// 见 <see cref="CustomCliCommand"/>。
    /// </summary>
    public string? Command { get; init; }

    /// <summary>自定义命令的工作目录（也用于描述文字）：配置的目录，否则解析到的 CLI 目录。</summary>
    public string? CommandWorkingDirectory => string.IsNullOrWhiteSpace(WorkingDirectory)
        ? DefaultPaths.ResolvedCliDirectory()
        : DefaultPaths.ExpandTilde(WorkingDirectory.Trim());

    /// <summary>按查找顺序解析 Python。找不到时返回 null（调用方给出可读错误）。</summary>
    public static (string Executable, IReadOnlyList<string> Prefix)? ResolvePython(string? preferred = null)
    {
        if (preferred is { Length: > 0 })
        {
            return (preferred, Array.Empty<string>());
        }
        if (DefaultPaths.BundledPython is { } bundled) return (bundled, Array.Empty<string>());
        if (OperatingSystem.IsWindows())
        {
            // py -3：官方 launcher，装在 PATH 上。
            if (WhichOnPath("py.exe") is not null || WhichOnPath("py") is not null)
            {
                return ("py", ["-3"]);
            }
            if (WhichOnPath("python.exe") is { } python) return (python, Array.Empty<string>());
            return null;
        }
        if (WhichOnPath("python3") is { } py3) return (py3, Array.Empty<string>());
        if (WhichOnPath("python") is { } py) return (py, Array.Empty<string>());
        return null;
    }

    public static string? WhichOnPath(string name)
    {
        var path = System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate)) return candidate;
                if (!OperatingSystem.IsWindows() && File.Exists(candidate + ".exe")) return candidate + ".exe";
            }
            catch (ArgumentException)
            {
                // PATH 里有非法字符。
            }
        }
        return null;
    }

    /// <summary>按查找顺序找 CLI 目录（含 `kanjo/__init__.py`）。</summary>
    public static string? ResolveCliDirectory(string? configured = null)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var dir = DefaultPaths.ExpandTilde(configured.Trim());
            return Directory.Exists(dir) ? dir : null;
        }
        return DefaultPaths.ResolvedCliDirectory();
    }

    public bool CanRun(out string error)
    {
        // 自定义命令自带解释器：只要求工作目录（如果有）存在。
        if (Command is not null)
        {
            var directory = CommandWorkingDirectory;
            error = directory is null || Directory.Exists(directory)
                ? string.Empty
                : $"working directory does not exist: {directory}";
            return error.Length == 0;
        }
        if (PythonExecutable is null && ResolvePython() is null)
        {
            error = "Python not found: bundle <appdir>\\python\\python.exe, or install Python 3.";
            return false;
        }
        if (ResolveCliDirectory(WorkingDirectory) is null)
        {
            error = "Kanjo CLI directory not found: bundle <appdir>\\cli, repo cli/, or %LOCALAPPDATA%\\KanjoFamily\\cli.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    /// <summary>运行 `kanjo &lt;args...&gt;`。返回 stdout / stderr / 退出码。</summary>
    public CliResult Run(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default, string? stdinText = null) =>
        Launch(arguments, Timeout, Environment, stdinText,
            cancellationToken.CanBeCanceled ? cancellationToken : CancellationToken);

    /// <summary>错误信息里显示的命令（和 Mac 一样，自定义命令显示实际执行的那一行）。</summary>
    private string Display(IReadOnlyList<string> arguments) =>
        Command is { } custom && CustomCliCommand.Line(custom, arguments) is { } line
            ? line
            : "python -m kanjo " + string.Join(" ", arguments);

    /// <summary>
    /// Mac 上固定用 <c>.background</c> / <c>.utility</c> 的命令：磁盘扫描、清理已合并的工作树（别的清理不算）、
    /// 日志目录、手机快照。
    /// </summary>
    private static bool AlwaysBackground(IReadOnlyList<string> arguments) =>
        arguments is ["disk", "--json", ..] or ["disk", "clean", "--merged-worktrees", ..]
            or ["paths", ..] or ["export", "--mobile", ..];

    /// <summary>所有子命令的唯一启动点：自定义命令经 shell，否则内置 Python `-m kanjo`。</summary>
    private CliResult Launch(IReadOnlyList<string> arguments, TimeSpan timeout,
        IReadOnlyDictionary<string, string> environment, string? stdinText, CancellationToken cancellationToken,
        bool binaryStdout = false, bool background = false)
    {
        background |= Background || AlwaysBackground(arguments);
        if (Command is { } custom && CustomCliCommand.Line(custom, arguments) is { } line)
        {
            return CustomCliCommand.Run(line, CommandWorkingDirectory, timeout, environment, stdinText,
                cancellationToken, binaryStdout, background);
        }
        var python = PythonExecutable is null ? ResolvePython() : (PythonExecutable, PythonPrefixArguments);
        if (python is not { } py)
        {
            throw DataSourceError.LaunchFailed("Python not found: bundle <appdir>\\python\\python.exe, or install Python 3.");
        }
        var cwd = ResolveCliDirectory(WorkingDirectory);
        if (cwd is null)
        {
            throw DataSourceError.LaunchFailed(
                "Kanjo CLI directory not found: bundle <appdir>\\cli, repo cli/, or %LOCALAPPDATA%\\KanjoFamily\\cli.");
        }
        var fullArgs = py.Item2.Concat(["-m", DefaultModule]).Concat(arguments).ToList();
        return ProcessRunner.Run(py.Item1, fullArgs, cwd, timeout, environment, stdinText, cancellationToken,
            binaryStdout: binaryStdout, background: background);
    }

    /// <summary>运行并把失败 / 超时 / 空输出转成 <see cref="DataSourceError"/>。</summary>
    public CliResult RunChecked(IReadOnlyList<string> arguments, string emptyWhat = "Command output", CancellationToken cancellationToken = default, string? stdinText = null)
    {
        var display = Display(arguments);
        var result = Run(arguments, cancellationToken, stdinText);
        if (result.TimedOut)
        {
            throw DataSourceError.CommandTimedOut(display, (int)Timeout.TotalSeconds);
        }
        if (result.ExitCode != 0)
        {
            throw DataSourceError.CommandFailed(display, result.ExitCode, result.Stderr);
        }
        if (result.Stdout.Length == 0)
        {
            throw DataSourceError.EmptyInput(emptyWhat);
        }
        return result;
    }

    public UsageReport Export()
    {
        var result = RunChecked(["export"]);
        return ReportDecoder.Decode(result.StdoutBytes);
    }

    /// <summary>手机快照的导出参数（Mac 的 <c>CLIDataSource.mobileExportCommand</c>，顺序一致）。</summary>
    public static List<string> MobileExportArguments(bool hideProjectNames)
    {
        var args = new List<string> { "export", "--mobile", "--gzip" };
        if (hideProjectNames) args.Add("--hide-project-names");
        args.AddRange(["--reuse-within", "300"]);
        return args;
    }

    /// <summary>`export --mobile --gzip …`：返回 stdout 原始字节（gzip 过的快照 JSON）。</summary>
    public byte[] ExportMobile(bool hideProjectNames, CancellationToken cancellationToken = default)
    {
        var args = MobileExportArguments(hideProjectNames);
        var result = Launch(args, Timeout, Environment, null,
            cancellationToken.CanBeCanceled ? cancellationToken : CancellationToken, binaryStdout: true);
        if (result.TimedOut) throw DataSourceError.CommandTimedOut(Display(args), (int)Timeout.TotalSeconds);
        if (result.ExitCode != 0) throw DataSourceError.CommandFailed(Display(args), result.ExitCode, result.Stderr);
        return result.RawStdout is { Length: > 0 } bytes
            ? bytes
            : throw DataSourceError.EmptyInput("Mobile export output");
    }

    public DiskReport Disk(bool rescan = false, TimeSpan? maxAge = null, CancellationToken cancellationToken = default)
    {
        var args = new List<string> { "disk", "--json" };
        if (rescan) args.Add("--rescan");
        else if (maxAge is { } age) args.AddRange(["--max-age", ((int)age.TotalSeconds).ToString(CultureInfo.InvariantCulture)]);
        var result = RunChecked(args, cancellationToken: cancellationToken);
        return DiskDecoder.Decode(result.StdoutBytes);
    }

    public CleanResult DiskClean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null,
        bool mergedWorktrees = false)
    {
        var args = DiskCleanArguments(ids, olderThan, confirmed, onlyPaths, mergedWorktrees);
        var result = RunChecked(args, stdinText: DiskCleanInput(onlyPaths));
        return DiskDecoder.DecodeClean(result.StdoutBytes);
    }

    public static List<string> DiskCleanArguments(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null,
        bool mergedWorktrees = false)
    {
        var args = new List<string> { "disk", "clean" };
        args.AddRange(ids);
        if (mergedWorktrees) args.Add("--merged-worktrees");
        if (!string.IsNullOrEmpty(olderThan)) args.AddRange(["--older-than", olderThan]);
        if (onlyPaths is not null) args.AddRange(["--only-paths", "-"]);
        args.Add(confirmed ? "--yes" : "--dry-run");
        return args;
    }

    public static string? DiskCleanInput(IReadOnlyList<string>? onlyPaths) =>
        onlyPaths is null ? null : System.Text.Json.JsonSerializer.Serialize(onlyPaths);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Paths()
    {
        var result = RunChecked(["paths", "--json"]);
        return ReportDecoder.DecodePathsJson(result.StdoutBytes);
    }

    public IReadOnlyDictionary<string, IReadOnlyList<KnownPlan>> KnownPlans()
    {
        try
        {
            var result = Run(["config", "plans", "--json"]);
            if (result.TimedOut || result.ExitCode != 0) return KnownPlan.FallbackPlans;
            var decoded = ReportDecoder.DecodeKnownPlans(result.StdoutBytes);
            return decoded.Count == 0 ? KnownPlan.FallbackPlans : decoded;
        }
        catch (DataSourceError)
        {
            return KnownPlan.FallbackPlans;
        }
    }

    public void ConfigSet(string key, string value) => RunChecked(["config", "set", key, value], "config output");

    public void ConfigUnset(string key) => RunChecked(["config", "unset", key], "config output");

    /// <summary>运行 `kanjo &lt;args...&gt;`，可以临时覆盖超时并附加环境变量。</summary>
    public CliResult RunDetailed(IReadOnlyList<string> arguments, string emptyWhat, TimeSpan? timeout = null,
        IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        var limit = timeout ?? Timeout;
        var result = RunForReport(arguments, limit, extraEnvironment);
        var display = Display(arguments);
        if (result.TimedOut) throw DataSourceError.CommandTimedOut(display, (int)limit.TotalSeconds);
        if (result.ExitCode != 0) throw DataSourceError.CommandFailed(display, result.ExitCode, result.Stderr);
        if (result.Stdout.Length == 0) throw DataSourceError.EmptyInput(emptyWhat);
        return result;
    }

    /// <summary>`kanjo publish-usage --repo … [--file …] [--branch …]` 的参数（Mac 的 PublishCommand）。</summary>
    public static List<string> PublishUsageArguments(string repo, string? file, string? branch)
    {
        var args = new List<string> { "publish-usage", "--repo", repo.Trim() };
        if (!string.IsNullOrWhiteSpace(file)) args.AddRange(["--file", file.Trim()]);
        if (!string.IsNullOrWhiteSpace(branch)) args.AddRange(["--branch", branch.Trim()]);
        return args;
    }

    /// <summary>`kanjo report-family --url … [--member-label …]` 的参数（Mac 的 FamilyReportCommand）。</summary>
    public static List<string> ReportFamilyArguments(string url, string? memberLabel)
    {
        var args = new List<string> { "report-family", "--url", url.Trim() };
        if (!string.IsNullOrWhiteSpace(memberLabel)) args.AddRange(["--member-label", memberLabel.Trim()]);
        return args;
    }

    /// <summary>`kanjo publish-usage --repo … [--file …] [--branch …]`（超时 120 秒）。</summary>
    public string PublishUsage(string repo, string? file, string? branch) =>
        RunDetailed(PublishUsageArguments(repo, file, branch), "publish output",
            PublishStore.Timeout).Stdout;

    /// <summary>`kanjo report-family --url … [--member-label …]`（超时 45 秒），令牌只走环境变量。</summary>
    public string ReportFamily(string url, string? memberLabel, string token) =>
        RunDetailed(ReportFamilyArguments(url, memberLabel), "family report output",
            FamilyReportStore.Timeout, FamilyReportEnvironment(token)).Stdout;

    /// <summary>令牌只走环境变量（和 Mac 一样，永远不出现在命令行参数里）。</summary>
    public static Dictionary<string, string> FamilyReportEnvironment(string token) =>
        new(StringComparer.Ordinal) { ["KANJO_FAMILY_TOKEN"] = token.Trim() };

    /// <summary>
    /// 和 <see cref="PublishUsage"/> 一样，但把「超时 / 非 0 退出 / 空输出」原样交回给调用方：
    /// 发布到网站要自己决定错误文案（Mac 是 <c>recordFailure</c>，不是抛异常）。
    /// </summary>
    public CliResult RunPublishUsage(string repo, string file, string branch, bool background) =>
        RunForReport(PublishUsageArguments(repo, file, branch), PublishStore.Timeout, background: background);

    /// <summary>同上，用于家庭上报。</summary>
    public CliResult RunFamilyReport(string url, string? memberLabel, string token, bool background) =>
        RunForReport(ReportFamilyArguments(url, memberLabel), FamilyReportStore.Timeout,
            FamilyReportEnvironment(token), background);

    private CliResult RunForReport(IReadOnlyList<string> arguments, TimeSpan timeout,
        IReadOnlyDictionary<string, string>? extraEnvironment = null, bool background = false)
    {
        var env = new Dictionary<string, string>(Environment, StringComparer.Ordinal);
        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment) env[key] = value;
        }
        return Launch(arguments, timeout, env, null, CancellationToken, background: background);
    }
}
