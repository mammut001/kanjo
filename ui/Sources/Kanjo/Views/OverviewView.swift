import SwiftUI
import KanjoCore

struct OverviewView: View {
    static let bottomAnchor = "overview-bottom"

    let report: UsageReport
    var panelData: PanelData?
    var scrollAnchor: String?
    let onSelect: (Route) -> Void
    let onSetRenewalDay: (String) -> Void

    init(
        report: UsageReport,
        panelData: PanelData? = nil,
        scrollAnchor: String? = nil,
        onSelect: @escaping (Route) -> Void,
        onSetRenewalDay: @escaping (String) -> Void
    ) {
        self.report = report
        self.panelData = panelData
        self.scrollAnchor = scrollAnchor
        self.onSelect = onSelect
        self.onSetRenewalDay = onSetRenewalDay
    }

    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.pinnedProjects, store: AppDefaults.store) private var pinnedRaw = ""
    @AppStorage(SettingsKeys.timeRange, store: AppDefaults.store) private var rangeRaw = TimeRange.all.rawValue
    @State private var showHidden = false
    @State private var showTemporary = false
    @State private var showAllModels = false

    private var cur: String { report.currency }

    /// 本周 token。报告生成时间比现在旧时按报告那一周算（样本数据 / 过期导出不会显示 0）。
    private func weeklyTokens() -> Int {
        let now = Date()
        let generated = ReportDates.parseTimestamp(report.generatedAt)
        let reference = WeeklyTokens.reference(now: now, generatedAt: generated)
        return WeeklyTokens.since(mondayOfWeekContaining: reference, projects: report.projects,
                                  buckets: [report.buckets.unattributed, report.buckets.excluded],
                                  calendar: report.heatCalendar)
    }

    /// 当前范围内有花费或 token 的所有 agent（按花费降序），用于图例。
    private func legendAgents(in f: FilteredReport) -> [Legend.Item] {
        var cost: [String: Double] = [:], tokens: [String: Int] = [:], label: [String: String] = [:]
        for p in f.projects {
            for a in p.byAgent {
                cost[a.agent, default: 0] += a.cost
                tokens[a.agent, default: 0] += a.tokens.total
                if label[a.agent] == nil || label[a.agent] == a.agent {
                    label[a.agent] = a.label
                }
            }
        }
        let keys = Set(cost.keys).union(tokens.keys)
        return keys.filter { (cost[$0] ?? 0) > 0 || (tokens[$0] ?? 0) > 0 }
            .sorted {
                let c0 = cost[$0] ?? 0, c1 = cost[$1] ?? 0
                return c0 != c1 ? c0 > c1 : $0 < $1
            }
            .map { Legend.Item(key: $0, label: label[$0] ?? report.agentLabels[$0] ?? $0,
                               cost: cost[$0] ?? 0, tokens: tokens[$0] ?? 0) }
    }

    /// 列表里的项目都是按当前范围过滤后的值（`projected`）。
    /// 按范围内 cost 降序；然后置顶的在前、隐藏的和临时目录分出去；范围内没有用量的（All 下不会有）单独计数、不显示。
    private struct Lists {
        var visible: [Project]
        var hidden: [Project]
        var temporary: [Project]
        var idle: Int
    }

    private func arrange(_ f: FilteredReport, isAll: Bool) -> Lists {
        let sorted = f.projects.sorted { $0.cost > $1.cost }
        let pinned = ProjectPrefs.parse(pinnedRaw)
        let a = ProjectPrefs.arrange(sorted, id: \.id, pinned: pinned, hidden: ProjectPrefs.parse(hiddenRaw))
        let temporaryIDs = TemporaryProjects.ids(in: report.projects, pinned: pinned)
        let listed = a.visible.filter { !temporaryIDs.contains($0.id) }
        let temporary = a.visible.filter { temporaryIDs.contains($0.id) && (isAll || $0.hasUsage) }
        let shown = isAll ? listed : listed.filter(\.hasUsage)
        return Lists(visible: shown.map(\.projected), hidden: a.hidden.map(\.projected),
                     temporary: temporary.map(\.projected), idle: listed.count - shown.count)
    }

    // 三段节奏：文字（hero）→ 图形（马赛克）→ 列表。列表行直接放在面板上，没有分组底色。
    var body: some View {
        let ctx = RangeContext(report: report, raw: rangeRaw)
        let f: FilteredReport = {
            if let pd = panelData, pd.matches(report: report, spec: ctx.spec) {
                return pd.filteredReport
            } else {
                return ctx.filtered()
            }
        }()
        let lists = arrange(f, isAll: ctx.isAll)
        ScrollViewReader { proxy in
            OptionalScrollView {
                VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
                    VStack(alignment: .leading, spacing: 14) {
                        hero(ctx, f, visible: lists.visible, hiddenCount: lists.hidden.count)
                        if lists.visible.contains(where: { $0.cost > 0 }) {
                            MosaicView(projects: lists.visible, currency: cur,
                                       pinnedTile: MosaicCardRoute.index(in: scrollAnchor)) { onSelect(.project($0)) }
                                .padding(.horizontal, Metrics.listInset - Metrics.flatPagePadding)
                                .zIndex(lists.visible.isEmpty ? 0 : 0.5)
                        }
                    }
                    .zIndex(1) // 悬停卡可以盖到下面的项目列表上
                    projectsSection(visible: lists.visible, hidden: lists.hidden, temporary: lists.temporary, idle: lists.idle,
                                    isAll: ctx.isAll, legendAgents: legendAgents(in: f))
                    if !(report.subscriptions ?? [:]).isEmpty {
                        SubscriptionValueCard(report: report, panelData: panelData, pinnedQuotaAgent: QuotaCardRoute.agent(in: scrollAnchor),
                                              onSetRenewalDay: onSetRenewalDay)
                            .zIndex(1)
                    }
                    modelsSection(f)
                    bucketsSection(f)
                    VStack(alignment: .leading, spacing: 8) {
                        // 对账只在 All 下有意义（契约 6.1）。
                        if ctx.isAll { ReconciliationView(report: report) }
                        Text(L10n.tr("overview.generated_footer", Fmt.timestamp(report.generatedAt), report.schemaVersion))
                            .font(.system(size: 10)).foregroundStyle(.tertiary)
                    }
                    .padding(.horizontal, Metrics.listInset)
                    .id(Self.bottomAnchor)
                }
                .padding(.horizontal, Metrics.flatPagePadding)
                .padding(.top, 16).padding(.bottom, 10)
            }
            .task(id: scrollAnchor) {
                guard let a = scrollAnchor else { return }
                try? await Task.sleep(nanoseconds: 300_000_000)
                proxy.scrollTo(a, anchor: .bottom)
            }
        }
    }

    // 唯一的 hero：总金额（All 下是报告总额，对账也按它；其他范围是范围内各项之和）。
    // 「Total cost」（含 cost_note tooltip 和 info 图标）右侧是范围分段控件。
    // 下面一行小字汇总日期范围和三个计数；Since reset / Billing cycle 时加一行范围说明。
    private func hero(_ ctx: RangeContext, _ f: FilteredReport, visible: [Project], hiddenCount: Int) -> some View {
        let t = report.totals
        let failed = report.buckets.parseFailed.sessions
        let projCountStr = visible.count == 1 ? L10n.tr("overview.count.project.singular", visible.count) : L10n.tr("overview.count.project.plural", visible.count)
        let projects = projCountStr + (hiddenCount > 0 ? L10n.tr("overview.count.hidden", hiddenCount) : "")
        let range = f.firstActive == nil && !ctx.isAll
            ? L10n.tr("overview.no_usage") : ShortDate.range(f.firstActive, f.lastActive, compact: true)
        let sessCountStr = f.sessions == 1 ? L10n.tr("overview.count.session.singular", f.sessions) : L10n.tr("overview.count.session.plural", f.sessions)
        let counts = [projects, sessCountStr,
                      L10n.tr("overview.tokens_count", Fmt.tokens(f.tokens))].joined(separator: " · ")
        let summaryLine = OverviewSummaryText.make(
            range: ctx.range,
            dateRange: range,
            projectsCount: visible.count,
            sessionsCount: f.sessions,
            tokensCount: f.tokens,
            hiddenCount: hiddenCount
        )
        var help = [f.firstActive == nil ? L10n.tr("overview.help.no_usage_range") : "\(ShortDate.range(f.firstActive, f.lastActive)).",
                    ctx.isAll ? L10n.tr("overview.help.cache_reads", Fmt.tokens(t.tokens.cacheRead))
                              : L10n.tr("overview.help.daily_summed")]
        if hiddenCount > 0 {
            help.insert(L10n.tr("overview.help.hidden_projects", report.projects.count, hiddenCount), at: 1)
        }
        if failed > 0 {
            help.append(failed == 1 ? L10n.tr("overview.help.failed_log.singular", failed) : L10n.tr("overview.help.failed_log.plural", failed))
        }
        return VStack(alignment: .leading, spacing: 3) {
            // 多数语言里标题和七个范围名一行放不下；换到标题下面，免得把整个面板撑宽。
            ViewThatFits(in: .horizontal) {
                HStack(alignment: .center, spacing: 8) {
                    totalCostTitle
                    Spacer(minLength: 4)
                    rangePicker(ctx)
                }
                VStack(alignment: .leading, spacing: 5) {
                    totalCostTitle
                    rangePicker(ctx)
                }
            }
            CustomRangeRow(raw: $rangeRaw, report: report)
            HStack(alignment: .top, spacing: 8) {
                HeroAmount(value: Fmt.money(f.cost, currency: cur)).contentTransition(.numericText())
                Spacer(minLength: 0)
                CustomRangeButton(raw: $rangeRaw, effective: ctx.range, report: report).padding(.top, 4)
            }
            if f.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(f.credits)))
                    .font(.system(size: 11)).foregroundStyle(.secondary).monospacedDigit()
                    .hoverTip(L10n.tr("common.credits_help"))
            }
            Text(L10n.tr("overview.this_week_tokens", Fmt.tokens(panelData?.weeklyTokens ?? weeklyTokens())))
                .font(.system(size: 11)).foregroundStyle(.secondary)
            // 一行放下就一行（先 11pt，再 10.5pt）；还放不下就在日期后面换行，不在词中间折。
            ViewThatFits(in: .horizontal) {
                Text(summaryLine).font(.system(size: 11)).lineLimit(1).fixedSize()
                Text(summaryLine).font(.system(size: 10.5)).lineLimit(1).fixedSize()
                if ctx.range != .today {
                    VStack(alignment: .leading, spacing: 1) {
                        Text(range).lineLimit(1)
                        Text(counts).lineLimit(1)
                    }
                    .font(.system(size: 11))
                }
            }
            .foregroundStyle(.secondary).monospacedDigit()
            .hoverCard {
                VStack(alignment: .leading, spacing: 6) {
                    Text(f.firstActive == nil ? L10n.tr("overview.help.no_usage_range") : ShortDate.range(f.firstActive, f.lastActive))
                        .font(.system(size: 12, weight: .semibold))
                    VStack(alignment: .leading, spacing: 4) {
                        Text(ctx.isAll ? L10n.tr("overview.help.cache_reads", Fmt.tokens(t.tokens.cacheRead)) : L10n.tr("overview.help.daily_summed"))
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
                        if hiddenCount > 0 {
                            Text(L10n.tr("overview.help.hidden_projects", report.projects.count, hiddenCount))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                        }
                        if failed > 0 {
                            HStack(spacing: 4) {
                                Image(systemName: "exclamationmark.triangle.fill")
                                    .foregroundStyle(AgentPalette.bad)
                                Text(failed == 1 ? L10n.tr("overview.help.failed_log.singular", failed) : L10n.tr("overview.help.failed_log.plural", failed))
                                    .foregroundStyle(AgentPalette.bad)
                            }
                            .font(.system(size: 11))
                        }
                    }
                }
                .hoverCard()
            }
            .accessibilityHint(help.joined(separator: "\n"))
            if let caption = ctx.caption {
                RangeCaption(text: caption, help: ctx.captionHelp).padding(.top, 1)
            }
        }
        .padding(.horizontal, Metrics.listInset)
    }

    private var totalCostTitle: some View {
        HStack(spacing: 4) {
            Text(L10n.tr("overview.total_cost"))
            if report.costNoteDisplayText != nil {
                Image(systemName: "info.circle")
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
            }
        }
        .font(.system(size: 11))
        .foregroundStyle(.secondary)
        .lineLimit(1)
        .fixedSize(horizontal: true, vertical: false)
        .hoverTip(report.costNoteDisplayText)
    }

    private func rangePicker(_ ctx: RangeContext) -> some View {
        RangePicker(raw: $rangeRaw, effective: ctx.range, resetAvailable: ctx.resetAvailable,
                    cycleAvailable: ctx.cycleAvailable)
    }

    private func projectsSection(visible: [Project], hidden: [Project], temporary: [Project], idle: Int, isAll: Bool,
                                 legendAgents: [Legend.Item]) -> some View {
        let pinned = ProjectPrefs.parse(pinnedRaw)
        let end = report.heatEndDate
        let labels = report.agentLabels
        return PanelSection(L10n.tr("settings.section.projects"), flat: true) {
            if !legendAgents.isEmpty {
                Legend(items: legendAgents, currency: cur)
                    .padding(.horizontal, Metrics.listInset)
                    .padding(.top, 2)
                    .padding(.bottom, 6)
            }
            if visible.isEmpty && temporary.isEmpty {
                Text(report.projects.isEmpty ? L10n.tr("overview.projects.empty")
                     : idle > 0 ? L10n.tr("overview.projects.no_usage_range") : L10n.tr("overview.projects.all_hidden"))
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                    .padding(.horizontal, Metrics.listInset).padding(.vertical, 8)
            }
            ForEach(Array(visible.enumerated()), id: \.element.id) { i, p in
                if i > 0 { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                ProjectRow(project: p, currency: cur,
                           weeks: panelData?.heatWeeks[p.id] ?? p.heatWeeks(endingOn: end, calendar: report.heatCalendar), agentLabels: labels,
                           pinned: pinned.contains(p.id),
                           projectIndex: i,
                           onOpen: { onSelect(.project(p.id)) },
                           onTogglePin: { pinnedRaw = ProjectPrefs.toggle(p.id, in: pinnedRaw) },
                           onHide: { hide(p.id) })
            }
            if !temporary.isEmpty {
                if !visible.isEmpty { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                temporaryFooter(temporary)
            }
            if !hidden.isEmpty {
                if !visible.isEmpty || !temporary.isEmpty { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                hiddenFooter(hidden)
            }
            if !isAll && idle > 0 {
                Text(idle == 1 ? L10n.tr("overview.projects.idle.singular", idle) : L10n.tr("overview.projects.idle.plural", idle))
                    .font(.system(size: 10.5)).foregroundStyle(.tertiary)
                    .padding(.horizontal, Metrics.listInset).padding(.vertical, 6)
            }
        }
    }

    private func hide(_ id: String) {
        withAnimation(.easeOut(duration: 0.2)) {
            hiddenRaw = ProjectPrefs.serialize(ProjectPrefs.parse(hiddenRaw).union([id]))
        }
    }

    private func unhide(_ id: String) {
        withAnimation(.easeOut(duration: 0.2)) {
            var s = ProjectPrefs.parse(hiddenRaw)
            s.remove(id)
            hiddenRaw = ProjectPrefs.serialize(s)
        }
    }

    /// 「N hidden · $X · Show」；展开后在下面列出隐藏的项目（次要色），每行可取消隐藏。
    @ViewBuilder private func hiddenFooter(_ hidden: [Project]) -> some View {
        let cost = hidden.reduce(0) { $0 + $1.cost }
        HStack(spacing: 4) {
            Image(systemName: "eye.slash").font(.system(size: 9))
            Text(L10n.tr("overview.hidden_footer", hidden.count, Fmt.money(cost, currency: cur))).monospacedDigit()
            Button(showHidden ? L10n.tr("common.hide") : L10n.tr("common.show")) {
                withAnimation(.easeOut(duration: 0.15)) { showHidden.toggle() }
            }
            .buttonStyle(.plain)
            .foregroundStyle(Color.accentColor)
            Spacer(minLength: 0)
        }
        .font(.system(size: 10.5))
        .foregroundStyle(.secondary)
        .padding(.horizontal, Metrics.listInset).padding(.vertical, 8)

        if showHidden {
            VStack(spacing: 0) {
                ForEach(Array(hidden.enumerated()), id: \.element.id) { i, p in
                    if i > 0 { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                    HiddenProjectRow(project: p, currency: cur,
                                     onOpen: { onSelect(.project(p.id)) },
                                     onUnhide: { unhide(p.id) })
                }
            }
        }
    }

    /// 「Temporary: N folders · $X · Show」；收起时一行都不建，展开后用轻量行（没有热力条）并按需创建。
    @ViewBuilder private func temporaryFooter(_ temporary: [Project]) -> some View {
        let cost = temporary.reduce(0) { $0 + $1.cost }
        HStack(spacing: 4) {
            Image(systemName: "clock.arrow.circlepath").font(.system(size: 9))
            Text(L10n.tr("overview.temporary_footer", temporary.count, Fmt.money(cost, currency: cur))).monospacedDigit()
                .hoverTip(L10n.tr("overview.temporary_help"))
            Button(showTemporary ? L10n.tr("common.hide") : L10n.tr("common.show")) {
                withAnimation(.easeOut(duration: 0.15)) { showTemporary.toggle() }
            }
            .buttonStyle(.plain)
            .foregroundStyle(Color.accentColor)
            Spacer(minLength: 0)
        }
        .font(.system(size: 10.5))
        .foregroundStyle(.secondary)
        .padding(.horizontal, Metrics.listInset).padding(.vertical, 8)

        if showTemporary {
            LazyVStack(spacing: 0) {
                ForEach(temporary) { p in
                    TemporaryProjectRow(project: p, currency: cur,
                                        onOpen: { onSelect(.project(p.id)) },
                                        onPin: { pinnedRaw = ProjectPrefs.toggle(p.id, in: pinnedRaw) },
                                        onHide: { hide(p.id) })
                }
            }
        }
    }

    private func modelsSection(_ f: FilteredReport) -> some View {
        let models = panelData?.models ?? ModelAggregation.aggregate(in: f)
        let shown = showAllModels ? models : Array(models.prefix(8))
        return PanelSection(L10n.tr("overview.section.by_model"), flat: true) {
            if models.isEmpty {
                Text(L10n.tr("overview.models.no_usage_range"))
                    .font(.system(size: 11)).foregroundStyle(.secondary)
                    .padding(.horizontal, Metrics.listInset).padding(.vertical, 8)
            } else {
                ForEach(Array(shown.enumerated()), id: \.element.id) { i, m in
                    if i > 0 { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                    modelRow(m, index: i)
                }
                if models.count > 8 {
                    RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset)
                    Button {
                        withAnimation(.easeOut(duration: 0.15)) { showAllModels.toggle() }
                    } label: {
                        HStack(spacing: 4) {
                            Text(showAllModels ? L10n.tr("common.show_fewer") : L10n.tr("overview.models.more", models.count - 8))
                                .font(.system(size: 10.5))
                                .foregroundStyle(Color.accentColor)
                            Spacer()
                        }
                        .padding(.horizontal, Metrics.listInset)
                        .padding(.vertical, 6)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
        }
    }

    private func modelRow(_ m: ModelCost, index: Int) -> some View {
        HStack(alignment: .center, spacing: 6) {
            AgentDot(agent: m.agent, size: 6)
            Text(m.model)
                .font(.system(size: 11.5, design: .monospaced))
                .lineLimit(1)
                .truncationMode(.middle)
            if m.estimated {
                Badge(text: L10n.tr("project.estimated"), style: .warn,
                      help: L10n.tr("project.estimated_help"))
            }
            Spacer(minLength: 8)
            Text(Fmt.tokens(m.tokens.total))
                .font(.system(size: 11, weight: .medium))
                .monospacedDigit()
                .lineLimit(1)
            Text(Fmt.money(m.cost, currency: cur))
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
                .monospacedDigit()
                .lineLimit(1)
            if m.credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(m.credits)))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .lineLimit(1)
                    .hoverTip(L10n.tr("common.credits_help"))
            }
        }
        .padding(.horizontal, Metrics.listInset)
        .padding(.vertical, 6)
        .hoverCard(id: "overview:hover:model:\(index)") {
            ModelHoverCard(model: m.model, agent: m.agent, cost: m.cost, tokens: m.tokens, currency: cur)
        }
        .accessibilityHint(TooltipBuilder.modelTooltip(model: m.model, agent: m.agent, cost: m.cost, tokens: m.tokens.total, currency: cur))
    }

    private func bucketsSection(_ f: FilteredReport) -> some View {
        let b = report.buckets
        let u = f.unattributed, e = f.excluded
        return PanelSection(L10n.tr("overview.section.not_in_project"), flat: true) {
            BucketRow(name: L10n.tr("overview.unattributed"),
                      desc: L10n.tr("overview.unattributed_desc"),
                      sessions: u.sessions,
                      value: Fmt.money(u.cost, currency: cur),
                      credits: u.credits > 0 ? L10n.tr("overview.credits_count", Fmt.credits(u.credits)) : nil,
                      action: u.sessionsDetail.isEmpty ? nil : { onSelect(.bucket(.unattributed)) })
            RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset)
            BucketRow(name: L10n.tr("overview.excluded"),
                      desc: L10n.tr("overview.excluded_desc"),
                      sessions: e.sessions,
                      value: Fmt.money(e.cost, currency: cur),
                      credits: e.credits > 0 ? L10n.tr("overview.credits_count", Fmt.credits(e.credits)) : nil,
                      action: e.sessionsDetail.isEmpty ? nil : { onSelect(.bucket(.excluded)) })
            if b.parseFailed.sessions > 0 {
                RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset)
                ParseFailedRow(bucket: b.parseFailed)
            }
        }
    }
}

/// 项目行，两行文字：
/// 第一行 名字 + agent 色点（1–3 个，按该项目用过的 agent）+ local / path missing 标签，右侧金额；
/// 第二行 sessions · tokens · 最近活跃，右侧 8 周热力条（每格按那周各 agent 份额分色带）。
/// 悬停时第二行热力条左边出现置顶 / 隐藏两个小按钮；右键菜单有更多动作。
/// 订阅价值：每个有订阅的 agent 一行。左边是月费，右边是本账期 API 等价用量和倍数。
/// 没有新的卡片描边，和总览其他节一样直接放在面板上。底部那句说明固定显示。
/// 默认展示前 3 行；超过 3 行可折叠展开；支持拖拽行自定义排序。
private struct SubscriptionValueCard: View {
    let report: UsageReport
    var panelData: PanelData? = nil
    var pinnedQuotaAgent: String? = nil
    let onSetRenewalDay: (String) -> Void
    @State private var isExpanded = false
    @State private var targetedAgent: String?
    @State private var userPinnedAgent: String? = nil
    @State private var dismissedRouteAgent: String? = nil
    @AppStorage(SettingsKeys.renewalNudgeDismissed, store: AppDefaults.store) private var dismissedRaw = ""
    @AppStorage(SettingsKeys.subscriptionOrder, store: AppDefaults.store) private var subscriptionOrderRaw = ""

    private var cur: String { report.currency }

    private var effectiveRoutePinnedAgent: String? {
        guard let pinnedQuotaAgent, dismissedRouteAgent != pinnedQuotaAgent else { return nil }
        return pinnedQuotaAgent
    }

    var body: some View {
        let now = Date()
        let defaultRows: [SubscriptionRow]
        if let pd = panelData, pd.canReuseSubscriptionRows(for: report, now: now) {
            defaultRows = pd.subscriptionRows
        } else {
            defaultRows = SubscriptionValue.rows(of: report, now: now)
        }
        let order = SubscriptionOrder.parse(subscriptionOrderRaw)
        let orderedRows = SubscriptionOrder.apply(order: order, to: defaultRows)
        let effectivePinnedAgent = userPinnedAgent ?? effectiveRoutePinnedAgent
        let autoExpandForPinned = effectivePinnedAgent != nil && orderedRows.contains(where: { $0.agent == effectivePinnedAgent })
        let showsAll = SubscriptionOrder.showsAllRows(userExpanded: isExpanded, autoExpanded: autoExpandForPinned)
        let visibleRows = SubscriptionOrder.visible(orderedRows, expanded: showsAll, limit: 3)

        return PanelSection(L10n.tr("overview.section.subscription_value"), flat: true) {
            VStack(alignment: .leading, spacing: 0) {
                ForEach(Array(visibleRows.enumerated()), id: \.element.id) { i, row in
                    if i > 0 { RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset) }
                    quotaHover(line(row), row: row)
                        .background(
                            RoundedRectangle(cornerRadius: 4)
                                .fill(targetedAgent == row.agent ? Color.accentColor.opacity(0.12) : Color.clear)
                        )
                        .contentShape(Rectangle())
                        .draggable(row.agent)
                        .dropDestination(for: String.self) { items, _ in
                            targetedAgent = nil
                            guard let source = items.first, source != row.agent,
                                  orderedRows.contains(where: { $0.agent == source }) else { return false }
                            withAnimation(.easeInOut(duration: 0.2)) {
                                let moved = SubscriptionOrder.move(from: source, to: row.agent, in: orderedRows)
                                subscriptionOrderRaw = SubscriptionOrder.serialize(moved.map(\.agent))
                            }
                            return true
                        } isTargeted: { targeted in
                            if targeted {
                                targetedAgent = row.agent
                            } else if targetedAgent == row.agent {
                                targetedAgent = nil
                            }
                        }
                }
                if orderedRows.count > 3 {
                    RowDivider(inset: Metrics.listInset, trailing: Metrics.listInset)
                    Button {
                        withAnimation(.easeOut(duration: 0.15)) {
                            if autoExpandForPinned && !isExpanded {
                                dismissedRouteAgent = pinnedQuotaAgent
                            } else {
                                isExpanded.toggle()
                            }
                        }
                    } label: {
                        HStack(spacing: 4) {
                            Text(showsAll
                                ? L10n.tr("overview.subscription_value.show_less")
                                : L10n.tr("overview.subscription_value.show_more", orderedRows.count - 3))
                                .font(.system(size: 10.5))
                                .foregroundStyle(Color.accentColor)
                            Spacer()
                        }
                        .padding(.horizontal, Metrics.listInset)
                        .padding(.vertical, 6)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
                Text(L10n.tr("overview.subscription_value.explanation"))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.tertiary)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.horizontal, Metrics.listInset)
                    .padding(.top, 3)
                    .padding(.bottom, 6)
                renewalNudge
            }
        }
        .onChange(of: pinnedQuotaAgent) { _ in
            dismissedRouteAgent = nil
        }
    }

    @ViewBuilder private var renewalNudge: some View {
        let subs = report.subscriptions ?? [:]
        let dismissed = RenewalNudge.parseDismissed(dismissedRaw)
        let pending = RenewalNudge.pendingAgents(subscriptions: subs, dismissed: dismissed)
        if let agent = pending.first {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                Button { onSetRenewalDay(agent) } label: {
                    (Text(L10n.tr("overview.renewal_not_set", pending.map { subs[$0]?.planLabel ?? $0 }.joined(separator: ", ")))
                        .foregroundColor(.secondary)
                     + Text(L10n.tr("overview.set_now")).foregroundColor(.accentColor))
                        .fixedSize(horizontal: false, vertical: true)
                        .multilineTextAlignment(.leading)
                        .contentShape(Rectangle())
                }
                Spacer(minLength: 0)
                Button("×") {
                    dismissedRaw = RenewalNudge.serializeDismissed(dismissed.union(pending))
                }
                .foregroundStyle(.secondary)
                .hoverTip(L10n.tr("overview.dismiss_renewal_reminder"))
                .accessibilityLabel(L10n.tr("overview.dismiss_renewal_reminder"))
            }
            .buttonStyle(.plain)
            .font(.system(size: 10.5))
            .padding(.horizontal, Metrics.listInset)
            .padding(.bottom, 6)
        }
    }

    private func line(_ row: SubscriptionRow) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .firstTextBaseline, spacing: 5) {
                AgentDot(agent: row.agent, size: 6)
                    .alignmentGuide(.firstTextBaseline) { $0[.bottom] - 1 }
                Text(row.planLabel)
                    .font(.system(size: 12))
                    .lineLimit(1)
                    .layoutPriority(-1)
                Text("· \(Fmt.perMonth(row.monthlyPriceUsd, currency: cur))")
                    .font(.system(size: 11))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                if row.extraUsageEnabled {
                    Badge(text: L10n.tr("overview.extra_usage_on"), style: .warn,
                          help: L10n.tr("overview.extra_usage_help"))
                        .fixedSize()
                }
                Spacer(minLength: 8)
                Text(Fmt.money(row.usage, currency: cur))
                    .font(.system(size: 12, weight: .medium, design: .rounded))
                    .lineLimit(1)
                    .layoutPriority(1)
                Text("·")
                    .font(.system(size: 11))
                    .foregroundStyle(.tertiary)
                Text(Fmt.multiple(row.multiplier))
                    .font(.system(size: 11.5, weight: .medium))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .layoutPriority(1)
                    .frame(minWidth: 42, alignment: .trailing)
            }
            .modifier(ConditionalSubscriptionHoverCard(
                enabled: !hasQuotaContent(for: row),
                row: row,
                currency: cur
            ))
            .accessibilityHint(help(row))
            if let n = row.accountsPriced, n > 1 {
                Text(L10n.tr("overview.accounts_count", n))
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .padding(.leading, 11)
            }
            if let sub = report.subscriptions?[row.agent] {
                Group {
                    if SubscriptionValue.needsRenewalDay(sub) {
                        Button { onSetRenewalDay(row.agent) } label: {
                            Text(Fmt.cycleCaption(sub, timezone: RangeEngine.timezone(of: report)))
                                .multilineTextAlignment(.leading)
                                .contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .hoverTip(SubscriptionValue.assumedDayHelp)
                    } else {
                        Text(Fmt.cycleCaption(sub, timezone: RangeEngine.timezone(of: report)))
                            .hoverTip(Fmt.cycleDates(sub, timezone: RangeEngine.timezone(of: report)))
                    }
                }
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.leading, 11)
            }
        }
        .monospacedDigit()
        .padding(.horizontal, Metrics.listInset)
        .padding(.vertical, 4)
    }

    private func hasQuotaContent(for row: SubscriptionRow) -> Bool {
        let quota = SubscriptionValue.quotaRows(report.quotaWindows?[row.agent],
                                                timezone: RangeEngine.timezone(of: report))
        let isAgy = (row.agent == "antigravity")
        let hasAgyAccounts = isAgy && report.antigravityAccounts != nil
        return !quota.isEmpty || hasAgyAccounts
    }

    /// 悬停 0.35 秒后在主面板侧边浮出额度卡；移出即收起。没有额度数据的 agent 不出卡片。
    /// Antigravity 行支持点击固定展开，以便操作账号切换。
    private func quotaHover(_ content: some View, row: SubscriptionRow) -> some View {
        let quota = SubscriptionValue.quotaRows(report.quotaWindows?[row.agent],
                                                timezone: RangeEngine.timezone(of: report))
        let quotaId = "overview:quota:\(row.agent)"
        let isPinned = (effectiveRoutePinnedAgent == row.agent) || (userPinnedAgent == row.agent)
        let isAgy = (row.agent == "antigravity")
        let hasAgyAccounts = isAgy && report.antigravityAccounts != nil
        let hasContent = !quota.isEmpty || hasAgyAccounts

        let agyKey: String = {
            guard isAgy, let agy = report.antigravityAccounts else { return "" }
            let accParts = agy.accounts.map { "\($0.email):\($0.tokens):\($0.costUsd)" }.joined(separator: ",")
            return "\(agy.current ?? "")|\(agy.windowStart)|\(accParts)|\(agy.unknown.tokens)"
        }()
        let quotaKey = "\(report.generatedAt)|\(row.planLabel)|\(cur)|\(quota.map { "\($0.id):\($0.percent ?? -1):\($0.detail)" }.joined(separator: ","))|\(agyKey)"

        return Group {
            if hasContent {
                content
                    .hoverCard(id: quotaId, isPinned: isPinned, contentKey: quotaKey, onDismiss: {
                        if userPinnedAgent == row.agent {
                            userPinnedAgent = nil
                        }
                        if pinnedQuotaAgent == row.agent {
                            dismissedRouteAgent = row.agent
                        }
                    }) {
                        QuotaCard(
                            agent: row.agent,
                            planLabel: row.planLabel,
                            rows: quota,
                            antigravityAccounts: isAgy ? report.antigravityAccounts : nil,
                            currency: cur,
                            timezone: RangeEngine.timezone(of: report)
                        )
                    }
                    .simultaneousGesture(
                        TapGesture().onEnded {
                            if isAgy {
                                if isPinned {
                                    userPinnedAgent = nil
                                    if pinnedQuotaAgent == row.agent {
                                        dismissedRouteAgent = row.agent
                                    }
                                } else {
                                    dismissedRouteAgent = nil
                                    userPinnedAgent = "antigravity"
                                }
                            }
                        }
                    )
            } else {
                content
            }
        }
    }

    private func help(_ row: SubscriptionRow) -> String {
        let price = Fmt.perMonth(row.monthlyPriceUsd, currency: cur)
        let usage = Fmt.money(row.usage, currency: cur)
        if let m = row.multiplier {
            return L10n.tr("overview.sub_help_multiplier", row.planLabel, price, usage, Fmt.multiple(m))
        }
        return L10n.tr("overview.sub_help_unknown", row.planLabel, usage)
    }
}

