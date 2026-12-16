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
}
