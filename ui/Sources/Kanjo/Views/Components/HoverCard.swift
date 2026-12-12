import AppKit
import SwiftUI
import KanjoCore

// MARK: - 悬停卡外观与基础组件

/// 悬停卡的外观：不透明底（深色实底 / 浅色不透明底 + 材质）、细描边、柔和阴影、圆角 10。
struct HoverCardChrome: ViewModifier {
    @Environment(\.hoverCardMaxHeight) private var maxHeight
    @Environment(\.hoverCardUsesWindowShadow) private var usesWindowShadow

    init() {}
    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: 10, style: .continuous)
        let padded = content
            .padding(.horizontal, 12)
            .padding(.vertical, 10)
            .background(
                GeometryReader { geo in
                    Color.clear.preference(key: HoverCardNaturalSizeKey.self, value: geo.size)
                }
            )

        Group {
            if let maxHeight {
                ScrollView(.vertical, showsIndicators: true) {
                    padded
                }
                .frame(height: max(maxHeight, 1))
            } else {
                padded
            }
        }
        .background(
            CardSurfaceBackground(
                shape: shape,
                lightBaseColor: Color(nsColor: .windowBackgroundColor)
            )
        )
        .clipShape(shape)
        .overlay(shape.strokeBorder(Color.primary.opacity(0.10), lineWidth: 0.5))
        .shadow(
            color: .black.opacity(usesWindowShadow ? 0 : 0.18),
            radius: usesWindowShadow ? 0 : 10,
            y: usesWindowShadow ? 0 : 4
        )
    }
}

private struct HoverCardMaxHeightKey: EnvironmentKey {
    static let defaultValue: CGFloat? = nil
}

private struct HoverCardUsesWindowShadowKey: EnvironmentKey {
    static let defaultValue: Bool = false
}

extension EnvironmentValues {
    var hoverCardMaxHeight: CGFloat? {
        get { self[HoverCardMaxHeightKey.self] }
        set { self[HoverCardMaxHeightKey.self] = newValue }
    }

    var hoverCardUsesWindowShadow: Bool {
        get { self[HoverCardUsesWindowShadowKey.self] }
        set { self[HoverCardUsesWindowShadowKey.self] = newValue }
    }
}

struct HoverCardNaturalSizeKey: PreferenceKey {
    static var defaultValue: CGSize = .zero
    static func reduce(value: inout CGSize, nextValue: () -> CGSize) {
        let next = nextValue()
        if next != .zero {
            value = next
        }
    }
}

extension View {
    /// 附加悬停卡标准外观（材质、描边、阴影）。
    func hoverCard() -> some View { modifier(HoverCardChrome()) }
}

/// 悬停卡里的细进度条：浅底轨 + 彩色填充。
struct QuotaBar: View {
    let fraction: Double
    let color: Color
    var height: CGFloat = 4

    init(fraction: Double, color: Color, height: CGFloat = 4) {
        self.fraction = fraction
        self.color = color
        self.height = height
    }

    var body: some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Color.primary.opacity(0.08))
                let w = LayoutMath.barWidth(available: geo.size.width, fraction: fraction, minWidth: height)
                if w > 0 {
                    Capsule().fill(color).frame(width: w)
                }
            }
        }
        .frame(height: height)
    }
}

// MARK: - 悬停卡宿主与 PreferenceKey

final class HoverCardAnchorBox {
    weak var view: NSView?
}

struct HoverCardPayload: Equatable {
    let id: String
    let anchor: Anchor<CGRect>
    let anchorBox: HoverCardAnchorBox
    let content: AnyView
    var contentKey: AnyHashable = AnyHashable(0)
    var isPinned: Bool = false
    var onDismiss: (() -> Void)? = nil
    var onHoverClosed: (() -> Void)? = nil

    public static func == (lhs: HoverCardPayload, rhs: HoverCardPayload) -> Bool {
        lhs.id == rhs.id
            && lhs.isPinned == rhs.isPinned
            && lhs.anchorBox === rhs.anchorBox
            && lhs.contentKey == rhs.contentKey
    }
}

private struct HoverCardContentKey: Hashable {
    let revision: String
    let key: AnyHashable
}

struct HoverCardRevisionKey: EnvironmentKey {
    public static let defaultValue: String = ""
}

extension EnvironmentValues {
    var hoverCardRevision: String {
        get { self[HoverCardRevisionKey.self] }
        set { self[HoverCardRevisionKey.self] = newValue }
    }
}

struct HoverCardPreferenceKey: PreferenceKey {
    public static var defaultValue: HoverCardPayload? = nil
    public static func reduce(value: inout HoverCardPayload?, nextValue: () -> HoverCardPayload?) {
        if let next = nextValue() {
            value = next
        }
    }
}

struct PinnedHoverIdKey: EnvironmentKey {
    public static let defaultValue: String? = nil
}

extension EnvironmentValues {
    var pinnedHoverId: String? {
        get { self[PinnedHoverIdKey.self] }
        set { self[PinnedHoverIdKey.self] = newValue }
    }
}

/// 悬停卡修饰器：悬停 0.35s 后激活；非快照模式下的详情卡走独立侧边浮窗，纯文本提示与快照模式留在面板内。
private struct HoverCardModifier<CardContent: View>: ViewModifier {
    let id: String?
    let isPinned: Bool
    let isTip: Bool
    let contentKey: AnyHashable?
    let onDismiss: (() -> Void)?
    let cardContent: () -> CardContent

    init(
        id: String?,
        isPinned: Bool,
        isTip: Bool = false,
        contentKey: AnyHashable? = nil,
        onDismiss: (() -> Void)? = nil,
        cardContent: @escaping () -> CardContent
    ) {
        self.id = id
        self.isPinned = isPinned
        self.isTip = isTip
        self.contentKey = contentKey
        self.onDismiss = onDismiss
        self.cardContent = cardContent
    }

