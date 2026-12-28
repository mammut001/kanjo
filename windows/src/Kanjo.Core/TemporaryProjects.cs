namespace Kanjo.Core;

/// <summary>
/// 工具每跑一次就新建的一次性目录（worktree、沙盒等），规则和 Mac 的 <c>TemporaryProjects.swift</c> 相同。
/// 按特征认，不认具体工具的名字。只有「路径缺失」不够：被移走或删掉的真实项目也缺失。
///
/// 没有 remote 的项目，满足下面任一条就算临时：
/// <list type="number">
/// <item>路径已缺失，且全部路径都是 <see cref="PathKinds.IsTemporaryPath"/>（worktrees / scratch 等目录里）。</item>
/// <item>属于一批机器命名的目录：同一个父目录下，把名字里的编号换成 <c>#</c> 后相同的目录至少 3 个，
/// 其中至少一半已缺失。只有最多 3 天有用量的项目才参与，长期使用的目录不算一次性。</item>
/// </list>
/// </summary>
public static class TemporaryProjects
{
    private const int MinBatch = 3;
    private const int MaxActiveDays = 3;

    /// <summary>
    /// 收进「临时」分组的项目 id。<paramref name="projects"/> 要传整份报告的项目，成批的判断才完整；
    /// 置顶过的留在列表里。Windows 的路径不分大小写，这里也不分。
    /// </summary>
    public static HashSet<string> Ids(IEnumerable<Project> projects, IEnumerable<string> pinned, string? home = null)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batches = new Dictionary<string, Batch>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            if (project.Remote is not null || !IsAbsolute(project.Id)) continue;
            if (project.PathMissing && project.Paths.Prepend(project.Id).All(p => PathKinds.IsTemporaryPath(p, home)))
            {
                result.Add(project.Id);
            }
            if (project.ByDay.Count > MaxActiveDays) continue;
            foreach (var (key, folder) in NumberedFolders(project.Id))
            {
                if (!batches.TryGetValue(key, out var batch)) batches[key] = batch = new Batch();
                batch.Add(project.Id, folder, project.PathMissing);
            }
        }
        foreach (var batch in batches.Values)
        {
            if (batch.IsDisposable) result.UnionWith(batch.Ids);
        }
        result.ExceptWith(pinned);
        return result;
    }

    private sealed class Batch
    {
        public List<string> Ids { get; } = [];

        /// <summary>目录名 → 是否缺失。同一目录下有多个项目时，有一个还在就算还在。</summary>
        private readonly Dictionary<string, bool> _folders = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string id, string folder, bool missing)
        {
            Ids.Add(id);
            _folders[folder] = _folders.GetValueOrDefault(folder, true) && missing;
        }

        public bool IsDisposable =>
            _folders.Count >= MinBatch && _folders.Values.Count(missing => missing) * 2 >= _folders.Count;
    }

    private static bool IsAbsolute(string path) =>
        path.StartsWith('/') || (path.Length > 1 && path[1] == ':');

    /// <summary>路径里每一层机器命名的目录：键是「父目录 + 名字模板」，值是目录名。</summary>
    private static IEnumerable<(string Key, string Folder)> NumberedFolders(string path)
    {
        var parts = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            if (NameTemplate(parts[i]) is { } template)
            {
                yield return (string.Join("/", parts.Take(i).Append(template)), parts[i]);
            }
        }
    }

    /// <summary>
    /// <c>run-1798173001-13179-0</c> → <c>run-#</c>；<c>job_a1b2c3d4</c> → <c>job-#</c>。
    /// 没有 6 位以上的编号时返回 null：<c>app-2</c>、<c>site-2026</c> 是人起的名字。
    /// </summary>
    public static string? NameTemplate(string name)
    {
        var tokens = new List<string>();
        var machineMade = false;
        foreach (var token in name.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries))
        {
            var digits = token.Count(char.IsAsciiDigit);
            var isId = digits > 0 && (token.All(char.IsAsciiHexDigit) || (token.Length >= 6 && digits >= 2));
            if (!isId)
            {
                tokens.Add(token);
                continue;
            }
            if (token.Length >= 6) machineMade = true;
            if (tokens.Count == 0 || tokens[^1] != "#") tokens.Add("#");
        }
        return machineMade ? string.Join("-", tokens) : null;
    }
}