private struct ConditionalSubscriptionHoverCard: ViewModifier {
    let enabled: Bool
    let row: SubscriptionRow
    let currency: String

    func body(content: Content) -> some View {
        if enabled {
            content.hoverCard {
                SubscriptionValueHoverCard(
                    agent: row.agent,
                    planLabel: row.planLabel,
                    monthlyPriceUsd: row.monthlyPriceUsd,
                    usage: row.usage,
                    multiplier: row.multiplier,
                    currency: currency,
                    account: row.account
                )
            }
        } else {
            content
        }
    }
}

/// `--route overview:quota:<agent>`：额度卡固定展开，供截图检查（不用悬停）。
enum QuotaCardRoute {
    static let prefix = "overview:quota:"
    static func agent(in anchor: String?) -> String? {
        guard let a = anchor, a.hasPrefix(prefix) else { return nil }
        let agent = String(a.dropFirst(prefix.count))
        return agent.isEmpty ? nil : agent
    }
}

/// `--route overview:tile:<n>`：马赛克第 n 块（按花费降序）的悬停卡固定展开。
enum MosaicCardRoute {
    static let prefix = "overview:tile:"
    static func index(in anchor: String?) -> Int? {
        guard let a = anchor, a.hasPrefix(prefix) else { return nil }
        return Int(a.dropFirst(prefix.count))
    }
}