    @Environment(\.isSnapshotMode) private var isSnapshotMode
    @Environment(\.isShareRender) private var isShareRender
    @Environment(\.pinnedHoverId) private var envPinnedId
    @Environment(\.hoverCardRevision) private var hoverCardRevision
    @State private var isShowing = false
    @State private var hoverTask: Task<Void, Never>?
    @State private var autoId = UUID().uuidString
    @State private var anchorBox = HoverCardAnchorBox()

    private var effectiveId: String { id ?? autoId }

    private var effectiveContentKey: AnyHashable {
        if let contentKey {
            return AnyHashable(HoverCardContentKey(revision: hoverCardRevision, key: contentKey))
        }
        return AnyHashable(hoverCardRevision)
    }

    private var usesSideWindow: Bool {
        !isSnapshotMode && !isTip
    }

    private var effectivePinned: Bool {
        if isPinned { return true }
        if let id, let envPinnedId, id == envPinnedId { return true }
        return false
    }

    private var shouldShow: Bool {
        effectivePinned || isShowing
    }

    @ViewBuilder
    func body(content: Content) -> some View {
        // 分享图不能挂 AppKit 探针：ImageRenderer 会把 NSViewRepresentable 画成黄色 ⊘。
        // 面板路径（isShareRender == false）仍走原来的悬停卡。
        if isShareRender {
            content
        } else {
            interactiveBody(content)
        }
    }

    private func interactiveBody(_ content: Content) -> some View {
        content
            .onHover { hovering in
                hoverTask?.cancel()
                if usesSideWindow {
                    if hovering {
                        SideCardController.shared.noteRowHoverEntered(id: effectiveId)
                        if !isShowing {
                            hoverTask = Task { @MainActor in
                                try? await Task.sleep(nanoseconds: 350_000_000)
                                if !Task.isCancelled {
                                    isShowing = true
                                }
                            }
                        }
                    } else {
                        if isShowing && !effectivePinned {
                            SideCardController.shared.noteRowHoverExited(id: effectiveId)
                        } else {
                            SideCardController.shared.noteRowHoverExitedWithoutShowing(id: effectiveId)
                        }
                    }
                } else {
                    if hovering {
                        hoverTask = Task { @MainActor in
                            try? await Task.sleep(nanoseconds: 350_000_000)
                            if !Task.isCancelled {
                                withAnimation(.easeOut(duration: 0.12)) {
                                    isShowing = true
                                }
                            }
                        }
                    } else {
                        withAnimation(.easeIn(duration: 0.08)) {
                            isShowing = false
                        }
                    }
                }
            }
            .onChange(of: effectivePinned) { pinned in
                if !pinned {
                    hoverTask?.cancel()
                    if usesSideWindow {
                        isShowing = false
                    } else {
                        withAnimation(.easeIn(duration: 0.08)) {
                            isShowing = false
                        }
                    }
                }
            }
            .onDisappear {
                hoverTask?.cancel()
                if usesSideWindow {
                    isShowing = false
                    SideCardController.shared.noteRowDisappeared(id: effectiveId)
                }
            }
            .background {
                if shouldShow {
                    HoverCardAnchorProbe(box: anchorBox, notifySideCard: usesSideWindow)
                        .allowsHitTesting(false)
                }
            }
            .anchorPreference(key: HoverCardPreferenceKey.self, value: .bounds) { anchor in
                guard !usesSideWindow, shouldShow else { return nil }
                return HoverCardPayload(
                    id: effectiveId,
                    anchor: anchor,
                    anchorBox: anchorBox,
                    content: AnyView(cardContent()),
                    contentKey: effectiveContentKey,
                    isPinned: effectivePinned,
                    onDismiss: onDismiss
                )
            }
            .anchorPreference(key: SideCardPreferenceKey.self, value: .bounds) { anchor in
                guard usesSideWindow, shouldShow else { return nil }
                return HoverCardPayload(
                    id: effectiveId,
                    anchor: anchor,
                    anchorBox: anchorBox,
                    content: AnyView(cardContent()),
                    contentKey: effectiveContentKey,
                    isPinned: effectivePinned,
                    onDismiss: onDismiss,
                    onHoverClosed: {
                        isShowing = false
                    }
                )
            }
    }
}

extension View {
    /// 注册一个富文本彩色悬停卡。
    func hoverCard<Content: View>(
        id: String? = nil,
        isPinned: Bool = false,
        contentKey: AnyHashable? = nil,
        onDismiss: (() -> Void)? = nil,
        @ViewBuilder content: @escaping () -> Content
    ) -> some View {
        modifier(HoverCardModifier(id: id, isPinned: isPinned, isTip: false, contentKey: contentKey, onDismiss: onDismiss, cardContent: content))
    }

    /// 注册纯文本悬停卡，无缝替代系统 .help / helpIfPresent。
    @ViewBuilder
    func hoverTip(
        _ text: String?,
        id: String? = nil,
        isPinned: Bool = false
    ) -> some View {
        if let text = text?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty {
            self.modifier(HoverCardModifier(id: id, isPinned: isPinned, isTip: true, contentKey: AnyHashable(text)) {
                PlainHoverCard(text: text)
            })
            .accessibilityHint(text)
        } else {
            self
        }
    }
}

/// 顶层悬停卡宿主：根据 PreferenceKey 计算位置并浮动展示，防止被子视图截断。
struct HoverCardOverlayHost: View {
    let payload: HoverCardPayload?
    let containerSize: CGSize
    var footerHeight: CGFloat = 0

    @State private var escMonitor: Any?
    @State private var rootProbe = HoverCardRootBox()
    @State private var scrollRevision: UInt = 0

    init(payload: HoverCardPayload?, containerSize: CGSize, footerHeight: CGFloat = 0) {
        self.payload = payload
        self.containerSize = containerSize
        self.footerHeight = footerHeight
    }

