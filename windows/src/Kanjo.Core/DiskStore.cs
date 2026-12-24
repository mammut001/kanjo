namespace Kanjo.Core;

/// <summary>
/// 磁盘报告的独立预取：同一时刻只跑一个扫描，扫描中来的请求排队（强制扫描优先），
/// 和 Mac 版 <c>DiskStore</c> 的行为一致。线程安全；UI 只读属性 + 订阅 <see cref="Changed"/>。
/// </summary>
public sealed class DiskStore
{
    private readonly object _lock = new();
    private readonly Func<bool, (IDiskSource Source, string Description)> _makeSource;
    private readonly DiskReportCache? _cache;

    private DiskReportState _state;
    private string? _error;
    private DateTimeOffset? _lastRefresh;
    private string _sourceDescription = "";
    private IDiskSource? _source;
    /// <summary>最近一次扫描开始时的数据源标识（不带 --rescan 的描述：命令和工作目录）。</summary>
    private string? _sourceKey;
    private int _generation;
    private CancellationTokenSource? _refreshCancellation;
    private bool _running;
    private bool _pending;
    private bool _pendingRescan;
    /// <summary>自动清理已合并 worktree 的开关（null = 这个来源从不清理，比如 --disk-data 演示）。</summary>
    private readonly Func<bool>? _autoCleanMerged;
    private bool _autoCleanRunning;
    private HashSet<string> _autoCleanLastAttempt = new(StringComparer.Ordinal);
    private AutoCleanRecord? _autoCleanRecord;

    /// <summary>状态变化（开始 / 结束刷新、错误）。可能在后台线程触发。</summary>
    public event Action? Changed;

    public DiskStore(
        Func<bool, (IDiskSource Source, string Description)> makeSource,
        DiskReportCache? cache = null,
        DiskReport? initial = null,
        Func<bool>? autoCleanMerged = null)
    {
        _makeSource = makeSource;
        _cache = cache;
        _autoCleanMerged = autoCleanMerged;
        _state = new DiskReportState(initial ?? cache?.Load());
    }

    /// <summary>上一次后台自动清理的结果，Disk 页显示一次，用户关掉后清空。</summary>
    public AutoCleanRecord? AutoCleanRecord
    {
        get { lock (_lock) return _autoCleanRecord; }
    }

    public void DismissAutoCleanRecord()
    {
        lock (_lock) _autoCleanRecord = null;
        NotifyChanged();
    }

    public DiskReport? Report
    {
        get { lock (_lock) return _state.Report; }
    }

    public bool HasReport => Report is not null;

    public bool IsLoading
    {
        get { lock (_lock) return _state.IsLoading; }
    }

    public bool IsRescanning
    {
        get { lock (_lock) return _state.IsRescanning; }
    }

    public string? Error
    {
        get { lock (_lock) return _error; }
    }

    /// <summary>当前时钟（默认 UtcNow）；测试可替换它来固定 <see cref="LastRefresh"/>。</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public DateTimeOffset? LastRefresh
    {
        get { lock (_lock) return _lastRefresh; }
    }

    public string SourceDescription
    {
        get { lock (_lock) return _sourceDescription; }
    }

    public bool IsStale(TimeSpan? maxAge = null, DateTimeOffset? now = null)
    {
        if (Report is not { } report) return true;
        var date = ReportDates.ParseTimestamp(report.ScannedAt ?? report.GeneratedAt);
        if (date is null) return true;
        return (now ?? DateTimeOffset.UtcNow) - date.Value > (maxAge ?? TimeSpan.FromHours(6));
    }

    /// <summary>请求一次刷新。扫描中再请求会排队（<paramref name="rescan"/> 为 true 时排队的也强制重扫）。</summary>
    public void Refresh(bool rescan = false)
    {
        lock (_lock)
        {
            if (_running)
            {
                _pending = true;
                if (rescan) _pendingRescan = true;
                return;
            }
            _running = true;
        }
        _ = Task.Run(() => LoopAsync(rescan));
    }

    /// <summary>同步刷新：跑完（含排队的请求）才返回。截图 / 测试用。</summary>
    public void RefreshBlocking(bool rescan = false)
    {
        lock (_lock)
        {
            if (_running)
            {
                _pending = true;
                if (rescan) _pendingRescan = true;
                return;
            }
            _running = true;
        }
        LoopAsync(rescan).GetAwaiter().GetResult();
    }