struct ProjectRow: View {
    let project: Project
    let currency: String
    let weeks: [WeekCost]
    let agentLabels: [String: String]
    let pinned: Bool
    var projectIndex: Int = 0
    let onOpen: () -> Void
    let onTogglePin: () -> Void
    let onHide: () -> Void
    @State private var hover = false

    private static let padV: CGFloat = 7

    var body: some View {
        let strip = HeatStripView(
            weeks: weeks,
            agentLabels: agentLabels,
            currency: currency,
            idPrefix: "overview:hover:heat:\(projectIndex)"
        )
        ZStack(alignment: .bottomTrailing) {
            Button(action: onOpen) {
                VStack(alignment: .leading, spacing: 3) {
                    titleLine(dotsOnly: false)
                    HStack(alignment: .center, spacing: 8) {
                        // 从长到短挑一个放得下的：日期截成「aktiv 1…」会被读成别的日期。
                        ViewThatFits(in: .horizontal) {
                            ForEach(subtitles, id: \.self) { Text($0).lineLimit(1) }
                        }
                        .font(.system(size: 10.5))
                        .foregroundStyle(.secondary)
                        .hoverTip(L10n.tr("overview.row.last_active", Fmt.day(project.lastActive)))
                        Spacer(minLength: 8)
                        strip.hidden()
                    }
                }
                .padding(.horizontal, Metrics.listInset).padding(.vertical, Self.padV)
                .contentShape(Rectangle())
            }
            .buttonStyle(RowButtonStyle(highlighted: hover, cornerRadius: Metrics.rowRadius))
            .hoverTip(project.id)
            .overlay(alignment: .topLeading) {
                titleLine(dotsOnly: true)
                    .padding(.horizontal, Metrics.listInset)
                    .padding(.top, Self.padV)
            }
            .overlay(alignment: .bottomTrailing) {
                strip
                    .padding(.trailing, Metrics.listInset)
                    .padding(.bottom, Self.padV)
                    .contentShape(Rectangle())
                    .onTapGesture(perform: onOpen)
            }

            HStack(spacing: 0) {
                RowIconButton(systemName: pinned ? "pin.fill" : "pin",
                              tint: pinned ? AgentPalette.pin : nil,
                              help: pinned ? L10n.tr("overview.action.unpin") : L10n.tr("overview.action.pin"), action: onTogglePin)
                RowIconButton(systemName: "eye.slash", help: L10n.tr("overview.action.hide"), action: onHide)
            }
            .padding(.trailing, Metrics.listInset + strip.width + 6)
            .padding(.bottom, Self.padV - 1)
            .opacity(hover ? 1 : 0)
            .allowsHitTesting(hover)
        }
        .onHover { hover = $0 }
        .contextMenu {
            ProjectContextMenu(project: project, pinned: pinned, hidden: false,
                               onTogglePin: onTogglePin, onToggleHidden: onHide)
        }
    }

