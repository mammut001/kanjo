import XCTest
@testable import KanjoCore

final class FormattingTests: KanjoTestCase {
    /// 相对时间用应用语言，不是系统语言。
    func testRelativeTimeUsesAppLanguage() {
        let now = Date(timeIntervalSince1970: 1_790_000_000)
        let cases = [("en", "5 minutes ago"), ("de", "vor 5 Minuten"), ("fr", "il y a 5 minutes"), ("zh-Hans", "5分钟前")]
        for (language, text) in cases {
            XCTAssertEqual(Fmt.relative(now.addingTimeInterval(-300), now: now, language: language), text)
        }
    }

    func testCredits() {
        XCTAssertEqual(Fmt.credits(0), "0")
        XCTAssertEqual(Fmt.credits(0.004), "<0.01")
        XCTAssertEqual(Fmt.credits(-0.004), "-<0.01")
        XCTAssertEqual(Fmt.credits(0.5), "0.5")
        XCTAssertEqual(Fmt.credits(12.345), "12.35")
        XCTAssertEqual(Fmt.credits(1234.5), "1,234.5")
        XCTAssertEqual(Fmt.credits(1000), "1,000")
    }

    func testMoney() {
        XCTAssertEqual(Fmt.money(0), "$0.00")
        XCTAssertEqual(Fmt.money(0.0013), "<$0.01")
        XCTAssertEqual(Fmt.money(0.009999), "<$0.01")
        XCTAssertEqual(Fmt.money(0.01), "$0.01")
        XCTAssertEqual(Fmt.money(12.345), "$12.35")
        XCTAssertEqual(Fmt.money(1234.5), "$1,234.50")
        XCTAssertEqual(Fmt.money(-1.5), "-$1.50")
        XCTAssertEqual(Fmt.money(3, currency: "EUR"), "EUR 3.00")
        XCTAssertEqual(Fmt.money(.nan), "—")
        XCTAssertEqual(Fmt.money(.infinity), "—")
    }

    func testBalanceAndQuotaCount() {
        XCTAssertEqual(Fmt.balance(36.63, currency: "CNY"), "¥36.63")
        XCTAssertEqual(Fmt.balance(14.35, currency: "USD"), "$14.35")
        XCTAssertEqual(Fmt.balance(1234.5, currency: "EUR"), "€1,234.50")
        XCTAssertEqual(Fmt.balance(9.0, currency: "GBP"), "£9.00")
        XCTAssertEqual(Fmt.balance(.nan, currency: "USD"), "—")
        XCTAssertEqual(Fmt.quotaCount(0), "0")
        XCTAssertEqual(Fmt.quotaCount(300), "300")
        XCTAssertEqual(Fmt.quotaCount(1500), "1.5k")
        XCTAssertEqual(Fmt.quotaCount(20000), "20k")
        XCTAssertEqual(Fmt.quotaCount(1_250_000), "1.3M")
    }

    func testMenuBarMoney() {
        // < 100：两位小数，保留 <$0.01
        XCTAssertEqual(Fmt.menuBarMoney(0.004), "<$0.01")
        XCTAssertEqual(Fmt.menuBarMoney(12.345), "$12.35")
        XCTAssertEqual(Fmt.menuBarMoney(99.99), "$99.99")

        // 100 ..< 10,000：无小数，千分位分组
        XCTAssertEqual(Fmt.menuBarMoney(100), "$100")
        XCTAssertEqual(Fmt.menuBarMoney(3056.88), "$3,057")

        // >= 10,000：紧凑 K/M 一位小数，去尾部 .0（四舍五入 >= 10,000 也进位到此档）
        XCTAssertEqual(Fmt.menuBarMoney(9999.6), "$10K")
        XCTAssertEqual(Fmt.menuBarMoney(10000), "$10K")
        XCTAssertEqual(Fmt.menuBarMoney(12345), "$12.3K")
        XCTAssertEqual(Fmt.menuBarMoney(1_234_567), "$1.2M")

        // 负数：保持前导 -
        XCTAssertEqual(Fmt.menuBarMoney(-0.004), "-<$0.01")
        XCTAssertEqual(Fmt.menuBarMoney(-12.345), "-$12.35")
        XCTAssertEqual(Fmt.menuBarMoney(-3056.88), "-$3,057")
        XCTAssertEqual(Fmt.menuBarMoney(-12345), "-$12.3K")

        // 非 USD
        XCTAssertEqual(Fmt.menuBarMoney(12.345, currency: "EUR"), "EUR 12.35")
        XCTAssertEqual(Fmt.menuBarMoney(3056.88, currency: "EUR"), "EUR 3,057")
        XCTAssertEqual(Fmt.menuBarMoney(12345, currency: "EUR"), "EUR 12.3K")
        XCTAssertEqual(Fmt.menuBarMoney(-3056.88, currency: "EUR"), "-EUR 3,057")
    }

