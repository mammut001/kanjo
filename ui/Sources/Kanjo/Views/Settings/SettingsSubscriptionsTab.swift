import AppKit
import SwiftUI
import KanjoCore

struct SettingsSubscriptionsTab: View {
    @EnvironmentObject var store: ReportStore
    let scrollTo: String?
    let initiallyEditingAgent: String?
    let proxy: ScrollViewProxy
    let scroll: (String, ScrollViewProxy) -> Void

    @State private var showsQuotaSettings = false
    @State private var addingSubscriptionAgent: String? = nil
    @State private var expansionOverrides: [String: Bool] = [:]

    private static let knownOrder = [
        "claude", "codex", "antigravity", "grok", "copilot", "minimax", "qwen", "commandcode", "opencode", "pi",
        "workbuddy", "workbuddy_ai", "grok_bot", "qoderwork", "qodercli", "qodercli_cn", "zcode", "kimicode", "musecode",
        "codebuddy", "qoder_ide", "hermes", "openclaw", "devin", "mimocode", "prime_agent", "omp", "deepseek_harness", "qwenwork",
        "trae", "trae_cn",
    ]

    private var routedAgent: String? {
        scrollTo.flatMap { SubscriptionSettingsRoute.parse($0)?.agent }
    }

    var body: some View {
        let detectedAgents = store.report.map {
            RangeContext(report: $0, raw: TimeRange.all.rawValue).agentOrder
        } ?? []
        let allAgents = store.report.map {
            subscriptionAgentList(report: $0, detectedAgents: detectedAgents)
        } ?? []

        VStack(alignment: .leading, spacing: Metrics.sectionSpacing) {
            subscriptionsSection(allAgents: allAgents)
            quotaSection(allAgents: allAgents)
        }
        .onAppear {
            if let agent = initiallyEditingAgent ?? routedAgent {
                expansionOverrides[agent] = true
            }
        }
        .onChange(of: initiallyEditingAgent) { agent in
            if let agent {
                expansionOverrides[agent] = true
            }
        }
        .onChange(of: scrollTo) { anchor in
            if let agent = anchor.flatMap({ SubscriptionSettingsRoute.parse($0)?.agent }) {
                expansionOverrides[agent] = true
            }
        }
    }

