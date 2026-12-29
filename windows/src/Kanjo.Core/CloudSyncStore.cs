namespace Kanjo.Core;

public enum CloudSyncState
{
    Off,
    WaitingForICloud,
    /// <summary>Windows 独有：刚登录，等用户核对账户识别码。</summary>
    AwaitingConfirmation,
    Uploaded,
    Failed,
}

/// <summary>失败的种类：界面按平台换文案用。</summary>
public enum CloudSyncFailure
{
    NotConfigured,
    QuotaExceeded,
    Throttled,
    Other,
}

/// <summary>同步状态（Mac 的 <c>CloudSyncStore.Status</c>：off / waitingForICloud / uploaded / failed）。</summary>
public sealed record CloudSyncStatus(
    CloudSyncState State,
    DateTimeOffset? UploadedAt = null,
    string? Message = null,
    CloudSyncFailure? Failure = null)
{
    public static readonly CloudSyncStatus Off = new(CloudSyncState.Off);
    public static readonly CloudSyncStatus Waiting = new(CloudSyncState.WaitingForICloud);
    public static readonly CloudSyncStatus AwaitingConfirmation = new(CloudSyncState.AwaitingConfirmation);

    public static CloudSyncStatus Uploaded(DateTimeOffset at) => new(CloudSyncState.Uploaded, UploadedAt: at);

    public static CloudSyncStatus Failed(string message, CloudSyncFailure failure = CloudSyncFailure.Other) =>
        new(CloudSyncState.Failed, Message: message, Failure: failure);
}

/// <summary>
/// iCloud 同步的状态机（移植 Mac 的 <c>CloudSyncStore</c>）：15 分钟节流、按内容去重、
/// 上传中来的新报告只留最后一份、开关或「隐藏项目名」变了就重传。
/// 和 Mac 的区别：iCloud 账户是否可用 = 本机有没有登录令牌；没有 iCloud KVS 这条备用通道；
/// 每次登录后要用户核对账户识别码，确认过才导出和上传。
/// </summary>
public sealed class CloudSyncStore
{
    public static readonly TimeSpan UploadInterval = TimeSpan.FromMinutes(15);
    /// <summary>服务器说限流但没给 retryAfter 时等这么久。</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromMinutes(5);

    private readonly AppSettings _settings;
    private readonly CloudKitWebClient _client;
    private readonly Func<bool, byte[]> _export;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string> _deviceName;
    private readonly bool _isPreview;
    private readonly object _lock = new();
    private bool _inFlight;
    private UsageReport? _pendingReport;
    private bool _forceNextUpload;
    /// <summary>重置上传状态一次加一：进行中的那次不能再把旧的指纹写回去。</summary>
    private int _generation;
    private DateTimeOffset? _retryNotBefore;

    /// <param name="exportMobile">参数是「隐藏项目名」，返回 gzip 快照（<see cref="CliRunner.ExportMobile"/>）。</param>
    /// <param name="isPreview">截图或测试用的 defaults suite：和 Mac 一样不同步。</param>
    public CloudSyncStore(AppSettings settings, CloudKitWebClient client, Func<bool, byte[]> exportMobile,
        bool isPreview = false, Func<DateTimeOffset>? clock = null, Func<string>? deviceName = null)
    {
        _settings = settings;
        _client = client;
        _export = exportMobile;
        _isPreview = isPreview;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _deviceName = deviceName ?? (() => SnapshotDevice.DeviceName);
        Status = IsEnabled ? EnabledStatus() : CloudSyncStatus.Off;
    }

    public CloudSyncStatus Status { get; private set; }

    /// <summary>当前 iCloud 账户识别码（<see cref="ICloudAccountCode"/>），设置页显示，方便和手机核对。</summary>
    public string? AccountCode { get; private set; }

    /// <summary>状态或识别码变了。可能在后台线程触发。</summary>
    public event Action? Changed;

    public bool IsEnabled =>
        _settings.Bool(SettingsKeys.CloudSyncEnabled, SettingsDefaults.CloudSyncEnabled);

    public bool HideProjectNames =>
        _settings.Bool(SettingsKeys.CloudSyncHideProjectNames, SettingsDefaults.CloudSyncHideProjectNames);

    public bool IsConfigured => _client.IsConfigured;

    public bool IsSignedIn => _client.IsSignedIn;

    /// <summary>要不要给出「登录 iCloud」入口：没配 API token 就没有。</summary>
    public bool CanSignIn => !_isPreview && _client.IsConfigured && !_client.IsSignedIn;