    /// 副标题的几种写法，从完整到最短。
    private var subtitles: [String] {
        let one = project.sessions == 1
        let tokens = Fmt.tokens(project.tokens.total)
        let active = ShortDate.relative(project.lastActive)
        return [
            one ? L10n.tr("overview.row.subtitle.singular", project.sessions, tokens, active)
                : L10n.tr("overview.row.subtitle.plural", project.sessions, tokens, active),
            one ? L10n.tr("overview.row.subtitle_short.singular", project.sessions, tokens, active)
                : L10n.tr("overview.row.subtitle_short.plural", project.sessions, tokens, active),
            L10n.tr("overview.tokens_count", tokens) + " · " + active,
        ]
    }

    /// 标题行画两遍：按钮里一遍（圆点隐藏），上层只显示圆点，这样圆点的悬停卡片不被按钮挡住。
    /// 两遍用同一套排版，名字被截断时圆点也不会压到标签或金额上。
    private func titleLine(dotsOnly: Bool) -> some View {
        HStack(alignment: .center, spacing: 6) {
            if pinned {
                Image(systemName: "pin.fill")
                    .font(.system(size: 8.5, weight: .semibold))
                    .foregroundStyle(AgentPalette.pin)
                    .hoverTip(L10n.tr("overview.badge.pinned"))
                    .hidden(if: dotsOnly)
            }
            Text(project.name).font(.system(size: 12.5, weight: .medium)).lineLimit(1)
                .hidden(if: dotsOnly)
            if dotsOnly {
                AgentDots(agents: project.byAgent, currency: currency, id: "overview:hover:dots:\(projectIndex)")
                    .contentShape(Rectangle())
                    .onTapGesture(perform: onOpen)
            } else {
                AgentDots(agents: project.byAgent, currency: currency).hidden()
            }
            if project.pathMissing {
                Badge(text: L10n.tr("overview.badge.path_missing"), style: .warn,
                      help: L10n.tr("overview.badge.path_missing_help"))
                    .hidden(if: dotsOnly)
            }
            if project.remote == nil {
                Badge(text: L10n.tr("overview.badge.local"), help: L10n.tr("overview.badge.local_help"))
                    .hidden(if: dotsOnly)
            }
            Spacer(minLength: 8)
            if project.credits > 0 {
                // credits 放在金额旁边，不挤进副标题（副标题会被截断）。
                Text(L10n.tr("overview.credits_count", Fmt.credits(project.credits)))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .lineLimit(1)
                    .hoverTip(L10n.tr("common.credits_help"))
                    .hidden(if: dotsOnly)
            }
            Text(Fmt.money(project.cost, currency: currency))
                .font(.system(size: 12.5, weight: .medium, design: .rounded).monospacedDigit())
                .lineLimit(1)
                .hidden(if: dotsOnly)
        }
    }
}

