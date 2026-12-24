using Xunit;

namespace Kanjo.Core.Tests;

public sealed class ProjectPrefsCaseTests
{
    [Fact]
    public void PinsSurviveAChangeInFolderCasing()
    {
        var saved = ProjectPrefs.Parse(@"c:\users\me\notes");
        Assert.Contains(@"C:\Users\Me\notes", saved);
        Assert.Empty(ProjectPrefs.Toggle(@"C:\Users\Me\notes", saved));
    }
}