import AppKit
import CoreImage
import KanjoCore
import SwiftUI

struct WelcomeView: View {
    static let width: CGFloat = 460

    @EnvironmentObject var store: ReportStore
    @StateObject private var cloudSync = CloudSyncStore.shared
    @StateObject private var loginItem = LoginItem.shared
    @AppStorage(SettingsKeys.appLanguage, store: AppDefaults.store) private var appLanguage = AppLanguage.system.rawValue
    @AppStorage(SettingsKeys.appAppearance, store: AppDefaults.store) private var appAppearance = AppAppearance.defaultValue.rawValue
    @AppStorage(SettingsKeys.hiddenProjects, store: AppDefaults.store) private var hiddenRaw = ""
    @AppStorage(SettingsKeys.cloudSyncEnabled, store: AppDefaults.store) private var cloudSyncEnabled = false

    let onDone: () -> Void

    var body: some View {
        let resolvedAppearance = AppAppearance.resolve(appAppearance)
        VStack(alignment: .leading, spacing: 14) {
            header
            usageSection
            iPhoneSection
            if loginItem.isAvailable {
                LoginItemToggleRow(useSwitchStyle: true)
                    .padding(.horizontal, 4)
            }
            footer
        }
        .padding(18)
        .frame(width: Self.width, alignment: .leading)
        .panelBackground()
        .preferredColorScheme(AppearanceController.colorScheme(for: resolvedAppearance))
        .background(WindowAppearanceBridge(appearance: resolvedAppearance).frame(width: 0, height: 0))
        .background(
            WindowTitleBridge(
                title: L10n.tr("welcome.window_title", language: L10n.effectiveLanguage(for: appLanguage))
            )
            .frame(width: 0, height: 0)
        )
        .onAppear {
            AppearanceController.apply(resolvedAppearance)
            loginItem.refresh()
        }
        .onChange(of: appAppearance) { newValue in
            AppearanceController.apply(AppAppearance.resolve(newValue))
        }
        .task {
            await cloudSync.loadAccountCode()
        }
        // 让语言切换即时触发视图刷新。
        .id(appLanguage)
    }

    private var header: some View {
        HStack(alignment: .center, spacing: 12) {
            if let icon = BrandIcon.image ?? NSApp.applicationIconImage {
                Image(nsImage: icon)
                    .resizable()
                    .interpolation(.high)
                    .frame(width: 48, height: 48)
                    .clipShape(RoundedRectangle(cornerRadius: 11, style: .continuous))
                    .accessibilityLabel(L10n.tr("welcome.icon_accessibility"))
            }
            VStack(alignment: .leading, spacing: 3) {
                Text(L10n.tr("welcome.title"))
                    .font(.system(size: 16, weight: .semibold))
                    .fixedSize(horizontal: false, vertical: true)
                Text(L10n.tr("welcome.subtitle"))
                    .font(.system(size: 12))
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 0)
        }
    }

    private var usageSection: some View {
        PanelSection(L10n.tr("welcome.section.usage"), inset: true) {
            if let report = store.report {
                let sorted = report.projects.sorted { $0.cost > $1.cost }
                let arranged = ProjectPrefs.arrange(
                    sorted,
                    id: \.id,
                    pinned: [],
                    hidden: ProjectPrefs.parse(hiddenRaw)
                ).visible
                let temporaryIDs = TemporaryProjects.ids(in: report.projects, pinned: [])
                let visible = arranged.filter { !temporaryIDs.contains($0.id) }
                let hasUsage = report.totals.cost > 0 || visible.contains(where: { $0.cost > 0 })
                if hasUsage {
                    VStack(alignment: .leading, spacing: 8) {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(L10n.tr("overview.total_cost"))
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            HeroAmount(value: Fmt.money(report.totals.cost, currency: report.currency), size: 28)
                        }
                        if visible.contains(where: { $0.cost > 0 }) {
                            MosaicView(projects: visible, currency: report.currency) { _ in }
                                .allowsHitTesting(false)
                                .accessibilityElement(children: .ignore)
                                .accessibilityLabel(L10n.tr("welcome.usage.treemap_accessibility"))
                        }
                    }
                } else {
                    Text(L10n.tr("welcome.usage.empty"))
                        .font(.system(size: 12))
                        .foregroundStyle(.secondary)
                        .padding(.vertical, 4)
                }
            } else if let error = store.error {
                StatusBlock(kind: .bad, icon: "xmark.octagon.fill") {
                    Text(error)
                        .fixedSize(horizontal: false, vertical: true)
                        .textSelection(.enabled)
                }
            } else {
                HStack(alignment: .center, spacing: 10) {
                    ProgressView().controlSize(.small)
                    Text(FirstScanHint.explanation())
                        .font(.system(size: 11.5))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .padding(.vertical, 8)
            }
        }
    }