    var body: some View {
        ZStack {
            HoverCardRootProbe(box: rootProbe, isActive: payload != nil) {
                if payload != nil {
                    scrollRevision &+= 1
                }
            }
            .allowsHitTesting(false)

            if let payload {
                ZStack {
                    if payload.isPinned {
                        Color.clear
                            .contentShape(Rectangle())
                            .onTapGesture {
                                payload.onDismiss?()
                            }
                    }
                    GeometryReader { rootGeo in
                        let _ = scrollRevision
                        let resolved = resolveAnchor(payload: payload, rootGeo: rootGeo)
                        if resolved.visible {
                            let bottomInset = resolved.isAboveFooter
                                ? max(16, footerHeight + 8)
                                : 16
                            HoverCardPresenter(
                                anchorRect: resolved.rect,
                                containerSize: containerSize,
                                topInset: resolved.topInset,
                                bottomInset: bottomInset,
                                content: payload.content
                            )
                            .id(payload.id)
                        }
                    }
                }
                .allowsHitTesting(payload.isPinned)
                .onAppear {
                    updateEscMonitor(pinned: payload.isPinned, onDismiss: payload.onDismiss)
                }
                .onChange(of: payload.isPinned) { pinned in
                    updateEscMonitor(pinned: pinned, onDismiss: payload.onDismiss)
                }
                .onChange(of: payload.id) { _ in
                    updateEscMonitor(pinned: payload.isPinned, onDismiss: payload.onDismiss)
                }
                .onDisappear {
                    removeEscMonitor()
                }
            }
        }
        .onChange(of: payload?.id) { _ in
            scrollRevision &+= 1
        }
    }

    private func resolveAnchor(
        payload: HoverCardPayload,
        rootGeo: GeometryProxy
    ) -> (rect: CGRect, visible: Bool, topInset: CGFloat, isAboveFooter: Bool) {
        let fallbackRect = rootGeo[payload.anchor]
        let footerBoundary = footerHeight > 0 ? max(0, containerSize.height - footerHeight) : containerSize.height

        if let anchorView = payload.anchorBox.view,
           let rootView = rootProbe.view,
           let anchorWin = anchorView.window,
           anchorWin === rootView.window {
            let liveRect = anchorView.convert(anchorView.bounds, to: rootView)
            if let clipView = anchorView.enclosingScrollView?.contentView {
                let clipRect = clipView.convert(clipView.bounds, to: rootView)
                let visible = liveRect.intersects(clipRect)
                let topInset = max(12, clipRect.minY + 4)
                let isAboveFooter = clipRect.maxY <= footerBoundary + 1 || liveRect.maxY <= footerBoundary
                return (liveRect, visible, topInset, isAboveFooter)
            }
            let panelRect = CGRect(origin: .zero, size: containerSize)
            return (liveRect, liveRect.intersects(panelRect), 16, liveRect.maxY <= footerBoundary)
        }

        let panelRect = CGRect(origin: .zero, size: containerSize)
        return (fallbackRect, fallbackRect.intersects(panelRect), 16, fallbackRect.maxY <= footerBoundary)
    }

    private func updateEscMonitor(pinned: Bool, onDismiss: (() -> Void)?) {
        removeEscMonitor()
        guard pinned, let onDismiss else { return }
        escMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            if event.keyCode == 53 {
                onDismiss()
                return nil
            }
            return event
        }
    }

    private func removeEscMonitor() {
        if let m = escMonitor {
            NSEvent.removeMonitor(m)
            escMonitor = nil
        }
    }
}

private final class HoverCardRootBox {
    weak var view: NSView?
}

private final class FlippedProbeView: NSView {
    override var isFlipped: Bool { true }
}

private final class AnchorProbeNSView: NSView {
    override var isFlipped: Bool { true }
    var notifySideCard: Bool = false
    private var lastReportedSize: CGSize = .zero

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        enableScrollNotifications()
        if window != nil {
            let shouldNotify = notifySideCard
            DispatchQueue.main.async { [weak self] in
                self?.enableScrollNotifications()
                if shouldNotify {
                    SideCardController.shared.noteAnchorWindowChanged()
                }
            }
        }
    }

    override func layout() {
        super.layout()
        if notifySideCard, window != nil, bounds.size != .zero, bounds.size != lastReportedSize {
            lastReportedSize = bounds.size
            DispatchQueue.main.async {
                SideCardController.shared.noteAnchorWindowChanged()
            }
        }
    }

    private func enableScrollNotifications() {
        enclosingScrollView?.contentView.postsBoundsChangedNotifications = true
    }
}

private struct HoverCardAnchorProbe: NSViewRepresentable {
    let box: HoverCardAnchorBox
    let notifySideCard: Bool

    func makeNSView(context: Context) -> AnchorProbeNSView {
        let v = AnchorProbeNSView(frame: .zero)
        v.notifySideCard = notifySideCard
        box.view = v
        return v
    }

    func updateNSView(_ nsView: AnchorProbeNSView, context: Context) {
        nsView.notifySideCard = notifySideCard
        box.view = nsView
        nsView.enclosingScrollView?.contentView.postsBoundsChangedNotifications = true
    }
}

private struct HoverCardRootProbe: NSViewRepresentable {
    let box: HoverCardRootBox
    let isActive: Bool
    let onScroll: () -> Void

    func makeCoordinator() -> Coordinator {
        Coordinator(isActive: isActive, onScroll: onScroll)
    }

    func makeNSView(context: Context) -> NSView {
        let v = FlippedProbeView(frame: .zero)
        box.view = v
        context.coordinator.isActive = isActive
        context.coordinator.attach(to: v)
        return v
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        box.view = nsView
        context.coordinator.isActive = isActive
        context.coordinator.onScroll = onScroll
        context.coordinator.attach(to: nsView)
    }

    final class Coordinator: NSObject {
        var isActive: Bool
        var onScroll: () -> Void
        private weak var observedView: NSView?
        private var observers: [NSObjectProtocol] = []

        init(isActive: Bool, onScroll: @escaping () -> Void) {
            self.isActive = isActive
            self.onScroll = onScroll
        }

