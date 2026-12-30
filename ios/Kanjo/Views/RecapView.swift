import KanjoCore
import StoreKit
import SwiftUI
import UIKit

/// 年度账单：选时间段、样式和项目，预览后走系统分享。
struct RecapView: View {
    let report: UsageReport
    var isSample = false

    private enum Period: Hashable {
        case year(Int)
        case custom
    }

    // 新的键：以前选过的样式不带过来，换新外观后先看到海水样式。
    @AppStorage("ios.recap.style.tide", store: AppDefaults.store) private var styleRaw = RecapStyle.sea.rawValue
    @AppStorage("ios.recap.mask", store: AppDefaults.store) private var maskNames = false
    /// nil = 还没改过勾选，默认沿用总览里隐藏的项目。
    @AppStorage("ios.recap.excluded", store: AppDefaults.store) private var excludedRaw: String?
    @AppStorage("ios.recap.unattributed", store: AppDefaults.store) private var includeUnattributed = true
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @State private var period: Period?
    @State private var customFrom = Date()
    @State private var customTo = Date()
    @State private var shareItem: ShareItem?
    @Environment(\.requestReview) private var requestReview

    private var style: RecapStyle { RecapStyle(rawValue: styleRaw) ?? .sea }

    private var excluded: Set<String> { ProjectPrefs.parse(excludedRaw ?? hiddenRaw) }

    private var today: String { Self.dayString(Date(), timezone: RangeEngine.timezone(of: report)) }

    /// 快照里出现过用量的年份，新的在前。
    private var years: [Int] {
        var days = report.projects.flatMap { $0.byDay.map(\.day) }
        for bucket in [report.buckets.unattributed, report.buckets.excluded] {
            days += (bucket.byModelByDay ?? []).map(\.day)
        }
        let found = Set(days.compactMap { Int($0.prefix(4)) })
        let current = Int(today.prefix(4)) ?? 0
        return found.isEmpty ? [current] : found.sorted(by: >)
    }

    private var selectedPeriod: Period { period ?? .year(years[0]) }

    private var bounds: (from: String, to: String) {
        switch selectedPeriod {
        case .year(let year):
            return (String(format: "%04d-01-01", year), min(String(format: "%04d-12-31", year), today))
        case .custom:
            // DatePicker 用本机日历选日期，这里也按本机时区取年月日。
            return (Self.dayString(customFrom, timezone: .current), Self.dayString(customTo, timezone: .current))
        }
    }