    @ViewBuilder
    private func subscriptionsSection(allAgents: [String]) -> some View {
        PanelSection(L10n.tr("settings.section.subscriptions"), inset: true) {
            if let r = store.report {
                let subs = r.subscriptions ?? [:]
                let quota = r.quotaWindows ?? [:]
                let activeRouted = routedAgent
                let visibleAgents = allAgents.filter { agent in
                    subs[agent] != nil
                        || quota[agent] != nil
                        || (agent == "antigravity" && !(r.antigravityAccounts?.accounts.isEmpty ?? true))
                        || agent == initiallyEditingAgent
                        || agent == activeRouted
                        || agent == addingSubscriptionAgent
                }
                let availableAgents = allAgents.filter { !visibleAgents.contains($0) }

                if visibleAgents.isEmpty {
                    Text(L10n.tr("settings.no_subscription_info"))
                        .font(.system(size: 11))
                        .foregroundStyle(.tertiary)
                } else {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(visibleAgents.map { (agent: $0, anchor: SubscriptionSettingsRoute.anchor(for: $0)) },
                                id: \.anchor) { item in
                            let agent = item.agent
                            let label = r.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent
                            let shouldEditInitially = agent == initiallyEditingAgent || agent == addingSubscriptionAgent
                            DisclosureGroup(isExpanded: subscriptionExpansion(for: agent, routedAgent: activeRouted)) {
                                SubscriptionSettingsRow(
                                    agent: agent,
                                    sub: subs[agent],
                                    currency: r.currency,
                                    initiallyEditing: shouldEditInitially,
                                    antigravityAccounts: agent == "antigravity" ? r.antigravityAccounts : nil,
                                    onCancelUnconfigured: {
                                        if addingSubscriptionAgent == agent {
                                            addingSubscriptionAgent = nil
                                            expansionOverrides[agent] = nil
                                        }
                                    }
                                )
                                .padding(.top, 5)
                            } label: {
                                HStack(spacing: 5) {
                                    AgentDot(agent: agent, size: 6)
                                    Text(label)
                                        .font(.system(size: 11.5))
                                        .lineLimit(1)
                                    Spacer(minLength: 6)
                                    if let summary = subscriptionHeaderSummary(agent: agent, sub: subs[agent], report: r) {
                                        HStack(spacing: 3) {
                                            Text(summary.plan)
                                                .lineLimit(1)
                                                .truncationMode(.tail)
                                            if let price = summary.price {
                                                Text("· \(price)")
                                                    .lineLimit(1)
                                                    .layoutPriority(1)
                                            }
                                        }
                                        .font(.system(size: 10.5))
                                        .foregroundStyle(.secondary)
                                    }
                                }
                            }
                            .id(item.anchor)
                            .onAppear {
                                if item.anchor == scrollTo {
                                    scroll(item.anchor, proxy)
                                }
                            }
                        }
                    }
                }

                if !availableAgents.isEmpty {
                    Menu(L10n.tr("settings.add_subscription")) {
                        ForEach(availableAgents, id: \.self) { agent in
                            Button(r.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent) {
                                addingSubscriptionAgent = agent
                                expansionOverrides[agent] = true
                                scroll(SubscriptionSettingsRoute.anchor(for: agent), proxy)
                            }
                        }
                    }
                    .controlSize(.small)
                    .disabled(!store.canEditSubscriptions || store.isLoading)
                }
            } else {
                SettingsNote(L10n.tr("settings.no_data_loaded"))
            }
            SettingsNote(L10n.tr("settings.subscriptions_note"))
        }
    }

    @ViewBuilder
    private func quotaSection(allAgents: [String]) -> some View {
        PanelSection(L10n.tr("settings.section.quota_reset"), inset: true) {
            DisclosureGroup(L10n.tr("settings.quota.manage"), isExpanded: $showsQuotaSettings) {
                VStack(alignment: .leading, spacing: 10) {
                    if let r = store.report {
                        let subs = r.subscriptions ?? [:]
                        let quota = r.quotaWindows ?? [:]
                        let agents = allAgents.filter { subs[$0] != nil || quota[$0] != nil }
                        let cal = RangeEngine.calendar(timezone: RangeEngine.timezone(of: r))
                        if agents.isEmpty {
                            Text(L10n.tr("settings.no_reset_info"))
                                .font(.system(size: 11))
                                .foregroundStyle(.tertiary)
                        } else {
                            ForEach(agents, id: \.self) { agent in
                                QuotaResetSettingsRow(
                                    agent: agent,
                                    quota: quota[agent],
                                    label: r.agentLabels[agent] ?? AgentColors.defaultLabels[agent] ?? agent,
                                    calendar: cal
                                )
                            }
                        }
                    } else {
                        SettingsNote(L10n.tr("settings.no_data_loaded"))
                    }
                    SettingsNote(L10n.tr("settings.quota_note"))
                }
                .padding(.top, 8)
            }
            .font(.system(size: 12))
        }
        .id(SettingsView.bottomAnchor)
    }

    private func subscriptionExpansion(for agent: String, routedAgent: String?) -> Binding<Bool> {
        Binding {
            expansionOverrides[agent] ?? (agent == routedAgent || agent == initiallyEditingAgent || agent == addingSubscriptionAgent)
        } set: { expanded in
            expansionOverrides[agent] = expanded
        }
    }

    private func subscriptionHeaderSummary(agent: String, sub: Subscription?, report: UsageReport) -> (plan: String, price: String?)? {
        if agent == "antigravity",
           let accounts = report.antigravityAccounts?.accounts,
           accounts.contains(where: { store.pendingAntigravityAccountPlans[$0.email.lowercased()] != nil }) {
            let known = store.knownPlans?["antigravity"] ?? KnownPlan.fallbackPlans["antigravity"] ?? []
            let applied = AntigravityAggregation.applyPending(
                accounts: accounts,
                pending: store.pendingAntigravityAccountPlans,
                knownPlans: known
            )
            if let agg = AntigravityAggregation.aggregate(accounts: applied) {
                return (agg.planLabel, Fmt.perMonth(agg.monthlyPriceUsd, currency: report.currency))
            }
            return (L10n.tr("settings.plan_none"), nil)
        }
        guard let sub else { return nil }
        return (sub.planLabel, Fmt.perMonth(sub.monthlyPriceUsd, currency: report.currency))
    }

    private func subscriptionAgentList(report r: UsageReport, detectedAgents: [String]) -> [String] {
        let subs = r.subscriptions ?? [:]
        var agentList: [String] = []
        var seen = Set<String>()
        for a in detectedAgents where subs[a] != nil {
            agentList.append(a)
            seen.insert(a)
        }
        for a in subs.keys.sorted() where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        for a in detectedAgents where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        for a in Self.knownOrder where !seen.contains(a) {
            agentList.append(a)
            seen.insert(a)
        }
        if let editing = initiallyEditingAgent, !seen.contains(editing) {
            agentList.append(editing)
            seen.insert(editing)
        }
        if let routed = routedAgent, !seen.contains(routed) {
            agentList.append(routed)
            seen.insert(routed)
        }
        return agentList
    }
}

