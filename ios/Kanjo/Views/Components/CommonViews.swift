import KanjoCore
import SwiftUI
import UIKit

struct SectionHeader: View {
    let title: String

    var body: some View {
        Text(title)
            .font(.headline)
            .frame(maxWidth: .infinity, alignment: .leading)
    }
}

/// 示例数据提示条，额度页和总览共用。
struct SampleBanner: View {
    var store: SnapshotStore?
    @Environment(\.dynamicTypeSize) private var typeSize

    private var realDataAvailable: Bool {
        store?.realDataAvailable == true
    }

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: realDataAvailable ? "checkmark.circle.fill" : "sparkles")
                .foregroundStyle(realDataAvailable ? Color.accentColor : IOSPalette.agent("claude"))
                .accessibilityHidden(true)
            Text(L10n.tr(realDataAvailable ? "ios.sample.arrived" : "ios.sample.banner"))
                .font(.caption)
                .foregroundStyle(realDataAvailable ? .primary : .secondary)
                // 德语 / 西班牙语 / 印地语的提示更长，给三行；大字号不限行数，不截成省略号。
                .lineLimit(typeSize > .large ? nil : 3)
                .minimumScaleFactor(0.9)
            Spacer(minLength: 6)
            Button {
                Task { await store?.exitSampleMode() }
            } label: {
                Text(L10n.tr(realDataAvailable ? "ios.sample.show_real" : "ios.sample.exit"))
                    .font(.footnote.weight(.semibold))
                    .foregroundStyle(realDataAvailable ? Color.white : Color.primary)
                    .padding(.horizontal, 12)
                    .frame(minHeight: 32)
                    .background(realDataAvailable ? Color.accentColor : Color(uiColor: .tertiarySystemFill), in: Capsule())
            }
            .buttonStyle(.plain)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .kanjoCard()
    }
}

private struct KanjoCard: ViewModifier {
    @Environment(\.receiptStyle) private var receipt

    func body(content: Content) -> some View {
        content
            .background(
                receipt ? ReceiptPalette.paper : Color(uiColor: .secondarySystemGroupedBackground),
                in: RoundedRectangle(cornerRadius: receipt ? 6 : 16, style: .continuous)
            )
    }
}

/// 总览页的「小票」样式（勘定 = 结账）。只在设了 `receiptStyle` 的视图里生效。
enum ReceiptPalette {
    static let desk = dynamic(light: 0xE9E2D0, dark: 0x12100C)
    static let paper = dynamic(light: 0xFFFDF7, dark: 0x25221B)
    static let stamp = dynamic(light: 0xC0392B, dark: 0xE8685A)
    static let rule = Color.primary.opacity(0.22)

    private static func dynamic(light: UInt32, dark: UInt32) -> Color {
        Color(uiColor: UIColor { traits in
            let v = traits.userInterfaceStyle == .dark ? dark : light
            return UIColor(red: CGFloat((v >> 16) & 0xFF) / 255, green: CGFloat((v >> 8) & 0xFF) / 255,
                           blue: CGFloat(v & 0xFF) / 255, alpha: 1)
        })
    }
}

private struct ReceiptStyleKey: EnvironmentKey {
    static let defaultValue = false
}

extension EnvironmentValues {
    var receiptStyle: Bool {
        get { self[ReceiptStyleKey.self] }
        set { self[ReceiptStyleKey.self] = newValue }
    }
}

extension View {
    /// 整个 App 的小票样式：纸卡片 + 等宽字体。
    func receiptSkin() -> some View {
        environment(\.receiptStyle, true).fontDesign(.monospaced)
    }
}

/// 上下撕口是锯齿的纸条。
struct TornPaper: Shape {
    var tooth: CGFloat = 6

    func path(in rect: CGRect) -> Path {
        let count = max(1, Int((rect.width / (tooth * 2)).rounded()))
        let step = rect.width / CGFloat(count)
        var path = Path()
        path.move(to: CGPoint(x: rect.minX, y: rect.minY + tooth))
        for i in 0..<count {
            let x = rect.minX + CGFloat(i) * step
            path.addLine(to: CGPoint(x: x + step / 2, y: rect.minY))
            path.addLine(to: CGPoint(x: x + step, y: rect.minY + tooth))
        }
        path.addLine(to: CGPoint(x: rect.maxX, y: rect.maxY - tooth))
        for i in 0..<count {
            let x = rect.maxX - CGFloat(i) * step
            path.addLine(to: CGPoint(x: x - step / 2, y: rect.maxY))
            path.addLine(to: CGPoint(x: x - step, y: rect.maxY - tooth))
        }
        path.closeSubpath()
        return path
    }
}

