using System.Collections;
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// 后台刷新可靠性：单调时钟、日志目录丢失 / 监听出错后的恢复、CLI 输出在孙进程占着管道时的处理、
/// 作业对象随应用结束、单实例连接超时。只用临时目录和本进程启动的小进程。
/// </summary>
public sealed class BackgroundReliabilityTests : KanjoTestCase
{
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    // ---- 1. 单调时钟 ----

    [Fact]
    public void TestMonotonicClockIgnoresWallClock()
    {
        long ticks = 1_000_000;
        var origin = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var clock = new MonotonicClock(() => ticks, origin);

        // 墙上时间往回拨一小时（这里根本不是输入）；单调读数只按真实经过的毫秒走。
        ticks += 30 * 60 * 1000;
        Assert.Equal(origin.AddMinutes(30), clock.Now);
    }

    [Fact]
    public void TestFallbackRefreshUsesMonotonicTimeAfterWallClockSetBack()
    {
        long ticks = 0;
        var mono = new MonotonicClock(() => ticks, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        var timers = new FakeBackgroundScheduler();
        using var engine = new RefreshEngine(timers, () => mono.Now, 30);
        var refreshes = new List<RefreshTrigger>();
        engine.RefreshRequested += trigger => refreshes.Add(trigger);
        engine.RestartFallbackTimer(30);

        engine.BeginRefresh();
        engine.EndRefresh(); // 上次刷新：单调 t=0

        // 墙上时钟回拨 1 小时与此无关：单调时间只过了 29 分钟，兜底不该触发。
        ticks += 29 * 60 * 1000;
        timers.Periodic!.Fire();
        Assert.Empty(refreshes);

        // 再过 1 分钟（单调时间共 30 分钟）：兜底应当触发，而不是等到墙上时间追上 90 分钟。
        ticks += 60 * 1000;
        timers.Periodic!.Fire();
        Assert.Single(refreshes);
    }

    [Fact]
    public void TestFileEventDelayUsesMonotonicTime()
    {
        long ticks = 0;
        var mono = new MonotonicClock(() => ticks, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
        var timers = new FakeBackgroundScheduler();
        using var engine = new RefreshEngine(timers, () => mono.Now, 30, TimeSpan.FromSeconds(60));
        engine.BeginRefresh();
        engine.EndRefresh(); // 上次刷新：单调 t=0

        ticks += 30_000;
        engine.OnFileEvent();

        // 文件事件在 t=30s；最小间隔要到 t=60s，所以排 30 秒后的刷新（与墙上时间无关）。
        var pending = timers.LastPending;
        Assert.NotNull(pending);
        Assert.Equal(TimeSpan.FromSeconds(30), pending!.Delay);
    }

    // ---- 2 / 3. 日志目录监听 ----

    private static object? PrivateField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target);

    [Fact]
    public async Task TestWatcherErrorSignalsRefreshAndRebuildsWatcher()
    {
        var factory = new FileSystemLogWatcherFactory { Coalesce = TimeSpan.FromMilliseconds(30) };
        var logs = TempDir();
        var signals = 0;
        using var watcher = factory.Start([logs], () => Interlocked.Increment(ref signals));
        Assert.NotNull(watcher);

        var path = watcher!.Paths[0];
        var dictionary = (IDictionary)PrivateField(watcher, "_watchers")!;
        var original = dictionary[path];
        var onError = watcher.GetType().GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // 模拟缓冲区溢出（FileSystemWatcher.Error）。
        onError.Invoke(watcher, [path, original, new InternalBufferOverflowException("simulated")]);

        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref signals) > 0, TimeSpan.FromSeconds(5)));
        Assert.True(watcher.IsActive);
        Assert.NotSame(original, dictionary[path]);

        // 重建后的 watcher 照常上报后续写入。
        var before = Volatile.Read(ref signals);
        File.WriteAllText(Path.Combine(logs, "after-error.jsonl"), "{}\n");
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref signals) > before, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task TestDeletedThenRecreatedDirectoryIsRecoveredWithoutFallbackTimer()
    {
        var factory = new FileSystemLogWatcherFactory
        {
            Coalesce = TimeSpan.FromMilliseconds(30),
            RecoveryInterval = TimeSpan.FromMilliseconds(100),
        };
        var root = TempDir();
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(logs);
        var signals = 0;
        using var watcher = factory.Start([logs], () => Interlocked.Increment(ref signals));
        Assert.NotNull(watcher);

        Directory.Delete(logs, true);
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref signals) > 0, TimeSpan.FromSeconds(10)));

        var afterDelete = Volatile.Read(ref signals);
        Directory.CreateDirectory(logs);
        // 目录回来后应当自己重新监听并再叫一次（不用等兜底定时器）。
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref signals) > afterDelete, TimeSpan.FromSeconds(10)));
        Assert.True(await WaitUntilAsync(() => watcher!.IsActive, TimeSpan.FromSeconds(5)));

        var beforeWrite = Volatile.Read(ref signals);
        File.WriteAllText(Path.Combine(logs, "recreated.jsonl"), "{}\n");
        Assert.True(await WaitUntilAsync(() => Volatile.Read(ref signals) > beforeWrite, TimeSpan.FromSeconds(10)));
    }

    // ---- 4. CLI 输出 ----

    [Fact]
    public void TestGrandchildHoldingPipeKeepsOutputReadSoFarAndIsNotCleanSuccess()
    {
        if (!OperatingSystem.IsWindows()) return;

        // 子进程先打印结果然后退出，但它开的后台 ping（孙进程）继承了管道，占着不放。
        var result = ProcessRunner.Run("cmd.exe", [], commandLine: "/d /c \"start /b ping -n 30 127.0.0.1 & echo HELLO_RESULT\"",
            timeout: TimeSpan.FromSeconds(60));

        Assert.Contains("HELLO_RESULT", result.Stdout);
        Assert.False(result.OutputComplete);
        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public void TestNormalCommandOutputIsCompleteWithExitCode()
    {
        if (!OperatingSystem.IsWindows()) return;

        var result = ProcessRunner.Run("cmd.exe", [], commandLine: "/d /c \"echo HELLO_RESULT\"", timeout: TimeSpan.FromSeconds(60));

        Assert.True(result.OutputComplete);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("HELLO_RESULT", result.Stdout);
    }

    // ---- 5. 作业对象 ----

    [Fact]
    public void TestKillOnCloseJobEndsAssignedProcessWhenClosed()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var job = KillOnCloseJob.TryCreate();
        Assert.NotNull(job);

        var psi = new ProcessStartInfo("ping.exe") { UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-n");
        psi.ArgumentList.Add("120");
        psi.ArgumentList.Add("127.0.0.1");
        using var process = Process.Start(psi)!;
        try
        {
            Assert.True(job!.TryAssign(process));

            // 模拟应用被强杀：句柄关闭，作业里的进程应当随之结束。
            job.Dispose();
            Assert.True(process.WaitForExit(10_000));
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    // ---- 6. 单实例连接超时 ----

    [Fact]
    public async Task TestStuckClientDoesNotBlockLaterMessages()
    {
        if (!OperatingSystem.IsWindows()) return;

        var name = "kanjo-test-" + Guid.NewGuid().ToString("N");
        var received = new List<SingleInstanceMessage>();
        using var primary = new NamedPipeSingleInstanceTransport();
        Assert.True(primary.TryRegister(name));
        primary.StartListening(name, m => { lock (received) received.Add(m); });
        var pipe = primary.PipeNameFor(name);

        using var second = new NamedPipeSingleInstanceTransport();
        // 几个本地客户端连上了，却只发了半行，一直不结束。
        var stuck = Enumerable.Range(0, 3)
            .Select(_ => new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.None)).ToList();
        try
        {
            foreach (var client in stuck)
            {
                client.Connect(10_000);
                client.Write("Acti"u8);
                client.Flush();
            }

            // 它们占着连接时，正常消息照常送达，不用等超时。
            Assert.True(second.Send(name, SingleInstanceMessage.Activate));
            Assert.True(await WaitUntilAsync(() =>
            {
                lock (received) return received.Any(m => m.IsActivate);
            }, TimeSpan.FromSeconds(10)));

            // 超时后服务端断开它们。
            Assert.True(await WaitUntilAsync(() => stuck.All(IsDropped), TimeSpan.FromSeconds(10)));
        }
        finally
        {
            foreach (var client in stuck) client.Dispose();
        }
    }

    /// <summary>服务端已经断开这个连接。</summary>
    private static bool IsDropped(NamedPipeClientStream client)
    {
        try
        {
            client.Write("v"u8);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }
}
