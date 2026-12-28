namespace Kanjo.Core;

/// <summary>欢迎窗口什么时候自己弹出来（对应 Mac 的 <c>WelcomeGate.swift</c>），以及里面的 App Store 二维码。</summary>
public static class WelcomeGate
{
    public const string IPhoneAppStoreUrl = "https://apps.apple.com/app/id6845208563";

    /// <summary>
    /// <see cref="IPhoneAppStoreUrl"/> 的二维码（版本 3，纠错级别 M）。网址固定，所以直接存点阵，不带二维码库；
    /// 改网址要重新生成，<c>WelcomeTests</c> 会把它解码出来核对。
    /// </summary>
    public static readonly IReadOnlyList<string> IPhoneQrRows =
    [
        "#######.###...#..###..#######",
        "#.....#.#...#.....#...#.....#",
        "#.###.#..#.#.##.#.###.#.###.#",
        "#.###.#.###..#..##.#..#.###.#",
        "#.###.#..#.##..#.#.#..#.###.#",
        "#.....#..##...#.#..##.#.....#",
        "#######.#.#.#.#.#.#.#.#######",
        "........##.#..#..###.........",
        "#.##.###.#.#.....##...#..#.##",
        ".####..#####..#....####.#...#",
        ".###.###..#####..#...##.#.##.",
        ".#.#...###..#####...........#",
        "#...#.##.####..###.....#.##..",
        ".####..##.#..###.###..#...###",
        ".#.##.####....#....#..#...###",
        ".#.###..#..#.#.##.###...#..#.",
        "....#.##...#....#..###..##.#.",
        ".###.#..#...##.###...#.#.###.",
        "#.###.#####....#.#..##..#.#..",
        "..#.##...##.#...###....#..#..",
        ".#..#####...##...##########..",
        "........#.##.##..##.#...#####",
        "#######.#.#.##...#.##.#.##.#.",
        "#.....#.#..##...#.#.#...##.#.",
        "#.###.#..#..#.#.##..#####.#..",
        "#.###.#.#.##.###.#..##..##..#",
        "#.###.#.###.....#.#.##.#..#.#",
        "#.....#..#.#....#.#.##.###.#.",
        "#######.####..#.#..##..#...#.",
    ];

    /// <summary>
    /// 用过的痕迹：CLI 的导出缓存已经在，或者设置里存过东西。要在启动时的设置迁移之前取，
    /// 迁移自己会写一个键。
    /// </summary>
    public static bool HasPriorUse(AppSettings settings, string exportCachePath) =>
        File.Exists(exportCachePath) || settings.Keys.Any(k => k != SettingsKeys.WelcomeShown);

    /// <summary>这次启动要不要弹：只有新用户的第一次。老用户只记一笔，以后也不弹。</summary>
    public static bool TakeFirstLaunch(AppSettings settings, bool hasPriorUse)
    {
        if (settings.Bool(SettingsKeys.WelcomeShown, false)) return false;
        settings.Set(SettingsKeys.WelcomeShown, true);
        return !hasPriorUse;
    }
}
