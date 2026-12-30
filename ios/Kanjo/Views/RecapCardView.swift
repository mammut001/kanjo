import KanjoCore
import SwiftUI

enum RecapStyle: String, CaseIterable, Identifiable {
    case sea, dark, light, receipt

    var id: String { rawValue }

    var title: String {
        switch self {
        case .sea: return L10n.tr("ios.recap.style.sea")
        case .dark: return L10n.tr("ios.recap.style.dark")
        case .light: return L10n.tr("ios.recap.style.light")
        case .receipt: return L10n.tr("ios.recap.style.receipt")
        }
    }

    var background: Color { pick(sea: 0xD8EAFC, dark: 0x1D1D1D, light: 0xFAFAF8, receipt: 0xF6F2E7) }
    var ink: Color { pick(sea: 0x082128, dark: 0xF2F2F2, light: 0x1D1D1D, receipt: 0x1D1D1D) }
    var muted: Color { pick(sea: 0x37545C, dark: 0xB4B4B4, light: 0x66665F, receipt: 0x5E584C) }
    var panel: Color {
        switch self {
        case .sea: return .white.opacity(0.6)
        case .receipt: return .clear
        case .dark, .light: return Self.rgb(self == .dark ? 0x2A2A2A : 0xEEEDE8)
        }
    }
    var accent: Color { self == .receipt ? ink : pick(sea: 0x007AFF, dark: 0xE99270, light: 0xC4603E, receipt: 0) }
    var bar: Color {
        switch self {
        case .sea: return accent.opacity(0.4)
        case .receipt: return ink.opacity(0.35)
        case .dark, .light: return Self.rgb(self == .dark ? 0x6E6E6E : 0xC9C7BF)
        }
    }
    var fontDesign: Font.Design {
        switch self {
        case .sea: return .rounded
        case .receipt: return .monospaced
        case .dark, .light: return .default
        }
    }

    private func pick(sea: UInt32, dark: UInt32, light: UInt32, receipt: UInt32) -> Color {
        switch self {
        case .sea: return Self.rgb(sea)
        case .dark: return Self.rgb(dark)
        case .light: return Self.rgb(light)
        case .receipt: return Self.rgb(receipt)
        }
    }

    private static func rgb(_ hex: UInt32) -> Color {
        Color(red: Double((hex >> 16) & 0xFF) / 255, green: Double((hex >> 8) & 0xFF) / 255,
              blue: Double(hex & 0xFF) / 255)
    }
}

/// 分享图本体：360pt 宽，按 3 倍渲染成 1080px。只画算得出来的区块。
struct RecapCardView: View {
    let recap: YearRecap
    let style: RecapStyle
    let title: String
    /// 记录起点晚于所选起点时的说明。
    var startNote: String? = nil
    var rangeNote: String? = nil
    var maskNames = false
    var isSample = false
    var currency = "USD"