    private var iPhoneSection: some View {
        PanelSection(L10n.tr("welcome.section.iphone"), inset: true) {
            HStack(alignment: .center, spacing: 14) {
                VStack(alignment: .leading, spacing: 6) {
                    Toggle(
                        L10n.tr("settings.sync.enable"),
                        isOn: Binding(
                            get: { cloudSyncEnabled },
                            set: { cloudSync.setUserEnabled($0, reportStore: store) }
                        )
                    )
                    .toggleStyle(.switch)
                    .controlSize(.small)
                    .font(.system(size: 12, weight: .medium))

                    Text(L10n.tr("welcome.iphone.privacy"))
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)

                    Text(cloudSync.statusText)
                        .font(.system(size: 10.5))
                        .foregroundStyle(cloudSync.statusColor)
                        .fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)

                VStack(spacing: 4) {
                    QRCodeView(url: WelcomeGate.iPhoneAppStoreURL, size: 78)
                        .accessibilityLabel(L10n.tr("welcome.iphone.qr_accessibility"))
                    Text(L10n.tr("welcome.iphone.qr_caption"))
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                }
            }
        }
    }

    private var footer: some View {
        HStack {
            Spacer()
            Button(L10n.tr("common.done"), action: onDone)
                .keyboardShortcut(.defaultAction)
                .buttonStyle(InkButtonStyle())
        }
        .padding(.top, 2)
    }
}

private struct WindowTitleBridge: NSViewRepresentable {
    let title: String

    func makeNSView(context: Context) -> BridgeView {
        let view = BridgeView()
        view.windowTitle = title
        return view
    }

    func updateNSView(_ nsView: BridgeView, context: Context) {
        nsView.windowTitle = title
        nsView.applyTitle()
    }

    final class BridgeView: NSView {
        var windowTitle = ""

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            applyTitle()
        }

        func applyTitle() {
            guard let window, window.title != windowTitle else { return }
            window.title = windowTitle
        }
    }
}

private struct QRCodeView: View {
    let url: URL
    let size: CGFloat

    @State private var image: NSImage?

    var body: some View {
        Group {
            if let image {
                Image(nsImage: image)
                    .interpolation(.none)
                    .resizable()
                    .scaledToFit()
                    .frame(width: size, height: size)
            } else {
                Color.white
                    .frame(width: size, height: size)
            }
        }
        .padding(6)
        .background(Color.white)
        .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 6, style: .continuous)
                .strokeBorder(Color.black.opacity(0.08), lineWidth: 0.5)
        )
        .onAppear {
            if image == nil {
                image = QRCodeRenderer.makeImage(from: url.absoluteString)
            }
        }
    }
}

private enum QRCodeRenderer {
    private static let context = CIContext()

    static func makeImage(from string: String) -> NSImage? {
        guard let data = string.data(using: .utf8),
              let filter = CIFilter(name: "CIQRCodeGenerator") else {
            return nil
        }
        filter.setValue(data, forKey: "inputMessage")
        filter.setValue("M", forKey: "inputCorrectionLevel")
        guard let output = filter.outputImage,
              let cgImage = context.createCGImage(output, from: output.extent) else {
            return nil
        }
        return NSImage(cgImage: cgImage, size: NSSize(width: cgImage.width, height: cgImage.height))
    }
}