/// 小票上的一行：名目……点线……金额。大字号放不下时金额另起一行，数字不截断。
struct ReceiptLine: View {
    let label: String
    let value: String

    var body: some View {
        ViewThatFits(in: .horizontal) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Text(label).layoutPriority(1)
                Line()
                    .stroke(ReceiptPalette.rule, style: StrokeStyle(lineWidth: 1.5, dash: [1.5, 4]))
                    .frame(height: 1)
                Text(value)
                    .fontWeight(.bold)
                    .layoutPriority(1)
            }
            VStack(alignment: .leading, spacing: 1) {
                Text(label)
                Text(value)
                    .fontWeight(.bold)
                    .minimumScaleFactor(0.5)
                    .frame(maxWidth: .infinity, alignment: .trailing)
            }
        }
        .font(.footnote)
        .monospacedDigit()
        .lineLimit(1)
        .accessibilityElement(children: .combine)
    }

    private struct Line: Shape {
        func path(in rect: CGRect) -> Path {
            var path = Path()
            path.move(to: CGPoint(x: rect.minX, y: rect.midY))
            path.addLine(to: CGPoint(x: rect.maxX, y: rect.midY))
            return path
        }
    }
}

extension View {
    func kanjoCard() -> some View { modifier(KanjoCard()) }
}

/// 报告里没有 quota_windows / subscriptions 时，Since reset / Billing cycle 没有可用起点。
/// 视图统一走 `RangeEngine.resolve`，它会把这两个范围退回 All。
func resolvedRange(_ range: TimeRange, in report: UsageReport) -> (range: TimeRange, spec: RangeSpec) {
    let resolved = RangeEngine.resolve(raw: range.rawValue, report: report, now: Date())
    return (resolved.range, resolved.spec)
}

/// 当范围解析为「今天」，但报告在自身时区里还没更新到今天时，界面不能把 $0.00 当成事实。
enum TodayStatus {
    static func isUnknown(range: TimeRange, report: UsageReport, now: Date = Date()) -> Bool {
        range == .today && !WidgetSnapshot.isTodayKnown(
            generatedAt: report.generatedAt,
            timezone: RangeEngine.timezone(of: report),
            now: now
        )
    }

    static func noUpdateMessage(for report: UsageReport) -> String {
        L10n.tr("ios.today.no_update", Fmt.timestamp(report.generatedAt))
    }
}

/// 七个范围全部列出（和 Mac 一致）。没有对应数据的两段置灰、不可选。
/// 七个短名横排放不进 iPhone 一行（「Since reset」曾被截断且看不出能滚动），
/// 所以收成一颗显示当前范围的下拉胶囊，点开是完整菜单。
struct RangeSegmentedPicker: View {
    @Binding var selection: TimeRange
    let report: UsageReport
    private var pro: ProStore { .shared }

    private var resetAvailable: Bool { !(report.quotaWindows ?? [:]).isEmpty }
    private var cycleAvailable: Bool { !(report.subscriptions ?? [:]).isEmpty }

    private func isAvailable(_ range: TimeRange) -> Bool {
        switch range {
        case .sinceReset: return resetAvailable
        case .billingCycle: return cycleAvailable
        default: return true
        }
    }

    private func isLocked(_ range: TimeRange) -> Bool { pro.isLocked(.timeRange(range)) }

    private var effective: TimeRange {
        isAvailable(selection) && !isLocked(selection) ? selection : .all
    }

