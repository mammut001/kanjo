using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>对应 Mac 的 <c>TemporaryProjectsTests.swift</c>，另加 Windows 路径（反斜杠、盘符、大小写、UNC）的用例。</summary>
public sealed class TemporaryProjectsTests : KanjoTestCase
{
    private const string Home = "/Users/me";
    private const string WinHome = @"C:\Users\me";

    private static Project Make(string id, string? remote = null, string[]? paths = null, bool missing = true,
        int days = 1)
    {
        var byDay = Enumerable.Range(0, days)
            .Select(i => new DayCost($"2026-12-{i + 1:00}", 1, 1, null, null));
        var pathList = paths is null ? new RoList<string>([id]) : new RoList<string>(paths);
        return new Project(id, id, remote, pathList, missing,
            1, Tokens.WithTotal(1), 1, "2026-12-01", "2026-12-01", [], [], new RoList<DayCost>(byDay), [], []);
    }

    private static HashSet<string> Ids(IEnumerable<Project> projects, ISet<string>? pinned = null,
        string home = Home) =>
        TemporaryProjects.Ids(projects, pinned ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase), home);

    [Fact]
    public void TestNameTemplate()
    {
        Assert.Equal("pipishrimp-relay-#", TemporaryProjects.NameTemplate("pipishrimp-relay-1798173001-13179-0"));
        Assert.Equal("job-#", TemporaryProjects.NameTemplate("job_a1b2c3d4"));
        Assert.Equal("#", TemporaryProjects.NameTemplate("550e8400-e29b-41d4-a716-446655440000"));
        foreach (var name in new[] { "kanjo", "app-2", "site-2026", "k12-teaching", "reussir-en-francais", "web3" })
        {
            Assert.Null(TemporaryProjects.NameTemplate(name));
        }
    }

    [Fact]
    public void TestBatchesOfAnyToolAreTemporary()
    {
        var relay = new[] { "1798173001-13179-0", "1798173073-16695-0", "1798173084-18559-0" }
            .Select(s => $"/Users/me/pipishrimp-relay-worktrees/pipishrimp-relay-{s}").ToList();
        var other = new[] { "a1b2c3d4", "9f8e7d6c", "0011aabb" }
            .Select(s => $"/Users/me/sandboxes/job_{s}").ToList();
        var all = relay.Concat(other).ToList();
        Assert.Equal(all.ToHashSet(), Ids(all.Select(p => Make(p))));
        // 会话的工作目录在一次性目录的子目录里也算。
        var nested = relay.Select(p => p + "/books-out").ToList();
        Assert.Equal(nested.ToHashSet(), Ids(nested.Select(p => Make(p))));
        // 同一批里还没清掉的那个跟着一起收。
        Assert.Equal(relay.ToHashSet(), Ids([Make(relay[0], missing: false), Make(relay[1]), Make(relay[2])]));
    }

    [Fact]
    public void TestMissingFoldersInsideWorktreeOrScratchFolders()
    {
        const string gone = "/Users/me/orca/worktrees/mako";
        Assert.Equal(new HashSet<string> { gone }, Ids([Make(gone)]));
        Assert.Empty(Ids([Make(gone, missing: false)]));
    }

    [Fact]
    public void TestRealProjectsStay()
    {
        // 整个父目录被移走：全部缺失，但名字不是机器起的。
        var moved = new[] { "app", "site", "notes", "app-2", "app-3" }
            .Select(n => Make($"/Users/me/code/{n}")).ToList();
        Assert.Empty(Ids(moved));
        // 按日期命名、还在的文件夹。
        var dated = new[] { "20261201", "20261202", "20261203" }
            .Select(n => Make($"/Users/me/log/{n}", missing: false)).ToList();
        Assert.Empty(Ids(dated));
        // 不够一批，或用了很多天。
        var runs = new[] { "111111", "222222", "333333" }.Select(n => $"/Users/me/x/run-{n}").ToList();
        Assert.Empty(Ids(runs.Take(2).Select(p => Make(p))));
        Assert.Empty(Ids(runs.Select(p => Make(p, days: 4))));
        // 能对上仓库的 worktree 已经归到真实项目。
        var linked = runs.Select(p => Make($"github.com/me/{p[^6..]}", remote: "github.com/me/app", paths: [p])).ToList();
        Assert.Empty(Ids(linked));
        // 用户目录名带编号时，下面的项目不能被当成一批。
        var numbered = new[] { "a", "b", "c" }.Select(n => Make($"/Users/me123456/code/{n}")).ToList();
        Assert.Empty(Ids(numbered));
    }

    [Fact]
    public void TestPinnedStaysInTheProjectList()
    {
        var runs = new[] { "111111", "222222", "333333" }.Select(n => $"/Users/me/x/run-{n}").ToList();
        var pinned = new HashSet<string>(new[] { runs[0] }, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(runs.Skip(1).ToHashSet(), Ids(runs.Select(p => Make(p)), pinned));
    }

    [Fact]
    public void TestWindowsPathsAreTemporaryByComponentAndPrefix()
    {
        // 反斜杠、盘符：worktrees / scratch 是分量，和 Mac 一样按分量认。
        var mako = Make(@"C:\Users\me\orca\worktrees\mako");
        Assert.Equal(new HashSet<string> { mako.Id }, Ids([mako], home: WinHome));
        var job = Make(@"C:\Users\me\scratch\job");
        Assert.Equal(new HashSet<string> { job.Id }, Ids([job], home: WinHome));
        // 盘符小写、分量大小写混用，同样认。
        var mixed = Make("c:/users/me/orca/WORKTREES/mako");
        Assert.Equal(new HashSet<string> { mixed.Id }, Ids([mixed], home: WinHome));
        // 普通目录缺失不算临时。
        var plain = Make(@"C:\Users\me\code\app");
        Assert.Empty(Ids([plain], home: WinHome));
    }

    [Fact]
    public void TestWindowsBatchesIgnoreLetterCaseOfParentAndFolder()
    {
        // 同一批的父目录只是盘符 / 大小写不同：Windows 上是同一个文件夹，要算成一批。
        var batch = new[]
        {
            @"C:\Users\Me\x\run-111111",
            @"c:\users\me\x\run-222222",
            @"C:\Users\Me\X\Run-333333",
        };
        Assert.Equal(batch.ToHashSet(), Ids(batch.Select(p => Make(p)), home: WinHome));
    }

    [Fact]
    public void TestPosixBatchesStayCaseSensitive()
    {
        // POSIX 路径区分大小写：`X` 下面的那个不和 `x` 下面的三个凑成一批。
        var lower = new[] { "111111", "222222", "333333" }.Select(n => $"/Users/me/x/run-{n}").ToList();
        var upper = Make("/Users/me/X/run-444444");
        Assert.Equal(lower.ToHashSet(), Ids(lower.Select(p => Make(p)).Append(upper)));
    }

    [Fact]
    public void TestWindowsUncPathsAreAbsolute()
    {
        // UNC（网络共享）是绝对路径；Mac 版的 isAbsolute 不认，这里补上。
        var mako = Make(@"\\server\share\x\worktrees\mako");
        Assert.Equal(new HashSet<string> { mako.Id }, Ids([mako], home: WinHome));
        var batch = new[] { @"\\server\share\x\run-111111", @"\\server\share\x\run-222222", @"\\server\share\x\run-333333" };
        Assert.Equal(batch.ToHashSet(), Ids(batch.Select(p => Make(p)), home: WinHome));
        // 相对路径不参与判断。
        var relative = new[] { "run-111111", "run-222222", "run-333333" }.Select(p => Make(p)).ToList();
        Assert.Empty(Ids(relative, home: WinHome));
    }

    [Fact]
    public void TestWindowsRealProjectsStay()
    {
        var moved = new[] { "app", "site", "notes", "app-2", "app-3" }
            .Select(n => Make($@"C:\Users\me\code\{n}")).ToList();
        Assert.Empty(Ids(moved, home: WinHome));
        var dated = new[] { "20261201", "20261202", "20261203" }
            .Select(n => Make($@"C:\Users\me\log\{n}", missing: false)).ToList();
        Assert.Empty(Ids(dated, home: WinHome));
        var runs = new[] { "111111", "222222", "333333" }.Select(n => $@"C:\Users\me\x\run-{n}").ToList();
        Assert.Empty(Ids(runs.Take(2).Select(p => Make(p)), home: WinHome));
        Assert.Empty(Ids(runs.Select(p => Make(p, days: 4)), home: WinHome));
        var linked = runs.Select(p => Make($"github.com/me/{p[^6..]}", remote: "github.com/me/app", paths: [p])).ToList();
        Assert.Empty(Ids(linked, home: WinHome));
        var numbered = new[] { "a", "b", "c" }.Select(n => Make($@"C:\Users\me123456\code\{n}")).ToList();
        Assert.Empty(Ids(numbered, home: WinHome));
    }

    [Fact]
    public void TestWindowsPinnedMatchesIgnoringLetterCase()
    {
        var runs = new[] { @"C:\Users\me\x\run-111111", @"C:\Users\me\x\run-222222", @"C:\Users\me\x\run-333333" };
        var pinned = ProjectPrefs.Parse(@"c:\users\me\x\RUN-111111");
        Assert.Equal(runs.Skip(1).ToHashSet(), Ids(runs.Select(p => Make(p)), pinned, WinHome));
    }
}