private struct SubscriptionSettingsRow: View {
    @EnvironmentObject var store: ReportStore
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    let agent: String
    let sub: Subscription?
    let currency: String
    let initiallyEditing: Bool
    let antigravityAccounts: AntigravityAccounts?
    var onCancelUnconfigured: (() -> Void)? = nil

    @State private var day: Int
    /// 表单是从「手动设置续订日」打开的：即使没动步进器，也要保存显示的日期。
    @State private var settingDay = false
    @State private var isEditingOverride: Bool? = nil
    private var isEditing: Bool {
        get { isEditingOverride ?? initiallyEditing }
        nonmutating set { isEditingOverride = newValue }
    }
    @State private var selectedPlanKey: String = ""
    @State private var customPlanText: String = ""
    @State private var inputPrice: String = ""
    @State private var saving = false
    @State private var actionError: String?

    private let otherPlanTag = "__custom_other__"

    init(
        agent: String,
        sub: Subscription?,
        currency: String,
        initiallyEditing: Bool = false,
        antigravityAccounts: AntigravityAccounts? = nil,
        onCancelUnconfigured: (() -> Void)? = nil
    ) {
        self.agent = agent
        self.sub = sub
        self.currency = currency
        self.initiallyEditing = initiallyEditing
        self.antigravityAccounts = antigravityAccounts
        self.onCancelUnconfigured = onCancelUnconfigured
        _isEditingOverride = State(initialValue: initiallyEditing ? true : nil)
        _day = State(initialValue: SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay))

        let plans = KnownPlan.fallbackPlans[agent] ?? []
        if let currentPlan = sub?.plan, !currentPlan.isEmpty {
            if let matching = plans.first(where: { $0.key == currentPlan }) ?? plans.first(where: { $0.label == sub?.planLabel }) {
                _selectedPlanKey = State(initialValue: matching.key)
                _customPlanText = State(initialValue: "")
            } else {
                _selectedPlanKey = State(initialValue: otherPlanTag)
                _customPlanText = State(initialValue: currentPlan)
            }
        } else if initiallyEditing, let first = plans.first {
            _selectedPlanKey = State(initialValue: first.key)
            _customPlanText = State(initialValue: "")
        } else {
            _selectedPlanKey = State(initialValue: sub?.plan ?? "")
            _customPlanText = State(initialValue: sub?.plan ?? sub?.planLabel ?? "")
        }

