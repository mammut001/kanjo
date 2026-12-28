import KanjoCore
import SwiftUI
import WidgetKit

/// W6 用量（主屏中号）的视图：左边今天的花费、token、credits，右边最多 3 个 agent 的额度。
/// 小组件定义在 KanjoWidgetBundle.swift；视图单独放这个文件，Debug 版 App 的小组件画廊也编译它。
struct UsageWidgetView: View {
    let entry: KanjoWidgetEntry

    /// 右侧最多放几个 agent 的额度。
    static let maxAgents = 3

    var body: some View {
        Group {
            if let snapshot = entry.snapshot {
                content(snapshot: snapshot)
            } else {
                WidgetEmptySyncView()
            }
        }
        .widgetURL(WidgetSnapshotCache.overviewDeepLink)
        .fontDesign(.monospaced)
        .widgetTextSizeLimit()
        .containerBackground(for: .widget) {
            IOSPalette.widgetPaper
        }
    }

    private func content(snapshot: WidgetSnapshot) -> some View {
        let now = entry.date
        let stale = snapshot.isStale(now: now)
        let agents = Array(snapshot.arrangedQuotaAgents(now: now).prefix(Self.maxAgents))
        return HStack(alignment: .top, spacing: 14) {
            todayColumn(snapshot: snapshot, now: now, stale: stale)
                .frame(maxWidth: .infinity, alignment: .leading)
            Divider()
            quotaColumn(snapshot: snapshot, agents: agents, now: now, stale: stale)
                .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func todayColumn(snapshot: WidgetSnapshot, now: Date, stale: Bool) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            Text(L10n.tr("ios.widget.today_title"))
                .font(.caption.weight(.semibold))
                .foregroundStyle(.secondary)
            Spacer(minLength: 2)
            Text(WidgetFormatting.todayAmountText(snapshot: snapshot, now: now))
                .font(.system(size: 28, weight: .semibold, design: .monospaced))
                .monospacedDigit()
                .lineLimit(1)
                .minimumScaleFactor(0.55)
                .foregroundStyle(stale ? .secondary : .primary)
            // 旧缓存没有 token 数时是 0，不显示「0 token」。
            if let tokens = snapshot.todayTokens(now: now), tokens > 0 {
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(tokens)))
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .lineLimit(1)
            }
            if let credits = snapshot.todayCredits(now: now), credits > 0 {
                Text(L10n.tr("overview.credits_count", Fmt.credits(credits)))
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .lineLimit(1)
            }
            Spacer(minLength: 2)
            Text(footerText(snapshot: snapshot, now: now))
                .font(.caption2)
                .foregroundStyle(.tertiary)
                .lineLimit(1)
                .minimumScaleFactor(0.75)
        }
    }

    @ViewBuilder
    private func quotaColumn(snapshot: WidgetSnapshot, agents: [String], now: Date, stale: Bool) -> some View {
        if agents.isEmpty {
            Text(L10n.tr("ios.widget.no_quota"))
                .font(.caption2)
                .foregroundStyle(.secondary)
                .frame(maxHeight: .infinity, alignment: .center)
        } else {
            VStack(alignment: .leading, spacing: agents.count > 2 ? 9 : 14) {
                ForEach(agents, id: \.self) { agent in
                    agentQuota(snapshot: snapshot, agent: agent, now: now, stale: stale)
                }
                Spacer(minLength: 0)
            }
        }
    }

    /// 每个 agent 只放一条：优先周窗口，没有再用 5 小时窗口。
    private func agentQuota(snapshot: WidgetSnapshot, agent: String, now: Date, stale: Bool) -> some View {
        let bar = snapshot.weeklyQuotaBar(for: agent, now: now) ?? snapshot.fiveHourQuotaBar(for: agent, now: now)
        return VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 5) {
                BrandMarkView(id: agent, size: 12)
                Text(WidgetSnapshot.shortAgentLabel(for: agent))
                    .font(.caption2.weight(.semibold))
                    .lineLimit(1)
                    .layoutPriority(1)
                Spacer(minLength: 4)
                // 重置倒计时放在名称同一行右侧（「4d 6h」），比具体时刻短，三个 agent 的名字都放得下。
                if let bar, !bar.isReset, let resetsAt = bar.resetsAt, resetsAt > now {
                    Text(SubscriptionValue.relative(from: now, to: resetsAt, language: nil))
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .lineLimit(1)
                        .minimumScaleFactor(0.7)
                }
            }
            if let bar {
                WidgetQuotaBarItemView(bar: bar, agent: agent, isStale: stale, compact: true, showsReset: false)
            } else {
                Text(L10n.tr("ios.widget.no_quota"))
                    .font(.caption2)
                    .foregroundStyle(.secondary)
            }
        }
    }

    /// 「10:42 更新 · MacBook Pro」；过期时是「3 小时前」；示例模式是「示例」。
    private func footerText(snapshot: WidgetSnapshot, now: Date) -> String {
        let status = WidgetFormatting.statusText(snapshot: snapshot, now: now)
        guard !WidgetSnapshotCache.isSampleMode,
              let device = snapshot.deviceName, !device.isEmpty else { return status }
        return status.isEmpty ? device : "\(status) · \(device)"
    }
}
