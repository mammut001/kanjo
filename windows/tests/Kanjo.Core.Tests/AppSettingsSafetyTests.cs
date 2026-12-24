using System.IO;
using System.Text.Json.Nodes;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>
/// settings.json 在 IO 失败（别的进程占着文件）时的行为：不能用残缺的内存值覆盖用户的整个文件；
/// 原子替换被占用时要重试，之后的成功保存要把先前的值一起写进去。
/// </summary>
public sealed class AppSettingsSafetyTests
{
    [Fact]
    public void TransientLockOnLoad_DoesNotWipeOtherSettingsOnNextSave()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kanjo-settings-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{\"language\":\"de\",\"familyReportURL\":\"https://example.test\"}");

            AppSettings settings;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                settings = new AppSettings(path);
            }

            settings.Set("panelViewMode", "agents");

            var onDisk = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.True(onDisk.ContainsKey("language"), "language was wiped from settings.json");
            Assert.True(onDisk.ContainsKey("familyReportURL"), "familyReportURL was wiped from settings.json");
            Assert.Equal("agents", onDisk["panelViewMode"]!.GetValue<string>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UnreadableFile_IsNotOverwrittenWhileStillLocked()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kanjo-settings-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            const string original = "{\"language\":\"de\",\"familyReportURL\":\"https://example.test\"}";
            File.WriteAllText(path, original);

            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var settings = new AppSettings(path);
                settings.Set("panelViewMode", "agents");
            }

            Assert.Equal(original, File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, "settings.json.bad*"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NewValueSetWhileUnreadable_WinsOverDiskOnMerge()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kanjo-settings-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{\"language\":\"de\",\"familyReportURL\":\"https://example.test\"}");

            AppSettings settings;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                settings = new AppSettings(path);
            }

            settings.Set("language", "fr");

            var onDisk = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal("fr", onDisk["language"]!.GetValue<string>());
            Assert.Equal("https://example.test", onDisk["familyReportURL"]!.GetValue<string>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void WriteWhileFileHeldOpenByAnotherReader_IsPersistedByLaterSave()
    {
        var dir = Path.Combine(Path.GetTempPath(), "kanjo-settings-safety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{\"language\":\"de\"}");
            var settings = new AppSettings(path);

            // Another process (indexer / AV / viewer) holds a read handle without FILE_SHARE_DELETE.
            // The atomic replace cannot succeed while this handle is open; Save retries briefly and then gives up,
            // but keeps the value in memory.
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                settings.Set("panelViewMode", "agents");
            }

            // The handle is released now. A later successful Save must include the earlier value.
            settings.Set("accent", "blue");

            var reloaded = new AppSettings(path);
            Assert.Equal("agents", reloaded.GetString("panelViewMode"));
            Assert.Equal("blue", reloaded.GetString("accent"));
            Assert.Equal("de", reloaded.GetString("language"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
