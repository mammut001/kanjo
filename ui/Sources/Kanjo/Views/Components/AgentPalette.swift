import AppKit
import SwiftUI
import KanjoCore

/// 全部颜色在这里定义。原则：
/// - 文字用 .primary / .secondary / .tertiary（实际颜色由 `tideInk()` 定），这里的颜色只给色块、细条、图表用；
/// - 各 agent 有辨识度的颜色（浅深两套，由 KanjoCore.AgentColors 提供），颜色跟着 agent 走，不跟名次走；
///   treemap 方块、热力条、详情页柱状图、agent 色点都用同一组；
/// - 合并的「+N more」和未知 agent 用中性灰；
/// - 状态色（警告 / 错误）只在真的出问题时出现。
enum AgentPalette {
    /// 合并的「+N more」方块、未知 agent、没有花费的项目。
    static let neutral = dynamic(light: AgentColors.neutral.light, dark: AgentColors.neutral.dark)

    static func color(for agent: String) -> Color {
        let pair = AgentColors.pair(for: agent)
        return dynamic(light: pair.light, dark: pair.dark)
    }

    static func dynamic(light: UInt32, dark: UInt32, lightAlpha: CGFloat = 1, darkAlpha: CGFloat = 1) -> Color {
        Color(nsColor: NSColor(name: nil) { appearance in
            let isDark = appearance.bestMatch(from: [.darkAqua, .aqua]) == .darkAqua
            return nsColor(isDark ? dark : light, alpha: isDark ? darkAlpha : lightAlpha)
        })
    }

    private static func nsColor(_ hex: UInt32, alpha: CGFloat) -> NSColor {
        NSColor(srgbRed: CGFloat((hex >> 16) & 0xFF) / 255,
                green: CGFloat((hex >> 8) & 0xFF) / 255,
                blue: CGFloat(hex & 0xFF) / 255, alpha: alpha)
    }

    // Token 构成：蓝、红、绿、紫，和 iPhone 版一致。
    static let tokenInput = TideTone.quota.accent
    static let tokenOutput = TideTone.critical.accent
    static let tokenCacheRead = TideTone.plan.accent
    static let tokenCacheWrite = TideTone.spend.accent

    // 图表默认色：中性的石板色（项目详情的 by_day 图改用该项目主力 agent 的颜色）。
    static let chartBar = dynamic(light: 0x8796B0, dark: 0x7E8EAA)

    // 分组底色：就是卡片色，靠和画布的明度差分开，没有描边。
    static let groupFill = Tide.card
    static let rowHover = Tide.primary.opacity(0.06)
    static let rowPressed = Tide.primary.opacity(0.11)

    // 置顶：琥珀色。
    static let pin = dynamic(light: 0xC2861A, dark: 0xE8B44F)
    // 热力条空周的底色。
    static let heatEmpty = Tide.primary.opacity(0.10)

    // 状态色。
    static let good = dynamic(light: 0x2E7D4A, dark: 0x74C98F)
    static let goodFill = dynamic(light: 0x2E7D4A, dark: 0x74C98F, lightAlpha: 0.14, darkAlpha: 0.20)
    static let bad = dynamic(light: 0xB3261E, dark: 0xFF8A80)
    static let badFill = dynamic(light: 0xE5484D, dark: 0xE5484D, lightAlpha: 0.10, darkAlpha: 0.18)
    static let warnInk = dynamic(light: 0x6E5512, dark: 0xE8CF94)
    static let warnFill = dynamic(light: 0xD9A53A, dark: 0xD9A53A, lightAlpha: 0.16, darkAlpha: 0.18)
}
