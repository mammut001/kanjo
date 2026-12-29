import XCTest
@testable import KanjoCore

final class LocalizationArgumentOrderTests: KanjoTestCase {
    /// 调用方按 (百分比, 套餐名) 传参；中文模板需用显式序号把套餐名放在前面。
    func testCycleShareChineseUsesPercentThenPlanArguments() {
        XCTAssertEqual(
            L10n.tr("project.cycle_share", language: "zh-Hans", "37%", "Claude Max 5x"),
            "此仓库：占本账期 Claude Max 5x 用量的 37%")
        XCTAssertEqual(
            L10n.tr("project.cycle_share", language: "en", "37%", "Claude Max 5x"),
            "This repo: 37% of your Claude Max 5x usage this cycle")
    }

    /// Typed dates keep the order of the user's region: 3 April is not March 4 in the UK.
    func testDateFieldsKeepTheRegionsOrder() {
        func short(_ language: String, _ region: String?) -> String {
            let f = DateFormatter()
            f.locale = L10n.dateFieldLocale(language: language, region: region)
            f.timeZone = TimeZone(identifier: "UTC")
            f.dateStyle = .short
            return f.string(from: Date(timeIntervalSince1970: 1_775_174_400))
        }
        XCTAssertEqual(short("en", "GB"), "03/04/2026")
        XCTAssertEqual(short("en", "US"), "4/3/26")
        XCTAssertEqual(short("fr", "CA"), "2026-04-03")
        XCTAssertEqual(short("de", nil), "03.04.26")
        XCTAssertEqual(L10n.dateFieldLocale(language: "zh-Hans", region: "GB").language.languageCode?.identifier, "zh")
    }
}
