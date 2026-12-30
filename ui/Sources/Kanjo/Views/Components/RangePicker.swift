import SwiftUI
import KanjoCore

/// 当前生效的时间范围：存储值 + 报告 → 区间、过滤结果、说明文字。
/// 「Since reset」在报告没有 quota_windows 时不可用，「Billing cycle」在没有 subscriptions 时不可用；
/// 存储值是它们也按 All 显示。
struct RangeContext {
    let report: UsageReport
    let range: TimeRange
    let spec: RangeSpec
    let resetAvailable: Bool
    let cycleAvailable: Bool

    init(report: UsageReport, raw: String, now: Date = Date()) {
        self.report = report
        let resolved = RangeEngine.resolve(raw: raw, report: report, now: now)
        self.range = resolved.range
        self.spec = resolved.spec
        self.resetAvailable = resolved.resetAvailable
        self.cycleAvailable = resolved.cycleAvailable
    }

    var isAll: Bool { range == .all }

    /// 缺 by_day.by_agent / by_agent_tokens 时的回退：项目级主力 agent。
    static func fallbackAgent(_ p: Project) -> String {
        RangeEngine.fallbackAgent(for: p)
    }

    func filtered() -> FilteredReport {
        RangeEngine.filtered(report, range: spec, fallbackAgentFor: Self.fallbackAgent)
    }

    func filter(_ p: Project) -> FilteredProject {
        RangeEngine.filter(p, range: spec, fallbackAgent: Self.fallbackAgent(p))
    }

    /// 范围说明结果（仅 Since reset / Billing cycle 有值；All / Today / 7d / 30d / Last week 为 nil）。
    var captionResult: RangeCaptionResult? {
        RangeCaptionBuilder.caption(
            for: range,
            spec: spec,
            agentOrder: agentOrder,
            agentLabels: report.agentLabels,
            subscriptions: report.subscriptions
        )
    }

    /// 范围说明文本（仅 Since reset / Billing cycle 有值；All / Today / 7d / 30d / Last week 为 nil）。
    /// 例：
    /// `Since Claude reset Oct 20 10:00 · Codex reset Oct 21 08:00 · 6 others have no reset info (not counted)`；
    /// `Billing cycle · Claude Max 5x since Oct 25 · ChatGPT Plus since Nov 1 · Antigravity: no subscription`。
    var caption: String? {
        captionResult?.text
    }

    /// 未计入 agent 的悬浮提示（若有）。
    var captionHelp: String? {
        captionResult?.help
    }

    /// 报告里出现的 agent（按总花费降序），后面接只在 quota_windows / subscriptions 里出现的。
    var agentOrder: [String] {
        RangeCaptionBuilder.agentOrder(report: report)
    }

    /// "Claude Code" → "Claude"；未知 agent 用 key。
    func shortName(_ agent: String) -> String {
        RangeCaptionBuilder.shortName(for: agent, labels: report.agentLabels)
    }
}

/// 紧凑的分段控件（自绘胶囊）：All · Today · 7d · 30d · Last week · Since reset · Cycle。
/// 自选日期是旁边单独的 `CustomRangeButton`：这一排的七个名字在多数语言里已经占满面板宽度。
/// 「Since reset」不可用时画成三级色、不可点，tooltip「No reset info」；
/// 「Cycle」同理，tooltip「No subscription info」。
struct RangePicker: View {
    @Binding var raw: String
    let effective: TimeRange
    let resetAvailable: Bool
    let cycleAvailable: Bool

    var body: some View {
        HStack(spacing: 0) {
            ForEach(TimeRange.allCases) { r in
                segment(r)
            }
        }
        .padding(1.5)
        .background(Capsule().fill(Tide.card.opacity(0.72)))
        .fixedSize()
    }

    /// 没有对应数据时的 tooltip；nil 表示这段可以点。
    private func unavailable(_ r: TimeRange) -> String? {
        if r == .sinceReset && !resetAvailable { return L10n.tr("timerange.tooltip.no_reset_info") }
        if r == .billingCycle && !cycleAvailable { return L10n.tr("timerange.tooltip.no_subscription_info") }
        return nil
    }

    @ViewBuilder private func segment(_ r: TimeRange) -> some View {
        let selected = r == effective
        let label = Text(r.shortLabel)
            .font(.system(size: 9.5, weight: selected ? .semibold : .regular))
            .lineLimit(1)
            .padding(.horizontal, 4).padding(.vertical, 2.5)
            .background(Capsule().fill(selected ? Tide.ink : Color.clear))
            .contentShape(Capsule())
        if let reason = unavailable(r) {
            // 不用 .disabled：禁用的按钮在 macOS 上不显示 tooltip。
            label.foregroundStyle(.tertiary).hoverTip(reason)
        } else {
            Button {
                withAnimation(.easeOut(duration: 0.15)) { raw = r.rawValue }
            } label: {
                label.foregroundStyle(selected ? AnyShapeStyle(Tide.onInk) : AnyShapeStyle(.secondary))
            }
            .buttonStyle(.plain)
            .hoverTip(r.longLabel)
        }
    }
}

