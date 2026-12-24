import AppKit
import KanjoCore
import SwiftUI

/// 年度账单图片。只画 `UsageRecap` 里有的数；为 nil 的块整块不画。
/// 颜色全部写死，不跟系统外观走：同一份设置在谁的电脑上都导出同一张图。
struct RecapImage: View {
    static let width: CGFloat = 540   // 2x 导出 = 1080 px
    static let link = "github.com/mammut001/kanjo"

    let recap: UsageRecap
    let style: RecapStyle

    var body: some View {
        switch style {
        case .dark: RecapCard(recap: recap, theme: .dark)
        case .light: RecapCard(recap: recap, theme: .light)
        case .receipt: RecapReceipt(recap: recap)
        }
    }

    @MainActor
    static func render(recap: UsageRecap, style: RecapStyle) -> NSImage? {
        let renderer = ImageRenderer(content: RecapImage(recap: recap, style: style)
            .environment(\.locale, Locale(identifier: L10n.currentLanguage)))
        renderer.scale = 2
        renderer.proposedSize = ProposedViewSize(width: width, height: nil)
        return renderer.nsImage
    }
}

/// 两种版式共用的文案。
private struct RecapText {
    let recap: UsageRecap

    var title: String {
        recap.year.map { L10n.tr("recap.title.year", String($0)) } ?? L10n.tr("recap.title.range")
    }

    var cost: String { money(recap.cost) }

    var counts: String {
        var parts = [
            L10n.tr(recap.sessions == 1 ? "overview.count.session.singular" : "overview.count.session.plural", recap.sessions),
            L10n.tr(recap.projectCount == 1 ? "overview.count.project.singular" : "overview.count.project.plural", recap.projectCount),
        ]
        if recap.credits > 0 { parts.append(L10n.tr("overview.credits_count", Fmt.credits(recap.credits))) }
        return parts.joined(separator: " · ")
    }

    var recordsStart: String? {
        recap.recordsStart.map { L10n.tr("recap.records_start", Fmt.day($0)) }
    }

    var kinds: [(label: String, value: String)] {
        guard let b = recap.breakdown else { return [] }
        return [(L10n.tr("share.input"), Fmt.tokens(b.input)),
                (L10n.tr("share.output"), Fmt.tokens(b.output)),
                (L10n.tr("share.cache_read"), Fmt.tokens(b.cacheRead)),
                (L10n.tr("share.cache_write"), Fmt.tokens(b.cacheWrite))]
    }

    var barsTitle: String {
        L10n.tr(recap.barUnit == .month ? "recap.by_month" : "recap.by_day")
    }

    var peakIndex: Int? {
        recap.bars.indices.max { recap.bars[$0].tokens < recap.bars[$1].tokens }
    }

    var plan: String? {
        recap.plan.map { L10n.tr("recap.plan", money($0.fees), money($0.value), Fmt.multiple($0.multiplier)) }
    }

    func money(_ v: Double) -> String { Fmt.money(v, currency: recap.currency) }

    func barLabel(_ bar: UsageRecap.Bar) -> String {
        date(bar.start, template: recap.barUnit == .month ? "MMM" : "MMMd")
    }

    func shortDay(_ day: String) -> String { date(day, template: "MMMd") }

    private func date(_ day: String, template: String) -> String {
        let cal = RangeEngine.calendar(timezone: .current)
        guard let d = HeatStrip.parseDay(day, calendar: cal) else { return day }
        return RangeCaptionBuilder.templateFormatter(template, cal).string(from: d)
    }
}

private struct RecapTheme {
    let background: Color
    let panel: Color
    let ink: Color
    let dim: Color
    let accent: Color
    let bar: Color
    let isDark: Bool

    static let dark = RecapTheme(background: Color(white: 0.11), panel: Color(hex: 0x2A2A2A), ink: Color(hex: 0xF2F2F2),
                                 dim: Color(hex: 0xB4B4B4), accent: Color(hex: 0xE99270), bar: Color(hex: 0x6E6E6E), isDark: true)
    static let light = RecapTheme(background: Color(hex: 0xFFFFFF), panel: Color(hex: 0xF3F3F1), ink: Color(hex: 0x1D1D1D),
                                  dim: Color(hex: 0x5E5E5E), accent: Color(hex: 0xD97757), bar: Color(hex: 0xB9B9B6), isDark: false)

    func color(for agent: String) -> Color {
        let pair = AgentColors.pair(for: agent)
        return Color(hex: isDark ? pair.dark : pair.light)
    }
}

private extension Color {
    init(hex: UInt32) {
        self.init(.sRGB, red: Double((hex >> 16) & 0xFF) / 255, green: Double((hex >> 8) & 0xFF) / 255,
                  blue: Double(hex & 0xFF) / 255)
    }
}

