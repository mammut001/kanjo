using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace Kanjo.Core;

/// <summary>`kanjo agy-account switch` 的参数（Swift <c>AgyAccountCommand</c>）。</summary>
public static class AgyAccountCommand
{
    public static List<string> SwitchArguments(string email, bool quitRunning = false)
    {
        var args = new List<string> { "agy-account", "switch", email.Trim(), "--json" };
        if (quitRunning) args.Add("--quit-running");
        return args;
    }
}

/// <summary>账号分区底部那句话：成功与否和要显示的文字。</summary>
public sealed record AgySwitchStatus(bool Success, string Message);

/// <summary>等用户决定的确认框。<see cref="Running"/> 为 null 表示进程列表读不到（不是 0）。</summary>
public sealed record AgySwitchConfirmation(string Email, int? Running);

/// <summary>
/// Antigravity 账号切换的进行状态（Mac <c>QuotaCard</c> 的 requestSwitch / switchAccount）。
/// 凭据全部由 CLI 处理，这里只数 agy 进程、跑命令、把结果变成一句话。
/// 状态放在这里而不是卡片上：卡片随页面重建。成员只在 UI 线程上访问（见 <see cref="Dispatch"/>）。
/// </summary>
public sealed class AgyAccountSwitcher
{
    /// <summary>Windows 上 agy 把登录存在哪里还没有实机核对过：默认关闭，这个环境变量是 "1" 才开。</summary>
    public const string EnableVariable = "KANJO_AGY_WINDOWS_SWITCH";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    public static bool IsEnabled(Func<string, string?>? environment = null) =>
        (environment ?? Environment.GetEnvironmentVariable)(EnableVariable) == "1";

    private readonly Func<IReadOnlyList<string>, CliResult> _run;
    private readonly Func<int?> _countRunning;

    public AgyAccountSwitcher(Func<IReadOnlyList<string>, CliResult> run, Func<int?>? countRunning = null)
    {
        _run = run;
        _countRunning = countRunning ?? CountRunningAgy;
    }

    /// <summary>数进程和跑 CLI 放哪里（测试换成原地执行）。</summary>
    public Action<Action> Background { get; init; } = work => Task.Run(work);

    /// <summary>把结果切回 UI 线程。</summary>
    public Action<Action> Dispatch { get; init; } = work => work();

    /// <summary>下面三个属性变了。</summary>
    public event Action? Changed;

    /// <summary>切换成功：该重新读用量了。</summary>
    public event Action? Switched;

    /// <summary>正在切换（含等确认）的账号；非 null 时再点「切换」不起作用。</summary>
    public string? SwitchingEmail { get; private set; }

    public AgySwitchConfirmation? Confirmation { get; private set; }

    public AgySwitchStatus? Status { get; private set; }

    /// <summary>正在运行的 agy 会把旧登录写回去：有进程（或数不出来）时先问。</summary>
    public void Request(string email)
    {
        if (SwitchingEmail is not null) return;
        SwitchingEmail = email;
        Status = null;
        Changed?.Invoke();
        Background(() =>
        {
            int? running;
            try
            {
                running = _countRunning();
            }
            catch (Exception)
            {
                running = null;
            }
            Dispatch(() =>
            {
                if (running == 0)
                {
                    Run(email, quitRunning: false);
                    return;
                }
                Confirmation = new AgySwitchConfirmation(email, running);
                Changed?.Invoke();
            });
        });
    }

    /// <summary>回答确认框。数不出进程时没有「全部退出」这个选项。</summary>
    public void Confirm(bool quitRunning)
    {
        if (Confirmation is not { } pending) return;
        if (quitRunning && pending.Running is null) return;
        Confirmation = null;
        Run(pending.Email, quitRunning);
    }

    public void Cancel()
    {
        if (Confirmation is null) return;
        Confirmation = null;
        SwitchingEmail = null;
        Changed?.Invoke();
    }

    /// <summary>卡片收起：没回答的确认框算取消，上一次的结果丢掉（Mac 的 @State）。进行中的切换不受影响。</summary>
    public void CardClosed()
    {
        if (Confirmation is null && Status is null) return;
        if (Confirmation is not null) SwitchingEmail = null;
        Confirmation = null;
        Status = null;
        Changed?.Invoke();
    }