    /// <summary>这一次登录的账户用户确认过了（下一次登录和退出都会撤掉）。</summary>
    public bool HasConfirmedAccount =>
        _settings.GetString(SettingsKeys.CloudSyncConfirmedAccount) is { Length: > 0 };

    /// <summary>已经登录，但这个账户还没经用户确认（或识别码和确认过的那个不一样）。</summary>
    public bool NeedsConfirmation => !_isPreview && _client.IsSignedIn && !IsConfirmed(AccountCode);

    /// <summary>用户核对过识别码、点了确认。只认正在显示的那个识别码；返回是否生效。</summary>
    public bool ConfirmAccount(string code)
    {
        if (_isPreview || !_client.IsSignedIn) return false;
        lock (_lock)
        {
            if (AccountCode != code) return false;
            _settings.Set(SettingsKeys.CloudSyncConfirmedAccount, code);
        }
        ResetUploadState();
        SetStatus(IsEnabled ? CloudSyncStatus.Waiting : CloudSyncStatus.Off);
        return true;
    }

    /// <summary>识别码这次没取到（null）时认之前的确认：令牌还是那一次登录的。</summary>
    private bool IsConfirmed(string? accountCode) =>
        _settings.GetString(SettingsKeys.CloudSyncConfirmedAccount) is { Length: > 0 } confirmed &&
        (accountCode is null || accountCode == confirmed);

    /// <summary>开关的值由设置页自己写；这里只跟着改状态。</summary>
    public void SetEnabled(bool enabled) => SetStatus(enabled ? EnabledStatus() : CloudSyncStatus.Off);

    /// <summary>开关打开或「隐藏项目名」变了时调用，让下一次刷新一定导出并重传。</summary>
    public void ResetUploadState()
    {
        lock (_lock)
        {
            _settings.Remove(SettingsKeys.CloudSyncLastUploadHash);
            _settings.Remove(SettingsKeys.CloudSyncLastFingerprint);
            _forceNextUpload = true;
            _generation++;
        }
    }

    /// <summary>Apple 托管的登录页；用浏览器打开，回调里的令牌交给 <see cref="CompleteSignIn"/>。</summary>
    public Task<Uri> GetSignInUrlAsync(CancellationToken cancellationToken = default) =>
        _client.GetSignInUrlAsync(cancellationToken);

    /// <summary>
    /// 登录完成。可能换了账户，所以当作从没传过、也没确认过；
    /// 之后要 <see cref="ConfirmAccount"/> 才会上传。
    /// </summary>
    public void CompleteSignIn(string webAuthToken)
    {
        if (_isPreview || !_client.IsConfigured) return;
        // 先撤掉确认再换令牌：进行中的刷新不能带着新账户、旧确认往下走。
        _settings.Remove(SettingsKeys.CloudSyncConfirmedAccount);
        _client.SignIn(webAuthToken);
        ResetUploadState();
        lock (_lock) _retryNotBefore = null;
        SetAccountCode(null);
        SetStatus(IsEnabled ? CloudSyncStatus.AwaitingConfirmation : CloudSyncStatus.Off);
    }

    public void SignOut()
    {
        _settings.Remove(SettingsKeys.CloudSyncConfirmedAccount);
        _client.SignOut();
        ResetUploadState();
        SetAccountCode(null);
        SetStatus(IsEnabled ? EnabledStatus() : CloudSyncStatus.Off);
    }

