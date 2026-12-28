namespace Kanjo.Core;

/// <summary>
/// 临时目录分组（对应 Mac 的 <c>TemporaryProjects.swift</c>）。工具每跑一次就新建一个目录（worktree、沙盒等），
/// 目录清掉后每个都会变成一个「路径缺失」的项目。这里按特征认，不认具体工具的名字。
/// 只有「路径缺失」不够：被移走或删掉的真实项目也缺失。
///
/// 没有 remote 的项目，满足下面任一条就算临时：
/// 1. 路径已缺失，且全部路径都是 <see cref="PathKinds.IsTemporaryPath"/>（worktrees / scratch 等目录里）。
/// 2. 属于一批机器命名的目录：同一个父目录下，把名字里的编号换成 `#` 后相同的目录至少 3 个，
///    其中至少一半已缺失。只有最多 3 天有用量的项目才参与，长期使用的目录不算一次性。
/// </summary>
public static class TemporaryProjects
{
    internal const int MinBatch = 3;
    internal const int MaxActiveDays = 3;

    /// <summary>
    /// 收进「临时」分组的项目 id。<paramref name="projects"/> 要传整份报告的项目，成批的判断才完整；置顶过的留在列表里。
    /// </summary>
    public static HashSet<string> Ids(IEnumerable<Project> projects, ISet<string> pinned, string? home = null)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var batches = new Dictionary<string, Batch>(StringComparer.Ordinal);
        foreach (var p in projects)
        {
            if (p.Remote is not null || !IsAbsolute(p.Id)) continue;
            if (p.PathMissing && new[] { p.Id }.Concat(p.Paths).All(path => PathKinds.IsTemporaryPath(path, home)))
            {
                result.Add(p.Id);
            }
            if (p.ByDay.Count > MaxActiveDays) continue;
            foreach (var (key, folder) in NumberedFolders(p.Id))
            {
                if (!batches.TryGetValue(key, out var batch)) batches[key] = batch = new Batch();
                batch.Add(p.Id, folder, p.PathMissing);
            }
        }
        foreach (var batch in batches.Values)
        {
            if (batch.IsDisposable) result.UnionWith(batch.Members);
        }
        // 置顶的集合本身不分大小写（ProjectPrefs.Parse），这里直接用它判断。
        result.RemoveWhere(pinned.Contains);
        return result;
    }

    private sealed class Batch
    {
        public HashSet<string> Members { get; } = new(StringComparer.Ordinal);

        /// <summary>目录名 → 是否缺失。同一目录下有多个项目时，有一个还在就算还在。</summary>
        private readonly Dictionary<string, bool> _folders = new(StringComparer.Ordinal);

        public void Add(string id, string folder, bool missing)
        {
            Members.Add(id);
            _folders[folder] = _folders.GetValueOrDefault(folder, true) && missing;
        }

        public bool IsDisposable =>
            _folders.Count >= MinBatch && _folders.Values.Count(missing => missing) * 2 >= _folders.Count;
    }

    /// <summary>
    /// 绝对路径：POSIX `/...`、盘符 `C:\...` / `C:/...`，以及 UNC `\\server\share\...`
    /// （Mac 版的 isAbsolute 不认 UNC，Windows 上的项目经常是网络共享，所以补上）。
    /// </summary>
    private static bool IsAbsolute(string path) =>
        path.StartsWith('/') || (path.Length > 1 && path[1] == ':') || path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// 路径里每一层机器命名的目录：键是「父目录 + 名字模板」，值是目录名。
    /// Windows 路径（非 `/` 开头）的盘符、目录名都不分大小写，所以统一转大写再比较；POSIX 路径保持区分大小写。
    /// </summary>
    private static IEnumerable<(string Key, string Folder)> NumberedFolders(string path)
    {
        var windows = !path.StartsWith('/');
        var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var template = NameTemplate(parts[i]);
            if (template is null) continue;
            var key = string.Join("/", parts[..i].Append(template));
            if (windows) yield return ("w:" + key.ToUpperInvariant(), parts[i].ToUpperInvariant());
            else yield return ("p:" + key, parts[i]);
        }
    }

    /// <summary>`run-1798173001-13179-0` → `run-#`；`job_a1b2c3d4` → `job-#`。
    /// 没有 6 位以上的编号时返回 null：`app-2`、`site-2026` 是人起的名字。</summary>
    internal static string? NameTemplate(string name)
    {
        var tokens = new List<string>();
        var machineMade = false;
        foreach (var token in name.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries))
        {
            var digits = token.Count(char.IsAsciiDigit);
            var isHex = token.All(char.IsAsciiHexDigit);
            var isId = digits > 0 && (isHex || (token.Length >= 6 && digits >= 2));
            if (isId)
            {
                if (token.Length >= 6) machineMade = true;
                if (tokens.Count == 0 || tokens[^1] != "#") tokens.Add("#");
            }
            else
            {
                tokens.Add(token);
            }
        }
        return machineMade ? string.Join("-", tokens) : null;
    }
}
