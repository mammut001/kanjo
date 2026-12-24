using System.Text;
using System.Text.Json;
using Xunit;

namespace Kanjo.Core.Tests;

public sealed class SnapshotRecordTests : KanjoTestCase
{
    [Fact]
    public void TestGzipDecompressesKnownPayload()
    {
        var compressed = Convert.FromHexString(
            "1f8b08000000000002ffab56ca48cdc9c957b2522acf2fca4951aa0500d14109d811000000");
        Assert.Equal("""{"hello":"world"}""", Encoding.UTF8.GetString(SnapshotPayload.Decompress(compressed)));
    }

    [Fact]
    public void TestAccountCodeIsStableShortHex()
    {
        var code = ICloudAccountCode.Make("_0123456789abcdef");
        Assert.Matches("^[0-9a-f]{6}$", code);
        Assert.Equal(code, ICloudAccountCode.Make("_0123456789abcdef"));
        Assert.NotEqual(code, ICloudAccountCode.Make("_fedcba9876543210"));
    }

    [Fact]
    public void TestLatestRecordNameConstant() => Assert.Equal("latest", SnapshotRecord.LatestRecordName);

    [Fact]
    public void TestGzipRejectsNonGzipData() => Assert.Throws<InvalidDataException>(
        () => SnapshotPayload.Decompress(Encoding.UTF8.GetBytes("not gzip")));

    [Fact]
    public void TestContentHashIgnoresGeneratedAt()
    {
        var first = Convert.FromHexString(
            "1f8b08000000000002ffab564a4fcd4b2d4a2c494d894f2c51b25232323032d3353004a21003032b308a52d2514a54b232d4514a022aa850aa0500f045042335000000");
        var second = Convert.FromHexString(
            "1f8b08000000000002ffab564a4fcd4b2d4a2c494d894f2c51b25232323032d3353002a21003232b308a52d2514a54b232d4514a022aa850aa0500daeb1aec35000000");
        Assert.Equal(SnapshotPayload.ContentHash(SnapshotPayload.Decompress(first), first),
            SnapshotPayload.ContentHash(SnapshotPayload.Decompress(second), second));

        var canonical = SnapshotPayload.CanonicalData(SnapshotPayload.Decompress(first));
        Assert.NotNull(canonical);
        using var document = JsonDocument.Parse(canonical);
        Assert.False(document.RootElement.TryGetProperty("generated_at", out _));
        Assert.Equal(1, document.RootElement.GetProperty("a").GetInt32());
        Assert.Equal("x", document.RootElement.GetProperty("b").GetString());
    }

    [Fact]
    public void TestDeviceIDIsStableAndPersisted()
    {
        var first = SnapshotDevice.DeviceID(Settings);
        Assert.NotEmpty(first);
        Assert.Equal(first, SnapshotDevice.DeviceID(Settings));
        Assert.Equal(first, Settings.GetString(SettingsKeys.CloudSyncDeviceID));
    }

    [Fact]
    public void TestMobileExportCommandIncludesReuseWithin()
    {
        static string? Command(string configured, bool hide) => CustomCliCommand.Line(
            CustomCliCommand.Effective(configured)!, CliRunner.MobileExportArguments(hide));

        Assert.Equal("python3 -m kanjo export --mobile --gzip --reuse-within 300",
            Command("python3 -m kanjo export", hide: false));
        Assert.Equal("kanjo export --mobile --gzip --hide-project-names --reuse-within 300",
            Command("  kanjo export  ", hide: true));
    }
}