    private void Run(string email, bool quitRunning)
    {
        Changed?.Invoke();
        Background(() =>
        {
            AgySwitchStatus status;
            try
            {
                status = Describe(_run(AgyAccountCommand.SwitchArguments(email, quitRunning)));
            }
            catch (Exception e)
            {
                status = new AgySwitchStatus(false, e.Message);
            }
            Dispatch(() =>
            {
                SwitchingEmail = null;
                Status = status;
                Changed?.Invoke();
                if (status.Success) Switched?.Invoke();
            });
        });
    }

    /// <summary>
    /// 正在运行的 <c>agy</c> 进程数；进程列表读不到时返回 null（不能当成 0）。
    /// 和 CLI 一个口径：确认属于别的用户的不算（凭据按用户分开，它写不到这一份）。
    /// </summary>
    public static int? CountRunningAgy()
    {
        try
        {
            var processes = Process.GetProcessesByName("agy");
            var count = CountOwn(processes.Select(p => p.Id), OwnerSid, OwnerSid(Environment.ProcessId));
            foreach (var process in processes) process.Dispose();
            return count;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>属主读不出（可能是自己以管理员身份开的会话）的照样算。</summary>
    public static int CountOwn(IEnumerable<int> processIds, Func<int, string?> ownerOf, string? self) =>
        processIds.Count(id => self is null || ownerOf(id) is not { } owner || owner == self);

    /// <summary>运行这个进程的用户 SID；读不出时返回 null。</summary>
    public static string? OwnerSid(int processId)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            if (!OpenProcessToken(process, TokenQuery, out var token)) return null;
            try
            {
                using var identity = new WindowsIdentity(token);
                return identity.User?.Value;
            }
            finally
            {
                CloseHandle(token);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>CLI 的结果变成一句话。出错时退出码是 1，但 JSON 照样在 stdout。</summary>
    public static AgySwitchStatus Describe(CliResult result, string? language = null)
    {
        if (result.TimedOut)
        {
            return new AgySwitchStatus(false, $"Command timed out after {(int)Timeout.TotalSeconds}s");
        }
        var stdout = result.Stdout.Trim();
        var stderr = result.Stderr.Trim();
        using var json = ParseObject(stdout) ?? ParseObject(stderr);

        if (result.ExitCode == 0 && Text(json, "status") == "ok")
        {
            // running_agy 为 null 是「不知道」：用不带数字的那句。
            var running = json!.RootElement.TryGetProperty("running_agy", out var value) &&
                          value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count)
                ? count
                : 0;
            return new AgySwitchStatus(true, running > 0
                ? WindowsL10n.TrL(language, "overview.agy.running_note", running)
                : WindowsL10n.TrL(language, "overview.agy.switched_note"));
        }

        var raw = Text(json, "message") ?? (stderr.Length > 0 ? stderr : stdout);
        var key = Text(json, "error") switch
        {
            { } code and ("no_saved_login" or "unsaved_login" or "unsupported_storage" or "unrecognized_login"
                or "login_too_large" or "credential_error" or "agy_list_unavailable") => "overview.agy." + code,
            // 带 quit_agy：有些会话已经被结束了，不能说「什么都没改」。
            "agy_still_running" => json!.RootElement.TryGetProperty("quit_agy", out var ended) &&
                                   ended.ValueKind == JsonValueKind.Number && ended.GetDouble() > 0
                ? "overview.agy.partly_ended"
                : "overview.agy.still_running",
            _ when raw.Contains("current login is not saved yet", StringComparison.Ordinal) =>
                "overview.agy.unsaved_login",
            _ => null,
        };
        var message = key is not null ? WindowsL10n.TrL(language, key)
            : raw.Length > 0 ? raw
            : WindowsL10n.TrL(language, "overview.agy.switch_failed");
        return new AgySwitchStatus(false, message);
    }

    private static JsonDocument? ParseObject(string text)
    {
        if (text.Length == 0) return null;
        try
        {
            var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonDocument? json, string name) =>
        json is not null && json.RootElement.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
