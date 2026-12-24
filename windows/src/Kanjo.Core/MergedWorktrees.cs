namespace Kanjo.Core;

/// <summary>
/// Disk 页顶部「N 个工作树已合并 · X 可清理」那一行用的数字（对应 Mac 的 <c>MergedWorktreeSummary</c>）。
/// </summary>
public sealed class MergedWorktreeSummary
{
    public MergedWorktreeSummary(DiskReport report)
    {
        var merged = report.AllEntries.Where(e => e.IsMergedWorktree).ToList();
        var ready = merged.Where(e => e.IsReclaimable).ToList();
        MergedCount = merged.Count;
        ReclaimableIds = ready.Select(e => e.Id).ToList();
        ReclaimableBytes = ready.Sum(e => e.Bytes);
    }

    /// <summary>分支已合并的 worktree 数（包括暂时被阻止的）。</summary>
    public int MergedCount { get; }

    /// <summary>其中现在就能清理的 id（已合并、没有改动、空闲）。</summary>
    public IReadOnlyList<string> ReclaimableIds { get; }

    public long ReclaimableBytes { get; }

    public bool IsEmpty => MergedCount == 0;

    public int ReclaimableCount => ReclaimableIds.Count;

    public string Text => L10n.TrL(null,
        MergedCount == 1 ? "disk.merged.summary.singular" : "disk.merged.summary.plural",
        MergedCount, Fmt.Bytes(ReclaimableBytes));
}

/// <summary>上一次后台自动清理的结果（Disk 页显示一次，用户关掉后清空）。</summary>
public sealed record AutoCleanRecord(CleanResult Result, DateTimeOffset Date);

/// <summary>自动清理已合并 worktree：何时运行、结果怎么说。</summary>
public static class MergedWorktreeAutoClean
{
    /// <summary>
    /// 打开开关且有可清理的已合并 worktree 时返回它们的 id。和上一次尝试的集合相同则返回 null，
    /// 这样 git 拒绝移除的 worktree 不会在每次扫描后被反复尝试。
    /// </summary>
    public static HashSet<string>? Candidates(bool enabled, DiskReport report, IReadOnlySet<string> lastAttempt)
    {
        if (!enabled) return null;
        var ids = new MergedWorktreeSummary(report).ReclaimableIds.ToHashSet(StringComparer.Ordinal);
        return ids.Count > 0 && !ids.SetEquals(lastAttempt) ? ids : null;
    }

    /// <summary>「已自动清理 3 个已合并的工作树，释放 2.1 GB · 14:05:09」。</summary>
    public static string Line(CleanResult result, DateTimeOffset date)
    {
        var count = result.Moved.Count;
        return L10n.TrL(null,
            count == 1 ? "disk.merged.auto_result.singular" : "disk.merged.auto_result.plural",
            count, Fmt.Bytes(result.FreedBytes), Fmt.Clock(date));
    }
}
