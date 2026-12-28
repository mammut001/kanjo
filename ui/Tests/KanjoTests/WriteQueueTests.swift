import XCTest
@testable import KanjoCore

final class WriteQueueTests: XCTestCase {
    func testCoalescesToLatestValueInFirstEnqueueOrder() {
        var queue = WriteQueue()
        queue.enqueue(WriteQueue.Write(email: "z@b.com", plan: "pro"))
        queue.enqueue(WriteQueue.Write(email: "a@d.com", plan: "max"))
        queue.enqueue(WriteQueue.Write(email: "m@d.com", plan: nil))
        queue.enqueue(WriteQueue.Write(email: "z@b.com", plan: "ultra"))
        XCTAssertEqual(queue.emails, ["z@b.com", "a@d.com", "m@d.com"])

        XCTAssertEqual(drain(&queue), [
            WriteQueue.Write(email: "z@b.com", plan: "ultra"),
            WriteQueue.Write(email: "a@d.com", plan: "max"),
            WriteQueue.Write(email: "m@d.com", plan: nil),
        ])
        XCTAssertTrue(queue.isEmpty)
        XCTAssertNil(queue.dequeueNext())
    }

    func testDiscardDropsOnlyTheseAccounts() {
        var queue = WriteQueue()
        queue.enqueue(WriteQueue.Write(email: "a@d.com", plan: "pro"))
        queue.enqueue(WriteQueue.Write(email: "b@d.com", plan: "pro"))
        queue.enqueue(WriteQueue.Write(email: "a@d.com", plan: "ultra"))
        queue.discard(emails: ["a@d.com"])
        XCTAssertEqual(drain(&queue), [WriteQueue.Write(email: "b@d.com", plan: "pro")])
    }

    /// 正在写第一个账号时整行移除：后面几个还在队列里，要能作废。
    func testAccountsBehindTheOneBeingWrittenCanStillBeDiscarded() {
        var queue = WriteQueue()
        for email in ["a@d.com", "b@d.com", "c@d.com"] { queue.enqueue(WriteQueue.Write(email: email, plan: "pro")) }
        XCTAssertEqual(queue.dequeueNext()?.email, "a@d.com")
        queue.discard(emails: ["a@d.com", "b@d.com", "c@d.com"])
        XCTAssertNil(queue.dequeueNext())
    }

    private func drain(_ queue: inout WriteQueue) -> [WriteQueue.Write] {
        var out: [WriteQueue.Write] = []
        while let write = queue.dequeueNext() { out.append(write) }
        return out
    }

    /// 移除三个账号时第二个写失败：第一个保持清空，后两个恢复；期间改选的套餐不动。
    func testFailedRemovalRestoresUnwrittenAccounts() {
        let pending = ["a@d.com": "", "b@d.com": "", "c@d.com": "", "d@d.com": "pro", "other@d.com": ""]
        XCTAssertEqual(
            AntigravityAggregation.undoingUnwrittenClears(
                pending, emails: ["a@d.com", "b@d.com", "c@d.com", "d@d.com"], written: ["a@d.com"]),
            ["a@d.com": "", "d@d.com": "pro", "other@d.com": ""])
    }

    func testOrderIsStableAcrossManyAccounts() {
        var queue = WriteQueue()
        let emails = (0..<50).map { "user\($0)@example.com" }
        for email in emails { queue.enqueue(WriteQueue.Write(email: email, plan: "a")) }
        for email in emails.reversed() { queue.enqueue(WriteQueue.Write(email: email, plan: "b")) }
        let batch = drain(&queue)
        XCTAssertEqual(batch.map(\.email), emails)
        XCTAssertTrue(batch.allSatisfy { $0.plan == "b" })
    }
}
