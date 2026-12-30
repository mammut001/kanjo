import KanjoCore
import SwiftUI
import UIKit

/// 整个手机 App 和小组件的外观，和 Lifemint 一套：浅海色画布、无阴影的白卡片、圆体字、装着水的色块。
enum Tide {
    static let canvas = dynamic((0.914, 0.949, 0.945), (0.027, 0.075, 0.090))
    static let card = dynamic((1, 1, 1), (0.055, 0.129, 0.149))
    static let well = dynamic((0.945, 0.969, 0.965), (0.086, 0.176, 0.200))
    static let primary = dynamic((0.031, 0.129, 0.157), (0.918, 0.961, 0.953))
    static let secondary = dynamic((0.216, 0.329, 0.361), (0.690, 0.784, 0.796))
    static let tertiary = dynamic((0.322, 0.435, 0.463), (0.573, 0.678, 0.694))
    static let accent = TideTone.spend.accent
    static let ink = dynamic((0.031, 0.169, 0.204), (0.867, 0.945, 0.933))
    static let onInk = dynamic((1, 1, 1), (0.027, 0.075, 0.090))
    static let warning = dynamic((0.655, 0.337, 0), (1.0, 0.690, 0.314))
    static var divider: Color { primary.opacity(0.09) }
    static var track: Color { primary.opacity(0.12) }

    static let heroRadius: CGFloat = 32
    static let cardRadius: CGFloat = 24
    static let rowRadius: CGFloat = 18
    static let controlRadius: CGFloat = 14

    typealias RGB = (CGFloat, CGFloat, CGFloat)

    static func dynamic(_ light: RGB, _ dark: RGB) -> Color {
        Color(uiColor: UIColor { traits in
            let v = traits.userInterfaceStyle == .dark ? dark : light
            return UIColor(red: v.0, green: v.1, blue: v.2, alpha: 1)
        })
    }

    /// 热力条的一格，`level` 0…4，0 = 没有花费。
    static func heat(_ level: Int) -> Color {
        let steps = [0, 0.32, 0.52, 0.76, 1]
        return level <= 0 ? track : accent.opacity(steps[min(level, steps.count - 1)])
    }
}

/// 颜色有固定含义：花费紫、额度蓝、订阅绿；额度快用完时变黄、变红。
enum TideTone {
    case spend, quota, plan, warning, critical

    var wash: Color {
        switch self {
        case .spend: return Tide.dynamic((0.902, 0.878, 0.984), (0.145, 0.125, 0.251))
        case .quota: return Tide.dynamic((0.847, 0.918, 0.988), (0.063, 0.157, 0.247))
        case .plan: return Tide.dynamic((0.808, 0.929, 0.871), (0.067, 0.180, 0.145))
        case .warning: return Tide.dynamic((0.992, 0.925, 0.812), (0.200, 0.149, 0.059))
        case .critical: return Tide.dynamic((0.996, 0.882, 0.878), (0.227, 0.110, 0.129))
        }
    }

    var accent: Color {
        switch self {
        case .spend: return Tide.dynamic((0.55, 0.36, 0.93), (0.678, 0.545, 1.0))
        case .quota: return Tide.dynamic((0, 0.478, 1), (0.353, 0.682, 1))
        case .plan: return Tide.dynamic((0.122, 0.502, 0.361), (0.302, 0.780, 0.549))
        case .warning: return Tide.dynamic((0.780, 0.471, 0), (1, 0.690, 0.314))
        case .critical: return Tide.dynamic((0.878, 0.227, 0.282), (1, 0.470, 0.510))
        }
    }
}

extension QuotaLevel {
    var tone: TideTone {
        switch self {
        case .normal: return .quota
        case .warning: return .warning
        case .critical: return .critical
        }
    }
}

/// 色块加两层水。`level` 是水位，0…1；nil 时不画水。
struct TideWash: View {
    let tone: TideTone
    var level: Double?

    var body: some View {
        ZStack {
            tone.wash
            if let level {
                TideWater(level: level, shift: 0).fill(tone.accent.opacity(0.11))
                TideWater(level: level, shift: 0.42).fill(tone.accent.opacity(0.11))
            }
        }
        .accessibilityHidden(true)
    }
}

/// 一层水。空的时候也留一点底，满的时候留一点顶，波浪总看得见。
struct TideWater: Shape {
    var level: Double
    var shift: Double

    var animatableData: Double {
        get { level }
        set { level = newValue }
    }

    func path(in rect: CGRect) -> Path {
        let shown = 0.06 + 0.88 * min(1, max(0, level))
        let top = rect.maxY - rect.height * shown
        let amplitude = min(6, rect.height * 0.04)
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.maxY))
        for step in 0...48 {
            let x = Double(step) / 48
            path.addLine(to: CGPoint(x: rect.minX + rect.width * x,
                                     y: top + amplitude * sin((x + shift) * 2 * .pi)))
        }
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY))
        path.closeSubpath()
        return path
    }
}

/// agent 品牌标放在同色系的圆角方块里。
struct BrandTile: View {
    let agent: String
    var size: CGFloat = 40

    var body: some View {
        RoundedRectangle(cornerRadius: size * 0.32, style: .continuous)
            .fill(IOSPalette.agent(agent).opacity(0.15))
            .frame(width: size, height: size)
            .overlay { BrandMarkView(id: agent, size: size * 0.52) }
            .accessibilityHidden(true)
    }
}

/// 圆角方块里的系统符号。
struct SymbolTile: View {
    let symbol: String
    let tint: Color
    var size: CGFloat = 40

    var body: some View {
        RoundedRectangle(cornerRadius: size * 0.32, style: .continuous)
            .fill(tint.opacity(0.15))
            .frame(width: size, height: size)
            .overlay {
                Image(systemName: symbol)
                    .font(.system(size: size * 0.42, weight: .semibold))
                    .foregroundStyle(tint)
            }
            .accessibilityHidden(true)
    }
}