    func testMenuBarText() {
        // 金额模式：固定窗口有后缀，其余无后缀
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .all), "$3,057")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .today), "$3,057 · \(TimeRange.today.menuBarSuffix!)")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .days7), "$3,057 · \(TimeRange.days7.shortLabel)")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .days30), "$3,057 · \(TimeRange.days30.shortLabel)")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .lastWeek), "$3,057")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .sinceReset), "$3,057")
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .billingCycle), "$3,057")

        // Token 模式：数字带 tok 单位，固定窗口有后缀，其余无后缀
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .all), "23.5B tok")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .today), "23.5B tok · \(TimeRange.today.menuBarSuffix!)")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .days7), "23.5B tok · \(TimeRange.days7.shortLabel)")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .days30), "23.5B tok · \(TimeRange.days30.shortLabel)")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .lastWeek), "23.5B tok")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .sinceReset), "23.5B tok")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .billingCycle), "23.5B tok")

        // 统一模式入口
        XCTAssertEqual(MenuBarText.make(mode: .cost, cost: 100, tokens: 500, range: .today), "$100 · today")
        XCTAssertEqual(MenuBarText.make(mode: .tokens, cost: 100, tokens: 500, range: .today), "500 tok · today")
        XCTAssertEqual(MenuBarText.make(mode: .cost, cost: 100, tokens: 500, range: .days7), "$100 · \(TimeRange.days7.shortLabel)")
        XCTAssertEqual(MenuBarText.make(mode: .tokens, cost: 100, tokens: 500, range: .days7), "500 tok · \(TimeRange.days7.shortLabel)")

        // 紧凑模式：去掉 tok 单位和/或隐藏时间范围后缀
        XCTAssertEqual(MenuBarText.make(cost: 3056.88, currency: "USD", range: .today, showRange: false), "$3,057")
        XCTAssertEqual(MenuBarText.make(tokens: 1_244_000, range: .today, language: "zh-Hans", includeUnit: false, showRange: false), "124万")
        XCTAssertEqual(MenuBarText.make(tokens: 1_244_000, range: .today, language: "zh-Hans", includeUnit: false, showRange: true), "124万 · \(TimeRange.today.menuBarSuffix!)")
        XCTAssertEqual(MenuBarText.make(mode: .tokens, cost: 100, tokens: 1_244_000, range: .today, language: "en", includeTokenUnit: false, showRange: false), "1.2M")
    }

    func testMenuBarTokens() {
        // English
        XCTAssertEqual(Fmt.menuBarTokens(999, language: "en"), "999")
        XCTAssertEqual(Fmt.menuBarTokens(1000, language: "en"), "1k")
        XCTAssertEqual(Fmt.menuBarTokens(12_345, language: "en"), "12.3k")
        XCTAssertEqual(Fmt.menuBarTokens(124_400, language: "en"), "124k")
        XCTAssertEqual(Fmt.menuBarTokens(999_500, language: "en"), "1M")
        XCTAssertEqual(Fmt.menuBarTokens(1_244_000, language: "en"), "1.2M")
        XCTAssertEqual(Fmt.menuBarTokens(188_000_000, language: "en"), "188M")
        XCTAssertEqual(Fmt.menuBarTokens(-124_400, language: "en"), "-124k")

        // Simplified Chinese
        XCTAssertEqual(Fmt.menuBarTokens(9999, language: "zh-Hans"), "9999")
        XCTAssertEqual(Fmt.menuBarTokens(10_000, language: "zh-Hans"), "1万")
        XCTAssertEqual(Fmt.menuBarTokens(12_345, language: "zh-Hans"), "1.2万")
        XCTAssertEqual(Fmt.menuBarTokens(1_244_000, language: "zh-Hans"), "124万")
        XCTAssertEqual(Fmt.menuBarTokens(999_500, language: "zh-Hans"), "100万")
        XCTAssertEqual(Fmt.menuBarTokens(99_995_000, language: "zh-Hans"), "1亿")
        XCTAssertEqual(Fmt.menuBarTokens(-1_244_000, language: "zh-Hans"), "-124万")

        // French
        XCTAssertEqual(Fmt.menuBarTokens(1000, language: "fr"), "1k")
        XCTAssertEqual(Fmt.menuBarTokens(12_345, language: "fr"), "12,3k")
        XCTAssertEqual(Fmt.menuBarTokens(124_400, language: "fr"), "124k")
        XCTAssertEqual(Fmt.menuBarTokens(1_244_000, language: "fr"), "1,2M")
        XCTAssertEqual(Fmt.menuBarTokens(188_000_000, language: "fr"), "188M")
    }

    func testTokens() {
        XCTAssertEqual(Fmt.tokens(0), "0")
        XCTAssertEqual(Fmt.tokens(999), "999")
        XCTAssertEqual(Fmt.tokens(1000), "1.0k")
        XCTAssertEqual(Fmt.tokens(12_345), "12.3k")
        XCTAssertEqual(Fmt.tokens(999_950), "1.0M")
        XCTAssertEqual(Fmt.tokens(999_960), "1.0M")
        XCTAssertEqual(Fmt.tokens(4_560_000), "4.6M")
        XCTAssertEqual(Fmt.tokens(188_000_000), "188.0M")
        XCTAssertEqual(Fmt.tokens(2_500_000_000), "2.5B")
        XCTAssertEqual(Fmt.tokens(23_500_000_000), "23.5B")
        XCTAssertEqual(Fmt.tokens(-12_345), "-12.3k")
    }

    func testTokensZh() {
        // < 10,000 plain digits with no grouping
        XCTAssertEqual(Fmt.tokens(0, language: "zh-Hans"), "0")
        XCTAssertEqual(Fmt.tokens(999, language: "zh-Hans"), "999")
        XCTAssertEqual(Fmt.tokens(9999, language: "zh-Hans"), "9999")

        // 10,000 boundary -> 1万
        XCTAssertEqual(Fmt.tokens(10_000, language: "zh-Hans"), "1万")
        XCTAssertEqual(Fmt.tokens(12_345, language: "zh-Hans"), "1.2万")
        XCTAssertEqual(Fmt.tokens(1_011_000, language: "zh-Hans"), "101.1万")

        // >= 1000万 (>= 10,000,000) show no decimal
        XCTAssertEqual(Fmt.tokens(10_000_000, language: "zh-Hans"), "1000万")
        XCTAssertEqual(Fmt.tokens(13_647_000, language: "zh-Hans"), "1365万")
        XCTAssertEqual(Fmt.tokens(75_137_000, language: "zh-Hans"), "7514万")
        XCTAssertEqual(Fmt.tokens(99_994_000, language: "zh-Hans"), "9999万")
        // 99,995,000 rounds to 10000万 and rolls over to 1亿
        XCTAssertEqual(Fmt.tokens(99_995_000, language: "zh-Hans"), "1亿")
        XCTAssertEqual(Fmt.tokens(99_999_600, language: "zh-Hans"), "1亿")

        // 1e8 boundary
        XCTAssertEqual(Fmt.tokens(100_000_000, language: "zh-Hans"), "1亿")
        XCTAssertEqual(Fmt.tokens(188_000_000, language: "zh-Hans"), "1.9亿")
        XCTAssertEqual(Fmt.tokens(23_500_000_000, language: "zh-Hans"), "235亿")
        XCTAssertEqual(Fmt.tokens(23_540_000_000, language: "zh-Hans"), "235.4亿")

        // >= 1000亿 (>= 100,000,000,000) show no decimal
        XCTAssertEqual(Fmt.tokens(100_000_000_000, language: "zh-Hans"), "1000亿")
        XCTAssertEqual(Fmt.tokens(123_456_789_000, language: "zh-Hans"), "1235亿")

        // 1e12 boundary
        XCTAssertEqual(Fmt.tokens(1_000_000_000_000, language: "zh-Hans"), "1万亿")
        XCTAssertEqual(Fmt.tokens(1_234_567_890_123, language: "zh-Hans"), "1.2万亿")

        // Negative values
        XCTAssertEqual(Fmt.tokens(-9999, language: "zh-Hans"), "-9999")
        XCTAssertEqual(Fmt.tokens(-12_345, language: "zh-Hans"), "-1.2万")
        XCTAssertEqual(Fmt.tokens(-188_000_000, language: "zh-Hans"), "-1.9亿")

        // Matches when language prefix is zh
        XCTAssertEqual(Fmt.tokens(12_345, language: "zh"), "1.2万")

        // Automatically follows L10n.currentLanguage
        AppDefaults.store.set(AppLanguage.zhHans.rawValue, forKey: SettingsKeys.appLanguage)
        XCTAssertEqual(Fmt.tokens(9999), "9999")
        XCTAssertEqual(Fmt.tokens(12_345), "1.2万")
        XCTAssertEqual(Fmt.tokens(23_500_000_000), "235亿")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .all), "235亿 tok")
    }

    func testTokensFr() {
        XCTAssertEqual(Fmt.tokens(0, language: "fr"), "0")
        XCTAssertEqual(Fmt.tokens(999, language: "fr"), "999")
        XCTAssertEqual(Fmt.tokens(1000, language: "fr"), "1k")
        XCTAssertEqual(Fmt.tokens(9999, language: "fr"), "10k")
        XCTAssertEqual(Fmt.tokens(10_000, language: "fr"), "10k")
        XCTAssertEqual(Fmt.tokens(12_345, language: "fr"), "12,3k")
        XCTAssertEqual(Fmt.tokens(999_950, language: "fr"), "1M")
        XCTAssertEqual(Fmt.tokens(99_995_000, language: "fr"), "100M")
        XCTAssertEqual(Fmt.tokens(100_000_000, language: "fr"), "100M")
        XCTAssertEqual(Fmt.tokens(188_000_000, language: "fr"), "188M")
        XCTAssertEqual(Fmt.tokens(23_500_000_000, language: "fr"), "23,5Md")
        XCTAssertEqual(Fmt.tokens(1_000_000_000_000, language: "fr"), "1000Md")

        // Negative values
        XCTAssertEqual(Fmt.tokens(-12_345, language: "fr"), "-12,3k")
        XCTAssertEqual(Fmt.tokens(-188_000_000, language: "fr"), "-188M")

        // Automatically follows L10n.currentLanguage
        AppDefaults.store.set(AppLanguage.fr.rawValue, forKey: SettingsKeys.appLanguage)
        XCTAssertEqual(Fmt.tokens(12_345), "12,3k")
        XCTAssertEqual(Fmt.tokens(188_000_000), "188M")
        XCTAssertEqual(Fmt.tokens(23_500_000_000), "23,5Md")
        XCTAssertEqual(MenuBarText.make(tokens: 23_500_000_000, range: .all), "23,5Md tok")
    }

    func testPerMonthAndMultiple() {
        XCTAssertEqual(Fmt.perMonth(100), "$100/mo")
        XCTAssertEqual(Fmt.perMonth(20), "$20/mo")
        XCTAssertEqual(Fmt.perMonth(19.5), "$19.50/mo")
        XCTAssertEqual(Fmt.perMonth(nil), "—")
        XCTAssertEqual(Fmt.multiple(15.72), "15.7×")
        XCTAssertEqual(Fmt.multiple(0), "0.0×")
        XCTAssertEqual(Fmt.multiple(nil), "—")
    }

    func testBytes() {
        XCTAssertEqual(Fmt.bytes(0), "0 B")
        XCTAssertEqual(Fmt.bytes(999), "999 B")
        XCTAssertEqual(Fmt.bytes(1_500), "1.5 KB")
        XCTAssertEqual(Fmt.bytes(626_000_000), "626 MB")
        XCTAssertEqual(Fmt.bytes(1_100_000_000), "1.1 GB")
        XCTAssertEqual(Fmt.bytes(11_800_000_000), "11.8 GB")
        XCTAssertEqual(Fmt.bytes(55_200_000_000), "55.2 GB")
        XCTAssertEqual(Fmt.bytes(8_000_000_000), "8 GB")
    }

    func testPercent() {
        XCTAssertEqual(Fmt.percent(1), "100%")
        XCTAssertEqual(Fmt.percent(0.6), "60%")
        XCTAssertEqual(Fmt.percent(0.004), "0.4%")
        XCTAssertEqual(Fmt.percent(.nan), "—")
        XCTAssertEqual(Fmt.percent(.infinity), "—")
    }

    func testDay() {
        XCTAssertEqual(Fmt.day("2026-10-22"), "Oct 22, 2026")
        XCTAssertEqual(Fmt.day(nil), "—")
    }

    func testAttributionExplanationUsesThreshold() {
        XCTAssertTrue(AttributionInfo.explanation("dominant", threshold: 0.8).contains("80%"))
        XCTAssertTrue(AttributionInfo.explanation("weird", threshold: 0.8).contains("Unknown"))
    }

    /// 刻度之间要分得开：每天只花几分钱时不能都写成 "$0.0"。
    func testAxisMoneyKeepsSmallTicksApart() {
        let cases: [(Double, String)] = [
            (0, "$0"), (5, "$5"), (2.5, "$2.5"), (1250, "$1250"), (0.5, "$0.5"), (0.25, "$0.25"),
            (0.05, "$0.05"), (0.025, "$0.025"), (0.02, "$0.02"), (0.001, "$0.001"), (0.1 + 0.2, "$0.3"),
            (0.06000000000000001, "$0.06"), (-0.0, "$0"),
        ]
        for (value, text) in cases { XCTAssertEqual(Fmt.axisMoney(value), text) }
        XCTAssertEqual(Fmt.axisMoney(0.05, currency: "eur"), "EUR 0.05")
    }
}