        func attach(to view: NSView) {
            guard observedView !== view || observers.isEmpty else { return }
            detach()
            observedView = view
            let nc = NotificationCenter.default
            let trigger: () -> Void = { [weak self] in
                guard let self, self.isActive else { return }
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.isActive else { return }
                    self.onScroll()
                }
            }
            let boundsObs = nc.addObserver(forName: NSView.boundsDidChangeNotification, object: nil, queue: .main) { [weak self] note in
                guard let self,
                      let clip = note.object as? NSClipView,
                      let win = self.observedView?.window,
                      clip.window === win else { return }
                trigger()
            }
            let scrollObs = nc.addObserver(forName: NSScrollView.didLiveScrollNotification, object: nil, queue: .main) { [weak self] note in
                guard let self,
                      let sv = note.object as? NSScrollView,
                      let win = self.observedView?.window,
                      sv.window === win else { return }
                trigger()
            }
            let endScrollObs = nc.addObserver(forName: NSScrollView.didEndLiveScrollNotification, object: nil, queue: .main) { [weak self] note in
                guard let self,
                      let sv = note.object as? NSScrollView,
                      let win = self.observedView?.window,
                      sv.window === win else { return }
                trigger()
            }
            observers = [boundsObs, scrollObs, endScrollObs]
        }

        func detach() {
            let nc = NotificationCenter.default
            for o in observers { nc.removeObserver(o) }
            observers.removeAll()
        }

        deinit { detach() }
    }
}

private struct HoverCardPresenter: View {
    let anchorRect: CGRect
    let containerSize: CGSize
    let topInset: CGFloat
    let bottomInset: CGFloat
    let content: AnyView
    @Environment(\.isSnapshotMode) private var isSnapshotMode
    @State private var cardSize: CGSize = .zero

    var body: some View {
        let placement = HoverCardLayout.placement(
            anchor: anchorRect,
            cardSize: cardSize,
            container: containerSize,
            topInset: topInset,
            bottomInset: bottomInset,
            horizontalInset: 16,
            gap: 4
        )
        let activeMaxHeight = isSnapshotMode ? nil : placement.maxHeight
        let displayHeight = activeMaxHeight.map { min(cardSize.height, $0) } ?? cardSize.height

        content
            .frame(maxWidth: 320)
            .fixedSize(horizontal: false, vertical: true)
            .environment(\.hoverCardMaxHeight, activeMaxHeight)
            .onPreferenceChange(HoverCardNaturalSizeKey.self) { size in
                if size != .zero {
                    cardSize = size
                }
            }
            .background(
                GeometryReader { c in
                    Color.clear
                        .onAppear {
                            if cardSize == .zero { cardSize = c.size }
                        }
                        .onChange(of: c.size) { newSize in
                            if activeMaxHeight == nil {
                                cardSize = newSize
                            }
                        }
                }
            )
            .position(
                x: placement.origin.x + max(cardSize.width, 1) / 2,
                y: placement.origin.y + max(displayHeight, 1) / 2
            )
            .opacity(cardSize == .zero ? 0 : 1)
            .transition(.opacity)
    }
}

// MARK: - 纯文本悬停卡

struct PlainHoverCard: View {
    let text: String

    init(text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .font(.system(size: 11))
            .foregroundStyle(.secondary)
            .fixedSize(horizontal: false, vertical: true)
            .hoverCard()
    }
}

// MARK: - 彩色富文本悬停卡组件

/// 额度卡：agent 色点 + 档位名做标题；每个窗口一行：细进度条、右对齐百分比、重置时间。
/// 对于 Antigravity，卡片下方追加本额度周各账号用量明细与一键切换按钮。
struct QuotaCard: View {
    let agent: String
    let planLabel: String
    let rows: [QuotaRow]
    var antigravityAccounts: AntigravityAccounts? = nil
    var currency: String = "USD"
    var timezone: TimeZone = .current

    @State private var switchingEmail: String? = nil
    @State private var statusMessage: String? = nil
    @State private var isSuccess: Bool = false