// MARK: - 深色 / 浅色卡片

private struct RecapCard: View {
    let recap: UsageRecap
    let theme: RecapTheme

    private var text: RecapText { RecapText(recap: recap) }

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            header
            hero
            if !text.kinds.isEmpty { kinds }
            if !recap.topProjects.isEmpty { projects }
            if recap.bars.count > 1 { chart }
            facts
            footer
        }
        // 高度只按内容算一次；否则量高度和实际排版会差几个点，图片上下留出透明边。
        .fixedSize(horizontal: false, vertical: true)
        .padding(28)
        .frame(width: RecapImage.width, alignment: .leading)
        .background(theme.background)
        .foregroundStyle(theme.ink)
    }

    private var header: some View {
        HStack(spacing: 8) {
            if let icon = BrandIcon.image {
                Image(nsImage: icon).resizable().frame(width: 24, height: 24)
            }
            Text(verbatim: "Kanjo · \(text.title)").font(.system(size: 16, weight: .bold)).lineLimit(1)
            Spacer(minLength: 8)
            Text(recap.covered.label())
                .font(.system(size: 11)).foregroundStyle(theme.dim)
                .lineLimit(1).fixedSize()
        }
    }

    private var hero: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(L10n.tr("recap.tokens_used")).font(.system(size: 14)).foregroundStyle(theme.dim)
            Text(Fmt.tokens(recap.tokens))
                .font(.system(size: 72, weight: .heavy)).monospacedDigit()
                .lineLimit(1).minimumScaleFactor(0.5)
            Text(L10n.tr("recap.api_cost", text.cost)).font(.system(size: 17, weight: .semibold))
            Text(text.counts).font(.system(size: 13)).foregroundStyle(theme.dim).padding(.top, 3)
            if let start = text.recordsStart {
                Text(start).font(.system(size: 13)).foregroundStyle(theme.dim)
            }
        }
    }

    private var kinds: some View {
        HStack(spacing: 8) {
            ForEach(text.kinds, id: \.label) { kind in
                VStack(alignment: .leading, spacing: 3) {
                    Text(kind.label).font(.system(size: 11)).foregroundStyle(theme.dim)
                    Text(kind.value).font(.system(size: 17, weight: .bold)).monospacedDigit()
                }
                .lineLimit(1).minimumScaleFactor(0.7)
                .padding(10)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(panel)
            }
        }
    }

    private var projects: some View {
        let widest = recap.topProjects.map(\.tokens).max() ?? 0
        return VStack(alignment: .leading, spacing: 9) {
            Text(L10n.tr("recap.top_projects")).font(.system(size: 13)).foregroundStyle(theme.dim)
            ForEach(Array(recap.topProjects.enumerated()), id: \.offset) { index, row in
                HStack(spacing: 10) {
                    Text(verbatim: "\(index + 1)").foregroundStyle(theme.dim).frame(width: 16, alignment: .leading)
                    Text(row.name).fontWeight(.semibold).lineLimit(1).truncationMode(.middle)
                        .frame(width: 132, alignment: .leading)
                    GeometryReader { geo in
                        RoundedRectangle(cornerRadius: 3)
                            .fill(theme.accent)
                            .frame(width: max(3, geo.size.width * share(row.tokens, of: widest)))
                    }
                    .frame(height: 10)
                    Text(Fmt.tokens(row.tokens)).fontWeight(.semibold).frame(width: 74, alignment: .trailing)
                    Text(text.money(row.cost)).foregroundStyle(theme.dim).frame(width: 78, alignment: .trailing)
                }
                .font(.system(size: 13)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.8)
            }
            if recap.otherProjects > 0 {
                Text(L10n.tr("share.more_agents", recap.otherProjects))
                    .font(.system(size: 12)).foregroundStyle(theme.dim).padding(.leading, 26)
            }
        }
        .padding(16)
        .background(panel)
    }

    private var chart: some View {
        let peak = text.peakIndex
        let highest = peak.map { recap.bars[$0].tokens } ?? 0
        return VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(text.barsTitle)
                Spacer()
                if let peak { Text(L10n.tr("recap.peak", text.barLabel(recap.bars[peak]), Fmt.tokens(highest))) }
            }
            .font(.system(size: 13)).foregroundStyle(theme.dim)
            HStack(alignment: .bottom, spacing: recap.bars.count > 31 ? 2 : recap.bars.count > 12 ? 4 : 7) {
                ForEach(Array(recap.bars.enumerated()), id: \.offset) { index, bar in
                    // 没有用量的格子只留一条细底线，和「用得很少」区分开。
                    RoundedRectangle(cornerRadius: bar.tokens > 0 ? 3 : 0)
                        .fill(index == peak ? theme.accent : theme.bar.opacity(bar.tokens > 0 ? 1 : 0.4))
                        .frame(height: bar.tokens > 0 ? max(3, 64 * share(bar.tokens, of: highest)) : 1)
                        .frame(maxWidth: .infinity)
                }
            }
            .frame(height: 64, alignment: .bottom)
            axis
        }
    }

    /// 12 根以内每根都标；更多就只标首尾。
    @ViewBuilder private var axis: some View {
        Group {
            if recap.bars.count <= 12 {
                HStack(spacing: 7) {
                    ForEach(Array(recap.bars.enumerated()), id: \.offset) { _, bar in
                        Text(text.barLabel(bar)).lineLimit(1).minimumScaleFactor(0.6).frame(maxWidth: .infinity)
                    }
                }
            } else {
                HStack {
                    Text(text.barLabel(recap.bars[0]))
                    Spacer()
                    Text(text.barLabel(recap.bars[recap.bars.count - 1]))
                }
            }
        }
        .font(.system(size: 10.5)).foregroundStyle(theme.dim)
    }

    @ViewBuilder private var facts: some View {
        if recap.busiestDay != nil || recap.topAgent != nil || recap.cacheHitRate != nil {
            HStack(spacing: 8) {
                if let day = recap.busiestDay {
                    fact(L10n.tr("recap.busiest_day"), text.shortDay(day.day),
                         L10n.tr("overview.tokens_count", Fmt.tokens(day.tokens)))
                }
                if let agent = recap.topAgent {
                    fact(L10n.tr("recap.top_agent"), agent.label, L10n.tr("recap.agent_share", Fmt.percent(agent.share)),
                         dot: theme.color(for: agent.agent))
                }
                if let rate = recap.cacheHitRate {
                    fact(L10n.tr("share.cache_hit"), Fmt.percent(rate), L10n.tr("recap.cache_hit_note"))
                }
            }
            .fixedSize(horizontal: false, vertical: true)
        }
    }

    private func fact(_ label: String, _ value: String, _ note: String, dot: Color? = nil) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(label).font(.system(size: 11)).foregroundStyle(theme.dim)
            HStack(spacing: 6) {
                if let dot { Circle().fill(dot).frame(width: 8, height: 8) }
                Text(value).font(.system(size: 18, weight: .bold))
            }
            Text(note).font(.system(size: 11)).foregroundStyle(theme.dim)
        }
        .lineLimit(1).minimumScaleFactor(0.6)
        .padding(12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(panel)
    }

    private var footer: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let plan = text.plan {
                Text(plan).font(.system(size: 12)).fixedSize(horizontal: false, vertical: true)
            }
            Text(RecapImage.link).font(.system(size: 12, design: .monospaced))
        }
        .foregroundStyle(theme.dim)
    }

    private var panel: some View { RoundedRectangle(cornerRadius: 11).fill(theme.panel) }

    private func share(_ part: Int, of whole: Int) -> CGFloat {
        whole > 0 ? CGFloat(part) / CGFloat(whole) : 0
    }
}