        if let price = sub?.monthlyPriceUsd {
            let s = price.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", price) : String(price)
            _inputPrice = State(initialValue: s)
        } else if initiallyEditing, let first = plans.first, let listPrice = first.monthlyPriceUsd {
            let s = listPrice.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", listPrice) : String(listPrice)
            _inputPrice = State(initialValue: s)
        } else {
            _inputPrice = State(initialValue: "")
        }
    }

    private var agentKnownPlans: [KnownPlan]? {
        store.knownPlans?[agent] ?? KnownPlan.fallbackPlans[agent]
    }

    private var hasKnownPlans: Bool {
        !(agentKnownPlans?.isEmpty ?? true)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if isEditing {
                editingForm
            } else if let sub {
                displaySub(sub)
            } else {
                displayEmpty
            }
            if let actionError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(actionError).fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
            }
            if agent == "antigravity", let accountPlanError = store.accountPlanError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(L10n.tr("settings.error.account_plan_failed", accountPlanError))
                        .fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
            }
        }
        .onAppear {
            if initiallyEditing {
                isEditingOverride = true
            }
            syncInputs()
            if !isSnapshotMode {
                Task { await store.loadKnownPlans() }
            }
        }
        .onChange(of: initiallyEditing) { editing in
            if editing {
                isEditingOverride = true
                syncInputs()
            }
        }
        .onChange(of: sub?.anchorDay) { value in
            day = SubscriptionRenewalDay.stepperValue(anchorDay: value)
        }
        .onChange(of: sub) { _ in
            if !isEditing {
                syncInputs()
            }
        }
        .onChange(of: store.knownPlans) { _ in
            if !isEditing || initiallyEditing {
                syncInputs()
            }
        }
        .onChange(of: selectedPlanKey) { newKey in
            onPlanSelectionChanged(newKey: newKey)
        }
    }

    private func onPlanSelectionChanged(newKey: String) {
        guard isEditing else { return }
        if newKey == otherPlanTag {
            if let price = sub?.monthlyPriceUsd {
                inputPrice = formatPrice(price)
            } else {
                inputPrice = ""
            }
        } else if let matching = agentKnownPlans?.first(where: { $0.key == newKey }) {
            customPlanText = ""
            if let listPrice = matching.monthlyPriceUsd {
                inputPrice = formatPrice(listPrice)
            } else {
                inputPrice = ""
            }
        }
    }

    private enum AntigravityPendingSummary {
        case plans(AntigravityAccountAggregation)
        case noPlans
    }

    /// 有还没体现在报告里的账号套餐选择时，按选择重算的合计；没有选择时为 nil，直接用报告。
    private var antigravityPendingSummary: AntigravityPendingSummary? {
        guard agent == "antigravity", let accounts = antigravityAccounts?.accounts,
              accounts.contains(where: { store.pendingAntigravityAccountPlans[$0.email.lowercased()] != nil }) else { return nil }
        let known = store.knownPlans?["antigravity"] ?? KnownPlan.fallbackPlans["antigravity"] ?? []
        let applied = AntigravityAggregation.applyPending(
            accounts: accounts,
            pending: store.pendingAntigravityAccountPlans,
            knownPlans: known
        )
        return AntigravityAggregation.aggregate(accounts: applied).map { .plans($0) } ?? .noPlans
    }

    @ViewBuilder
    private func subscriptionSummary(label: String, price: Double?, accounts: Int?) -> some View {
        Text("\(label) · \(Fmt.perMonth(price, currency: currency))")
            .font(.system(size: 10)).foregroundStyle(.secondary)
            .padding(.leading, 11)
        if let n = accounts, n > 1 {
            Text(L10n.tr("overview.accounts_count", n))
                .font(.system(size: 10)).foregroundStyle(.tertiary)
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private func displaySub(_ sub: Subscription) -> some View {
        switch antigravityPendingSummary {
        case .plans(let agg)?:
            subscriptionSummary(label: agg.planLabel, price: agg.monthlyPriceUsd, accounts: agg.accountsPriced)
        case .noPlans? where sub.accountsPriced != nil:
            Text(L10n.tr("settings.plan_none"))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .padding(.leading, 11)
        default:
            if let n = sub.accountsPriced, n > 1 {
                Text(L10n.tr("overview.accounts_count", n))
                    .font(.system(size: 10)).foregroundStyle(.tertiary)
                    .padding(.leading, 11)
            }
        }
        if agent == "antigravity", let accounts = antigravityAccounts?.accounts, !accounts.isEmpty {
            antigravityAccountPickers(accounts)
        }
        if SubscriptionRenewalDay.allowsManualStepper(sub) {
            Stepper(L10n.tr("settings.renews_on_day", day), value: $day, in: 1...28)
                .font(.system(size: 11)).monospacedDigit()
                .lineLimit(1)
                .disabled(!store.canEditSubscriptions || saving || store.isLoading)
                .hoverTip(store.canEditSubscriptions ? L10n.tr("settings.renews_day_help") : L10n.tr("settings.renews_day_disabled_help"))
                .padding(.leading, 11)
            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("common.apply")) { saveAnchor(day) }
                Button(L10n.tr("common.reset")) { resetAll() }
                Button(L10n.tr("settings.edit")) {
                    syncInputs()
                    isEditingOverride = true
                }
                Button(L10n.tr("settings.remove_subscription")) { removeAll() }
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            .padding(.leading, 11)
        } else if let detected = sub.anchorDay {
            let tz = store.report.map { RangeEngine.timezone(of: $0) } ?? .current
            Text(L10n.tr("settings.renews_on_detected_day", detected))
                .font(.system(size: 11)).monospacedDigit()
                .padding(.leading, 11)
            Text(Fmt.cycleCaption(sub, timezone: tz))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .padding(.leading, 11)
            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("settings.set_manual_renewal_day")) {
                    syncInputs()
                    settingDay = true
                    isEditingOverride = true
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(!store.canEditSubscriptions || saving || store.isLoading)
                Button(L10n.tr("settings.remove_subscription")) { removeAll() }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                    .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            }
            .padding(.leading, 11)
        }
        Text(saving ? L10n.tr("settings.saving") : SubscriptionValue.anchorSource(sub))
            .font(.system(size: 10)).foregroundStyle(.secondary)
            .padding(.leading, 11)
        if let url = SubscriptionValue.billingPage(for: agent) {
            Button(L10n.tr("settings.open_billing_page")) { NSWorkspace.shared.open(url) }
                .buttonStyle(.link)
                .font(.system(size: 11))
                .padding(.leading, 11)
            Text(L10n.tr("settings.billing_page_hint"))
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private var displayEmpty: some View {
        if case .plans(let agg)? = antigravityPendingSummary {
            subscriptionSummary(label: agg.planLabel, price: agg.monthlyPriceUsd, accounts: agg.accountsPriced)
        }
        HStack(spacing: 8) {
            Text(L10n.tr("settings.no_subscription_info"))
                .font(.system(size: 10)).foregroundStyle(.tertiary)
            Button(L10n.tr("settings.add_subscription")) {
                syncInputs()
                isEditingOverride = true
            }
            .buttonStyle(.bordered)
            .controlSize(.small)
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
        }
        .padding(.leading, 11)
        if agent == "antigravity", let accounts = antigravityAccounts?.accounts, !accounts.isEmpty {
            antigravityAccountPickers(accounts)
        }
        if let url = SubscriptionValue.billingPage(for: agent) {
            Button(L10n.tr("settings.open_billing_page")) { NSWorkspace.shared.open(url) }
                .buttonStyle(.link)
                .font(.system(size: 11))
                .padding(.leading, 11)
        }
    }

    @ViewBuilder
    private var editingForm: some View {
        VStack(alignment: .leading, spacing: 6) {
            if let plans = agentKnownPlans, !plans.isEmpty {
                Picker("", selection: $selectedPlanKey) {
                    ForEach(plans) { plan in
                        Text(planMenuLabel(plan)).tag(plan.key)
                    }
                    Text(L10n.tr("settings.plan_other")).tag(otherPlanTag)
                }
                .labelsHidden()
                .pickerStyle(.menu)

                if selectedPlanKey == otherPlanTag {
                    TextField(L10n.tr("settings.plan"), text: $customPlanText)
                        .textFieldStyle(.roundedBorder)
                        .font(.system(size: 11))
                }
            } else {
                TextField(L10n.tr("settings.plan"), text: $customPlanText)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(size: 11))
            }

            HStack(spacing: 8) {
                TextField(L10n.tr("settings.monthly_price_usd"), text: $inputPrice)
                    .textFieldStyle(.roundedBorder)
                    .font(.system(size: 11, design: .monospaced))
                    .frame(width: 85)
                Stepper(L10n.tr("settings.renews_on_day", day), value: $day, in: 1...28)
                    .font(.system(size: 11)).monospacedDigit()
                Spacer(minLength: 0)
            }

            HStack(spacing: 6) {
                Spacer()
                Button(L10n.tr("common.apply")) { applyManual() }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.small)
                Button(L10n.tr("common.cancel")) {
                    isEditingOverride = false
                    syncInputs()
                    if sub == nil {
                        onCancelUnconfigured?()
                    }
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                if sub != nil {
                    Button(L10n.tr("settings.remove_subscription")) { removeAll() }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                }
            }
        }
        .disabled(saving || store.isLoading)
        .padding(.leading, 11)
    }

    @ViewBuilder
    private func antigravityAccountPickers(_ accounts: [AntigravityAccount]) -> some View {
        let plans = agentKnownPlans ?? []
        VStack(alignment: .leading, spacing: 5) {
            ForEach(accounts) { acc in
                let emailKey = acc.email.lowercased()
                let currentSelection = store.pendingAntigravityAccountPlans[emailKey]
                    ?? AntigravityAggregation.normalizedPlanKey(acc.plan?.plan)
                let selection = Binding<String>(
                    get: { currentSelection },
                    set: { newValue in
                        saveAntigravityAccountPlan(email: emailKey, planKey: newValue)
                    }
                )
                HStack(spacing: 6) {
                    Text(AntigravityAccountLogic.displayName(for: acc, among: accounts))
                        .font(.system(size: 10.5))
                        .foregroundStyle(.primary)
                        .lineLimit(1)
                        .truncationMode(.middle)
                        .hoverTip(acc.email)
                    Spacer(minLength: 6)
                    Picker("", selection: selection) {
                        Text(L10n.tr("settings.plan_none")).tag("")
                        ForEach(plans) { plan in
                            Text(planMenuLabel(plan)).tag(plan.key)
                        }
                        if let custom = acc.plan,
                           !AntigravityAggregation.normalizedPlanKey(custom.plan).isEmpty,
                           !plans.contains(where: { $0.key == custom.plan }) {
                            let customLabel = custom.monthlyPriceUsd.map {
                                "\(custom.planLabel) · \(Fmt.perMonth($0, currency: currency))"
                            } ?? custom.planLabel
                            Text(customLabel).tag(custom.plan)
                        }
                        if !currentSelection.isEmpty,
                           currentSelection != acc.plan?.plan,
                           !plans.contains(where: { $0.key == currentSelection }) {
                            Text(currentSelection).tag(currentSelection)
                        }
                    }
                    .labelsHidden()
                    .pickerStyle(.menu)
                    .controlSize(.small)
                    .fixedSize()
                    .disabled(!store.canEditSubscriptions)
                    RowIconButton(systemName: "trash", help: L10n.tr("settings.remove_account_plan")) {
                        saveAntigravityAccountPlan(email: emailKey, planKey: "")
                    }
                    .disabled(!store.canEditSubscriptions || currentSelection.isEmpty)
                }
            }
        }
        .padding(.leading, 11)
        .padding(.vertical, 2)
    }

    private func saveAntigravityAccountPlan(email: String, planKey: String) {
        let emailKey = email.lowercased()
        let acc = antigravityAccounts?.accounts.first(where: { $0.email.lowercased() == emailKey })
        let current = store.pendingAntigravityAccountPlans[emailKey]
            ?? AntigravityAggregation.normalizedPlanKey(acc?.plan?.plan)
        let new = AntigravityAggregation.normalizedPlanKey(planKey)
        guard new != current else { return }
        store.setAntigravityAccountPlan(email: emailKey, plan: new.isEmpty ? nil : new)
    }

    private func planMenuLabel(_ plan: KnownPlan) -> String {
        if let price = plan.monthlyPriceUsd {
            return "\(plan.label) · \(Fmt.perMonth(price, currency: currency))"
        }
        return plan.label
    }

    private func syncInputs() {
        settingDay = false
        day = SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay)
        let plans = agentKnownPlans ?? []
        if let currentPlan = sub?.plan, !currentPlan.isEmpty {
            if let matching = plans.first(where: { $0.key == currentPlan }) ?? plans.first(where: { $0.label == sub?.planLabel }) {
                selectedPlanKey = matching.key
                customPlanText = ""
            } else {
                selectedPlanKey = otherPlanTag
                customPlanText = currentPlan
            }
        } else if let first = plans.first {
            selectedPlanKey = first.key
            customPlanText = ""
        } else {
            selectedPlanKey = otherPlanTag
            customPlanText = sub?.planLabel ?? ""
        }

        if let price = sub?.monthlyPriceUsd {
            inputPrice = formatPrice(price)
        } else if let matching = plans.first(where: { $0.key == selectedPlanKey }), let listPrice = matching.monthlyPriceUsd {
            inputPrice = formatPrice(listPrice)
        } else {
            inputPrice = ""
        }
    }

    private func formatPrice(_ price: Double) -> String {
        price.truncatingRemainder(dividingBy: 1) == 0 ? String(format: "%.0f", price) : String(price)
    }

    private func saveAnchor(_ value: Int?) {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setAnchorDay(agent: agent, day: value)
                if value == nil { day = SubscriptionRenewalDay.stepperValue(anchorDay: sub?.anchorDay) }
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    private func applyManual() {
        let isCustom = !hasKnownPlans || selectedPlanKey == otherPlanTag
        let plan = isCustom ? customPlanText.trimmingCharacters(in: .whitespacesAndNewlines) : selectedPlanKey
        guard !plan.isEmpty else {
            actionError = L10n.tr("settings.error.plan_required")
            return
        }

        let matchingPlan = hasKnownPlans ? agentKnownPlans?.first(where: { $0.key == selectedPlanKey }) : nil
        let listPrice = isCustom ? nil : matchingPlan?.monthlyPriceUsd
        let priceStr = inputPrice.trimmingCharacters(in: .whitespacesAndNewlines)

        var enteredPrice: Double? = nil
        if !priceStr.isEmpty {
            guard let p = Double(priceStr), p >= 0, p.isFinite else {
                actionError = L10n.tr("settings.error.invalid_price")
                return
            }
            enteredPrice = p
        } else if listPrice == nil {
            actionError = L10n.tr("settings.error.price_required")
            return
        } else {
            enteredPrice = listPrice
        }

        let fields = SubscriptionPlanHelper.fieldsToSave(
            plan: plan,
            isCustom: isCustom,
            enteredPrice: enteredPrice,
            listPrice: listPrice,
            anchorDay: SubscriptionRenewalDay.dayToSave(selected: day, sub: sub, settingDay: settingDay)
        )

        saving = true
        actionError = nil
        Task {
            do {
                try await store.setSubscription(
                    agent: agent,
                    plan: fields.plan,
                    monthlyPriceUsd: fields.monthlyPriceUsd,
                    anchorDay: fields.anchorDay
                )
                isEditing = false
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    /// 「重置」：只清掉手动覆盖，让检测源重新接管。
    private func removeManual() {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.resetSubscriptionOverrides(agent: agent)
                isEditing = false
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    /// 「移除」：删掉这一整条订阅。写入 `plan = "none"` 墓碑，挡掉检测源和 attribution.toml；
    /// Antigravity 的订阅由逐账号套餐聚合而来，所以连每个账号的套餐一起清掉。
    private func removeAll() {
        saving = true
        actionError = nil
        var emailsToClear: [String] = []
        if agent == "antigravity" {
            for acc in antigravityAccounts?.accounts ?? [] {
                let emailKey = acc.email.lowercased()
                let current = store.pendingAntigravityAccountPlans[emailKey]
                    ?? AntigravityAggregation.normalizedPlanKey(acc.plan?.plan)
                guard !current.isEmpty else { continue }
                emailsToClear.append(emailKey)
            }
        }
        Task {
            do {
                try await store.removeSubscription(agent: agent, clearAntigravityEmails: emailsToClear)
                isEditing = false
            } catch {
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
            saving = false
        }
    }

    private func resetAll() {
        if sub?.source == "manual" {
            removeManual()
        } else {
            saveAnchor(nil)
        }
    }
}

private struct QuotaResetSettingsRow: View {
    @EnvironmentObject var store: ReportStore
    let agent: String
    let quota: QuotaWindow?
    let label: String
    let calendar: Calendar

    @State private var weekday: String
    @State private var time: String
    @State private var saving = false
    @State private var actionError: String?

    private static var weekdays: [(key: String, label: String)] {
        [
            ("mon", L10n.tr("weekday.mon")),
            ("tue", L10n.tr("weekday.tue")),
            ("wed", L10n.tr("weekday.wed")),
            ("thu", L10n.tr("weekday.thu")),
            ("fri", L10n.tr("weekday.fri")),
            ("sat", L10n.tr("weekday.sat")),
            ("sun", L10n.tr("weekday.sun")),
        ]
    }

    private static let standardTimes: [String] = {
        var res: [String] = []
        for h in 0..<24 {
            res.append(String(format: "%02d:00", h))
            res.append(String(format: "%02d:30", h))
        }
        return res
    }()

    private var availableTimes: [String] {
        var set = Set(Self.standardTimes)
        set.insert(time)
        return set.sorted()
    }

    init(agent: String, quota: QuotaWindow?, label: String, calendar: Calendar) {
        self.agent = agent
        self.quota = quota
        self.label = label
        self.calendar = calendar

        let (initWeekday, initTime) = Self.parseWeekdayAndTime(quota: quota, calendar: calendar)
        _weekday = State(initialValue: initWeekday)
        _time = State(initialValue: initTime)
    }

    private static func parseWeekdayAndTime(quota: QuotaWindow?, calendar: Calendar) -> (String, String) {
        if let quota, let date = ReportDates.parseTimestamp(quota.weeklyResetsAt) {
            let weekdayKeys = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"]
            let wIdx = calendar.component(.weekday, from: date)
            let wKey = (1...7).contains(wIdx) ? weekdayKeys[wIdx - 1] : "tue"
            let h = calendar.component(.hour, from: date)
            let m = calendar.component(.minute, from: date)
            return (wKey, String(format: "%02d:%02d", h, m))
        }
        return ("tue", "05:00")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 5) {
                AgentDot(agent: agent, size: 6)
                Text(label).font(.system(size: 11.5)).lineLimit(1)
                Spacer(minLength: 4)
                Text(quota?.source ?? "none")
                    .font(.system(size: 10, design: .monospaced))
                    .foregroundStyle(quota == nil ? .tertiary : .secondary)
            }

            if let quota, let reset = ReportDates.parseTimestamp(quota.weeklyResetsAt) {
                let start = RangeEngine.windowStart(quota, now: Date(), calendar: calendar)
                HStack(spacing: 4) {
                    Text(SettingsView.stamp(reset, calendar))
                        .font(.system(size: 10.5)).monospacedDigit()
                    if let start {
                        Text("· " + L10n.tr("settings.quota_window_since", SettingsView.stamp(start, calendar), quota.weeklyWindowHours))
                            .font(.system(size: 10)).foregroundStyle(.secondary).monospacedDigit()
                    }
                }
                .padding(.leading, 11)
            } else {
                Text(L10n.tr("settings.no_reset_info"))
                    .font(.system(size: 10.5)).foregroundStyle(.tertiary)
                    .padding(.leading, 11)
            }

            HStack(spacing: 6) {
                Picker("", selection: $weekday) {
                    ForEach(Self.weekdays, id: \.key) { w in
                        Text(w.label).tag(w.key)
                    }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(width: 68)

                Picker("", selection: $time) {
                    ForEach(availableTimes, id: \.self) { t in
                        Text(t).tag(t)
                    }
                }
                .labelsHidden()
                .controlSize(.small)
                .frame(width: 64)

                Button(L10n.tr("common.apply")) {
                    saveReset("\(weekday) \(time)")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Button(L10n.tr("common.reset")) {
                    clearReset()
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .disabled(quota?.source != "manual")
            }
            .disabled(!store.canEditSubscriptions || saving || store.isLoading)
            .hoverTip(store.canEditSubscriptions ? "" : L10n.tr("settings.renews_day_disabled_help"))
            .padding(.leading, 11)

            if saving {
                Text(L10n.tr("settings.saving"))
                    .font(.system(size: 10)).foregroundStyle(.secondary)
                    .padding(.leading, 11)
            }

            if let actionError {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(actionError).fixedSize(horizontal: false, vertical: true).textSelection(.enabled)
                }
                .padding(.leading, 11)
            }
        }
        .onChange(of: quota) { newQuota in
            let (w, t) = Self.parseWeekdayAndTime(quota: newQuota, calendar: calendar)
            weekday = w
            time = t
        }
    }

    private func saveReset(_ val: String) {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setWeeklyReset(agent: agent, reset: val)
                saving = false
            } catch {
                saving = false
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
        }
    }

    private func clearReset() {
        saving = true
        actionError = nil
        Task {
            do {
                try await store.setWeeklyReset(agent: agent, reset: nil)
                saving = false
            } catch {
                saving = false
                actionError = (error as? LocalizedError)?.errorDescription ?? error.localizedDescription
            }
        }
    }
}
