import AppKit
import KanjoCore
import SwiftUI

/// 面板的外观，和 iPhone 版一套：浅海色画布、没有描边的白卡片、装着水的色块。
enum Tide {
    static let canvas = AgentPalette.dynamic(light: 0xE9F2F1, dark: 0x071317)
    static let card = AgentPalette.dynamic(light: 0xFFFFFF, dark: 0x0E2126)
    /// 卡片里再凹一层：分段控件的底。
    static let well = AgentPalette.dynamic(light: 0xF1F7F6, dark: 0x162D33)
    static let primary = AgentPalette.dynamic(light: 0x082128, dark: 0xEAF5F3)
    static let secondary = AgentPalette.dynamic(light: 0x37545C, dark: 0xB0C8CB)
    static let tertiary = AgentPalette.dynamic(light: 0x4C6970, dark: 0x92ADB1)
    /// 行间细线。
    static let line = primary.opacity(0.14)
    /// 选中的胶囊和主按钮：深墨色底，深色模式反过来。
    static let ink = AgentPalette.dynamic(light: 0x082B34, dark: 0xDDF1EE)
    static let onInk = AgentPalette.dynamic(light: 0xFFFFFF, dark: 0x071317)
    /// 链接、开关和选中态，不跟随系统的强调色。
    static let accent = TideTone.spend.accent

    /// 花费卡的水位只是装饰，固定不变。
    static let spendLevel = 0.42

    /// 剩余百分比（0…100）；没有用量数据时为 nil。
    static func remaining(_ usedPercent: Double?) -> Double? {
        usedPercent.map { min(100, max(0, 100 - $0)) }
    }

    /// 「剩余 87%」；没有数据时是「—」。
    static func remainingText(_ usedPercent: Double?) -> String {
        remaining(usedPercent).map { L10n.tr("ios.quota.remaining_percent", "\(Int($0.rounded()))%") } ?? "—"
    }
}

/// 颜色有固定含义：花费紫、额度蓝、订阅和可清理绿；额度快用完时变黄、变红。
enum TideTone {
    case spend, quota, plan, warning, critical

    init(_ level: QuotaLevel) {
        switch level {
        case .normal: self = .quota
        case .warning: self = .warning
        case .critical: self = .critical
        }
    }

    var wash: Color {
        switch self {
        case .spend: return AgentPalette.dynamic(light: 0xE6E0FB, dark: 0x252040)
        case .quota: return AgentPalette.dynamic(light: 0xD8EAFC, dark: 0x10283F)
        case .plan: return AgentPalette.dynamic(light: 0xCEEDDE, dark: 0x112E25)
        case .warning: return AgentPalette.dynamic(light: 0xFDECCF, dark: 0x33260F)
        case .critical: return AgentPalette.dynamic(light: 0xFEE1E0, dark: 0x3A1C21)
        }
    }

    var accent: Color {
        switch self {
        case .spend: return AgentPalette.dynamic(light: 0x8C5CED, dark: 0xAD8BFF)
        case .quota: return AgentPalette.dynamic(light: 0x007AFF, dark: 0x5AAEFF)
        case .plan: return AgentPalette.dynamic(light: 0x1F805C, dark: 0x4DC78C)
        case .warning: return AgentPalette.dynamic(light: 0xC77800, dark: 0xFFB050)
        case .critical: return AgentPalette.dynamic(light: 0xE03A48, dark: 0xFF7882)
        }
    }
}

/// 色块加两层水。`level` 是水位 0…1；nil 时不画水。
struct TideWash: View {
    let tone: TideTone
    var level: Double?