// MARK: - 小票

private struct RecapReceipt: View {
    let recap: UsageRecap

    private static let paper = Color(hex: 0xFBF9F3)
    private static let ink = Color(hex: 0x26231E)
    private static let dim = Color(hex: 0x6A645A)

    private var text: RecapText { RecapText(recap: recap) }

    var body: some View {
        VStack(spacing: 13) {
            VStack(spacing: 4) {
                Text(verbatim: "KANJO 勘定").font(font(24, .bold))
                Text(text.title).font(font(14))
                Text(recap.covered.label()).font(font(12)).foregroundStyle(Self.dim)
                if let start = text.recordsStart {
                    Text(start).font(font(12)).foregroundStyle(Self.dim)
                }
            }
            if !recap.topProjects.isEmpty {
                rule
                VStack(spacing: 7) {
                    ForEach(Array(recap.topProjects.enumerated()), id: \.offset) { index, row in
                        HStack(spacing: 8) {
                            Text(verbatim: "\(index + 1). \(row.name)").truncationMode(.middle)
                            Spacer(minLength: 8)
                            Text(Fmt.tokens(row.tokens)).fixedSize()
                            Text(text.money(row.cost)).frame(width: 92, alignment: .trailing)
                        }
                    }
                    if recap.otherProjects > 0 {
                        HStack { Text(L10n.tr("share.more_agents", recap.otherProjects)); Spacer() }
                            .foregroundStyle(Self.dim)
                    }
                }
                .font(font(13)).lineLimit(1)
            }
            if !text.kinds.isEmpty {
                rule
                VStack(spacing: 6) { ForEach(text.kinds, id: \.label) { line($0.label, $0.value) } }
            }
            rule
            HStack(alignment: .firstTextBaseline) {
                Text(L10n.tr("recap.tokens_used")).font(font(15, .bold))
                Spacer(minLength: 8)
                Text(Fmt.tokens(recap.tokens)).font(font(32, .bold))
            }
            .lineLimit(1).minimumScaleFactor(0.6)
            line(L10n.tr("recap.api_cost_label"), text.cost, bold: true)
            HStack { Text(text.counts); Spacer() }.font(font(12)).foregroundStyle(Self.dim)
            if recap.bars.count > 1 {
                rule
                chart
            }
            if recap.busiestDay != nil || recap.topAgent != nil || recap.cacheHitRate != nil {
                rule
                VStack(spacing: 6) {
                    if let day = recap.busiestDay {
                        line(L10n.tr("recap.busiest_day"), "\(text.shortDay(day.day)) · \(Fmt.tokens(day.tokens))")
                    }
                    if let agent = recap.topAgent {
                        line(L10n.tr("recap.top_agent"), "\(agent.label) · \(Fmt.percent(agent.share))")
                    }
                    if let rate = recap.cacheHitRate { line(L10n.tr("share.cache_hit"), Fmt.percent(rate)) }
                }
            }
            if let plan = text.plan {
                rule
                Text(plan).font(font(12)).multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
            }
            rule
            Text(RecapImage.link).font(font(13, .semibold))
        }
        .padding(.horizontal, 34).padding(.vertical, 36)
        .foregroundStyle(Self.ink)
        .background(ReceiptPaper().fill(Self.paper).shadow(color: .black.opacity(0.18), radius: 8, y: 3))
        .padding(26)
        .frame(width: RecapImage.width)
        .background(Color(hex: 0xD9D3C6))
    }

