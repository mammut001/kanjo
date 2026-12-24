using Xunit;

namespace Kanjo.Core.Tests;

public sealed class SyncFingerprintTests : KanjoTestCase
{
    [Fact]
    public void TestFingerprintIsStableAndTracksTotals()
    {
        var report = LoadFixture();
        var baseValue = SyncFingerprint.Make(report);
        Assert.Equal(baseValue, SyncFingerprint.Make(report));

        var costChanged = report with { Totals = report.Totals with { Cost = report.Totals.Cost + 0.01 } };
        Assert.NotEqual(baseValue, SyncFingerprint.Make(costChanged));

        var tokensChanged = report with
        {
            Totals = report.Totals with { Tokens = report.Totals.Tokens with { Total = report.Totals.Tokens.Total + 1 } },
        };
        Assert.NotEqual(baseValue, SyncFingerprint.Make(tokensChanged));

        var sessionsChanged = report with { Totals = report.Totals with { Sessions = report.Totals.Sessions + 1 } };
        Assert.NotEqual(baseValue, SyncFingerprint.Make(sessionsChanged));
    }

    [Fact]
    public void TestFingerprintTracksQuotaAndRounds()
    {
        var report = LoadFixture();
        var quota = new Dictionary<string, QuotaWindow>(report.QuotaWindows!)
        {
            ["claude"] = report.QuotaWindows!["claude"] with { WeeklyUsedPercent = 57 },
        };
        var withQuota = report with
        {
            Totals = report.Totals with { Cost = 10 },
            QuotaWindows = quota,
        };
        var baseValue = SyncFingerprint.Make(withQuota);

        var rounded = withQuota with
        {
            QuotaWindows = new Dictionary<string, QuotaWindow>(quota)
            {
                ["claude"] = quota["claude"] with { WeeklyUsedPercent = 57.4 },
            },
        };
        Assert.Equal(baseValue, SyncFingerprint.Make(rounded));

        var changed = withQuota with
        {
            QuotaWindows = new Dictionary<string, QuotaWindow>(quota)
            {
                ["claude"] = quota["claude"] with { WeeklyUsedPercent = 58 },
            },
        };
        Assert.NotEqual(baseValue, SyncFingerprint.Make(changed));

        var costRounded = report with { Totals = report.Totals with { Cost = 10.004 } };
        Assert.Equal(baseValue, SyncFingerprint.Make(costRounded));
    }

    [Fact]
    public void TestFingerprintTracksWeeklyCountsAndBalances()
    {
        var report = LoadFixture();
        QuotaWindow claude = report.QuotaWindows!["claude"] with { WeeklyUsed = 10.4, WeeklyLimit = 100 };
        UsageReport With(QuotaWindow window, double balance) => report with
        {
            QuotaWindows = new Dictionary<string, QuotaWindow> { ["claude"] = window },
            ProviderBalances = new RoList<ProviderBalance>(
            [
                new ProviderBalance("openrouter", "OpenRouter", 2, "USD", null, null, "2026-11-17T00:00:00Z", "live"),
                new ProviderBalance("deepseek", "DeepSeek", balance, "CNY", null, null, "2026-11-17T00:00:00Z", "live"),
            ]),
        };

        var baseValue = SyncFingerprint.Make(With(claude, 1.5));
        // 和 Mac 的拼法一样。
        Assert.Contains("claude.weekly_count:10/100", baseValue);
        Assert.EndsWith("|bal.deepseek-CNY:150|bal.openrouter-USD:200", baseValue);
        Assert.NotEqual(baseValue, SyncFingerprint.Make(With(claude with { WeeklyUsed = 11 }, 1.5)));
        Assert.NotEqual(baseValue, SyncFingerprint.Make(With(claude, 1.51)));
    }
}