    init(
        agent: String,
        planLabel: String,
        rows: [QuotaRow],
        antigravityAccounts: AntigravityAccounts? = nil,
        currency: String = "USD",
        timezone: TimeZone = .current
    ) {
        self.agent = agent
        self.planLabel = planLabel
        self.rows = rows
        self.antigravityAccounts = antigravityAccounts
        self.currency = currency
        self.timezone = timezone
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(spacing: 6) {
                AgentDot(agent: agent, size: 7)
                Text(planLabel).font(.system(size: 12, weight: .semibold)).lineLimit(1)
            }
            ForEach(rows) { r in
                VStack(alignment: .leading, spacing: 4) {
                    HStack(alignment: .firstTextBaseline) {
                        Text(r.title).font(.system(size: 11, weight: .medium))
                        Spacer(minLength: 8)
                        Text(r.percent.map { "\(Int($0.rounded()))%" } ?? "—")
                            .font(.system(size: 11.5, weight: .semibold, design: .rounded))
                            .monospacedDigit()
                            .foregroundStyle(r.percent == nil ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.primary))
                    }
                    QuotaBar(fraction: (r.percent ?? 0) / 100, color: barColor(r.percent))
                    Text(r.detail)
                        .font(.system(size: 10))
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.85)
                }
            }
            if agent == "antigravity", let agy = antigravityAccounts {
                antigravityAccountsSection(agy)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .monospacedDigit()
        .hoverCard()
    }

    @ViewBuilder
    private func antigravityAccountsSection(_ agy: AntigravityAccounts) -> some View {
        if !rows.isEmpty {
            Divider().opacity(0.3).padding(.vertical, 2)
        }
        let formattedDate = Fmt.shortDateTime(agy.windowStart)
        let title = AntigravityAccountLogic.sectionTitle(windowKind: agy.windowKind, windowStartFormatted: formattedDate)
        VStack(alignment: .leading, spacing: 7) {
            Text(title)
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            VStack(alignment: .leading, spacing: 6) {
                ForEach(agy.accounts) { acc in
                    accountRow(acc, currentEmail: agy.current,
                               displayName: AntigravityAccountLogic.displayName(for: acc, among: agy.accounts))
                }
                if agy.unknown.tokens > 0 {
                    unknownRow(agy.unknown)
                }
            }

            if let statusMessage {
                HStack(alignment: .firstTextBaseline, spacing: 4) {
                    Image(systemName: isSuccess ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                        .foregroundStyle(isSuccess ? AgentPalette.good : AgentPalette.bad)
                        .font(.system(size: 10))
                    Text(statusMessage)
                        .font(.system(size: 10))
                        .foregroundStyle(isSuccess ? .secondary : AgentPalette.bad)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(.top, 2)
            }
        }
    }

    private func accountRow(_ acc: AntigravityAccount, currentEmail: String?, displayName: String) -> some View {
        let isCurrent = (acc.email.lowercased() == (currentEmail ?? "").lowercased())
        let state = AntigravityAccountLogic.buttonState(for: acc, currentEmail: currentEmail)
        let quotaText: String? = (!isCurrent && acc.quota != nil)
            ? AntigravityAccountLogic.compactQuotaText(acc.quota!, timezone: timezone)
            : nil

        return VStack(alignment: .leading, spacing: 2.5) {
            HStack(alignment: .center, spacing: 6) {
                HStack(spacing: 4) {
                    Text(displayName)
                        .font(.system(size: 11, weight: .medium))
                        .lineLimit(1)
                        .hoverTip(acc.email)

                    if isCurrent {
                        Text(L10n.tr("overview.agy.current_badge"))
                            .font(.system(size: 9.5, weight: .semibold))
                            .foregroundStyle(AgentPalette.color(for: "antigravity"))
                    }
                }

                Spacer(minLength: 4)

                HStack(spacing: 3) {
                    Text(Fmt.tokens(acc.tokens))
                        .font(.system(size: 10.5, weight: .medium, design: .rounded))
                        .foregroundStyle(acc.tokens == 0 ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.primary))
                    Text("·")
                        .font(.system(size: 10))
                        .foregroundStyle(.tertiary)
                    Text(Fmt.money(acc.costUsd, currency: currency))
                        .font(.system(size: 10.5, weight: .medium, design: .rounded))
                        .foregroundStyle(acc.costUsd == 0 ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.secondary))
                }

                actionButton(for: acc, state: state)
            }

            if let quotaText {
                Text(quotaText)
                    .font(.system(size: 9.5))
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    @ViewBuilder
    private func actionButton(for acc: AntigravityAccount, state: AntigravityAccountButtonState) -> some View {
        switch state {
        case .current:
            EmptyView()
        case .canSwitch:
            if switchingEmail == acc.email {
                ProgressView()
                    .controlSize(.small)
                    .scaleEffect(0.65)
                    .frame(width: 38, height: 16)
            } else {
                Button(L10n.tr("overview.agy.switch")) {
                    requestSwitch(acc.email)
                }
                .buttonStyle(.bordered)
                .font(.system(size: 9.5, weight: .medium))
                .controlSize(.mini)
            }
        case .needSignInOnce:
            Button(L10n.tr("overview.agy.sign_in_once")) {}
                .buttonStyle(.bordered)
                .font(.system(size: 9.5))
                .controlSize(.mini)
                .disabled(true)
                .hoverTip(L10n.tr("overview.agy.sign_in_once_tip"))
        }
    }

    private func unknownRow(_ unk: AntigravityUnknown) -> some View {
        HStack(alignment: .center, spacing: 6) {
            Text(L10n.tr("overview.agy.unattributed"))
                .font(.system(size: 10.5))
                .foregroundStyle(.secondary)
                .lineLimit(1)

            Spacer(minLength: 4)

            HStack(spacing: 3) {
                Text(Fmt.tokens(unk.tokens))
                    .font(.system(size: 10.5, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
                Text("·")
                    .font(.system(size: 10))
                    .foregroundStyle(.tertiary)
                Text(Fmt.money(unk.costUsd, currency: currency))
                    .font(.system(size: 10.5, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
            }
        }
    }

    /// Number of running `agy` processes (nil when pgrep fails).
    nonisolated private static func runningAgyCount() -> Int? {
        let p = Process()
        p.executableURL = URL(fileURLWithPath: "/usr/bin/pgrep")
        p.arguments = ["-x", "agy"]
        let pipe = Pipe()
        p.standardOutput = pipe
        p.standardError = FileHandle.nullDevice
        do { try p.run() } catch { return nil }
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard p.terminationStatus == 0 || p.terminationStatus == 1 else { return nil }
        return String(decoding: data, as: UTF8.self)
            .split(separator: "\n").filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.count
    }

    private static func shellWord(_ raw: String) -> String {
        let ok = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_:./")
        if !raw.isEmpty && raw.unicodeScalars.allSatisfy({ ok.contains($0) }) { return raw }
        return "'" + raw.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    /// Running agy sessions would write their old login back; ask before quitting them.
    private func requestSwitch(_ email: String) {
        guard switchingEmail == nil else { return }
        switchingEmail = email
        statusMessage = nil
        Task { @MainActor in
            let running = await Task.detached(priority: .userInitiated) {
                Self.runningAgyCount() ?? 0
            }.value
            guard running > 0 else {
                switchAccount(email, quitRunning: false)
                return
            }
            NSApp.activate(ignoringOtherApps: true)
            let alert = NSAlert()
            alert.messageText = L10n.tr("overview.agy.quit_confirm_title", running)
            alert.informativeText = L10n.tr("overview.agy.quit_confirm_body")
            alert.addButton(withTitle: L10n.tr("overview.agy.quit_confirm_quit"))
            alert.addButton(withTitle: L10n.tr("overview.agy.quit_confirm_keep"))
            alert.addButton(withTitle: L10n.tr("overview.agy.quit_confirm_cancel"))
            switch alert.runModal() {
            case .alertFirstButtonReturn:
                switchAccount(email, quitRunning: true)
            case .alertSecondButtonReturn:
                switchAccount(email, quitRunning: false)
            default:
                switchingEmail = nil
            }
        }
    }

    private func switchAccount(_ email: String, quitRunning: Bool = false) {
        switchingEmail = email
        statusMessage = nil
        Task { @MainActor in
            let defaults = AppDefaults.store
            let baseCli = CLILaunch.command(defaults: defaults)
            let workingDir = CLILaunch.workingDirectory(defaults: defaults)
            do {
                let command: String
                if let derived = try? AgyAccountCommand.switchCommand(from: baseCli, email: email, quitRunning: quitRunning) {
                    command = derived
                } else {
                    let cleanEmail = email.trimmingCharacters(in: .whitespacesAndNewlines)
                    command = "python3 -m kanjo agy-account switch \(Self.shellWord(cleanEmail)) --json" + (quitRunning ? " --quit-running" : "")
                }
                let (status, outData, errData, timedOut) = try await Task.detached(priority: .userInitiated) {
                    try CLIDataSource.run(
                        command: command,
                        cwd: workingDir,
                        timeout: 40,
                        qualityOfService: .userInitiated
                    )
                }.value

                switchingEmail = nil
                if timedOut {
                    statusMessage = "Command timed out after 40s"
                    isSuccess = false
                    return
                }

                let outStr = String(decoding: outData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                let errStr = String(decoding: errData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)

                var parsedJson: [String: Any]? = nil
                if let d = outStr.data(using: .utf8), let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                    parsedJson = j
                } else if let d = errStr.data(using: .utf8), let j = try? JSONSerialization.jsonObject(with: d) as? [String: Any] {
                    parsedJson = j
                }

                if status == 0 && parsedJson?["status"] as? String == "ok" {
                    isSuccess = true
                    if let running = parsedJson?["running_agy"] as? Int, running > 0 {
                        statusMessage = L10n.tr("overview.agy.running_note", running)
                    } else {
                        statusMessage = L10n.tr("overview.agy.switched_note")
                    }
                    ReportStore.shared.refresh()
                } else {
                    isSuccess = false
                    let errCode = parsedJson?["error"] as? String
                    let rawMsg = (parsedJson?["message"] as? String) ?? (!errStr.isEmpty ? errStr : outStr)
                    if errCode == "no_saved_login" {
                        statusMessage = L10n.tr("overview.agy.no_saved_login")
                    } else if errCode == "agy_still_running" {
                        statusMessage = L10n.tr("overview.agy.still_running")
                    } else if errCode == "unsaved_login" || rawMsg.contains("current login is not saved yet") {
                        statusMessage = L10n.tr("overview.agy.unsaved_login")
                    } else {
                        statusMessage = rawMsg.isEmpty ? L10n.tr("overview.agy.switch_failed") : rawMsg
                    }
                }
            } catch {
                switchingEmail = nil
                isSuccess = false
                statusMessage = error.localizedDescription
            }
        }
    }

    private func barColor(_ pct: Double?) -> Color {
        switch SubscriptionValue.level(pct) {
        case .normal: return AgentPalette.color(for: agent)
        case .warning: return AgentPalette.quotaWarn
        case .critical: return AgentPalette.bad
        }
    }
}

/// 马赛克方块的悬停卡：标题行（色点 + 名字 + 金额），下面一行总 token；
/// 每个 agent（「+N more」块则是每个项目）一行：色点、名字、金额 · token，下方按占比的彩色细条。
struct MosaicHoverCard: View {
    let tile: MosaicView.Tile
    let currency: String

    init(tile: MosaicView.Tile, currency: String) {
        self.tile = tile
        self.currency = currency
    }

    private struct Line: Identifiable {
        let id: String, label: String, color: Color, cost: Double, tokens: Int
    }

    var body: some View {
        let lines = self.lines
        let peak = max(lines.map(\.cost).max() ?? 0, 0)
        VStack(alignment: .leading, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Circle().fill(tile.color).frame(width: 7, height: 7)
                    Text(title).font(.system(size: 12, weight: .semibold)).lineLimit(1)
                    Spacer(minLength: 8)
                    Text(Fmt.money(tile.cost, currency: currency))
                        .font(.system(size: 12, weight: .semibold, design: .rounded))
                }
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(totalTokens)))
                    .font(.system(size: 10)).foregroundStyle(.secondary)
                    .padding(.leading, 13)
            }
            ForEach(lines.prefix(6)) { l in
                VStack(alignment: .leading, spacing: 3) {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        Circle().fill(l.color).frame(width: 6, height: 6)
                        Text(l.label).font(.system(size: 11)).lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.money(l.cost, currency: currency))
                            .font(.system(size: 11, weight: .medium, design: .rounded))
                        Text(L10n.tr("overview.tokens_count", Fmt.tokens(l.tokens)))
                            .font(.system(size: 10)).foregroundStyle(.secondary)
                            .frame(minWidth: 62, alignment: .trailing)
                    }
                    QuotaBar(fraction: peak > 0 ? l.cost / peak : 0, color: l.color, height: 3)
                        .padding(.leading, 12)
                }
            }
            if lines.count > 6 {
                Text("+\(lines.count - 6)").font(.system(size: 10)).foregroundStyle(.tertiary)
            }
        }
        .monospacedDigit()
        .hoverCard()
    }

    private var title: String {
        switch tile.kind {
        case .project(let p): return p.name
        case .more(let ps): return L10n.tr("mosaic.more.format", ps.count)
        }
    }

    private var totalTokens: Int {
        switch tile.kind {
        case .project(let p): return p.tokens.total
        case .more(let ps): return ps.reduce(0) { $0 + $1.tokens.total }
        }
    }

    private var lines: [Line] {
        let raw: [Line]
        switch tile.kind {
        case .project(let p):
            raw = p.byAgent.filter { $0.cost > 0 || $0.tokens.total > 0 }.map {
                Line(id: $0.agent, label: $0.label, color: AgentPalette.color(for: $0.agent),
                     cost: $0.cost, tokens: $0.tokens.total)
            }
        case .more(let ps):
            raw = ps.map { Line(id: $0.id, label: $0.name, color: ProjectTint.color(of: $0),
                                cost: $0.cost, tokens: $0.tokens.total) }
        }
        return raw.sorted { $0.cost != $1.cost ? $0.cost > $1.cost : $0.label < $1.label }
    }
}

/// Agent 列表悬停卡（用于 AgentDots、HeatStripView、DayChart 等）：
/// 标题行（总金额 + 总 token），下方各 Agent 的色点、名字、金额、token 与占比细条。
struct AgentRowsHoverCard: View {
    let title: String
    var titleDotColor: Color? = nil
    let cost: Double
    let tokens: Int
    let currency: String
    let rows: [HoverCardRowItem]
    var subtitle: String? = nil

    init(
        title: String,
        titleDotColor: Color? = nil,
        cost: Double,
        tokens: Int,
        currency: String,
        rows: [HoverCardRowItem],
        subtitle: String? = nil
    ) {
        self.title = title
        self.titleDotColor = titleDotColor
        self.cost = cost
        self.tokens = tokens
        self.currency = currency
        self.rows = rows
        self.subtitle = subtitle
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    if let titleDotColor {
                        Circle().fill(titleDotColor).frame(width: 7, height: 7)
                    }
                    Text(title).font(.system(size: 12, weight: .semibold)).lineLimit(1)
                    Spacer(minLength: 8)
                    if cost > 0 {
                        Text(Fmt.money(cost, currency: currency))
                            .font(.system(size: 12, weight: .semibold, design: .rounded))
                    }
                }
                HStack(spacing: 6) {
                    if tokens > 0 {
                        Text(L10n.tr("overview.tokens_count", Fmt.tokens(tokens)))
                    }
                    if let subtitle {
                        Text(subtitle)
                    }
                }
                .font(.system(size: 10)).foregroundStyle(.secondary)
                .padding(.leading, titleDotColor == nil ? 0 : 13)
            }
            if !rows.isEmpty {
                VStack(alignment: .leading, spacing: 3) {
                    ForEach(rows.prefix(6)) { r in
                        let color = AgentPalette.color(for: r.id)
                        VStack(alignment: .leading, spacing: 3) {
                            HStack(alignment: .firstTextBaseline, spacing: 6) {
                                Circle().fill(color).frame(width: 6, height: 6)
                                Text(r.label).font(.system(size: 11)).lineLimit(1)
                                Spacer(minLength: 8)
                                if r.cost > 0 {
                                    Text(Fmt.money(r.cost, currency: currency))
                                        .font(.system(size: 11, weight: .medium, design: .rounded))
                                }
                                if r.tokens > 0 {
                                    Text(L10n.tr("overview.tokens_count", Fmt.tokens(r.tokens)))
                                        .font(.system(size: 10)).foregroundStyle(.secondary)
                                        .frame(minWidth: 62, alignment: .trailing)
                                }
                            }
                            QuotaBar(fraction: r.fraction, color: color, height: 3)
                                .padding(.leading, 12)
                        }
                    }
                    if rows.count > 6 {
                        Text("+\(rows.count - 6)").font(.system(size: 10)).foregroundStyle(.tertiary)
                    }
                }
            }
        }
        .monospacedDigit()
        .hoverCard()
    }
}

