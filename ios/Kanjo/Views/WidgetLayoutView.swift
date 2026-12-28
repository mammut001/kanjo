import KanjoCore
import SwiftUI
#if canImport(WidgetKit)
import WidgetKit
#endif

/// 「小组件排列」：用户拖动订阅（agent）决定它在小组件里的位置，也可以关掉某个订阅让它不出现。
/// 顺序和隐藏写在 App Group 里（`WidgetAgentLayout`），小组件扩展按它填位置。
struct WidgetLayoutView: View {
    let report: UsageReport
    var isSampleMode = false
    /// 从设置页 push 进来时不包第二层 NavigationStack；Done 回调用于关闭整个设置 sheet。
    var embedded = false
    var onDone: (() -> Void)? = nil

    @Environment(\.dismiss) private var dismiss
    @Environment(\.dynamicTypeSize) private var typeSize
    @State private var agents: [String] = []
    @State private var titles: [String: String] = [:]
    @State private var plans: [String: String] = [:]
    @State private var hidden: Set<String> = []

    var body: some View {
        if embedded {
            listContent
                .onAppear(perform: load)
        } else {
            NavigationStack {
                listContent
            }
            .onAppear(perform: load)
        }
    }

    private var listContent: some View {
        List {
            Group {
            if agents.isEmpty {
                Section {
                    Text(L10n.tr("ios.widget_layout.empty"))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                }
            } else {
                Section {
                    ForEach(Array(agents.enumerated()), id: \.element) { index, agent in
                        row(agent: agent, slot: index + 1)
                    }
                    .onMove(perform: move)
                } header: {
                    Text(L10n.tr("ios.widget_layout.intro"))
                        .textCase(nil)
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .padding(.bottom, 4)
                } footer: {
                    Text(L10n.tr("ios.widget_layout.slots"))
                }

                Section {
                    Button(L10n.tr("ios.widget_layout.reset"), role: .destructive) {
                        WidgetAgentLayout.reset()
                        load()
                        commit(save: false)
                    }
                }
            }
            }
            .listRowBackground(ReceiptPalette.paper)
        }
        .scrollContentBackground(.hidden)
        .background(ReceiptPalette.desk)
        .environment(\.editMode, .constant(.active))
        .navigationTitle(L10n.tr("ios.widget_layout.title"))
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button(L10n.tr("common.done")) {
                    if let onDone {
                        onDone()
                    } else {
                        dismiss()
                    }
                }
                .fontWeight(.semibold)
            }
        }
    }

    private func row(agent: String, slot: Int) -> some View {
        let isOn = !hidden.contains(agent)
        let visibleCount = agents.filter { !hidden.contains($0) }.count
        return HStack(spacing: 12) {
            Text("\(slot)")
                .font(.caption.weight(.semibold))
                .monospacedDigit()
                .foregroundStyle(isOn ? Color.white : Color.secondary)
                .frame(width: 22, height: 22)
                .background(Circle().fill(isOn ? IOSPalette.agent(agent) : Color.primary.opacity(0.08)))
                .accessibilityHidden(true)
            BrandMarkView(id: agent, size: 20)
            VStack(alignment: .leading, spacing: 1) {
                Text(titles[agent] ?? AgentColors.label(for: agent))
                    .font(.body)
                    .foregroundStyle(isOn ? Color.primary : Color.secondary)
                    .lineLimit(typeSize.isAccessibilitySize ? 2 : 1)
                    .minimumScaleFactor(0.6)
                if let plan = plans[agent] {
                    Text(plan)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.6)
                }
            }
            Spacer(minLength: 8)
            Toggle("", isOn: Binding(
                get: { isOn },
                set: { newValue in
                    if newValue { hidden.remove(agent) } else { hidden.insert(agent) }
                    commit()
                }
            ))
            .labelsHidden()
            // 至少留一个，否则小组件会变空。
            .disabled(isOn && visibleCount <= 1)
        }
        .accessibilityElement(children: .combine)
    }

    private func move(from source: IndexSet, to destination: Int) {
        agents.move(fromOffsets: source, toOffset: destination)
        commit()
    }

    private func load() {
        let board = UsageQuotaBoard.build(
            report: report,
            now: AgentSummary.quotaReference(report: report, now: Date(), isSnapshot: isSampleMode)
        )
        var names: [String: String] = [:]
        var planLabels: [String: String] = [:]
        for card in board.cards {
            names[card.agent] = card.title
            if let badge = card.planBadge { planLabels[card.agent] = badge }
        }
        titles = names
        plans = planLabels
        agents = WidgetAgentLayout.editableList(board.cards.map(\.agent))
        hidden = WidgetAgentLayout.hidden.intersection(agents)
    }

    private func commit(save: Bool = true) {
        if save {
            WidgetAgentLayout.order = agents
            WidgetAgentLayout.hidden = hidden
        }
        #if canImport(WidgetKit)
        WidgetCenter.shared.reloadAllTimelines()
        #endif
    }
}