    var body: some View {
        ZStack {
            tone.wash
            if let level {
                TideWater(level: level, shift: 0).fill(tone.accent.opacity(0.13))
                TideWater(level: level, shift: 0.42).fill(tone.accent.opacity(0.13))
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
        let amplitude = min(5, rect.height * 0.04)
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

extension View {
    /// 把内容放进一格水里。
    func tideCard(_ tone: TideTone, level: Double?, radius: CGFloat = Metrics.heroRadius,
                  padding: EdgeInsets = EdgeInsets(top: 12, leading: Metrics.listInset,
                                                   bottom: 12, trailing: Metrics.listInset)) -> some View {
        self.padding(padding)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(TideWash(tone: tone, level: level)
                .clipShape(RoundedRectangle(cornerRadius: radius, style: .continuous)))
    }

    /// 窗口和浮层最外层的文字三级色与强调色；里面的 `.primary` / `.secondary` / `.tertiary` 都按它走。
    func tideInk() -> some View {
        foregroundStyle(Tide.primary, Tide.secondary, Tide.tertiary)
            .tint(Tide.accent)
    }
}

/// 细线。系统的 `Divider` 会跟着 `tideInk()` 的文字色变成深色粗线，所以自己画。
struct TideDivider: View {
    var axis: Axis = .horizontal

    var body: some View {
        Rectangle().fill(Tide.line)
            .frame(width: axis == .vertical ? 1 : nil, height: axis == .horizontal ? 1 : nil)
            .accessibilityHidden(true)
    }
}

/// 一格统计：小标题加一个大数字（磁盘页的总量和可清理）。
struct TideStat: View {
    let title: String
    let value: String
    let tone: TideTone
    let level: Double

    var body: some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(title).font(.system(size: 11)).foregroundStyle(.secondary)
            HeroAmount(value: value, size: 24)
        }
        .tideCard(tone, level: level, radius: Metrics.groupRadius)
        .accessibilityElement(children: .combine)
    }
}

/// 一个额度窗口：名目、剩余百分比、多久后重置。水位就是剩余量，快用完时变黄、变红。
struct QuotaTank: View {
    let row: QuotaRow

    var body: some View {
        VStack(alignment: .leading, spacing: 1) {
            Text(row.title)
                .font(.system(size: 9.5)).foregroundStyle(.secondary)
            Text(Tide.remainingText(row.percent))
                .font(.system(size: 15, weight: .bold, design: .rounded))
                .foregroundStyle(row.percent == nil ? .tertiary : .primary)
            Text(row.compactDetail)
                .font(.system(size: 9.5)).foregroundStyle(.secondary)
                .hoverTip(row.detail)
        }
        .monospacedDigit()
        .lineLimit(1)
        .minimumScaleFactor(0.85)
        .tideCard(TideTone(SubscriptionValue.level(row.percent)),
                  level: Tide.remaining(row.percent).map { $0 / 100 },
                  radius: Metrics.tankRadius,
                  padding: EdgeInsets(top: 7, leading: 10, bottom: 7, trailing: 10))
        .accessibilityElement(children: .combine)
    }
}

/// 两个一排；单数时最后一格占满整行。
struct QuotaTanks: View {
    let rows: [QuotaRow]

    var body: some View {
        VStack(spacing: 6) {
            ForEach(Array(stride(from: 0, to: rows.count, by: 2)), id: \.self) { i in
                HStack(spacing: 6) {
                    QuotaTank(row: rows[i])
                    if i + 1 < rows.count { QuotaTank(row: rows[i + 1]) }
                }
            }
        }
    }
}

/// agent 的品牌标放在同色系的圆角方块里；没有品牌标的 agent 画色点。图和 iPhone 版是同一份，缩小过。
struct BrandTile: View {
    let agent: String
    var size: CGFloat = 24
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        RoundedRectangle(cornerRadius: size * 0.3, style: .continuous)
            .fill(AgentPalette.color(for: agent).opacity(0.15))
            .frame(width: size, height: size)
            .overlay {
                if let mark = BrandMarks.image(for: agent, dark: colorScheme == .dark) {
                    Image(nsImage: mark).resizable().interpolation(.high).scaledToFit()
                        .frame(width: size * 0.56, height: size * 0.56)
                } else {
                    AgentDot(agent: agent, size: size * 0.32)
                }
            }
            .accessibilityHidden(true)
    }
}

@MainActor
private enum BrandMarks {
    private static var cache: [String: NSImage?] = [:]

