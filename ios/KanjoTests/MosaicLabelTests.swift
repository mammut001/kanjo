import KanjoCore
import SwiftUI
import UIKit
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

    /// 画出来是等宽字体：窄字母（l、i）也占一样宽，不能按普通字体的宽度判断放得下。
    func testNarrowLettersAreMeasuredAsDrawn() throws {
        let font = UIFont.monospacedSystemFont(ofSize: 11, weight: .semibold)
        for name in ["illicit-little-utilities", "PocketTimer-desktop-client-monorepo", "weather-cli-desktop"] {
            for width in stride(from: 40.0, through: 260.0, by: 10) {
                let fit = MosaicLabel.fit(names: [name], amount: "$1.00", size: CGSize(width: width, height: 60))
                let label = try XCTUnwrap(fit.name)
                let drawn = (label as NSString).size(withAttributes: [.font: font]).width
                XCTAssertLessThanOrEqual(drawn, width - (width < 56 ? 8 : 12), "\(label) at \(width)")
            }
        }
    }

    func testNarrowestTileStillShowsThreeChars() {
        let result = MosaicLabel.fit(names: ["WWWWWWWWWW"], amount: "$1.00", size: CGSize(width: 40, height: 44))
        XCTAssertEqual(result.name, "WWW…")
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
