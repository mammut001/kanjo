import XCTest
@testable import KanjoCore

final class SyncExportDecisionTests: XCTestCase {
    func testUnchangedSettingsUpload() {
        for hide in [true, false] {
            XCTAssertEqual(.upload, SyncExportDecision.make(enabledNow: true, hidNames: hide, hideNamesNow: hide))
        }
    }

    func testTurningSyncOffDuringTheExportStopsTheUpload() {
        for (before, now) in [(false, false), (false, true), (true, false), (true, true)] {
            XCTAssertEqual(.stop, SyncExportDecision.make(enabledNow: false, hidNames: before, hideNamesNow: now))
        }
    }

    func testChangingHiddenNamesDuringTheExportStartsOver() {
        XCTAssertEqual(.exportAgain, SyncExportDecision.make(enabledNow: true, hidNames: false, hideNamesNow: true))
        XCTAssertEqual(.exportAgain, SyncExportDecision.make(enabledNow: true, hidNames: true, hideNamesNow: false))
    }
}
