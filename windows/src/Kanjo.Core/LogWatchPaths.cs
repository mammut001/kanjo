namespace Kanjo.Core;

/// <summary>
/// 文件监听的准入规则（Mac 的 <c>ReportStore.setupWatcher</c>）：只有 CLI 数据源、且没有 `--data` 覆盖时
/// 才监听日志目录；路径来自 CLI 的 `paths --json`，多 agent 重复的目录只留一份。
/// </summary>
public static class LogWatchPaths
{
    public static bool ShouldWatch(bool hasDataOverride, SourceKind sourceKind) =>
        !hasDataOverride && sourceKind == SourceKind.Cli;

    /// <summary>所有 agent 的日志目录去重（忽略大小写：Windows 路径不区分大小写）。</summary>
    public static IReadOnlyList<string> Flatten(IReadOnlyDictionary<string, IReadOnlyList<string>>? map)
    {
        if (map is null) return [];
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var paths in map.Values)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                if (seen.Add(path)) result.Add(path);
            }
        }
        return result;
    }

    /// <summary>只留下真实存在的目录（Mac 的 <c>LogWatcher.start</c> 也会过滤掉不存在的路径）。</summary>
    public static IReadOnlyList<string> Existing(IEnumerable<string> paths) =>
        paths.Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).ToList();
}

/// <summary>
/// 日志监听目录的获取状态（Mac 的 <c>WatcherPathsState</c>）：启动后才出现的 agent 目录要在之后的刷新里补取，
/// 不能只靠兜底定时器。可以从任何线程调用。
/// </summary>
public sealed class WatcherPathsState
{
    /// <summary>成功取到之后，再隔多久重新取一次。</summary>
    public static readonly TimeSpan RefetchInterval = TimeSpan.FromMinutes(30);

    private readonly object _lock = new();
    private HashSet<string>? _paths;
    private DateTimeOffset? _lastSuccess;
    private bool _isFetching;

    /// <summary>准备获取；<paramref name="force"/> 总是获取，否则只在从未成功或已过间隔时获取。</summary>
    public bool Begin(bool force, DateTimeOffset? now = null)
    {
        lock (_lock)
        {
            if (!force)
            {
                if (_isFetching) return false;
                var elapsed = (now ?? DateTimeOffset.UtcNow) - _lastSuccess;
                if (elapsed is { } e && e >= TimeSpan.Zero && e < RefetchInterval) return false;
            }
            _isFetching = true;
            return true;
        }
    }

    /// <summary>获取结束；null 表示失败。返回目录集合是否变了（需要重建监听）。</summary>
    public bool Finish(IReadOnlyList<string>? paths, DateTimeOffset? now = null)
    {
        lock (_lock)
        {
            _isFetching = false;
            if (paths is null) return false;
            var changed = _paths is null || !_paths.SetEquals(paths);
            _paths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
            _lastSuccess = now ?? DateTimeOffset.UtcNow;
            return changed;
        }
    }
}
