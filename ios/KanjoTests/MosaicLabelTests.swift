import KanjoCore
import SwiftUI
import XCTest
@testable import Kanjo

final class MosaicLabelTests: XCTestCase {
    func testTooSmallTileShowsNothing() {
        XCTAssertEqual(
            MosaicLabel.fit(names: ["Kanjo"], amount: "$12.34", size: CGSize(width: 39, height: 50)).name,
            nil
        )
        XCTAssertFalse(
            MosaicLabel.fit(names: ["Kanjo"], amount: "$12.34", size: CGSize(width: 39, height: 50)).amount
        )
        XCTAssertEqual(
            MosaicLabel.fit(names: ["Kanjo"], amount: "$12.34", size: CGSize(width: 120, height: 17)).name,
            nil
        )
    }

    func testWideTallTileShowsFullNameAndAmount() {
        let result = MosaicLabel.fit(names: ["Kanjo"], amount: "$12.34", size: CGSize(width: 140, height: 60))
        XCTAssertEqual(result.name, "Kanjo")
        XCTAssertTrue(result.amount)
    }

    func testShortTileShowsNameWithoutAmount() {
        let result = MosaicLabel.fit(names: ["Kanjo"], amount: "$12.34", size: CGSize(width: 140, height: 24))
        XCTAssertEqual(result.name, "Kanjo")
        XCTAssertFalse(result.amount)
    }

    func testLongNameTruncatesWithEllipsisWhenAtLeastThreeCharsFit() {
        let result = MosaicLabel.fit(
            names: ["SuperLongProjectNameThatDoesNotFit"],
            amount: "$123,456.78",
            size: CGSize(width: 60, height: 48)
        )
        guard let name = result.name else {
            return XCTFail("Expected truncated name to fit in 60x48 tile")
        }
        XCTAssertTrue(name.hasSuffix("…"), "Expected ellipsis suffix, got \(name)")
        let visibleCount = name.dropLast().count
        XCTAssertGreaterThanOrEqual(visibleCount, 3)
        // Amount does not fit completely inside 60pt width.
        XCTAssertFalse(result.amount)
    }

    func testFewerThanThreeVisibleCharsReturnsNoLabel() {
        // Very narrow tile (40pt wide) with wide glyphs ("WWWWWWWW") cannot fit 3 visible chars + ellipsis.
        let result = MosaicLabel.fit(
            names: ["WWWWWWWWWW"],
            amount: "$1.00",
            size: CGSize(width: 40, height: 44)
        )
        XCTAssertNil(result.name)
        XCTAssertFalse(result.amount)
    }

    func testShortNameThatCannotFitIsNotTruncatedBelowThreeChars() {
        let result = MosaicLabel.fit(
            names: ["WW"],
            amount: "$1.00",
            size: CGSize(width: 40, height: 44)
        )
        // "WW" is only 2 chars; if it fits whole it's fine, if not it must return nil (never truncate below 3 chars).
        if let name = result.name {
            XCTAssertFalse(name.hasSuffix("…"))
        }
    }

    func testMoreTilePrefersFullShortFallbackOverTruncatedLongName() {
        let result = MosaicLabel.fit(
            names: ["+12 more", "+12"],
            amount: "$1.23",
            size: CGSize(width: 48, height: 28)
        )
        XCTAssertEqual(result.name, "+12")
        XCTAssertFalse(result.amount)
    }

    func testAmountOnlyShowsWhenItFitsCompletely() {
        let fits = MosaicLabel.fit(names: ["App"], amount: "$5", size: CGSize(width: 46, height: 44))
        XCTAssertTrue(fits.amount)

        let tooWide = MosaicLabel.fit(names: ["App"], amount: "$1,234,567.89", size: CGSize(width: 46, height: 44))
        XCTAssertFalse(tooWide.amount)
    }
}