    var body: some View {
        let range = bounds
        let recap = YearRecap.build(report: report, from: range.from, to: range.to,
                                    excluded: excluded, includeUnattributed: includeUnattributed)
        let entries = YearRecap.entries(report: report, from: range.from, to: range.to)
        let card = card(recap, from: range.from, to: range.to)
        List {
            Group {
            Section {
                if recap.tokens > 0 || recap.cost > 0 {
                    card
                        .clipShape(RoundedRectangle(cornerRadius: Tide.heroRadius, style: .continuous))
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 12)
                        .listRowInsets(EdgeInsets())
                        .listRowBackground(Color.clear)
                        .accessibilityIdentifier("recap.card")
                } else {
                    Text(L10n.tr("ios.recap.empty"))
                        .foregroundStyle(.secondary)
                }
            }
            Section {
                VStack(alignment: .leading, spacing: 10) {
                    Text(L10n.tr("ios.recap.style"))
                        .fontWeight(.semibold)
                        .accessibilityAddTraits(.isHeader)
                    ChipRow {
                        ForEach(RecapStyle.allCases) { option in
                            Button { styleRaw = option.rawValue } label: {
                                TideChip(title: option.title, isSelected: style == option, inCard: true)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                .padding(.vertical, 6)
                Picker(L10n.tr("ios.recap.period"), selection: Binding(get: { selectedPeriod }, set: { period = $0 })) {
                    ForEach(years, id: \.self) { Text(String($0)).tag(Period.year($0)) }
                    Text(L10n.tr("ios.recap.custom")).tag(Period.custom)
                }
                if selectedPeriod == .custom {
                    Group {
                        DatePicker(L10n.tr("ios.recap.from"), selection: $customFrom, in: ...customTo,
                                   displayedComponents: .date)
                        DatePicker(L10n.tr("ios.recap.to"), selection: $customTo, in: customFrom...Date(),
                                   displayedComponents: .date)
                    }
                    .environment(\.locale, L10n.dateFieldLocale)
                }
                Toggle(L10n.tr("ios.recap.mask"), isOn: $maskNames)
            }
            if !entries.isEmpty {
                Section {
                    ForEach(entries) { entry in
                        Toggle(isOn: binding(for: entry)) {
                            ValueRow {
                                Text(entry.isUnattributed ? L10n.tr("overview.unattributed") : entry.name)
                                    .fontWeight(.medium)
                                    .lineLimit(1)
                                    .truncationMode(.middle)
                            } value: {
                                Text(entry.cost > 0 ? Fmt.money(entry.cost, currency: report.currency)
                                                    : Fmt.tokens(entry.tokens))
                                    .foregroundStyle(.secondary)
                                    .monospacedDigit()
                            }
                        }
                    }
                } header: {
                    Text(L10n.tr("ios.projects"))
                        .font(.title3.bold())
                        .foregroundStyle(Tide.primary)
                        .textCase(nil)
                } footer: {
                    Text(L10n.tr("ios.recap.projects_footer"))
                }
            }
                RepositoryLink()
                    .frame(maxWidth: .infinity)
            }
            .listRowBackground(Tide.card)
        }
        .scrollContentBackground(.hidden)
        .background(Tide.canvas)
        .navigationTitle(L10n.tr("ios.recap.title"))
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    // 和用量分享图一样是 Pro 功能：可以预览，分享时未解锁弹付费墙。
                    guard ProStore.shared.gate(.shareCard) else { return }
                    shareItem = render(card).map(ShareItem.init)
                } label: {
                    Image(systemName: "square.and.arrow.up")
                }
                .disabled(recap.tokens == 0 && recap.cost == 0)
                .accessibilityLabel(L10n.tr("ios.recap.share"))
                .accessibilityIdentifier("recap.share")
            }
        }
        .sheet(item: $shareItem, onDismiss: { ReviewPrompt.ask(requestReview) }) { item in
            ShareSheet(items: [item.image])
        }
        .onAppear {
            guard period == nil else { return }
            let start = String(format: "%04d-01-01", years[0])
            customFrom = ReportDates.parseDay(start) ?? Date()
        }
    }

    private func card(_ recap: YearRecap, from: String, to: String) -> RecapCardView {
        let title: String
        var rangeNote: String?
        if case .year(let year) = selectedPeriod {
            title = L10n.tr("ios.recap.card_title", String(year))
        } else {
            title = L10n.tr("ios.recap.card_title_custom")
            rangeNote = "\(Fmt.day(from)) – \(Fmt.day(to))"
        }
        let startNote = recap.firstDay.flatMap { first in
            first > from ? L10n.tr("ios.recap.records_start", Fmt.day(first)) : nil
        }
        return RecapCardView(recap: recap, style: style, title: title, startNote: startNote, rangeNote: rangeNote,
                             maskNames: maskNames, isSample: isSample, currency: report.currency)
    }

    private func binding(for entry: YearRecap.Entry) -> Binding<Bool> {
        if entry.isUnattributed { return $includeUnattributed }
        return Binding(
            get: { !excluded.contains(entry.name) },
            set: { include in
                let raw = excludedRaw ?? hiddenRaw
                if ProjectPrefs.parse(raw).contains(entry.name) == include {
                    excludedRaw = ProjectPrefs.toggle(entry.name, in: raw)
                }
            }
        )
    }

    private func render(_ card: RecapCardView) -> UIImage? {
        let renderer = ImageRenderer(content: card)
        renderer.scale = 3
        return renderer.uiImage
    }

    private static func dayString(_ date: Date, timezone: TimeZone) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.calendar = Calendar(identifier: .gregorian)
        formatter.timeZone = timezone
        formatter.dateFormat = "yyyy-MM-dd"
        return formatter.string(from: date)
    }
}