    var body: some View {
        Menu {
            // 锁住的范围留在菜单里并带锁标，点了打开付费墙，不改变当前选择。
            Picker(selection: Binding(get: { effective }, set: { newValue in
                if pro.gate(.timeRange(newValue)) { selection = newValue }
            })) {
                ForEach(TimeRange.allCases) { range in
                    if isLocked(range) {
                        Label(range.longLabel, systemImage: "lock.fill").tag(range)
                            .disabled(!isAvailable(range))
                    } else {
                        Text(range.longLabel).tag(range)
                            .disabled(!isAvailable(range))
                    }
                }
            } label: {
                EmptyView()
            }
        } label: {
            HStack(spacing: 5) {
                Text(effective.longLabel)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(1)
                Image(systemName: "chevron.up.chevron.down")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.secondary)
            }
            .foregroundStyle(.primary)
            .padding(.horizontal, 12)
            .frame(minHeight: 36)
            .background(Capsule().fill(Color.primary.opacity(0.07)))
            .contentShape(Capsule())
        }
        .tint(.primary)
        .accessibilityIdentifier("range.menu")
        .onChange(of: resetAvailable) { _, available in
            if !available, selection == .sinceReset { selection = .all }
        }
        .onChange(of: cycleAvailable) { _, available in
            if !available, selection == .billingCycle { selection = .all }
        }
        // 解锁被收回（退款）或进入示例模式后，不能停在已锁的范围上。
        .onChange(of: pro.isPro) { _, _ in
            if isLocked(selection) { selection = .all }
        }
        .onAppear {
            if isLocked(selection) { selection = .all }
        }
    }
}

/// Since reset / Billing cycle 下的范围说明（哪些 agent 计入、哪些没有数据）。
struct RangeCaptionText: View {
    let range: TimeRange
    let report: UsageReport

    var body: some View {
        if let caption = RangeCaptionBuilder.caption(for: range, report: report) {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                Image(systemName: "calendar")
                Text(caption.text).fixedSize(horizontal: false, vertical: true)
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            .monospacedDigit()
        }
    }
}

struct AgentDot: View {
    let agent: String
    var size: CGFloat = 8

    var body: some View {
        Circle()
            .fill(IOSPalette.agent(agent))
            .frame(width: size, height: size)
            .accessibilityHidden(true)
    }
}

struct AgentDots: View {
    let agents: [AgentCost]

    var body: some View {
        HStack(spacing: 3) {
            ForEach(agents.prefix(3)) { agent in
                AgentDot(agent: agent.agent, size: 7)
            }
        }
        .accessibilityHidden(true)
    }
}

struct QuotaBarRow: View {
    let row: QuotaRow
    let agent: String
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize

    var body: some View {
        if let used = row.percent, let remaining = QuotaStyle.remainingPercent(fromUsed: used) {
            VStack(alignment: .leading, spacing: 4) {
                if dynamicTypeSize.isAccessibilitySize {
                    VStack(alignment: .leading, spacing: 2) {
                        Text(row.title)
                            .fixedSize(horizontal: false, vertical: true)
                        HStack(alignment: .firstTextBaseline, spacing: 8) {
                            Text(row.detail)
                                .font(.caption2)
                                .foregroundStyle(.tertiary)
                                .fixedSize(horizontal: false, vertical: true)
                            Spacer(minLength: 8)
                            Text(QuotaStyle.remainingText(remaining))
                                .foregroundStyle(SubscriptionValue.level(used) == .critical ? IOSPalette.bad : Color.secondary)
                                .monospacedDigit()
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    .font(.caption)
                } else {
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        Text(row.title)
                            .lineLimit(1)
                            .minimumScaleFactor(0.85)
                        Spacer(minLength: 8)
                        Text(QuotaStyle.remainingText(remaining))
                            .foregroundStyle(SubscriptionValue.level(used) == .critical ? IOSPalette.bad : Color.secondary)
                            .monospacedDigit()
                            .lineLimit(1)
                            .fixedSize(horizontal: true, vertical: false)
                            .layoutPriority(2)
                    }
                    .font(.caption)
                }

                GeometryReader { geo in
                    ZStack(alignment: .leading) {
                        Capsule().fill(Color.primary.opacity(0.08))
                        Capsule()
                            .fill(tint(for: used))
                            .frame(width: LayoutMath.barWidth(available: geo.size.width,
                                                              fraction: remaining / 100,
                                                              minWidth: 0))
                    }
                }
                .frame(height: 6)

                if !dynamicTypeSize.isAccessibilitySize {
                    Text(row.detail)
                        .font(.caption2)
                        .foregroundStyle(.tertiary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                }
            }
            .accessibilityElement(children: .combine)
        } else {
            Text("\(row.title) · \(row.detail)")
                .font(.caption2)
                .foregroundStyle(.secondary)
                .lineLimit(dynamicTypeSize.isAccessibilitySize ? nil : 1)
                .accessibilityElement(children: .combine)
        }
    }

    private func tint(for usedPercent: Double) -> Color {
        switch SubscriptionValue.level(usedPercent) {
        case .normal: return IOSPalette.agent(agent)
        case .warning: return IOSPalette.quotaWarn
        case .critical: return IOSPalette.bad
        }
    }
}

struct ProjectRowView: View {
    let project: Project
    let currency: String
    var isPinned = false
    var showsChevron = true

    var body: some View {
        ValueRow(spacing: 10) {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 6) {
                    if isPinned {
                        Image(systemName: "pin.fill")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(Color.accentColor)
                            .accessibilityLabel(L10n.tr("overview.badge.pinned"))
                    }
                    Text(project.name)
                        .font(.subheadline.weight(.medium))
                        .lineLimit(1)
                    AgentDots(agents: project.byAgent)
                }
                Text(detail)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    // 最后一段是 credits：放不下就换行，截成「1,23…」会被读成别的数。
                    .fixedSize(horizontal: false, vertical: true)
            }
        } value: {
            Text(Fmt.money(project.cost, currency: currency))
                .font(.subheadline.weight(.semibold))
                .monospacedDigit()
                .lineLimit(1)
            if showsChevron {
                Image(systemName: "chevron.right")
                    .font(.caption2.weight(.semibold))
                    .foregroundStyle(.tertiary)
                    .accessibilityHidden(true)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 11)
        .contentShape(Rectangle())
    }

    private var detail: String {
        var parts = [L10n.tr("overview.tokens_count", Fmt.tokens(project.tokens.total))]
        if project.sessions > 0 {
            parts.append(project.sessions == 1
                ? L10n.tr("overview.count.session.singular", project.sessions)
                : L10n.tr("overview.count.session.plural", project.sessions))
        }
        if project.credits > 0 {
            parts.append(L10n.tr("overview.credits_count", Fmt.credits(project.credits)))
        }
        return parts.joined(separator: "\u{00A0}· ")
    }
}

/// 左边名字、右边数值的一行。数值不截断也不从中间折行，名字让位；
/// 辅助功能字号下名字和数值各占一行。
struct ValueRow<Leading: View, Value: View>: View {
    var spacing: CGFloat = 8
    @ViewBuilder let leading: () -> Leading
    @ViewBuilder let value: () -> Value
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        if typeSize.isAccessibilitySize {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: spacing) { leading() }
                HStack(spacing: spacing) { value() }
                    .lineLimit(1)
                    .fixedSize(horizontal: false, vertical: true)
                    .frame(maxWidth: .infinity, alignment: .trailing)
            }
        } else {
            HStack(spacing: spacing) {
                leading()
                Spacer(minLength: 8)
                HStack(spacing: spacing) { value() }
                    .lineLimit(1)
                    .layoutPriority(1)
            }
        }
    }
}