private extension View {
    /// 占位但不显示，也不接收鼠标。
    @ViewBuilder
    func hidden(if condition: Bool) -> some View {
        if condition { hidden() } else { self }
    }
}

/// 隐藏列表里的一行：次要色，右侧一个 eye 按钮取消隐藏。
struct HiddenProjectRow: View {
    let project: Project
    let currency: String
    let onOpen: () -> Void
    let onUnhide: () -> Void

    var body: some View {
        HStack(spacing: 6) {
            Button(action: onOpen) {
                HStack(spacing: 6) {
                    Text(project.name).font(.system(size: 11.5)).lineLimit(1)
                    Spacer(minLength: 6)
                    Text(Fmt.money(project.cost, currency: currency))
                        .font(.system(size: 11.5, design: .rounded).monospacedDigit())
                }
                .foregroundStyle(.secondary)
                .padding(.vertical, 5)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .hoverTip(project.id)
            RowIconButton(systemName: "eye", help: L10n.tr("overview.action.unhide"), action: onUnhide)
        }
        .padding(.leading, Metrics.listInset).padding(.trailing, Metrics.listInset - 4)
        .contextMenu {
            ProjectContextMenu(project: project, pinned: false, hidden: true,
                               onTogglePin: {}, onToggleHidden: onUnhide)
        }
    }
}

/// 「临时」分组里的一行：次要色，右侧按钮置顶后回到项目列表。
struct TemporaryProjectRow: View {
    let project: Project
    let currency: String
    let onOpen: () -> Void
    let onPin: () -> Void
    let onHide: () -> Void

