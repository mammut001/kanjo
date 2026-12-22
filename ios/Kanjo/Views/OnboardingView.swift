import KanjoCore
import SwiftUI
import UIKit

/// 四屏引导的前三屏：intro → sendToMac → waiting。
/// 连接成功后由 RootView 切换到下方的 `ConnectedView`。
struct OnboardingView: View {
    var store: SnapshotStore
    @Binding var step: OnboardingStep
    var isSignedOut: Bool
    var accountCode: String?
    /// 老用户曾完成过引导、后来快照又为空时直接停在 `.waiting`，不让退回 `.intro`。
    var isReturningUser: Bool = false
    /// Debug 预览模式：不访问 iCloud，也不写入持久化。
    var isDebugPreview: Bool = false
    var onAppearStep: (OnboardingStep) -> Void = { _ in }
    var onStepChange: (OnboardingStep) -> Void = { _ in }

    private enum CheckFeedback {
        case nothingYet
        case failed
    }

    @State private var copiedLink = false
    @State private var copyResetTask: Task<Void, Never>?
    @State private var checkTask: Task<Void, Never>?
    @State private var isCheckingNow = false
    @State private var checkFeedback: CheckFeedback?
    @State private var movingForward = true

    @ScaledMetric(relativeTo: .caption) private var stepCircleSize: CGFloat = 22
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    private let contentMaxWidth: CGFloat = 520

    private var showsBackButton: Bool {
        !isReturningUser && step != .intro
    }

    private var stepTransition: AnyTransition {
        if reduceMotion {
            return .opacity
        }
        return .asymmetric(
            insertion: .move(edge: movingForward ? .trailing : .leading).combined(with: .opacity),
            removal: .move(edge: movingForward ? .leading : .trailing).combined(with: .opacity)
        )
    }