    static let width: CGFloat = 360
    static let link = "github.com/mammut001/kanjo"
    private static let shownProjects = 5

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            headline
            if let breakdown = recap.breakdown { tokenParts(breakdown) }
            if !recap.topProjects.isEmpty { projects }
            if recap.months.count > 1 { months }
            stats
            footer
        }
        .padding(22)
        .frame(width: Self.width, alignment: .leading)
        .frame(minHeight: 450, alignment: .top)
        .foregroundStyle(style.ink)
        .fontDesign(style.fontDesign)
        .background {
            if style == .sea {
                TideWash(tone: .quota, level: 0.62)
            } else {
                style.background
            }
        }
        .environment(\.colorScheme, style == .dark ? .dark : .light)
        .environment(\.dynamicTypeSize, .large)
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline) {
                Text(title)
                    .font(.system(size: 16, weight: .bold, design: style.fontDesign))
                    .lineLimit(1)
                    .minimumScaleFactor(0.6)
                Spacer(minLength: 8)
                if isSample {
                    Text(L10n.tr("ios.recap.sample"))
                        .font(.system(size: 9, design: style.fontDesign))
                        .foregroundStyle(style.muted)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 2)
                        .overlay(Capsule().stroke(style.muted.opacity(0.6)))
                }
            }
            if let rangeNote { note(rangeNote) }
            if let startNote { note(startNote) }
            rule
        }
    }

    private var headline: some View {
        VStack(alignment: .leading, spacing: 0) {
            note(L10n.tr("ios.recap.total_tokens"), size: 11)
            Text(Fmt.tokens(recap.tokens))
                .font(.system(size: 52, weight: .heavy, design: style.fontDesign))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.4)
            if recap.cost > 0 {
                Text(L10n.tr("ios.recap.cost_line", Fmt.money(recap.cost, currency: currency)))
                    .font(.system(size: 14, weight: .semibold, design: style.fontDesign))
                    .lineLimit(1)
                    .minimumScaleFactor(0.6)
                    .padding(.bottom, 2)
            }
            note(counts, size: 11)
        }
    }

    private var counts: String {
        var parts: [String] = []
        if recap.sessions > 0 {
            parts.append(L10n.tr(recap.sessions == 1 ? "overview.count.session.singular" : "overview.count.session.plural",
                                 recap.sessions))
        }
        if recap.projectCount > 0 {
            parts.append(L10n.tr(recap.projectCount == 1 ? "ios.recap.projects.singular" : "ios.recap.projects.plural",
                                 recap.projectCount))
        }
        return parts.joined(separator: " · ")
    }

    private func tokenParts(_ t: Tokens) -> some View {
        HStack(spacing: 6) {
            tile(L10n.tr("ios.recap.input"), Fmt.tokens(t.input))
            tile(L10n.tr("ios.recap.output"), Fmt.tokens(t.output))
            tile(L10n.tr("ios.recap.cache_read"), Fmt.tokens(t.cacheRead))
            tile(L10n.tr("ios.recap.cache_write"), Fmt.tokens(t.cacheWrite))
        }
        .fixedSize(horizontal: false, vertical: true)
    }

    private var projects: some View {
        let shown = Array(recap.topProjects.prefix(Self.shownProjects))
        let byCost = recap.cost > 0
        let value: (YearRecap.Entry) -> Double = { byCost ? $0.cost : Double($0.tokens) }
        let peak = max(shown.map(value).max() ?? 0, 0.000001)
        return VStack(alignment: .leading, spacing: 6) {
            note(L10n.tr("ios.recap.top_projects"), size: 11)
            ForEach(Array(shown.enumerated()), id: \.element.id) { index, project in
                HStack(spacing: 8) {
                    Text(maskNames ? L10n.tr("ios.recap.masked_project", Self.letter(index)) : project.name)
                        .font(.system(size: 12, weight: .semibold, design: style.fontDesign))
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .frame(width: 118, alignment: .leading)
                    GeometryReader { geo in
                        Capsule()
                            .fill(style.accent)
                            .frame(width: max(3, geo.size.width * value(project) / peak))
                    }
                    .frame(height: 7)
                    Text(byCost ? Fmt.money(project.cost, currency: currency) : Fmt.tokens(project.tokens))
                        .font(.system(size: 12, design: style.fontDesign))
                        .monospacedDigit()
                        .lineLimit(1)
                        .fixedSize()
                }
            }
        }
        // 海水样式里项目条直接画在水上，不加底。
        .modifier(RecapPanel(style: style, isPlain: style == .sea))
    }

    private var months: some View {
        let byCost = recap.cost > 0
        let value: (YearRecap.Month) -> Double = { byCost ? $0.cost : Double($0.tokens) }
        let peak = recap.months.max { value($0) < value($1) }
        let top = max(peak.map(value) ?? 0, 0.000001)
        return VStack(alignment: .leading, spacing: 5) {
            HStack {
                note(L10n.tr("ios.recap.monthly"), size: 11)
                Spacer(minLength: 8)
                if let peak {
                    note(L10n.tr("ios.recap.peak_month", Self.monthName(peak.key),
                                 byCost ? Fmt.money(peak.cost, currency: currency) : Fmt.tokens(peak.tokens)))
                }
            }
            HStack(alignment: .bottom, spacing: recap.months.count > 24 ? 1 : 4) {
                ForEach(recap.months) { month in
                    RoundedRectangle(cornerRadius: 2)
                        .fill(month.key == peak?.key ? style.accent : style.bar)
                        .frame(maxWidth: .infinity)
                        .frame(height: value(month) > 0 ? max(2, 44 * value(month) / top) : 0)
                }
            }
            .frame(height: 44, alignment: .bottom)
            HStack {
                note(Self.monthName(recap.months.first?.key ?? ""))
                Spacer()
                note(Self.monthName(recap.months.last?.key ?? ""))
            }
        }
    }

    @ViewBuilder
    private var stats: some View {
        if recap.busiestDay != nil || recap.topAgent != nil || recap.cacheHitRate != nil {
            HStack(alignment: .top, spacing: 6) {
                if let day = recap.busiestDay {
                    tile(L10n.tr("ios.recap.busiest_day"), Self.shortDay(day.day),
                         day.cost > 0 ? Fmt.money(day.cost, currency: currency) : Fmt.tokens(day.tokens))
                }
                if let agent = recap.topAgent {
                    tile(L10n.tr("ios.recap.top_agent"), agent.label, Fmt.percent(agent.share))
                }
                if let rate = recap.cacheHitRate {
                    tile(L10n.tr("ios.recap.cache_hit"), Fmt.percent(rate))
                }
            }
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var footer: some View {
        VStack(alignment: .leading, spacing: 4) {
            rule
            if recap.cost > 0 { note(L10n.tr("ios.recap.estimate_note")) }
            Text(Self.link)
                .font(.system(size: 11, weight: .semibold, design: style.fontDesign))
        }
    }

    private func tile(_ label: String, _ value: String, _ detail: String? = nil) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            note(label)
            Text(value)
                .font(.system(size: 14, weight: .bold, design: style.fontDesign))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.5)
            if let detail { note(detail) }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .modifier(RecapPanel(style: style))
    }

    private func note(_ text: String, size: CGFloat = 9) -> some View {
        Text(text)
            .font(.system(size: size, design: style.fontDesign))
            .foregroundStyle(style.muted)
            .lineLimit(1)
            .minimumScaleFactor(0.6)
    }

    @ViewBuilder
    private var rule: some View {
        if style == .receipt {
            Line()
                .stroke(style.ink.opacity(0.5), style: StrokeStyle(lineWidth: 1, dash: [4, 3]))
                .frame(height: 1)
                .padding(.top, 2)
        }
    }

    private struct Line: Shape {
        func path(in rect: CGRect) -> Path {
            Path { p in
                p.move(to: CGPoint(x: rect.minX, y: rect.midY))
                p.addLine(to: CGPoint(x: rect.maxX, y: rect.midY))
            }
        }
    }

    static func letter(_ index: Int) -> String {
        let letter = String(UnicodeScalar(UInt8(65 + index % 26)))
        return index < 26 ? letter : self.letter(index / 26 - 1) + letter
    }

    /// "2026-10" → 当前语言的月份缩写。
    static func monthName(_ key: String) -> String { format(key + "-01", template: "MMM") }

    static func shortDay(_ day: String) -> String { format(day, template: "MMMd") }

    private static func format(_ day: String, template: String) -> String {
        guard let date = ReportDates.parseDay(day) else { return day }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: L10n.currentLanguage)
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.setLocalizedDateFormatFromTemplate(template)
        return formatter.string(from: date)
    }
}

private struct RecapPanel: ViewModifier {
    let style: RecapStyle
    var isPlain = false

    func body(content: Content) -> some View {
        let flat = isPlain || style == .receipt
        content
            .padding(.horizontal, flat ? 0 : 9)
            .padding(.vertical, flat ? 0 : 8)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(flat ? Color.clear : style.panel, in: RoundedRectangle(cornerRadius: style == .sea ? 14 : 10, style: .continuous))
    }
}