    var body: some View {
        HStack(spacing: 6) {
            Button(action: onOpen) {
                HStack(spacing: 6) {
                    Text(project.name).font(.system(size: 11.5)).lineLimit(1).truncationMode(.middle)
                    Spacer(minLength: 6)
                    Text(Fmt.money(project.cost, currency: currency))
                        .font(.system(size: 11.5, design: .rounded).monospacedDigit())
                }
                .foregroundStyle(.secondary)
                .padding(.vertical, 5)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            RowIconButton(systemName: "pin", help: L10n.tr("overview.action.pin"), action: onPin)
        }
        .padding(.leading, Metrics.listInset).padding(.trailing, Metrics.listInset - 4)
        .contextMenu {
            ProjectContextMenu(project: project, pinned: false, hidden: false,
                               onTogglePin: onPin, onToggleHidden: onHide)
        }
    }
}

struct BucketRow: View {
    let name: String
    let desc: String
    let sessions: Int
    let value: String
    var credits: String? = nil
    let action: (() -> Void)?

    var body: some View {
        let row = VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(name).font(.system(size: 12))
                Spacer(minLength: 6)
                Text(sessions == 1 ? L10n.tr("overview.count.session.singular", sessions) : L10n.tr("overview.count.session.plural", sessions))
                    .font(.system(size: 10.5)).foregroundStyle(.secondary).monospacedDigit()
                Text(value).font(.system(size: 12, weight: .medium, design: .rounded)).monospacedDigit()
                    .frame(minWidth: 52, alignment: .trailing)
                if let credits {
                    Text(credits).font(.system(size: 10.5)).foregroundStyle(.secondary).monospacedDigit()
                        .hoverTip(L10n.tr("common.credits_help"))
                }
            }
            Text(desc).font(.system(size: 10)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(.horizontal, Metrics.listInset).padding(.vertical, 7)
        .contentShape(Rectangle())

        if let action {
            Button(action: action) { row }.buttonStyle(RowButtonStyle(cornerRadius: Metrics.rowRadius)).hoverTip(L10n.tr("overview.show_these_sessions"))
        } else {
            row
        }
    }
}

struct ParseFailedRow: View {
    let bucket: ParseFailedBucket
    @State private var expanded = false

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Button {
                withAnimation(.easeOut(duration: 0.15)) { expanded.toggle() }
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    HStack(alignment: .firstTextBaseline, spacing: 8) {
                        HStack(spacing: 4) {
                            Text(L10n.tr("overview.parse_failed")).font(.system(size: 12))
                            if !bucket.files.isEmpty {
                                Image(systemName: expanded ? "chevron.down" : "chevron.right")
                                    .font(.system(size: 8, weight: .semibold))
                                    .foregroundStyle(.tertiary)
                            }
                        }
                        Spacer(minLength: 6)
                        Text(bucket.sessions == 1 ? L10n.tr("overview.count.session.singular", bucket.sessions) : L10n.tr("overview.count.session.plural", bucket.sessions))
                            .font(.system(size: 10.5)).foregroundStyle(.secondary).monospacedDigit()
                        Text("—").font(.system(size: 12, weight: .medium))
                            .foregroundStyle(.secondary)
                            .frame(minWidth: 52, alignment: .trailing)
                            .hoverTip(L10n.tr("overview.parse_failed_help"))
                    }
                    Text(L10n.tr("overview.parse_failed_desc"))
                        .font(.system(size: 10)).foregroundStyle(.secondary)
                }
                .padding(.horizontal, Metrics.listInset).padding(.vertical, 7)
                .contentShape(Rectangle())
            }
            .buttonStyle(RowButtonStyle(cornerRadius: Metrics.rowRadius))
            .disabled(bucket.files.isEmpty)

