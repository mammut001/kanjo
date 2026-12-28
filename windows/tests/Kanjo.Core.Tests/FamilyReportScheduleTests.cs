using Xunit;

namespace Kanjo.Core.Tests;

public sealed class FamilyReportScheduleTests : KanjoTestCase
{
    private const string DummyUrl = "https://usage.example.com";

    private static DateTimeOffset At(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds);

    [Fact]
    public void TestDisabledState()
    {
        Assert.False(FamilyReportSchedule.ShouldReport(false, true, DummyUrl, null, null));
    }

    [Fact]
    public void TestMissingToken()
    {
        Assert.False(FamilyReportSchedule.ShouldReport(true, false, DummyUrl, null, null));
    }

    [Fact]
    public void TestUrlValidation()
    {
        // HTTPS
        Assert.True(FamilyReportSchedule.IsValidUrl("https://usage.example.com"));
        Assert.True(FamilyReportSchedule.IsValidUrl("https://example.com/api"));
        Assert.True(FamilyReportSchedule.IsAllowedFamilyServerUrl("https://192.168.1.10:8788"));
        Assert.False(FamilyReportSchedule.IsPlaintextLanHttpUrl("https://usage.example.com"));
        Assert.False(FamilyReportSchedule.IsPlaintextLanHttpUrl("https://192.168.1.10:8788"));

        // Loopback HTTP (allowed, not LAN HTTP)
        foreach (var url in new[] { "http://127.0.0.1:8788", "http://127.0.1.1:8788", "http://localhost:8788", "http://[::1]:8788" })
        {
            Assert.True(FamilyReportSchedule.IsAllowedFamilyServerUrl(url));
            Assert.True(FamilyReportSchedule.IsValidUrl(url));
            Assert.False(FamilyReportSchedule.IsPlaintextLanHttpUrl(url));
        }

        // Allowed private LAN / Tailscale / intranet HTTP URLs
        var allowedLanHttp = new[]
        {
            "http://10.0.0.5:8788",
            "http://172.16.0.1:8788",
            "http://172.31.255.254:8788",
            "http://192.168.1.10:8788",
            "http://100.64.0.1:8788",
            "http://100.127.255.254:8788",
            "http://[fe80::1]:8788",
            "http://[fc00::1]:8788",
            "http://[fd7a:115c:a1e0::1]:8788",
            "http://[::ffff:192.168.1.10]:8788",
            "http://nas.local:8788",
            "http://server.lan:8788",
            "http://kanjo.internal:8788",
            "http://usage.home.arpa:8788",
            "http://mybox.tail1234.ts.net:8788",
            "http://nas:8788",
            "http://homelab:8788",
            "http://kanjo-server:8788",
        };
        foreach (var url in allowedLanHttp)
        {
            Assert.True(FamilyReportSchedule.IsAllowedFamilyServerUrl(url), $"expected allowed LAN HTTP: {url}");
            Assert.True(FamilyReportSchedule.IsPlaintextLanHttpUrl(url), $"expected plaintext LAN HTTP: {url}");
        }

        // Disallowed public HTTP & invalid URLs
        var rejected = new[]
        {
            "",
            "   ",
            "not-a-url",
            "http://",
            "https://",
            "ftp://127.0.0.1",
            "file:///etc/passwd",
            "http://usage.example.com",
            "http://8.8.8.8:8788",
            "http://1.1.1.1:8788",
            "http://100.63.255.255:8788",
            "http://100.128.0.1:8788",
            "http://172.15.255.255:8788",
            "http://172.32.0.1:8788",
            "http://192.169.1.1:8788",
            "http://[2001:4860:4860::8888]:8788",
            "http://[::ffff:8.8.8.8]:8788",
            "http://134744072:8788",
            "http://0x08080808:8788",
            "http://.local:8788",
            "http://local.example.com:8788",
            "http://ts.net.evil.com:8788",
        };
        foreach (var url in rejected)
        {
            Assert.False(FamilyReportSchedule.IsAllowedFamilyServerUrl(url), $"expected rejected: {url}");
            Assert.False(FamilyReportSchedule.IsPlaintextLanHttpUrl(url), $"expected rejected not LAN HTTP: {url}");
        }

        Assert.True(FamilyReportSchedule.ShouldReport(true, true, "http://192.168.1.10:8788", null, null));
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, "http://insecure.example.com", null, null));
    }

    [Fact]
    public void TestNoNetwork()
    {
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, null, null, noNetwork: true));
    }

    [Fact]
    public void TestFirstTimeReport()
    {
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, null, null, At(1_700_000_000)));
    }

    [Fact]
    public void TestFailureBackoff()
    {
        var now = At(1_700_000_000);
        var attemptRecent = now.AddSeconds(-600);
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, null, attemptRecent, now));

        var attemptOld = now.AddSeconds(-2100);
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, null, attemptOld, now));

        var lastSuccess = now.AddSeconds(-3600);
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, lastSuccess, attemptRecent, now));
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, lastSuccess, attemptOld, now));
    }

    [Fact]
    public void TestSuccessInterval()
    {
        var now = At(1_700_000_000);
        var success10m = now.AddSeconds(-600);
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, success10m, success10m, now));

        var success16m = now.AddSeconds(-960);
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, success16m, success16m, now));
    }

    [Fact]
    public void TestClockSkew()
    {
        var now = At(1_700_000_000);
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, now.AddSeconds(3600), null, now));
    }

    [Fact]
    public void TestCommandConstruction()
    {
        var withLabel = FamilyReportCommand.Command("python.exe -m kanjo export", DummyUrl, "Alice (MacBook)");
        Assert.Equal("python.exe -m kanjo report-family --url https://usage.example.com --member-label 'Alice (MacBook)'",
            withLabel);

        var withoutLabel = FamilyReportCommand.Command("python.exe -m kanjo export", DummyUrl, null);
        Assert.Equal("python.exe -m kanjo report-family --url https://usage.example.com", withoutLabel);

        // 令牌永远不会出现在命令里
        Assert.DoesNotContain("token", withLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", withoutLabel, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestFamilyReportStatusCalculation()
    {
        Assert.Equal(FamilyReportStatusStateKind.NoServer,
            FamilyReportStatus.State("", true, false, null, null, false).Kind);
        Assert.Equal(L10n.Tr("settings.family.status.no_server"),
            FamilyReportStatus.Text("", true, false, null, null, false));
        Assert.Equal(FamilyReportStatusStateKind.NoServer,
            FamilyReportStatus.State("invalid-url", true, false, null, null, false).Kind);
        Assert.Equal(FamilyReportStatusStateKind.MissingToken,
            FamilyReportStatus.State(DummyUrl, false, false, null, null, false).Kind);
        Assert.Equal(FamilyReportStatusStateKind.Never,
            FamilyReportStatus.State(DummyUrl, true, false, null, null, false).Kind);
        Assert.Equal(FamilyReportStatusStateKind.InProgress,
            FamilyReportStatus.State(DummyUrl, true, true, null, null, false).Kind);
        Assert.Equal(FamilyReportStatusStateKind.NoNetwork,
            FamilyReportStatus.State(DummyUrl, true, false, null, null, true).Kind);
        Assert.Equal(FamilyReportStatusStateKind.Failed,
            FamilyReportStatus.State(DummyUrl, true, false, "boom", null, false).Kind);
    }

    [Fact]
    public void TestEmptyOrInvalidUrlNoReport()
    {
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, "", null, null));
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, "   ", null, null));
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, "http://remote.example.com", null, null));
    }

    [Fact]
    public void TestTimesSavedWithAWrongClockAreIgnored()
    {
        var now = At(1_700_000_000);
        var years = now.AddDays(800);
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, years, years, now));
        Assert.True(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, null, years, now));
        Assert.False(FamilyReportSchedule.ShouldReport(true, true, DummyUrl, years, now.AddMinutes(-1), now));
    }
}