/// 模型悬停卡：agent 色点 + 模型名 + 花费；下方展示总 token 及各类 token（input/output/cacheRead/cacheWrite）的构成细条。
struct ModelHoverCard: View {
    let model: String
    let agent: String
    let cost: Double
    let tokens: Tokens
    let currency: String

    init(model: String, agent: String, cost: Double, tokens: Tokens, currency: String) {
        self.model = model
        self.agent = agent
        self.cost = cost
        self.tokens = tokens
        self.currency = currency
    }

    var body: some View {
        let tokenRows = HoverCardRowBuilder.tokenRows(tokens: tokens)
        VStack(alignment: .leading, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Circle().fill(AgentPalette.color(for: agent)).frame(width: 7, height: 7)
                    Text(model).font(.system(size: 12, weight: .semibold, design: .monospaced)).lineLimit(1)
                    Spacer(minLength: 8)
                    Text(Fmt.money(cost, currency: currency))
                        .font(.system(size: 12, weight: .semibold, design: .rounded))
                }
                Text(L10n.tr("overview.tokens_count", Fmt.tokens(tokens.total)))
                    .font(.system(size: 10)).foregroundStyle(.secondary)
                    .padding(.leading, 13)
            }
            if !tokenRows.isEmpty {
                VStack(alignment: .leading, spacing: 3) {
                    ForEach(tokenRows, id: \.id) { row in
                        let color = tokenColor(for: row.id)
                        VStack(alignment: .leading, spacing: 3) {
                            HStack(alignment: .firstTextBaseline, spacing: 6) {
                                Circle().fill(color).frame(width: 6, height: 6)
                                Text(L10n.tr(row.labelKey)).font(.system(size: 11)).lineLimit(1)
                                Spacer(minLength: 8)
                                Text(Fmt.tokens(row.count))
                                    .font(.system(size: 10.5, weight: .medium, design: .rounded))
                                Text(Fmt.percent(row.fraction))
                                    .font(.system(size: 10)).foregroundStyle(.secondary)
                                    .frame(minWidth: 42, alignment: .trailing)
                            }
                            QuotaBar(fraction: row.fraction, color: color, height: 3)
                                .padding(.leading, 12)
                        }
                    }
                }
            }
        }
        .monospacedDigit()
        .hoverCard()
    }

    private func tokenColor(for id: String) -> Color {
        switch id {
        case "input": return AgentPalette.tokenInput
        case "output": return AgentPalette.tokenOutput
        case "cache_read": return AgentPalette.tokenCacheRead
        case "cache_write": return AgentPalette.tokenCacheWrite
        default: return .secondary
        }
    }
}

