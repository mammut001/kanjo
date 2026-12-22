import Foundation

/// 纯函数：根据 WCAG 2.1 相对亮度计算前景色与背景色的对比度，
/// 为 `0xRRGGBB` 背景色选择对比度更高的纯黑（`0x000000`）或纯白（`0xFFFFFF`）文字。
public enum InkContrast {
    public static let blackHex: UInt32 = 0x000000
    public static let whiteHex: UInt32 = 0xFFFFFF

    /// sRGB 颜色（`0xRRGGBB`）的 WCAG 相对亮度，范围 `0...1`。
    public static func relativeLuminance(_ hex: UInt32) -> Double {
        func linearChannel(_ shift: UInt32) -> Double {
            let s = Double((hex >> shift) & 0xFF) / 255.0
            return s <= 0.04045 ? s / 12.92 : pow((s + 0.055) / 1.055, 2.4)
        }
        return 0.2126 * linearChannel(16)
            + 0.7152 * linearChannel(8)
            + 0.0722 * linearChannel(0)
    }

    /// 两种 sRGB 颜色（`0xRRGGBB`）之间的 WCAG 对比度，范围 `1...21`。
    public static func contrastRatio(_ a: UInt32, _ b: UInt32) -> Double {
        let l1 = relativeLuminance(a)
        let l2 = relativeLuminance(b)
        let lighter = max(l1, l2)
        let darker = min(l1, l2)
        return (lighter + 0.05) / (darker + 0.05)
    }

    /// 返回在指定 `0xRRGGBB` 背景上对比度更高的纯色文字（`0x000000` 或 `0xFFFFFF`，无透明度）。
    public static func inkHex(on background: UInt32) -> UInt32 {
        let blackContrast = contrastRatio(blackHex, background)
        let whiteContrast = contrastRatio(whiteHex, background)
        return blackContrast >= whiteContrast ? blackHex : whiteHex
    }
}
