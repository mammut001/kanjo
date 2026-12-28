import BackgroundTasks
import KanjoCore
import SwiftUI
import WidgetKit
import os

enum BackgroundRefreshManager {
    static let taskIdentifier = WidgetSnapshotCache.backgroundRefreshIdentifier

    static func register() {
        BGTaskScheduler.shared.register(forTaskWithIdentifier: taskIdentifier, using: nil) { task in
            guard let refreshTask = task as? BGAppRefreshTask else {
                task.setTaskCompleted(success: false)
                return
            }
            handle(task: refreshTask)
        }
    }

    static func schedule() {
        let request = BGAppRefreshTaskRequest(identifier: taskIdentifier)
        request.earliestBeginDate = Date(timeIntervalSinceNow: 30 * 60)
        do {
            try BGTaskScheduler.shared.submit(request)
            SyncLog.sync.info("BGAppRefreshTask scheduled")
        } catch {
            SyncLog.sync.info("BGAppRefreshTask schedule skipped: \(error.localizedDescription, privacy: .public)")
        }
    }

    private static func handle(task: BGAppRefreshTask) {
        schedule()
        let gate = CompletionGate()
        let fetchTask = Task {
            let source = CloudKitSnapshotSource()
            do {
                if let report = try await source.load() {
                    // iCloud 的两条通道快慢不一，后台可能拿到比缓存旧的快照：旧的不写，没变化也不用刷新小组件。
                    let changed = try? WidgetSnapshotCache.writeIfChanged(
                        report: report, deviceName: source.lastDeviceName
                    )
                    if changed == true {
                        WidgetCenter.shared.reloadAllTimelines()
                    }
                }
                gate.finish { task.setTaskCompleted(success: true) }
            } catch {
                SyncLog.sync.error("BGAppRefreshTask failed: \(error.localizedDescription, privacy: .private)")
                gate.finish { task.setTaskCompleted(success: false) }
            }
        }
        task.expirationHandler = {
            fetchTask.cancel()
            gate.finish { task.setTaskCompleted(success: false) }
        }
    }

    /// `setTaskCompleted` 只能调用一次；过期回调和拉取任务谁先结束谁提交。
    private final class CompletionGate: @unchecked Sendable {
        private let lock = NSLock()
        private var done = false

        func finish(_ body: () -> Void) {
            lock.lock()
            let first = !done
            if first { done = true }
            lock.unlock()
            if first { body() }
        }
    }
}

@main
struct KanjoApp: App {
    @State private var store = SnapshotStore()
    @State private var hasActivatedOnce = false
    @Environment(\.scenePhase) private var scenePhase

    init() {
        BackgroundRefreshManager.register()
        WidgetSnapshotCache.syncLanguagePreference()
    }

    var body: some Scene {
        WindowGroup {
            #if DEBUG
            if CommandLine.arguments.contains("-widgetGallery") {
                WidgetGalleryView()
            } else {
                appRoot
            }
            #else
            appRoot
            #endif
        }
        .onChange(of: scenePhase) { _, newPhase in
            if newPhase == .background {
                hasActivatedOnce = true
                BackgroundRefreshManager.schedule()
            } else if newPhase == .active, !ProStore.isRunningUnitTests {
                #if DEBUG
                if OnboardingDebugLaunch.parse() != nil { return }
                #endif
                // 回到前台时重新核对 Pro 资格（退款、家庭共享、离线期间的变化）。
                Task { await ProStore.shared.refreshEntitlement() }
                if hasActivatedOnce {
                    Task { await store.checkForUpdates() }
                } else {
                    hasActivatedOnce = true
                }
            }
        }
    }

    private var appRoot: some View {
        RootView(store: store)
            .onAppear {
                print("KANJO root appear args=\(CommandLine.arguments)")
                BackgroundRefreshManager.schedule()
            }
    }
}
