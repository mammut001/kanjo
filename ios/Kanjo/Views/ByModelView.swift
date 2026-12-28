import KanjoCore
import SwiftUI

struct ByModelView: View {
    let report: UsageReport
    let range: TimeRange

    private var models: [ModelCost] {
        let spec = resolvedRange(range, in: report).spec
        let filtered = RangeEngine.filtered(report, range: spec, fallbackAgentFor: OverviewView.fallbackAgent)
        return ModelAggregation.aggregate(in: filtered)
    }

    var body: some View {
        List {
            Group {
            if models.isEmpty {
                Text(L10n.tr("overview.models.no_usage_range"))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
            } else {
                Section {
                    ForEach(models) { model in
                        ModelRowView(model: model, currency: report.currency)
                            .listRowInsets(EdgeInsets())
                    }
                } header: {
                    Text(resolvedRange(range, in: report).range.longLabel)
                } footer: {
                    Text(L10n.tr("ios.updated", Fmt.timestamp(report.generatedAt)))
                }
            }
            }
            .listRowBackground(ReceiptPalette.paper)
        }
        .scrollContentBackground(.hidden)
        .background(ReceiptPalette.desk)
        .listStyle(.insetGrouped)
        .navigationTitle(L10n.tr("ios.all_models"))
        .navigationBarTitleDisplayMode(.inline)
    }
}