    var body: some View {
        ScrollView {
            VStack(spacing: 20) {
                headerBar

                stepContent
                    .id(step)
                    .transition(stepTransition)

                if dynamicTypeSize.isAccessibilitySize {
                    actionBar
                        .padding(.top, 8)
                }
            }
            .frame(maxWidth: contentMaxWidth)
            .padding(.horizontal, 20)
            .padding(.top, 12)
            .padding(.bottom, 24)
            .frame(maxWidth: .infinity)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .safeAreaInset(edge: .bottom, spacing: 0) {
            if !dynamicTypeSize.isAccessibilitySize {
                pinnedActionBar
            }
        }
        // 记录实际展示的步骤，包括登录 iCloud 后步骤发生变化的情况。
        .onChange(of: step, initial: true) { _, shownStep in
            onAppearStep(shownStep)
        }
    }

    // MARK: - Header (Back + 3-dot progress)

    @ViewBuilder
    private var headerBar: some View {
        if !isReturningUser {
            if dynamicTypeSize.isAccessibilitySize {
                VStack(alignment: .leading, spacing: 8) {
                    if showsBackButton {
                        backButton
                    }
                    progressDots
                        .frame(maxWidth: .infinity, alignment: .center)
                }
            } else {
                ZStack {
                    progressDots
                    HStack {
                        if showsBackButton {
                            backButton
                        }
                        Spacer(minLength: 0)
                    }
                }
                .frame(minHeight: 44)
            }
        }
    }

    private var backButton: some View {
        Button {
            if let prev = step.previous {
                navigate(to: prev)
            }
        } label: {
            HStack(spacing: 4) {
                Image(systemName: "chevron.backward")
                    .font(.body.weight(.semibold))
                Text(L10n.tr("ios.onboarding.back"))
                    .font(.body)
            }
            .foregroundStyle(Color.accentColor)
            .frame(minHeight: 44)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(L10n.tr("ios.onboarding.back"))
    }

    private var progressDots: some View {
        HStack(spacing: 6) {
            ForEach(OnboardingStep.allCases) { item in
                let isCurrent = item == step
                Capsule()
                    .fill(isCurrent ? Color.accentColor : Color.primary.opacity(0.18))
                    .frame(width: isCurrent ? 20 : 7, height: 7)
            }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(L10n.tr("ios.onboarding.progress", step.stepNumber, OnboardingStep.allCases.count))
    }

    // MARK: - Step content

    @ViewBuilder
    private var stepContent: some View {
        switch step {
        case .intro:
            introContent
        case .sendToMac:
            sendToMacContent
        case .waiting:
            waitingContent
        }
    }

    private var introContent: some View {
        VStack(spacing: 20) {
            OnboardingTreemapPreview()
                .padding(.top, 8)

            VStack(spacing: 10) {
                Text(L10n.tr("ios.onboarding.intro.title"))
                    .font(.title2.weight(.bold))
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)

                Text(L10n.tr("ios.onboarding.intro.body"))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var sendToMacContent: some View {
        VStack(spacing: 20) {
            KanjoAvatarIcon(size: 56)
                .accessibilityHidden(true)
                .padding(.top, 4)

            VStack(spacing: 10) {
                Text(L10n.tr("ios.onboarding.mac.title"))
                    .font(.title2.weight(.bold))
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)

                Text(L10n.tr("ios.onboarding.mac.body"))
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
            }

            VStack(alignment: .leading, spacing: 14) {
                sendToMacButton(isPrimary: true)
                Divider()
                downloadAddressRow
            }
            .padding(16)
            .kanjoCard()

            Text(L10n.tr("ios.empty.windows_note"))
                .font(.footnote)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var waitingContent: some View {
        VStack(spacing: 20) {
            KanjoAvatarIcon(size: 56)
                .accessibilityHidden(true)
                .padding(.top, 4)

            Text(L10n.tr("ios.onboarding.waiting.title"))
                .font(.title2.weight(.bold))
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)

            if isSignedOut {
                VStack(alignment: .leading, spacing: 8) {
                    HStack(alignment: .top, spacing: 10) {
                        Image(systemName: "icloud.slash")
                            .font(.headline)
                            .foregroundStyle(IOSPalette.quotaWarn)
                            .accessibilityHidden(true)
                        Text(L10n.tr("ios.empty.signed_out.title"))
                            .font(.headline)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                    Text(L10n.tr("ios.empty.signed_out.body"))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(16)
                .kanjoCard()
            }

            VStack(alignment: .leading, spacing: 14) {
                setupStepRow(number: "1", text: L10n.tr("ios.onboarding.waiting.step1"))
                setupStepRow(number: "2", text: L10n.tr("ios.empty.step3"))

                if let code = accountCode, !code.isEmpty {
                    Divider()
                    Text(L10n.tr("ios.empty.account", code))
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            }
            .padding(16)
            .kanjoCard()

            if !isSignedOut {
                VStack(spacing: 8) {
                    HStack(spacing: 8) {
                        ProgressView()
                            .controlSize(.small)
                        Text(L10n.tr("ios.empty.waiting"))
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.leading)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    if let checkFeedback {
                        Text(L10n.tr(checkFeedback == .nothingYet
                            ? "ios.onboarding.waiting.nothing_yet"
                            : "ios.onboarding.waiting.check_failed"))
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
        }
    }

    // MARK: - Action bars

    private var pinnedActionBar: some View {
        VStack(spacing: 0) {
            Divider()
            actionBar
                .frame(maxWidth: contentMaxWidth)
                .padding(.horizontal, 20)
                .padding(.top, 12)
                .padding(.bottom, 12)
                .frame(maxWidth: .infinity)
        }
        .background(Color(uiColor: .systemGroupedBackground))
    }

    @ViewBuilder
    private var actionBar: some View {
        switch step {
        case .intro:
            VStack(spacing: 10) {
                primaryButton(title: L10n.tr("ios.onboarding.intro.cta")) {
                    navigate(to: .sendToMac)
                }
                sampleButton
            }
        case .sendToMac:
            primaryButton(title: L10n.tr("ios.onboarding.mac.continue")) {
                navigate(to: .waiting)
            }
        case .waiting:
            VStack(spacing: 10) {
                if isSignedOut, let settingsURL = URL(string: UIApplication.openSettingsURLString) {
                    Link(destination: settingsURL) {
                        Text(L10n.tr("ios.empty.signed_out.open_settings"))
                            .font(.body.weight(.semibold))
                            .multilineTextAlignment(.center)
                            .frame(maxWidth: .infinity, minHeight: 44)
                            .padding(.horizontal, 12)
                            .padding(.vertical, 8)
                            .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                            .foregroundStyle(.white)
                    }
                    checkNowButton(isPrimary: false)
                } else {
                    checkNowButton(isPrimary: true)
                }
                sampleButton
            }
        }
    }

    private func primaryButton(title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.body.weight(.semibold))
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity, minHeight: 44)
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                .foregroundStyle(.white)
        }
        .buttonStyle(.plain)
    }

    private func checkNowButton(isPrimary: Bool) -> some View {
        Button {
            checkNow()
        } label: {
            HStack(spacing: 8) {
                if isCheckingNow {
                    ProgressView()
                        .controlSize(.small)
                        .tint(isPrimary ? .white : .primary)
                }
                Text(L10n.tr(isCheckingNow ? "ios.onboarding.waiting.checking" : "ios.onboarding.waiting.check_now"))
                    .font(isPrimary ? .body.weight(.semibold) : .body.weight(.medium))
                    .multilineTextAlignment(.center)
            }
            .frame(maxWidth: .infinity, minHeight: 44)
            .padding(.horizontal, 12)
            .padding(.vertical, 8)
            .background(
                isPrimary ? Color.accentColor : Color(uiColor: .tertiarySystemFill),
                in: RoundedRectangle(cornerRadius: 12, style: .continuous)
            )
            .foregroundStyle(isPrimary ? Color.white : Color.primary)
            .opacity(isCheckingNow ? 0.8 : 1)
        }
        .buttonStyle(.plain)
        .disabled(isCheckingNow)
    }

    private var sampleButton: some View {
        Button {
            Task { await store.loadSample() }
        } label: {
            Text(L10n.tr("ios.empty.try_sample"))
                .font(.body.weight(.medium))
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity, minHeight: 44)
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .background(Color(uiColor: .tertiarySystemFill), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                .foregroundStyle(.primary)
        }
        .buttonStyle(.plain)
    }

    // MARK: - Helpers moved from RootView

    private func sendToMacButton(isPrimary: Bool) -> some View {
        SendToMacShareLink {
            Label(L10n.tr("ios.empty.send_to_mac"), systemImage: "square.and.arrow.up")
                .font(isPrimary ? .body.weight(.semibold) : .body.weight(.medium))
                .frame(maxWidth: .infinity, minHeight: 44)
                .padding(.horizontal, 12)
                .padding(.vertical, 6)
                .background(
                    isPrimary ? Color.accentColor : Color(uiColor: .tertiarySystemFill),
                    in: RoundedRectangle(cornerRadius: 12, style: .continuous)
                )
                .foregroundStyle(isPrimary ? Color.white : Color.accentColor)
        }
        .buttonStyle(.plain)
    }

    private var downloadAddressRow: some View {
        ViewThatFits(in: .horizontal) {
            HStack(spacing: 8) {
                Text(KanjoLinks.desktopDownloadDisplay)
                    .font(.footnote.monospaced())
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
                    .fixedSize(horizontal: true, vertical: false)
                Spacer(minLength: 4)
                copyDownloadButton
                    .fixedSize(horizontal: true, vertical: false)
            }

            VStack(alignment: .leading, spacing: 6) {
                Text(KanjoLinks.desktopDownloadDisplay)
                    .font(.footnote.monospaced())
                    .foregroundStyle(.secondary)
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                copyDownloadButton
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var copyDownloadButton: some View {
        Button {
            copyDownloadLink()
        } label: {
            HStack(spacing: 4) {
                Image(systemName: copiedLink ? "checkmark" : "doc.on.doc")
                Text(L10n.tr(copiedLink ? "menu.copied" : "ios.empty.copy_link"))
            }
            .font(.caption.weight(.medium))
            .foregroundStyle(copiedLink ? IOSPalette.good : Color.accentColor)
            .padding(.horizontal, 12)
            .padding(.vertical, 6)
            .frame(minHeight: 44)
            .background(Color(uiColor: .tertiarySystemFill), in: Capsule())
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(L10n.tr(copiedLink ? "menu.copied" : "ios.empty.copy_link"))
    }

    private func setupStepRow(number: String, text: String) -> some View {
        HStack(alignment: .top, spacing: 12) {
            Text(number)
                .font(.caption.weight(.bold))
                .foregroundStyle(.white)
                .frame(width: stepCircleSize, height: stepCircleSize)
                .background(Circle().fill(Color.accentColor))
                .accessibilityHidden(true)
            Text(text)
                .font(.subheadline)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    // MARK: - Actions

    private func navigate(to destination: OnboardingStep) {
        movingForward = destination.rawValue >= step.rawValue
        checkFeedback = nil
        withAnimation(reduceMotion ? nil : .snappy(duration: 0.25)) {
            step = destination
        }
        onStepChange(destination)
    }

    private func copyDownloadLink() {
        UIPasteboard.general.string = KanjoLinks.desktopDownload.absoluteString
        copiedLink = true
        copyResetTask?.cancel()
        copyResetTask = Task {
            try? await Task.sleep(for: .seconds(2))
            guard !Task.isCancelled else { return }
            copiedLink = false
        }
    }

    private func checkNow() {
        guard !isCheckingNow else { return }
        isCheckingNow = true
        checkFeedback = nil
        checkTask?.cancel()
        checkTask = Task {
            if isDebugPreview {
                try? await Task.sleep(for: .milliseconds(350))
                guard !Task.isCancelled else { return }
                isCheckingNow = false
                checkFeedback = .nothingYet
                return
            }
            let outcome = await store.checkForUpdates(force: true)
            guard !Task.isCancelled else { return }
            isCheckingNow = false
            switch outcome {
            case .updated:
                checkFeedback = nil
            case .noSnapshot:
                if case .empty = store.state {
                    checkFeedback = .nothingYet
                }
            case .failed, .rateLimited:
                checkFeedback = .failed
            }
        }
    }
}

/// 首次连接成功后的确认页：展示设备名、总花费和更新时间。
struct ConnectedView: View {
    let report: UsageReport
    var deviceName: String?
    var onContinue: () -> Void

    @ScaledMetric(relativeTo: .largeTitle) private var iconSize: CGFloat = 60
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize

    private let contentMaxWidth: CGFloat = 520

    var body: some View {
        ScrollView {
            VStack(spacing: 22) {
                Image(systemName: "checkmark.circle.fill")
                    .font(.system(size: iconSize))
                    .foregroundStyle(IOSPalette.good)
                    .accessibilityHidden(true)
                    .padding(.top, 24)

                VStack(spacing: 8) {
                    Text(L10n.tr("ios.onboarding.connected.title"))
                        .font(.title.weight(.bold))
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)

                    if let deviceName, !deviceName.isEmpty {
                        Text(L10n.tr("ios.onboarding.connected.from_device", deviceName))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                            .multilineTextAlignment(.center)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }

                VStack(spacing: 12) {
                    VStack(spacing: 4) {
                        Text(L10n.tr("overview.total_cost"))
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                        Text(Fmt.money(report.totals.cost, currency: report.currency))
                            .font(.system(.largeTitle, design: .rounded).weight(.bold))
                            .monospacedDigit()
                            .lineLimit(1)
                            .minimumScaleFactor(0.6)
                    }

                    Divider()

                    Text(L10n.tr("ios.updated", Fmt.timestamp(report.generatedAt)))
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .multilineTextAlignment(.center)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity)
                .padding(20)
                .kanjoCard()

                if dynamicTypeSize.isAccessibilitySize {
                    continueButton
                        .padding(.top, 8)
                }
            }
            .frame(maxWidth: contentMaxWidth)
            .padding(.horizontal, 20)
            .padding(.top, 12)
            .padding(.bottom, 24)
            .frame(maxWidth: .infinity)
        }
        .background(Color(uiColor: .systemGroupedBackground))
        .safeAreaInset(edge: .bottom, spacing: 0) {
            if !dynamicTypeSize.isAccessibilitySize {
                VStack(spacing: 0) {
                    Divider()
                    continueButton
                        .frame(maxWidth: contentMaxWidth)
                        .padding(.horizontal, 20)
                        .padding(.top, 12)
                        .padding(.bottom, 12)
                        .frame(maxWidth: .infinity)
                }
                .background(Color(uiColor: .systemGroupedBackground))
            }
        }
    }

    private var continueButton: some View {
        Button(action: onContinue) {
            Text(L10n.tr("ios.onboarding.connected.cta"))
                .font(.body.weight(.semibold))
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity, minHeight: 44)
                .padding(.horizontal, 12)
                .padding(.vertical, 8)
                .background(Color.accentColor, in: RoundedRectangle(cornerRadius: 12, style: .continuous))
                .foregroundStyle(.white)
        }
        .buttonStyle(.plain)
    }
}

/// Intro 页的装饰性迷你 treemap：6 块虚构项目，复用 `Treemap.layout` 和 `IOSPalette.agent`。
private struct OnboardingTreemapPreview: View {
    private struct DemoTile: Identifiable {
        let id: String
        let name: String
        let cost: Double
        let agent: String
    }

    private static let items: [DemoTile] = [
        DemoTile(id: "shop-api", name: "shop-api", cost: 48, agent: "claude"),
        DemoTile(id: "mobile-app", name: "mobile-app", cost: 31, agent: "codex"),
        DemoTile(id: "docs-site", name: "docs-site", cost: 18, agent: "antigravity"),
        DemoTile(id: "cli-tool", name: "cli-tool", cost: 11, agent: "copilot"),
        DemoTile(id: "analytics", name: "analytics", cost: 8, agent: "grok"),
        DemoTile(id: "infra", name: "infra", cost: 5, agent: "opencode"),
    ]

    private static let gap: CGFloat = 4
    private static let byID = Dictionary(uniqueKeysWithValues: items.map { ($0.id, $0) })

    var body: some View {
        GeometryReader { geo in
            let half = Self.gap / 2
            let bounds = CGRect(origin: .zero, size: geo.size).insetBy(dx: -half, dy: -half)
            let laidOut = Treemap.layout(Self.items.map { (id: $0.id, value: $0.cost) }, in: bounds)
            ZStack(alignment: .topLeading) {
                ForEach(laidOut, id: \.id) { cell in
                    let rect = cell.rect.insetBy(dx: half, dy: half)
                    if rect.width > 1, rect.height > 1, let tile = Self.byID[cell.id] {
                        let shape = RoundedRectangle(cornerRadius: 10, style: .continuous)
                        ZStack(alignment: .topLeading) {
                            shape.fill(IOSPalette.agent(tile.agent))
                            if rect.width >= 58, rect.height >= 34 {
                                Text(tile.name)
                                    .font(.caption2.weight(.semibold))
                                    .foregroundStyle(IOSPalette.ink(onAgent: tile.agent))
                                    .lineLimit(1)
                                    .minimumScaleFactor(0.75)
                                    .padding(.horizontal, 8)
                                    .padding(.vertical, 6)
                            }
                        }
                        .frame(width: rect.width, height: rect.height)
                        .clipShape(shape)
                        .position(x: rect.midX, y: rect.midY)
                    }
                }
            }
            .frame(width: geo.size.width, height: geo.size.height, alignment: .topLeading)
        }
        .frame(height: 164)
        .padding(8)
        .kanjoCard()
        .accessibilityHidden(true)
    }
}
