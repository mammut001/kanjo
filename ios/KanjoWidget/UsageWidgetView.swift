import KanjoCore
import SwiftUI
import WidgetKit

/// W6 用量（主屏中号）的视图：上面是今天的花费、token、credits，下面最多 3 格水，每格是一个 agent 剩余的额度。
/// 小组件定义在 KanjoWidgetBundle.swift；视图单独放这个文件，Debug 版 App 的小组件画廊也编译它。
struct UsageWidgetView: View {
    let entry: KanjoWidgetEntry

    /// 最多放几个 agent 的额度。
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
        .fontDesign(.rounded)
        .widgetTextSizeLimit()
        .containerBackground(for: .widget) {
            KanjoWidgetBackground(kind: .board, family: .systemMedium, entry: entry)
        }
    }

    private func content(snapshot: WidgetSnapshot) -> some View {
        let now = entry.date
        let stale = snapshot.isStale(now: now)
        let agents = Array(snapshot.arrangedQuotaAgents(now: now).prefix(Self.maxAgents))
        return VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 6) {
                Text(L10n.tr("ios.widget.today_title"))
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                Text(footerText(snapshot: snapshot, now: now))
                    .font(.caption2)
                    .foregroundStyle(.tertiary)
                    .monospacedDigit()
                    .minimumScaleFactor(0.75)
            }
            .lineLimit(1)
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(WidgetFormatting.todayAmountText(snapshot: snapshot, now: now))
                    .font(.system(size: 24, weight: .bold))
                    .foregroundStyle(stale ? .secondary : .primary)
                    .minimumScaleFactor(0.6)
                    .layoutPriority(1)
                Text(details(snapshot: snapshot, now: now))
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .minimumScaleFactor(0.7)
            }
            .monospacedDigit()
            .lineLimit(1)
            if agents.isEmpty {
                Text(L10n.tr("ios.widget.no_quota"))
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .frame(maxHeight: .infinity, alignment: .center)
            } else {
                HStack(spacing: 8) {
                    ForEach(agents, id: \.self) { agent in
                        // 每个 agent 只放一格：优先周窗口，没有再用 5 小时窗口。
                        WidgetQuotaTank(
                            agent: agent,
                            bar: snapshot.weeklyQuotaBar(for: agent, now: now)
                                ?? snapshot.fiveHourQuotaBar(for: agent, now: now),
                            now: now,
                            isStale: stale
                        )
                    }
                }
            }
        }
    }

    /// 「7.1M token · 12 credits」。旧缓存没有 token 数时是 0，不显示「0 token」。
    private func details(snapshot: WidgetSnapshot, now: Date) -> String {
        var parts: [String] = []
        if let tokens = snapshot.todayTokens(now: now), tokens > 0 {
            parts.append(L10n.tr("overview.tokens_count", Fmt.tokens(tokens)))
        }
        if let credits = snapshot.todayCredits(now: now), credits > 0 {
            parts.append(L10n.tr("overview.credits_count", Fmt.credits(credits)))
        }
        return parts.joined(separator: " · ")
    }

    /// 「10:42 更新 · MacBook Pro」；过期时是「3 小时前」；示例模式是「示例」。
    private func footerText(snapshot: WidgetSnapshot, now: Date) -> String {
        let status = WidgetFormatting.statusText(snapshot: snapshot, now: now)
        guard !WidgetSnapshotCache.isSampleMode,
              let device = snapshot.deviceName, !device.isEmpty else { return status }
        return status.isEmpty ? device : "\(status) · \(device)"
    }
}