    /// `Bundle.module` 找不到资源时会直接退出，这里自己找：.app 里在 Contents/Resources，
    /// `swift run` 时在可执行文件旁边。找不到就退回色点。
    private static let bundle: Bundle? = [Bundle.main.resourceURL, Bundle.main.bundleURL]
        .compactMap { $0?.appendingPathComponent("Kanjo_Kanjo.bundle") }
        .lazy.compactMap { Bundle(url: $0) }.first

    static func image(for agent: String, dark: Bool) -> NSImage? {
        guard let asset = asset(for: agent) else { return nil }
        let name = "brand-\(asset.name)" + (dark && asset.hasDark ? "-dark" : "")
        if let cached = cache[name] { return cached }
        let image = bundle?.url(forResource: name, withExtension: "png", subdirectory: "Brands")
            .flatMap { NSImage(contentsOf: $0) }
        cache[name] = .some(image)
        return image
    }

    private static func asset(for agent: String) -> (name: String, hasDark: Bool)? {
        switch agent {
        case "claude": return ("claude", false)
        case "antigravity": return ("antigravity", false)
        case "codex": return ("codex", true)
        case "grok", "grok_bot": return ("grok", true)
        case "copilot": return ("copilot", true)
        case "deepseek_harness": return ("deepseek", false)
        case "kimicode": return ("moonshot", true)
        case "qwen", "qwenwork": return ("qwen", false)
        case "minimax": return ("minimax", false)
        case "trae", "trae_cn": return ("trae", false)
        default: return nil
        }
    }
}

/// 分段控件：选中的一段是墨色胶囊。
struct InkSegments<Value: Hashable>: View {
    let options: [(value: Value, label: String)]
    @Binding var selection: Value
    /// 直接放在画布上（不在卡片里）时用卡片色做底。
    var onCanvas = false
    @Environment(\.isEnabled) private var enabled

    var body: some View {
        HStack(spacing: 0) {
            ForEach(options, id: \.value) { option in
                let active = option.value == selection
                Button {
                    withAnimation(.easeOut(duration: 0.15)) { selection = option.value }
                } label: {
                    Text(option.label)
                        .font(.system(size: 11, weight: active ? .semibold : .regular))
                        .foregroundStyle(active ? AnyShapeStyle(Tide.onInk) : AnyShapeStyle(.secondary))
                        .lineLimit(1).minimumScaleFactor(0.8)
                        .padding(.horizontal, 6).padding(.vertical, 3.5)
                        .frame(maxWidth: .infinity)
                        .background(Capsule().fill(active ? Tide.ink : Color.clear))
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(active ? .isSelected : [])
            }
        }
        .padding(2)
        .background(Capsule().fill(onCanvas ? Tide.card : Tide.well))
        .opacity(enabled ? 1 : 0.55)
    }
}

/// 主按钮：墨色底。`fill` 给危险操作换成红色。
struct InkButtonStyle: ButtonStyle {
    var fill: Color = Tide.ink

    func makeBody(configuration: Configuration) -> some View {
        InkBody(configuration: configuration, fill: fill)
    }

    private struct InkBody: View {
        let configuration: ButtonStyleConfiguration
        let fill: Color
        @Environment(\.isEnabled) private var enabled
        @Environment(\.controlSize) private var controlSize

        var body: some View {
            let small = controlSize == .small || controlSize == .mini
            configuration.label
                .font(.system(size: small ? 11 : 12, weight: .semibold))
                .foregroundStyle(Tide.onInk)
                .padding(.horizontal, small ? 10 : 14).padding(.vertical, small ? 4 : 6)
                .background(RoundedRectangle(cornerRadius: small ? 7 : 9, style: .continuous).fill(fill))
                .opacity(enabled ? (configuration.isPressed ? 0.8 : 1) : 0.4)
                .contentShape(Rectangle())
        }
    }
}