/// 平时横排，辅助功能字号下竖排。
struct AdaptiveStack<Content: View>: View {
    var spacing: CGFloat = 8
    var stackedSpacing: CGFloat = 4
    @ViewBuilder let content: () -> Content
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        if typeSize.isAccessibilitySize {
            VStack(alignment: .leading, spacing: stackedSpacing) { content() }
        } else {
            HStack(alignment: .firstTextBaseline, spacing: spacing) { content() }
        }
    }
}

/// Token 明细里的一格：色点 + 名目，下面是数量。
struct TokenMetric: View {
    let label: String
    let value: Int
    /// nil = 空心圆（thinking 已含在输出里）。
    let color: Color?
    @ScaledMetric(relativeTo: .footnote) private var valueSize: CGFloat = 14

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 4) {
                if let color {
                    Circle().fill(color).frame(width: 6, height: 6)
                } else {
                    Circle().strokeBorder(Color.secondary, lineWidth: 1).frame(width: 6, height: 6)
                }
                Text(label)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }
            Text(Fmt.tokens(value))
                .font(.system(size: valueSize, weight: .medium, design: .monospaced).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

struct ModelRowView: View {
    let model: ModelCost
    let currency: String

    var body: some View {
        ValueRow(spacing: 8) {
            AgentDot(agent: model.agent, size: 7)
            Text(model.model)
                .font(.system(.subheadline, design: .monospaced))
                .lineLimit(1)
                .truncationMode(.middle)
            if model.estimated {
                Text(L10n.tr("project.estimated"))
                    .font(.caption2)
                    .foregroundStyle(IOSPalette.quotaWarn)
            }
        } value: {
            Text(Fmt.tokens(model.tokens.total))
                .font(.caption)
                .foregroundStyle(.secondary)
                .monospacedDigit()
            if model.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(model.credits)))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
            }
            Text(Fmt.money(model.cost, currency: currency))
                .font(.subheadline.weight(.medium))
                .monospacedDigit()
                .frame(minWidth: 64, alignment: .trailing)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 9)
    }
}

