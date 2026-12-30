using Kanjo.App;
using Kanjo.Core;
using Xunit;

namespace Kanjo.Core.Tests;

/// <summary>水格：显示的是剩余量，水位、颜色和文字要对得上。</summary>
public class TideTests : KanjoTestCase
{
    [Fact]
    public void RemainingIsWhatTheWindowHasLeft()
    {
        Assert.Equal(87, Tide.Remaining(13));
        Assert.Equal(0, Tide.Remaining(140));
        Assert.Equal(100, Tide.Remaining(-3));
        Assert.Null(Tide.Remaining(null));
        Assert.Equal("—", Tide.RemainingText(null));
        Assert.Contains("87%", Tide.RemainingText(13));
    }

    [Fact]
    public void WaterStaysVisibleAtBothEnds()
    {
        Assert.Equal(0.06, TideWash.Shown(0), 6);
        Assert.Equal(0.94, TideWash.Shown(1), 6);
        Assert.Equal(0.94, TideWash.Shown(3), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextOnTheWaterStaysReadable(bool dark)
    {
        var before = Palette.IsDark;
        try
        {
            Palette.IsDark = dark;
            foreach (var tone in Enum.GetValues<TideTone>())
            {
                // 最深的地方是两层水叠在一起。
                var once = Palette.Blend(Palette.ToneAccent(tone), Palette.ToneWash(tone), 0.13);
                var deep = Palette.Blend(Palette.ToneAccent(tone), once, 0.13);
                foreach (var surface in new[] { Palette.ToneWash(tone), once, deep })
                {
                    Assert.True(Palette.Contrast(Palette.ForegroundColor, surface) >= 7, $"{tone} primary");
                    Assert.True(Palette.Contrast(Palette.SecondaryColor, surface) >= 4.5,
                        $"{tone} secondary {Palette.Contrast(Palette.SecondaryColor, surface):F2}");
                }
            }
        }
        finally
        {
            Palette.IsDark = before;
        }
    }
}