            if expanded {
                VStack(alignment: .leading, spacing: 3) {
                    ForEach(bucket.files, id: \.self) { f in
                        Text(f).font(.system(size: 9.5, design: .monospaced)).foregroundStyle(.secondary)
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
                .padding(.horizontal, Metrics.listInset).padding(.bottom, 8)
            }
        }
    }
}

/// 对账：正常时一行绿色小字（明细在 tooltip）；对不上时变成醒目的红色块，逐项列出差异。
struct ReconciliationView: View {
    let report: UsageReport

    var body: some View {
        let rec = Reconciliation(report: report)
        let cur = report.currency
        let diffCost = rec.cost.ok ? "" : L10n.tr("reconcile.diff", signedMoney(rec.cost.diff, cur))
        let diffTokens = rec.tokens.ok ? "" : L10n.tr("reconcile.diff", "\(Int(rec.tokens.diff))")
        let diffSessions = rec.sessions.ok ? "" : L10n.tr("reconcile.diff", "\(Int(rec.sessions.diff))")
        let lines = [
            (rec.cost.ok, L10n.tr("reconcile.cost_line", Fmt.money(rec.cost.reported, currency: cur), Fmt.money(rec.projectsCost, currency: cur), Fmt.money(rec.unattributedCost, currency: cur), Fmt.money(rec.excludedCost, currency: cur), Fmt.money(rec.cost.summed, currency: cur)) + diffCost),
            (rec.tokens.ok, L10n.tr("reconcile.tokens_line", Fmt.tokens(Int(rec.tokens.reported)), Fmt.tokens(Int(rec.tokens.summed))) + diffTokens),
            (rec.sessions.ok, L10n.tr("reconcile.sessions_line", "\(Int(rec.sessions.reported))", "\(Int(rec.sessions.summed))") + diffSessions),
        ]
        let contract = L10n.tr("reconcile.contract_invariant")

        if rec.ok {
            HStack(alignment: .firstTextBaseline, spacing: 4) {
                Image(systemName: "checkmark.circle.fill")
                Text(L10n.tr("overview.reconciled", Fmt.money(rec.cost.reported, currency: cur)))
                    .fixedSize(horizontal: false, vertical: true)
            }
            .font(.system(size: 10.5))
            .foregroundStyle(AgentPalette.good)
            .monospacedDigit()
            .hoverCard {
                ReconciliationHoverCard(
                    ok: true,
                    title: L10n.tr("overview.reconciled", Fmt.money(rec.cost.reported, currency: cur)),
                    lines: lines,
                    contract: contract
                )
            }
            .accessibilityHint(lines.map(\.1).joined(separator: "\n") + "\n\n" + contract)
        } else {
            StatusBlock(kind: .bad, icon: "exclamationmark.triangle.fill") {
                Text(L10n.tr("overview.reconcile_failed")).font(.system(size: 12, weight: .semibold))
                ForEach(Array(lines.enumerated()), id: \.offset) { _, l in
                    Text(l.1)
                        .font(.system(size: 10.5, weight: l.0 ? .regular : .semibold))
                        .foregroundStyle(l.0 ? Color.secondary : AgentPalette.bad)
                        .monospacedDigit()
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .hoverCard {
                ReconciliationHoverCard(
                    ok: false,
                    title: L10n.tr("overview.reconcile_failed"),
                    lines: lines,
                    contract: contract
                )
            }
            .accessibilityHint(contract)
        }
    }

    private func signedMoney(_ v: Double, _ cur: String) -> String {
        (v > 0 ? "+" : "") + Fmt.money(v, currency: cur)
    }
}