struct SendToMacShareLink<Label: View>: View {
    @ViewBuilder let label: () -> Label

    var body: some View {
        ShareLink(item: KanjoLinks.desktopDownload, label: label)
            .accessibilityLabel(L10n.tr("ios.empty.send_to_mac"))
    }
}

/// 手机快照的会话只有 agent / started / ended / cost / credits / tokens / models，
/// 没有标题、branch、share、attribution，所以这一行比 Mac 的 SessionRow 简单。
struct SessionRowView: View {
    let session: Session
    let currency: String

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                AgentDot(agent: session.agent, size: 7)
                Text(session.label)
                    .font(.subheadline.weight(.medium))
                    .lineLimit(1)
                Spacer(minLength: 6)
                Text(Fmt.money(session.cost, currency: currency))
                    .font(.subheadline.weight(.medium))
                    .monospacedDigit()
                    .lineLimit(1)
                    .layoutPriority(1)
            }
            // 一整段文字：放不下时按词换行，各段不会各自折成几行。
            Text(detail)
                .font(.caption)
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .fixedSize(horizontal: false, vertical: true)
            if !session.models.isEmpty {
                Text(session.models.joined(separator: ", "))
                    .font(.system(.caption2, design: .monospaced))
                    .foregroundStyle(.tertiary)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 10)
        .contentShape(Rectangle())
    }

    private var detail: String {
        var parts = [Fmt.timestamp(session.started), L10n.tr("overview.tokens_count", Fmt.tokens(session.tokens.total))]
        if session.credits > 0 {
            parts.append(L10n.tr("overview.credits_count", Fmt.credits(session.credits)))
        }
        return parts.joined(separator: "\u{00A0}· ")
    }
}

/// 会话列表：可按开始时间 / 花费排序，默认只展示前 25 条。
struct SessionListView: View {
    enum SortKey: String, CaseIterable, Identifiable {
        case started, cost
        var id: String { rawValue }
        var label: String { self == .started ? L10n.tr("session.sort.started") : L10n.tr("session.sort.cost") }
    }

    let sessions: [Session]
    let currency: String
    @State private var sortKey: SortKey = .started
    @State private var descending = true
    @State private var showAll = false
    private let initialLimit = 25

    private var sorted: [Session] {
        let s: [Session]
        switch sortKey {
        case .started:
            s = sessions.sorted { ($0.startedDate ?? .distantPast) < ($1.startedDate ?? .distantPast) }
        case .cost:
            s = sessions.sorted { $0.cost < $1.cost }
        }
        return descending ? s.reversed() : s
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                Picker(L10n.tr("session.sort"), selection: $sortKey) {
                    ForEach(SortKey.allCases) { Text($0.label).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                Button {
                    descending.toggle()
                } label: {
                    Image(systemName: descending ? "arrow.down" : "arrow.up")
                        .frame(minWidth: 44, minHeight: 44)
                }
                .buttonStyle(.plain)
                .foregroundStyle(.secondary)
                .accessibilityLabel(descending ? L10n.tr("session.sort.descending") : L10n.tr("session.sort.ascending"))
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 14)
            .padding(.top, 10)

            if sessions.isEmpty {
                Text(L10n.tr("session.empty"))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(14)
            } else {
                let list = sorted
                if showAll {
                    // 会话可能有几千个，全部创建会卡住：只创建看得见的行。
                    LazyVStack(alignment: .leading, spacing: 0) { rows(list) }
                } else {
                    rows(Array(list.prefix(initialLimit)))
                }
                if list.count > initialLimit {
                    Divider().padding(.leading, 14)
                    Button {
                        withAnimation(.easeOut(duration: 0.15)) { showAll.toggle() }
                    } label: {
                        Text(showAll
                             ? L10n.tr("overview.subscription_value.show_less")
                             : L10n.tr("overview.subscription_value.show_more", list.count - initialLimit))
                            .font(.footnote)
                            .foregroundStyle(Color.accentColor)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(.horizontal, 14)
                            .padding(.vertical, 11)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
        }
    }

    private func rows(_ shown: [Session]) -> some View {
        ForEach(Array(shown.enumerated()), id: \.element.id) { index, session in
            if index > 0 {
                Divider().padding(.leading, 14)
            }
            SessionRowView(session: session, currency: currency)
        }
    }
}