/// 切到自选日期的日历按钮；第一次用最近 30 天，之后记住上次选的。
struct CustomRangeButton: View {
    @Binding var raw: String
    let effective: TimeRange
    let report: UsageReport
    @AppStorage(SettingsKeys.lastCustomRange, store: AppDefaults.store) private var lastCustomRaw = ""

    var body: some View {
        let selected = effective == .custom
        Button {
            guard !selected else { return }
            let range = CustomRange(raw: lastCustomRaw) ?? .recentMonth(of: report)
            withAnimation(.easeOut(duration: 0.15)) { raw = range.raw }
        } label: {
            Image(systemName: "calendar")
                .font(.system(size: 11, weight: selected ? .semibold : .regular))
                .padding(.horizontal, 7).padding(.vertical, 4)
                .background(Capsule().fill(selected ? Tide.ink : Tide.card.opacity(0.72)))
                .contentShape(Capsule())
                .foregroundStyle(selected ? AnyShapeStyle(Tide.onInk) : AnyShapeStyle(.secondary))
        }
        .buttonStyle(.plain)
        .accessibilityLabel(L10n.tr("timerange.custom"))
        .accessibilityAddTraits(selected ? .isSelected : [])
        .hoverTip(L10n.tr("timerange.custom"))
    }
}

/// 选中自选日期时，范围控件下面的那一行。直接写在面板里：菜单栏面板上的弹出层会被压到面板后面。
struct CustomRangeRow: View {
    @Binding var raw: String
    let report: UsageReport
    @AppStorage(SettingsKeys.lastCustomRange, store: AppDefaults.store) private var lastCustomRaw = ""

    var body: some View {
        if let range = CustomRange(raw: raw) {
            CustomRangeFields(range: range, timezone: RangeEngine.timezone(of: report)) { new in
                raw = new.raw
                lastCustomRaw = new.raw
            }
            .controlSize(.small)
        }
    }
}

/// 起止两个日期框，两端都含。
struct CustomRangeFields: View {
    let range: CustomRange
    let timezone: TimeZone
    let onChange: (CustomRange) -> Void

    var body: some View {
        let first = range.startDate(timezone: timezone), last = range.lastDate(timezone: timezone)
        HStack(spacing: 6) {
            field(L10n.tr("timerange.custom.from"), first) { onChange(CustomRange(from: $0, through: max($0, last), timezone: timezone)) }
            Text(verbatim: "–").foregroundStyle(.secondary)
            field(L10n.tr("timerange.custom.to"), last) { onChange(CustomRange(from: min(first, $0), through: $0, timezone: timezone)) }
        }
        .environment(\.timeZone, timezone)
        .environment(\.calendar, RangeEngine.calendar(timezone: timezone))
        .environment(\.locale, L10n.dateFieldLocale)
    }

    private func field(_ label: String, _ date: Date, set: @escaping (Date) -> Void) -> some View {
        DatePicker(label, selection: Binding(get: { date }, set: set), displayedComponents: .date)
            .datePickerStyle(.stepperField)
            .labelsHidden()
            .accessibilityLabel(label)
            .fixedSize()
    }
}

extension CustomRange {
    /// 第一次选自选日期时的起点：最近 30 天。
    static func recentMonth(of report: UsageReport) -> CustomRange {
        let timezone = RangeEngine.timezone(of: report)
        let now = ReportDates.parseTimestamp(report.generatedAt) ?? Date()
        let start = RangeEngine.calendar(timezone: timezone).date(byAdding: .day, value: -29, to: now) ?? now
        return CustomRange(from: start, through: now, timezone: timezone)
    }
}

/// 范围说明行：caption 字号、次要色、可折行。
struct RangeCaption: View {
    let text: String
    var help: String? = nil

    init(text: String, help: String? = nil) {
        self.text = text
        self.help = help
    }

    init(caption: RangeCaptionResult) {
        self.text = caption.text
        self.help = caption.help
    }

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 4) {
            Image(systemName: "calendar")
            Text(text).fixedSize(horizontal: false, vertical: true)
        }
        .font(.system(size: 10.5))
        .foregroundStyle(.secondary)
        .monospacedDigit()
        .hoverTip(help)
    }
}