    public async Task LoadAccountCodeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || _isPreview || !_client.IsSignedIn)
        {
            SetAccountCode(null);
            return;
        }
        if (IsBackingOff()) return;
        try
        {
            await FetchAccountCodeAsync(cancellationToken).ConfigureAwait(false);
            if (IsEnabled && NeedsConfirmation) SetStatus(CloudSyncStatus.AwaitingConfirmation);
        }
        catch (CloudKitException e)
        {
            BackOff(e);
            if (e.Kind == CloudKitErrorKind.SignedOut) ShowSignedOut();
        }
    }

    /// <summary>每次用量刷新成功后调用。已经在传时只记下最后一份报告，传完接着处理。</summary>
    public async Task ReportDidRefreshAsync(UsageReport report, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            SetStatus(CloudSyncStatus.Off);
            return;
        }
        if (_isPreview) return;
        lock (_lock)
        {
            if (_inFlight)
            {
                _pendingReport = report;
                return;
            }
            _inFlight = true;
        }

        var next = report;
        try
        {
            while (true)
            {
                await PerformSyncAsync(next, cancellationToken).ConfigureAwait(false);
                lock (_lock)
                {
                    if (_pendingReport is null)
                    {
                        _inFlight = false;
                        return;
                    }
                    next = _pendingReport;
                    _pendingReport = null;
                }
            }
        }
        catch
        {
            lock (_lock)
            {
                _inFlight = false;
                _pendingReport = null;
            }
            throw;
        }
    }

    private async Task PerformSyncAsync(UsageReport report, CancellationToken cancellationToken)
    {
        int? bound = null; // 这一轮用的是哪一次登录。
        try
        {
            if (!IsEnabled)
            {
                SetStatus(CloudSyncStatus.Off);
                return;
            }
            if (!_client.IsConfigured)
            {
                SetStatus(NotConfigured());
                return;
            }
            // 先记下是哪一次登录，再看确认：之后换了账户，这一轮的请求发不出去。
            var session = _client.Session;
            bound = session;
            // 看登录令牌只读本机，放在节流前面：退出登录后马上显示「等待 iCloud」。
            if (!_client.IsSignedIn)
            {
                ShowSignedOut();
                return;
            }
            if (IsBackingOff()) return;
            // 还没核对过账户：只取识别码给设置页显示，什么都不导出、不上传。
            if (!IsConfirmed(AccountCode))
            {
                await FetchAccountCodeAsync(cancellationToken).ConfigureAwait(false);
                if (SignInChanged(session)) return;
                SetStatus(IsEnabled ? CloudSyncStatus.AwaitingConfirmation : CloudSyncStatus.Off);
                return;
            }

            var fingerprint = SyncFingerprint.Make(report);
            bool force;
            int generation;
            lock (_lock)
            {
                force = _forceNextUpload;
                _forceNextUpload = false;
                generation = _generation;
            }
            if (!force &&
                StoredUploadDate() is { } last &&
                _clock() - last < UploadInterval &&
                _settings.GetString(SettingsKeys.CloudSyncLastFingerprint) == fingerprint)
            {
                SetStatus(CloudSyncStatus.Uploaded(last));
                return;
            }

            await FetchAccountCodeAsync(cancellationToken).ConfigureAwait(false);
            if (SignInChanged(session)) return;
            if (!IsConfirmed(AccountCode))
            {
                SetStatus(IsEnabled ? CloudSyncStatus.AwaitingConfirmation : CloudSyncStatus.Off);
                return;
            }
            var hide = HideProjectNames;
            var payload = await Task.Run(() => _export(hide), cancellationToken).ConfigureAwait(false);
            var json = SnapshotPayload.Decompress(payload);
            var hash = SnapshotPayload.ContentHash(json, payload);

            // 导出期间用户关了同步、改了「隐藏项目名」或换了账户：这一份不发。
            if (!IsEnabled)
            {
                SetStatus(CloudSyncStatus.Off);
                return;
            }
            lock (_lock)
            {
                if (generation != _generation || hide != HideProjectNames)
                {
                    _forceNextUpload = true;
                    return;
                }
            }

            if (hash == _settings.GetString(SettingsKeys.CloudSyncLastUploadHash))
            {
                Remember(generation, hash, fingerprint);
                if (StoredUploadDate() is { } previous) SetStatus(CloudSyncStatus.Uploaded(previous));
                return;
            }

            var mobile = ReportDecoder.Decode(json);
            var snapshot = new SnapshotRecord(
                SnapshotDevice.DeviceID(_settings),
                _deviceName(),
                ReportDates.ParseTimestamp(mobile.GeneratedAt) ?? _clock(),
                mobile.SchemaVersion,
                payload);
            await _client.SaveSnapshotAsync(snapshot, cancellationToken, session).ConfigureAwait(false);

            var uploaded = _clock();
            // records/modify 发出去以后才退出或换了登录：请求照样成功，但上传时间和状态归现在这次。
            // 在锁里判断和写：退出 / 登录要先过 ResetUploadState 的锁才写状态，不会被这里盖掉。
            lock (_lock)
            {
                if (SignInChanged(session)) return;
                Remember(generation, hash, fingerprint);
                _settings.Set(SettingsKeys.CloudSyncLastUploadedAt, uploaded.ToUnixTimeMilliseconds() / 1000.0);
                SetStatus(IsEnabled ? CloudSyncStatus.Uploaded(uploaded) : CloudSyncStatus.Off);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CloudKitException e)
        {
            // 上传途中重新登录 / 退出（包括上一次登录的请求这时才失败）：状态由那边写。
            if (bound is { } session && SignInChanged(session)) return;
            BackOff(e);
            if (!IsEnabled)
            {
                SetStatus(CloudSyncStatus.Off);
                return;
            }
            switch (e.Kind)
            {
                case CloudKitErrorKind.SignedOut:
                    ShowSignedOut();
                    break;
                case CloudKitErrorKind.NotConfigured:
                    SetStatus(NotConfigured());
                    break;
                case CloudKitErrorKind.QuotaExceeded:
                    SetStatus(CloudSyncStatus.Failed(L10n.Tr("settings.sync.status.quota_exceeded"),
                        CloudSyncFailure.QuotaExceeded));
                    break;
                case CloudKitErrorKind.Throttled:
                    SetStatus(CloudSyncStatus.Failed(e.Message, CloudSyncFailure.Throttled));
                    break;
                default:
                    SetStatus(CloudSyncStatus.Failed(e.Message));
                    break;
            }
        }
        catch (Exception e)
        {
            SetStatus(IsEnabled ? CloudSyncStatus.Failed(e.Message) : CloudSyncStatus.Off);
        }
    }

    /// <summary>登录换过了（退出或重新登录）：这一轮到此为止，只记着下次一定重传。</summary>
    private bool SignInChanged(int session)
    {
        if (session == _client.Session) return false;
        lock (_lock) _forceNextUpload = true;
        return true;
    }

    /// <summary>识别码拿不到不挡上传（Mac 的 <c>try?</c>）；掉登录和限流除外。</summary>
    private async Task FetchAccountCodeAsync(CancellationToken cancellationToken)
    {
        if (AccountCode is not null) return;
        var session = _client.Session;
        try
        {
            var name = await _client.CurrentUserRecordNameAsync(cancellationToken).ConfigureAwait(false);
            // 期间换过登录：这个识别码是上一个账户的，不能拿给用户核对。
            if (session != _client.Session) return;
            SetAccountCode(ICloudAccountCode.Make(name));
        }
        catch (CloudKitException e) when (e.Kind is not (CloudKitErrorKind.SignedOut or CloudKitErrorKind.Throttled))
        {
            // 下次再取。
        }
    }

    private void Remember(int generation, string hash, string fingerprint)
    {
        lock (_lock)
        {
            if (generation != _generation) return;
            _settings.Set(SettingsKeys.CloudSyncLastUploadHash, hash);
            _settings.Set(SettingsKeys.CloudSyncLastFingerprint, fingerprint);
        }
    }

    private CloudSyncStatus EnabledStatus()
    {
        if (!_client.IsConfigured) return NotConfigured();
        if (!_client.IsSignedIn) return CloudSyncStatus.Waiting;
        if (!_isPreview && !IsConfirmed(AccountCode)) return CloudSyncStatus.AwaitingConfirmation;
        return StoredUploadDate() is { } at ? CloudSyncStatus.Uploaded(at) : CloudSyncStatus.Waiting;
    }

    private static CloudSyncStatus NotConfigured() =>
        CloudSyncStatus.Failed(WindowsL10n.Tr("settings.sync.status.not_configured"), CloudSyncFailure.NotConfigured);

    private void ShowSignedOut()
    {
        SetAccountCode(null);
        SetStatus(CloudSyncStatus.Waiting);
    }

    private bool IsBackingOff()
    {
        lock (_lock) return _retryNotBefore is { } notBefore && _clock() < notBefore;
    }

    private void BackOff(CloudKitException e)
    {
        if (e.RetryAfter is null && e.Kind != CloudKitErrorKind.Throttled) return;
        lock (_lock) _retryNotBefore = _clock() + (e.RetryAfter ?? DefaultRetryAfter);
    }

    private DateTimeOffset? StoredUploadDate()
    {
        var seconds = _settings.GetDouble(SettingsKeys.CloudSyncLastUploadedAt) ?? 0;
        return seconds > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000)) : null;
    }

    private void SetStatus(CloudSyncStatus status)
    {
        if (Status == status) return;
        Status = status;
        Changed?.Invoke();
    }

    private void SetAccountCode(string? code)
    {
        if (AccountCode == code) return;
        AccountCode = code;
        Changed?.Invoke();
    }
}
