using Kanjo.App;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>应用意外退出时留下的文件和给用户的提示。</summary>
public sealed class CrashReportTests : KanjoTestCase
{
    private static Exception Thrown()
    {
        try
        {
            throw new InvalidDataException("Invalid double value", new FormatException("1,5"));
        }
        catch (Exception e)
        {
            return e;
        }
    }

    [Fact]
    public void TheFileSaysWhatHappenedAndWhere()
    {
        var path = Path.Combine(TempDir(), "not there yet", CrashReport.FileName);

        Assert.True(CrashReport.Write(Thrown(), path));

        var lines = File.ReadAllLines(path);
        Assert.Equal($"Kanjo {AppVersion.Current}", lines[0]);
        Assert.Matches(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d [+-]\d\d:\d\d$", lines[1]);
        Assert.Contains(".NET", lines[2]);
        Assert.Matches("^region [A-Za-z-]+, system language", lines[3]);
        var text = File.ReadAllText(path);
        Assert.Contains("System.IO.InvalidDataException: Invalid double value", text);
        Assert.Contains("System.FormatException: 1,5", text);
        Assert.Contains(nameof(CrashReportTests) + "." + nameof(Thrown), text);
    }

    [Fact]
    public void OnlyTheLastCrashIsKept()
    {
        var path = Path.Combine(TempDir(), CrashReport.FileName);
        CrashReport.Write(new InvalidOperationException("first"), path);
        CrashReport.Write(new InvalidOperationException("second"), path);

        var text = File.ReadAllText(path);
        Assert.Contains("second", text);
        Assert.DoesNotContain("first", text);
    }

    [Fact]
    public void EveryThreadThatFailsWaitsUntilTheMessageIsClosed()
    {
        var notice = new CrashNotice();
        using var shown = new ManualResetEventSlim();
        using var close = new ManualResetEventSlim();
        int messages = 0, cleanUps = 0;
        void Fail() => notice.Run(() => () =>
        {
            Interlocked.Increment(ref messages);
            shown.Set();
            close.Wait();
        }, () =>
        {
            // 收尾时又出错：不能死锁，也不能再提示一次。
            if (Interlocked.Increment(ref cleanUps) == 1) new Thread(Fail) { IsBackground = true }.Start();
        });

        var threads = Enumerable.Range(0, 3).Select(_ => new Thread(Fail) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        Assert.True(shown.Wait(TimeSpan.FromSeconds(20)));
        Assert.DoesNotContain(threads, t => t.Join(100));

        close.Set();
        Assert.All(threads, t => Assert.True(t.Join(TimeSpan.FromSeconds(20))));
        Assert.Equal((1, 1), (messages, cleanUps));
    }

    [Fact]
    public void WithoutAMessageNothingWaits()
    {
        var cleanedUp = 0;
        new CrashNotice().Run(() => null, () => cleanedUp++);
        new CrashNotice().Run(() => throw new InvalidOperationException("no memory"), () => cleanedUp++);
        Assert.Equal(2, cleanedUp);
    }

    [Fact]
    public void AFileThatCannotBeWrittenIsNotAnError()
    {
        var taken = Path.Combine(TempDir(), "taken");
        File.WriteAllText(taken, "a file where the folder should be");

        Assert.False(CrashReport.Write(Thrown(), Path.Combine(taken, CrashReport.FileName)));
    }

    [Theory]
    [InlineData("en", "Kanjo ran into a problem and has to close.")]
    [InlineData("zh-Hans", "Kanjo 遇到问题，需要关闭。")]
    [InlineData("de", "Kanjo ist auf ein Problem gestoßen und muss beendet werden.")]
    public void TheMessageIsInTheAppLanguageAndNamesTheFile(string language, string start)
    {
        Settings.Set(SettingsKeys.AppLanguage, language);
        L10n.Store = Settings;
        L10n.ResetCache();

        var path = @"C:\Users\someone\AppData\Roaming\Kanjo\last-crash.txt";
        Assert.StartsWith(start, CrashReport.Message(path), StringComparison.Ordinal);
        Assert.EndsWith(path, CrashReport.Message(path), StringComparison.Ordinal);
        Assert.StartsWith(start, CrashReport.Message(null), StringComparison.Ordinal);
        Assert.DoesNotContain("\n", CrashReport.Message(null));
    }
}