/// Token 构成悬停卡：四类计费 token 的构成明细（输入、输出、缓存读、缓存写）。
struct TokensBreakdownHoverCard: View {
    let tokens: Tokens
    var highlightedType: String? = nil

    init(tokens: Tokens, highlightedType: String? = nil) {
        self.tokens = tokens
        self.highlightedType = highlightedType
    }

    var body: some View {
        let tokenRows = HoverCardRowBuilder.tokenRows(tokens: tokens)
        VStack(alignment: .leading, spacing: 8) {
            VStack(alignment: .leading, spacing: 1) {
                HStack(alignment: .firstTextBaseline, spacing: 6) {
                    Text(L10n.tr("project.section.tokens")).font(.system(size: 12, weight: .semibold))
                    Spacer(minLength: 8)
                    Text(Fmt.tokens(tokens.total))
                        .font(.system(size: 12, weight: .semibold, design: .rounded))
                }
                if tokens.thinking > 0 {
                    Text(L10n.tr("project.token.thinking") + ": " + Fmt.tokens(tokens.thinking))
                        .font(.system(size: 10)).foregroundStyle(.secondary)
                }
            }
            ForEach(tokenRows, id: \.id) { row in
                let color = tokenColor(for: row.id)
                let isHighlighted = highlightedType == nil || highlightedType == row.id
                VStack(alignment: .leading, spacing: 3) {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        Circle().fill(color).frame(width: 6, height: 6)
                        Text(L10n.tr(row.labelKey)).font(.system(size: 11)).lineLimit(1)
                        Spacer(minLength: 8)
                        Text(Fmt.tokens(row.count))
                            .font(.system(size: 10.5, weight: .medium, design: .rounded))
                        Text(Fmt.percent(row.fraction))
                            .font(.system(size: 10)).foregroundStyle(.secondary)
                            .frame(minWidth: 42, alignment: .trailing)
                    }
                    QuotaBar(fraction: row.fraction, color: color, height: 3)
                        .padding(.leading, 12)
                }
                .opacity(isHighlighted ? 1 : 0.45)
            }
        }
        .monospacedDigit()
        .hoverCard()
    }

    private func tokenColor(for id: String) -> Color {
        switch id {
        case "input": return AgentPalette.tokenInput
        case "output": return AgentPalette.tokenOutput
        case "cache_read": return AgentPalette.tokenCacheRead
        case "cache_write": return AgentPalette.tokenCacheWrite
        default: return .secondary
        }
    }
}

