import KanjoCore
import UserNotifications

/// 续费和免费试用到期前的本地通知。每次把自己的通知全部撤下再重排，清单就是唯一依据。
@MainActor
final class SubscriptionReminderScheduler {
    static let shared = SubscriptionReminderScheduler()

    private static let prefix = "kanjo.subscription."
    private var task: Task<Void, Never>?

    /// 有提醒打开时才问；已经选过的不会再弹。
    func requestPermission() async {
        guard !ProStore.isRunningUnitTests else { return }
        _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
    }

    func isDenied() async -> Bool {
        guard !ProStore.isRunningUnitTests else { return false }
        return await UNUserNotificationCenter.current().notificationSettings().authorizationStatus == .denied
    }

    func sync(report: UsageReport, book: SubscriptionBook) {
        guard !ProStore.isRunningUnitTests else { return }
        let requests = SubscriptionLedger.reminders(SubscriptionLedger.lines(report: report, book: book),
                                                    timezone: RangeEngine.timezone(of: report)).map(Self.request)
        // 一次接一次地做，后来的结果留下。
        let previous = task
        task = Task {
            await previous?.value
            await Self.replacePending(with: requests)
        }
    }

    private static func replacePending(with requests: [UNNotificationRequest]) async {
        let center = UNUserNotificationCenter.current()
        let old = await center.pendingNotificationRequests().map(\.identifier).filter { $0.hasPrefix(prefix) }
        center.removePendingNotificationRequests(withIdentifiers: old)
        for request in requests {
            try? await center.add(request)
        }
    }

    private static func request(_ reminder: SubscriptionReminder) -> UNNotificationRequest {
        let content = UNMutableNotificationContent()
        let cancel: String
        if let days = reminder.trialDaysLeft {
            content.title = L10n.tr(days == 1 ? "ios.subs.notify.trial_tomorrow" : "ios.subs.notify.trial_in_2_days",
                                    reminder.name)
            cancel = L10n.tr("ios.subs.notify.trial_body")
        } else if reminder.daysLeft > 1 {
            content.title = L10n.tr("ios.subs.notify.title_days", reminder.name, reminder.daysLeft)
            cancel = L10n.tr("ios.subs.notify.body_days")
        } else {
            content.title = L10n.tr("ios.subs.notify.title", reminder.name)
            cancel = L10n.tr("ios.subs.notify.body")
        }
        if let price = reminder.price {
            content.body = SubscriptionLedger.money(price, currency: reminder.currency) + " · " + cancel
        } else {
            content.body = cancel
        }
        content.sound = .default
        return UNNotificationRequest(identifier: prefix + reminder.id, content: content,
                                     trigger: UNCalendarNotificationTrigger(dateMatching: reminder.fireAt, repeats: false))
    }
}
