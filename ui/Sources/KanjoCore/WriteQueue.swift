import Foundation

/// 账号套餐写入的待办队列。同一账号只保留最后一次选择，账号之间按首次入队的顺序写。
public struct WriteQueue: Equatable, Sendable {
    public struct Write: Equatable, Sendable {
        public let email: String
        public let plan: String?
        public init(email: String, plan: String?) {
            self.email = email
            self.plan = plan
        }
    }

    private var queue: [Write] = []

    public init() {}

    public var isEmpty: Bool { queue.isEmpty }

    /// 还有写入排队的账号。
    public var emails: Set<String> { Set(queue.map(\.email)) }

    public mutating func enqueue(_ write: Write) {
        queue.append(write)
    }

    /// 作废这些账号还没写的选择：整行移除之后不能再把旧选择写回去。
    public mutating func discard(emails: Set<String>) {
        queue.removeAll { emails.contains($0.email) }
    }

    /// 取出下一个要写的：最先入队的账号，只取它最后一次选择。一次只取一个，其余的留在队列里还能作废。
    public mutating func dequeueNext() -> Write? {
        guard let email = queue.first?.email, let latest = queue.last(where: { $0.email == email }) else { return nil }
        queue.removeAll { $0.email == email }
        return latest
    }
}
