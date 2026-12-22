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
                // 德语 / 西班牙语 / 印地语的提示更长，给三行，不再截成省略号。
                .lineLimit(3)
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
    func body(content: Content) -> some View {
        content
            .background(
                Color(uiColor: .secondarySystemGroupedBackground),
                in: RoundedRectangle(cornerRadius: 16, style: .continuous)
            )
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
        HStack(spacing: 10) {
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
                    .lineLimit(1)
            }
            Spacer(minLength: 8)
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
        return parts.joined(separator: " · ")
    }
}

struct ModelRowView: View {
    let model: ModelCost
    let currency: String

    var body: some View {
        HStack(spacing: 8) {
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
            Spacer(minLength: 8)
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

struct LanguageMenu: View {
    @Binding var language: String
    var pro: ProStore = .shared

    var body: some View {
        Menu {
            // Kanjo Pro 状态与恢复购买。付费墙里也有同样的入口。
            Section {
                Button {
                    pro.showsPaywall = true
                } label: {
                    if pro.isPro {
                        Label(L10n.tr("ios.pro.menu.unlocked"), systemImage: "checkmark.seal")
                    } else {
                        Label(L10n.tr("ios.pro.menu.unlock"), systemImage: "lock")
                    }
                }
                .accessibilityIdentifier("menu.pro")
                Button {
                    // 打开付费墙再恢复，结果（包括「没找到购买」）显示在付费墙里。
                    pro.showsPaywall = true
                    Task { await pro.restore() }
                } label: {
                    Label(L10n.tr("ios.pro.restore"), systemImage: "arrow.clockwise")
                }
                .accessibilityIdentifier("menu.restore")
            }
            Section {
                ForEach(AppLanguage.allCases) { item in
                    Button {
                        language = item.rawValue
                    } label: {
                        if language == item.rawValue {
                            Label(item.displayName, systemImage: "checkmark")
                        } else {
                            Text(item.displayName)
                        }
                    }
                }
            }
        } label: {
            Image(systemName: "globe")
        }
        .accessibilityLabel(L10n.tr("ios.language"))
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
            }
            HStack(spacing: 5) {
                Text(Fmt.timestamp(session.started)).monospacedDigit()
                Text("·")
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(session.tokens.total))).monospacedDigit()
                if session.credits > 0 {
                    Text("·")
                    Text(L10n.tr("overview.credits_count", Fmt.credits(session.credits))).monospacedDigit()
                }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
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
                let shown = showAll ? list : Array(list.prefix(initialLimit))
                ForEach(Array(shown.enumerated()), id: \.element.id) { index, session in
                    if index > 0 {
                        Divider().padding(.leading, 14)
                    }
                    SessionRowView(session: session, currency: currency)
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
}
