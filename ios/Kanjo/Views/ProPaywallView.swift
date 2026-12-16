import KanjoCore
import StoreKit
import SwiftUI

/// Kanjo Pro 付费墙。一次性内购，只走 Apple 的应用内购买。
/// 视觉沿用 App 里的卡片语言（`kanjoCard`、`IOSPalette`、Claude 橙强调色）。
struct ProPaywallView: View {
    var pro: ProStore = .shared
    @Environment(\.dismiss) private var dismiss

    private var accent: Color { IOSPalette.agent("claude") }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 16) {
                    hero
                    if pro.isPro {
                        unlockedCard
                    } else {
                        benefitsCard
                        if pro.ownsProOutsideSampleMode {
                            statusLine(L10n.tr("ios.pro.sample_owned"), symbol: "checkmark.seal", tint: .secondary)
                                .padding(14)
                                .kanjoCard()
                        } else {
                            purchaseSection
                        }
                    }
                    restoreSection
                    legalLinks
                }
                .padding(.horizontal, 16)
                .padding(.top, 8)
                .padding(.bottom, 28)
            }
            .background(Color(uiColor: .systemGroupedBackground))
            .navigationTitle("")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Button(L10n.tr("common.done")) { dismiss() }
                        .fontWeight(.semibold)
                        .accessibilityIdentifier("pro.close")
                }
            }
        }
        .accessibilityIdentifier("pro.paywall")
        .task {
            if case .unavailable = pro.productState { await pro.loadProduct() }
        }
    }

    // MARK: - 头部

    private var hero: some View {
        VStack(spacing: 10) {
            KanjoAvatarIcon(size: 64)
            Text(L10n.tr("ios.pro.title"))
                .font(.title.weight(.bold))
            Text(L10n.tr("ios.pro.subtitle"))
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
        .padding(.top, 4)
    }

    // MARK: - 权益

    private var benefitsCard: some View {
        VStack(alignment: .leading, spacing: 0) {
            benefit("widget.small", "ios.pro.benefit.widgets.title", "ios.pro.benefit.widgets.detail")
            Divider().padding(.leading, 52)
            benefit("list.number", "ios.pro.benefit.order.title", "ios.pro.benefit.order.detail")
            Divider().padding(.leading, 52)
            benefit("square.and.arrow.up", "ios.pro.benefit.share.title", "ios.pro.benefit.share.detail")
            Divider().padding(.leading, 52)
            benefit("calendar", "ios.pro.benefit.ranges.title", "ios.pro.benefit.ranges.detail")
            Text(L10n.tr("ios.pro.free_note"))
                .font(.footnote)
                .foregroundStyle(.secondary)
                .padding(.horizontal, 14)
                .padding(.vertical, 12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Color.primary.opacity(0.04))
        }
        .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
        .kanjoCard()
    }

    private func benefit(_ symbol: String, _ titleKey: String, _ detailKey: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Image(systemName: symbol)
                .font(.body.weight(.semibold))
                .foregroundStyle(accent)
                .frame(width: 28, height: 28)
                .accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(L10n.tr(titleKey))
                    .font(.subheadline.weight(.semibold))
                Text(L10n.tr(detailKey))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .accessibilityElement(children: .combine)
    }

    // MARK: - 购买

    @ViewBuilder
    private var purchaseSection: some View {
        VStack(spacing: 10) {
            switch pro.productState {
            case .loading:
                buyButton(title: L10n.tr("ios.pro.price_loading"), busy: true, enabled: false) {}
            case .unavailable:
                Text(L10n.tr("ios.pro.price_unavailable"))
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                Button {
                    Task { await pro.loadProduct() }
                } label: {
                    Text(L10n.tr("common.retry"))
                        .font(.body.weight(.medium))
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 14)
                        .background(Color(uiColor: .tertiarySystemFill), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                        .foregroundStyle(.primary)
                }
                .buttonStyle(.plain)
            case .ready(let product):
                buyButton(
                    title: L10n.tr("ios.pro.buy", product.displayPrice),
                    busy: pro.purchaseState == .purchasing,
                    enabled: pro.purchaseState != .purchasing && !pro.isRestoring
                ) {
                    Task { await pro.purchase() }
                }
            }

            switch pro.purchaseState {
            case .pending:
                statusLine(L10n.tr("ios.pro.pending"), symbol: "clock", tint: .secondary)
            case .failed(let message):
                statusLine(message, symbol: "exclamationmark.triangle", tint: IOSPalette.quotaWarn)
            case .idle, .purchasing:
                EmptyView()
            }

            Text(L10n.tr("ios.pro.one_time"))
                .font(.caption)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
    }

    private func buyButton(title: String, busy: Bool, enabled: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 8) {
                if busy {
                    ProgressView().tint(.white)
                }
                Text(title)
                    .font(.body.weight(.semibold))
            }
            .frame(maxWidth: .infinity)
            .padding(.vertical, 15)
            .background(accent.opacity(enabled ? 1 : 0.55), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
            .foregroundStyle(.white)
        }
        .buttonStyle(.plain)
        .disabled(!enabled)
        .accessibilityIdentifier("pro.buy")
    }

    private func statusLine(_ text: String, symbol: String, tint: Color) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Image(systemName: symbol)
            Text(text).fixedSize(horizontal: false, vertical: true)
        }
        .font(.footnote)
        .foregroundStyle(tint)
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityElement(children: .combine)
    }

    // MARK: - 已解锁

    private var unlockedCard: some View {
        VStack(spacing: 8) {
            Image(systemName: "checkmark.seal.fill")
                .font(.system(size: 34))
                .foregroundStyle(IOSPalette.good)
                .accessibilityHidden(true)
            Text(L10n.tr("ios.pro.unlocked.title"))
                .font(.headline)
            Text(unlockedDetail)
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .padding(18)
        .frame(maxWidth: .infinity)
        .kanjoCard()
        .accessibilityElement(children: .combine)
        .accessibilityIdentifier("pro.unlocked")
    }

    private var unlockedDetail: String {
        switch pro.source {
        case .purchase: return L10n.tr("ios.pro.unlocked.purchase")
        case .grandfathered: return L10n.tr("ios.pro.unlocked.grandfathered")
        case nil: return L10n.tr("ios.pro.unlocked.generic")
        }
    }

    // MARK: - 恢复与链接

    private var restoreSection: some View {
        VStack(spacing: 6) {
            Button {
                Task { await pro.restore() }
            } label: {
                HStack(spacing: 6) {
                    if pro.isRestoring { ProgressView() }
                    Text(L10n.tr(pro.isRestoring ? "ios.pro.restoring" : "ios.pro.restore"))
                        .font(.subheadline.weight(.medium))
                }
                .frame(minHeight: 36)
                .padding(.horizontal, 12)
            }
            .disabled(pro.isRestoring || pro.purchaseState == .purchasing)
            .accessibilityIdentifier("pro.restore")
            if let message = pro.restoreMessage {
                Text(message)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
        }
    }

    private var legalLinks: some View {
        HStack(spacing: 18) {
            Link(L10n.tr("ios.pro.privacy"), destination: ProEntitlement.privacyPolicyURL)
            Link(L10n.tr("ios.pro.terms"), destination: ProEntitlement.termsURL)
        }
        .font(.footnote)
        .foregroundStyle(.secondary)
    }
}
