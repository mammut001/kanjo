import XCTest
@testable import Kanjo

final class WidgetAgentLayoutTests: XCTestCase {
    private func arrange(_ agents: [String], order: [String], hidden: Set<String> = []) -> [String] {
        WidgetAgentLayout.arrange(agents, id: { $0 }, order: order, hidden: hidden)
    }

    func testSavedOrderComesFirstAndTheRestKeepDefaultOrder() {
        let result = arrange(["claude", "codex", "antigravity", "grok"], order: ["grok", "claude"])
        XCTAssertEqual(result, ["grok", "claude", "codex", "antigravity"])
    }

    func testUnknownAgentsInSavedOrderAreIgnored() {
        let result = arrange(["claude", "codex"], order: ["minimax", "codex", "claude"])
        XCTAssertEqual(result, ["codex", "claude"])
    }

    func testHiddenAgentsAreDroppedEvenWhenOrdered() {
        let result = arrange(["claude", "codex", "grok"], order: ["codex", "claude"], hidden: ["codex"])
        XCTAssertEqual(result, ["claude", "grok"])
    }

    func testDuplicateEntriesInSavedOrderPlaceAgentOnce() {
        let result = arrange(["claude", "codex"], order: ["codex", "codex", "claude"])
        XCTAssertEqual(result, ["codex", "claude"])
    }

    func testEmptyOrderKeepsDefault() {
        XCTAssertEqual(arrange(["claude", "codex"], order: []), ["claude", "codex"])
    }

    func testAgentsWithoutDataKeepTheirPlaceWhenTheListIsReordered() {
        // cursor 暂时没有额度数据，不在页面上。
        XCTAssertEqual(
            WidgetAgentLayout.mergedOrder(["codex", "claude"], saved: ["claude", "cursor", "codex"]),
            ["codex", "cursor", "claude"]
        )
        XCTAssertEqual(WidgetAgentLayout.mergedOrder(["codex"], saved: ["claude", "grok"]), ["claude", "grok", "codex"])
        XCTAssertEqual(WidgetAgentLayout.mergedOrder(["codex", "claude"], saved: []), ["codex", "claude"])
    }

    func testAHiddenAgentWithoutDataStaysHiddenAfterSaving() throws {
        try XCTSkipIf(WidgetSnapshotCache.sharedDefaults == nil, "App Group defaults unavailable")
        let savedOrder = WidgetAgentLayout.order
        let savedHidden = WidgetAgentLayout.hidden
        defer {
            WidgetAgentLayout.reset()
            if !savedOrder.isEmpty { WidgetAgentLayout.order = savedOrder }
            if !savedHidden.isEmpty { WidgetAgentLayout.hidden = savedHidden }
        }
        WidgetAgentLayout.order = ["claude", "cursor", "codex"]
        WidgetAgentLayout.hidden = ["cursor", "codex"]

        WidgetAgentLayout.save(agents: ["codex", "claude"], hidden: ["claude"])

        XCTAssertEqual(WidgetAgentLayout.order, ["codex", "cursor", "claude"])
        XCTAssertEqual(WidgetAgentLayout.hidden, ["cursor", "claude"])
    }
}