    private async Task LoopAsync(bool rescan)
    {
        var force = rescan;
        var completed = false;
        try
        {
            while (true)
            {
                await RunOnceAsync(force).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_pending)
                    {
                        force = _pendingRescan;
                        _pending = false;
                        _pendingRescan = false;
                    }
                    else
                    {
                        _running = false;
                        completed = true;
                        return;
                    }
                }
            }
        }
        finally
        {
            if (!completed)
            {
                lock (_lock)
                {
                    _running = false;
                    _pending = false;
                    _pendingRescan = false;
                }
            }
        }
    }

    private async Task RunOnceAsync(bool rescan)
    {
        int generation;
        CancellationTokenSource cancellation;
        lock (_lock)
        {
            if (!_state.BeginRefresh()) return;
            generation = _generation;
            cancellation = new CancellationTokenSource();
            _refreshCancellation = cancellation;
            _sourceKey = SourceKey();
        }
        NotifyChanged();

        DiskReport? loaded = null;
        string? error = null;
        try
        {
            var (source, description) = _makeSource(rescan);
            lock (_lock)
            {
                // 中途换了数据源：这个已经作废，清理操作不能再用它。
                if (_generation == generation)
                {
                    _source = source;
                    _sourceDescription = description;
                }
            }
            var report = await Task.Run(() => source is ICancellableDiskSource cancellable
                ? cancellable.Load(cancellation.Token) : source.Load()).ConfigureAwait(false);
            if (CurrentGeneration() == generation)
            {
                loaded = report;
                _cache?.Save(report);
            }
        }
        catch (Exception e)
        {
            if (CurrentGeneration() == generation) error = e.Message;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_refreshCancellation, cancellation)) _refreshCancellation = null;
                cancellation.Dispose();
                if (CurrentGenerationLocked() == generation)
                {
                    _error = error;
                    _state.FinishRefresh(loaded);
                    if (loaded is not null) _lastRefresh = Clock();
                }
                else
                {
                    _state.FinishRefresh(null);
                }
            }
        }
        NotifyChanged();
        if (loaded is not null) AutoCleanMergedAfter(loaded);
    }

    /// <summary>
    /// 打开「自动清理已合并的工作树」后，每次扫描完成都在后台跑一次
    /// <c>disk clean --merged-worktrees --yes</c>。CLI 会重新扫描并重新检查每个 worktree，
    /// 这里只决定要不要启动。
    /// </summary>
    private void AutoCleanMergedAfter(DiskReport report)
    {
        if (_autoCleanMerged is null) return;
        var enabled = _autoCleanMerged();
        lock (_lock)
        {
            if (_autoCleanRunning) return;
            var ids = MergedWorktreeAutoClean.Candidates(enabled, report, _autoCleanLastAttempt);
            if (ids is null) return;
            _autoCleanLastAttempt = ids;
            _autoCleanRunning = true;
        }
        _ = Task.Run(() =>
        {
            try
            {
                var result = CleanMergedWorktrees(confirmed: true);
                if (result.Moved.Count == 0) return;
                lock (_lock) _autoCleanRecord = new AutoCleanRecord(result, DateTimeOffset.Now);
                NotifyChanged();
                RefreshAfterClean();
            }
            catch (Exception e)
            {
                System.Diagnostics.Trace.WriteLine($"kanjo: merged worktree auto-clean failed: {e.Message}");
            }
            finally
            {
                lock (_lock) _autoCleanRunning = false;
            }
        });
    }

    private void NotifyChanged()
    {
        var handler = Changed;
        if (handler is null) return;
        foreach (Action subscriber in handler.GetInvocationList())
        {
            try
            {
                subscriber();
            }
            catch (Exception e)
            {
                System.Diagnostics.Trace.WriteLine($"kanjo: disk store subscriber failed: {e.Message}");
            }
        }
    }

    private int CurrentGeneration()
    {
        lock (_lock) return _generation;
    }

    private int CurrentGenerationLocked() => _generation;

    /// <summary>清理：先 dry-run（confirmed=false），用户确认后再带 --yes。文件来源会拒绝。</summary>
    public CleanResult Clean(IReadOnlyList<string> ids, string? olderThan, bool confirmed, IReadOnlyList<string>? onlyPaths = null)
    {
        IDiskSource source;
        lock (_lock) source = _source ?? _makeSource(false).Source;
        return source.Clean(ids, olderThan, confirmed, onlyPaths);
    }

    /// <summary>`disk clean --merged-worktrees`，同样先 dry-run（confirmed=false）再确认。</summary>
    public CleanResult CleanMergedWorktrees(bool confirmed, IReadOnlyList<string>? onlyPaths = null)
    {
        IDiskSource source;
        lock (_lock) source = _source ?? _makeSource(false).Source;
        return source.CleanMergedWorktrees(confirmed, onlyPaths);
    }

    /// <summary>清理成功后：丢掉应用侧磁盘报告缓存，再强制重扫。</summary>
    public void RefreshAfterClean()
    {
        _cache?.Invalidate();
        Refresh(rescan: true);
    }

    /// <summary>
    /// 设置改动后调用（Mac 的 <c>DiskStore.applySettings</c>）：只有磁盘命令或工作目录变了，
    /// 才作废旧数据源仍在运行的扫描，并用新数据源补跑一次；没变就什么都不动。
    /// </summary>
    public void ApplySettings()
    {
        var key = SourceKey();
        lock (_lock)
        {
            if (key == _sourceKey) return;
            _sourceKey = key;
            _generation++;
            _refreshCancellation?.Cancel();
            _source = null;
            // 已经排队的强制重扫保持强制。
            if (_state.IsLoading) _pending = true;
        }
    }

    /// <summary>当前设置下的数据源标识；造不出数据源时为 null（扫描本身会报错）。</summary>
    private string? SourceKey()
    {
        try
        {
            return _makeSource(false).Description;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine($"kanjo: disk source unavailable: {e.Message}");
            return null;
        }
    }
}