/// 订阅价值说明悬停卡：agent 色点 + 档位名，月费、周期用量、倍数说明。
struct SubscriptionValueHoverCard: View {
    let agent: String
    let planLabel: String
    let monthlyPriceUsd: Double?
    let usage: Double
    let multiplier: Double?
    let currency: String
    let account: SubscriptionAccount?

    init(
        agent: String,
        planLabel: String,
        monthlyPriceUsd: Double?,
        usage: Double,
        multiplier: Double?,
        currency: String,
        account: SubscriptionAccount? = nil
    ) {
        self.agent = agent
        self.planLabel = planLabel
        self.monthlyPriceUsd = monthlyPriceUsd
        self.usage = usage
        self.multiplier = multiplier
        self.currency = currency
        self.account = account
    }

    private func accountText(_ acc: SubscriptionAccount) -> String {
        if let name = acc.name, !name.isEmpty {
            return "\(acc.email) (\(name))"
        }
        return acc.email
    }

    var body: some View {
        let price = Fmt.perMonth(monthlyPriceUsd, currency: currency)
        let usageText = Fmt.money(usage, currency: currency)
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                AgentDot(agent: agent, size: 7)
                Text(planLabel).font(.system(size: 12, weight: .semibold)).lineLimit(1)
                Spacer(minLength: 8)
                if let m = multiplier {
                    Text(Fmt.multiple(m))
                        .font(.system(size: 12, weight: .semibold, design: .rounded))
                }
            }
            VStack(alignment: .leading, spacing: 3) {
                if let account = account {
                    HStack {
                        Text(L10n.tr("overview.account"))
                            .font(.system(size: 10.5)).foregroundStyle(.secondary)
                        Spacer()
                        Text(accountText(account))
                            .font(.system(size: 10.5))
                            .lineLimit(1)
                    }
                }
                HStack {
                    Text(L10n.tr("settings.subscriptions.price"))
                        .font(.system(size: 10.5)).foregroundStyle(.secondary)
                    Spacer()
                    Text(price)
                        .font(.system(size: 10.5, design: .rounded)).monospacedDigit()
                }
                HStack {
                    Text(L10n.tr("overview.cycle_usage"))
                        .font(.system(size: 10.5)).foregroundStyle(.secondary)
                    Spacer()
                    Text(usageText)
                        .font(.system(size: 10.5, design: .rounded)).monospacedDigit()
                }
            }
            if let m = multiplier {
                Text(L10n.tr("overview.sub_help_multiplier", planLabel, price, usageText, Fmt.multiple(m)))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                Text(L10n.tr("overview.sub_help_unknown", planLabel, usageText))
                    .font(.system(size: 10.5))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .monospacedDigit()
        .hoverCard()
    }
}

/// 对账说明悬停卡：状态图标与明细。
struct ReconciliationHoverCard: View {
    let ok: Bool
    let title: String
    let lines: [(Bool, String)]
    let contract: String

    init(ok: Bool, title: String, lines: [(Bool, String)], contract: String) {
        self.ok = ok
        self.title = title
        self.lines = lines
        self.contract = contract
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Image(systemName: ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                    .foregroundStyle(ok ? AgentPalette.good : AgentPalette.bad)
                    .font(.system(size: 12))
                Text(title)
                    .font(.system(size: 12, weight: .semibold))
            }
            VStack(alignment: .leading, spacing: 3) {
                ForEach(Array(lines.enumerated()), id: \.offset) { _, l in
                    HStack(alignment: .firstTextBaseline, spacing: 5) {
                        Circle()
                            .fill(l.0 ? AgentPalette.good : AgentPalette.bad)
                            .frame(width: 5, height: 5)
                            .alignmentGuide(.firstTextBaseline) { $0[.bottom] - 2 }
                        Text(l.1)
                            .font(.system(size: 10.5))
                            .foregroundStyle(l.0 ? .secondary : AgentPalette.bad)
                            .monospacedDigit()
                    }
                }
            }
            if !contract.isEmpty {
                Divider().opacity(0.3)
                Text(contract)
                    .font(.system(size: 10))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .monospacedDigit()
        .hoverCard()
    }
}
