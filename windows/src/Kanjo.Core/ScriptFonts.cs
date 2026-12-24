namespace Kanjo.Core;

/// <summary>
/// Segoe UI 没有汉字 / 假名 / 天城文。不指定回退的话，系统按自己的区域设置挑字体
/// （en-US 的机器会挑到繁体字体，简体中文的标点就居中了）。这里按应用语言排回退顺序，
/// 和 Mac 上系统按语言切换中日文字体一致。只补缺的字形，数字和英文仍是 Segoe UI。
/// </summary>
public static class ScriptFonts
{
    /// <summary>其它语言返回空：交给系统默认的回退。</summary>
    public static IReadOnlyList<string> FallbacksFor(string language) => L10n.NormalizeLanguage(language) switch
    {
        "zh-hans" => ["Microsoft YaHei UI", "Yu Gothic UI", "Nirmala UI"],
        "ja" => ["Yu Gothic UI", "Microsoft YaHei UI", "Nirmala UI"],
        "hi" => ["Nirmala UI"],
        _ => [],
    };
}
