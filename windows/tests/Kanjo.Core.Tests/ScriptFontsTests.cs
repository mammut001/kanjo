using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

public class ScriptFontsTests
{
    [Theory]
    [InlineData("zh-Hans", "Microsoft YaHei UI")]
    [InlineData("zh_hans", "Microsoft YaHei UI")]
    [InlineData("ja", "Yu Gothic UI")]
    [InlineData("hi", "Nirmala UI")]
    public void TheAppLanguagesScriptFontIsTriedFirst(string language, string expected) =>
        Assert.Equal(expected, ScriptFonts.FallbacksFor(language)[0]);

    [Theory]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("de")]
    public void LatinLanguagesKeepTheSystemFallback(string language) =>
        Assert.Empty(ScriptFonts.FallbacksFor(language));
}
