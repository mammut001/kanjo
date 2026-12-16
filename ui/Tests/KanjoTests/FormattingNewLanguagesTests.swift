import XCTest
@testable import KanjoCore

/// ja / de / es 的 token 缩写单位。
final class FormattingNewLanguagesTests: XCTestCase {
    func testJapaneseUsesManOkuCho() {
        XCTAssertEqual(Fmt.tokens(9999, language: "ja"), "9999")
        XCTAssertEqual(Fmt.tokens(12_345, language: "ja"), "1.2万")
        XCTAssertEqual(Fmt.tokens(188_000_000, language: "ja"), "1.9億")
        XCTAssertEqual(Fmt.tokens(1_200_000_000_000, language: "ja"), "1.2兆")
        XCTAssertEqual(Fmt.menuBarTokens(1_244_000, language: "ja"), "124万")
    }

    func testGermanUsesCommaAndMioMrd() {
        XCTAssertEqual(Fmt.tokens(999, language: "de"), "999")
        XCTAssertEqual(Fmt.tokens(12_345, language: "de"), "12,3k")
        XCTAssertEqual(Fmt.tokens(188_000_000, language: "de"), "188 Mio.")
        XCTAssertEqual(Fmt.tokens(23_500_000_000, language: "de"), "23,5 Mrd.")
        XCTAssertEqual(Fmt.menuBarTokens(12_345, language: "de"), "12,3k")
    }

    func testSpanishUsesCommaAndMM() {
        XCTAssertEqual(Fmt.tokens(12_345, language: "es"), "12,3k")
        XCTAssertEqual(Fmt.tokens(1_244_000, language: "es"), "1,2M")
        XCTAssertEqual(Fmt.tokens(23_500_000_000, language: "es"), "23,5MM")
    }

    func testHindiFallsBackToEnglishAbbreviations() {
        XCTAssertEqual(Fmt.tokens(12_345, language: "hi"), "12.3k")
        XCTAssertEqual(Fmt.tokens(188_000_000, language: "hi"), "188.0M")
    }
}
