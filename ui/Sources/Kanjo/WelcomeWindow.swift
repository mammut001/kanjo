import AppKit
import KanjoCore
import SwiftUI

/// 单例欢迎窗口控制器：普通带标题栏可关闭 NSWindow，不改变应用的 `.accessory` 策略。
@MainActor
final class WelcomeWindowController {
    static let shared = WelcomeWindowController()

    private var window: NSWindow?

    private init() {}

    func show(store: ReportStore = .shared) {
        let w: NSWindow
        if let existing = window {
            w = existing
            w.title = L10n.tr("welcome.window_title")
            if !w.isVisible {
                w.center()
            }
        } else {
            w = Self.makeWindow(store: store) { [weak self] in
                self?.close()
            }
            window = w
        }
        w.makeKeyAndOrderFront(nil)
        AppearanceController.applyStored()
        NSApp.activate(ignoringOtherApps: true)
    }

    func close() {
        window?.close()
    }

    static func makeWindow(store: ReportStore = .shared, onClose: @escaping () -> Void) -> NSWindow {
        let root = WelcomeView(onDone: onClose)
            .environmentObject(store)
        let hosting = NSHostingController(rootView: root)
        hosting.sizingOptions = .preferredContentSize
        let w = NSWindow(contentViewController: hosting)
        w.styleMask = [.titled, .closable]
        w.title = L10n.tr("welcome.window_title")
        w.isReleasedWhenClosed = false
        hosting.view.layoutSubtreeIfNeeded()
        let fitting = hosting.view.fittingSize
        if fitting.width > 0 && fitting.height > 0 {
            w.setContentSize(NSSize(width: WelcomeView.width, height: fitting.height))
        }
        w.center()
        return w
    }
}
