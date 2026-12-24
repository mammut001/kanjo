using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>手机快照的导出：gzip 是二进制，必须按字节原样收回来。</summary>
public sealed class MobileExportTests : KanjoTestCase
{
    [Fact]
    public void FlagsMatchTheMacCommand()
    {
        Assert.Equal(["export", "--mobile", "--gzip", "--reuse-within", "300"],
            CliRunner.MobileExportArguments(false));
        Assert.Equal(["export", "--mobile", "--gzip", "--hide-project-names", "--reuse-within", "300"],
            CliRunner.MobileExportArguments(true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StdoutBytesAreNotDecodedAsText(bool customCommand)
    {
        // 假 CLI：把参数记下来，往 stdout 写全部 256 种字节。
        var cli = TempDir();
        Directory.CreateDirectory(Path.Combine(cli, "kanjo"));
        File.WriteAllText(Path.Combine(cli, "kanjo", "__init__.py"), "");
        File.WriteAllText(Path.Combine(cli, "kanjo", "__main__.py"),
            """
            import json, sys
            with open('args.json', 'w') as handle:
                json.dump(sys.argv[1:], handle)
            sys.stdout.buffer.write(bytes(range(256)) * 4096)
            """);
        var python = CliRunner.ResolvePython();
        Assert.NotNull(python);
        var runner = customCommand
            ? new CliRunner
            {
                Command = string.Join(" ",
                    new[] { $"\"{python.Value.Executable}\"" }.Concat(python.Value.Prefix)) + " -m kanjo export",
                WorkingDirectory = cli,
            }
            : new CliRunner
            {
                PythonExecutable = python.Value.Executable,
                PythonPrefixArguments = python.Value.Prefix,
                WorkingDirectory = cli,
            };

        var bytes = runner.ExportMobile(hideProjectNames: true);

        Assert.Equal(256 * 4096, bytes.Length);
        Assert.Equal(Enumerable.Range(0, 256 * 4096).Select(i => (byte)i), bytes);
        Assert.Equal(CliRunner.MobileExportArguments(true),
            JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(cli, "args.json"))));
    }

    [Fact]
    public void RealCliSnapshotDecodes()
    {
        // 真的跑一次 CLI，家目录和所有数据目录都指向临时文件夹，只读这里写的一份日志。
        var repo = DefaultPaths.RepoRoot;
        Assert.NotNull(repo);
        var home = TempDir();
        // CLI 不把系统临时目录里的文件夹当项目，所以让它认另一个 TEMP。
        var temp = Directory.CreateDirectory(Path.Combine(home, "tmp")).FullName;
        var project = Directory.CreateDirectory(Path.Combine(home, "work", "demo-app")).FullName;
        var logs = Directory.CreateDirectory(Path.Combine(home, "claude", "demo")).FullName;
        var line = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "u1",
            sessionId = "s1",
            timestamp = DateTimeOffset.UtcNow.AddHours(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            cwd = project,
            requestId = "r1",
            message = new
            {
                id = "m1",
                role = "assistant",
                model = "claude-sonnet-4-5",
                usage = new { input_tokens = 100, output_tokens = 50 },
            },
        });
        File.WriteAllText(Path.Combine(logs, "s1.jsonl"), line + "\n");

        var environment = new Dictionary<string, string>
        {
            ["KANJO_NO_NETWORK"] = "1",
            ["KANJO_CLAUDE_DIR"] = Path.Combine(home, "claude"),
            ["USERPROFILE"] = home,
            ["HOME"] = home,
            ["TEMP"] = temp,
            ["TMP"] = temp,
        };
        foreach (var name in new[]
                 {
                     "APPDATA", "LOCALAPPDATA", "KANJO_DATA_DIR", "KANJO_CACHE_DIR", "KANJO_CONFIG_DIR",
                     "KANJO_SCRATCH_DIR", "KANJO_CLAUDE_APP_CACHE", "KANJO_TRASH_DIR", "KANJO_CLAUDE_CONFIG",
                     "KANJO_CODEX_DIR", "KANJO_CODEX_AUTH", "KANJO_GROK_DIR", "KANJO_GROK_AUTH",
                     "KANJO_ANTIGRAVITY_DIR", "KANJO_ANTIGRAVITY_APP_STORAGE",
                 })
        {
            environment[name] = Path.Combine(home, name);
        }
        var runner = new CliRunner
        {
            WorkingDirectory = Path.Combine(repo, "cli"),
            Environment = environment,
        };

        var named = ReportDecoder.Decode(SnapshotPayload.Decompress(runner.ExportMobile(hideProjectNames: false)));
        var hidden = ReportDecoder.Decode(SnapshotPayload.Decompress(runner.ExportMobile(hideProjectNames: true)));

        Assert.Equal(1, named.SchemaVersion);
        Assert.NotNull(ReportDates.ParseTimestamp(named.GeneratedAt));
        Assert.Equal("demo-app", Assert.Single(named.Projects).Name);
        Assert.Equal("Project 1", Assert.Single(hidden.Projects).Name);
    }
}