    private var chart: some View {
        let peak = text.peakIndex
        let highest = peak.map { recap.bars[$0].tokens } ?? 0
        return VStack(spacing: 6) {
            HStack {
                Text(text.barsTitle)
                Spacer(minLength: 8)
                if let peak { Text(L10n.tr("recap.peak", text.barLabel(recap.bars[peak]), Fmt.tokens(highest))) }
            }
            .lineLimit(1)
            HStack(alignment: .bottom, spacing: recap.bars.count > 31 ? 1 : 3) {
                ForEach(Array(recap.bars.enumerated()), id: \.offset) { index, bar in
                    Rectangle()
                        .fill(index == peak ? Self.ink : Self.dim.opacity(0.55))
                        .frame(height: bar.tokens > 0 ? max(2, 46 * CGFloat(bar.tokens) / CGFloat(max(1, highest))) : 1)
                        .frame(maxWidth: .infinity)
                }
            }
            .frame(height: 46, alignment: .bottom)
            HStack {
                Text(text.barLabel(recap.bars[0]))
                Spacer()
                Text(text.barLabel(recap.bars[recap.bars.count - 1]))
            }
            .foregroundStyle(Self.dim)
        }
        .font(font(12))
    }

    private var rule: some View {
        Line().stroke(Self.dim.opacity(0.7), style: StrokeStyle(lineWidth: 1, dash: [5, 4])).frame(height: 1)
    }

    private func line(_ label: String, _ value: String, bold: Bool = false) -> some View {
        HStack(spacing: 8) {
            Text(label)
            Spacer(minLength: 8)
            Text(value)
        }
        .font(font(13, bold ? .bold : .regular)).lineLimit(1).minimumScaleFactor(0.7)
    }

    private func font(_ size: CGFloat, _ weight: Font.Weight = .regular) -> Font {
        .system(size: size, weight: weight, design: .monospaced)
    }

    private struct Line: Shape {
        func path(in rect: CGRect) -> Path {
            Path { p in
                p.move(to: CGPoint(x: rect.minX, y: rect.midY))
                p.addLine(to: CGPoint(x: rect.maxX, y: rect.midY))
            }
        }
    }
}

/// 上下边是锯齿的纸。
private struct ReceiptPaper: Shape {
    func path(in rect: CGRect) -> Path {
        let count = max(1, (rect.width / 13).rounded())
        let step = rect.width / count, depth: CGFloat = 6
        return Path { p in
            p.move(to: CGPoint(x: rect.minX, y: rect.minY + depth))
            for i in 0..<Int(count) {
                let x = rect.minX + CGFloat(i) * step
                p.addLine(to: CGPoint(x: x + step / 2, y: rect.minY))
                p.addLine(to: CGPoint(x: x + step, y: rect.minY + depth))
            }
            for i in 0..<Int(count) {
                let x = rect.maxX - CGFloat(i) * step
                p.addLine(to: CGPoint(x: x, y: rect.maxY - depth))
                p.addLine(to: CGPoint(x: x - step / 2, y: rect.maxY))
            }
            p.addLine(to: CGPoint(x: rect.minX, y: rect.maxY - depth))
            p.closeSubpath()
        }
    }
}
