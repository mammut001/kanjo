import Foundation
import XCTest
@testable import KanjoCore

/// 每种受支持语言都要有和 en 完全相同的 key 集合，格式符的类型也要一致。
/// （scripts/check_l10n.py 在 CI 里查同样的事；这里确保打进 App 包的资源也没缺。）
final class LocalizationCompletenessTests: XCTestCase {
    private static let languages = ["en", "zh-Hans", "fr", "ja", "de", "es", "hi"]

    func testSupportedLanguagesAreTheSevenShippedOnes() {
        XCTAssertEqual(Set(L10n.supportedLanguages), Set(Self.languages))
        XCTAssertEqual(Set(AppLanguage.allCases.map(\.rawValue)), Set(Self.languages + ["system"]))
    }

    func testEveryLanguageHasTheSameKeysAsEnglish() throws {
        let en = try XCTUnwrap(L10n.allStrings(for: "en"))
        XCTAssertFalse(en.isEmpty)
        for lang in L10n.supportedLanguages where lang != "en" {
            let table = try XCTUnwrap(L10n.allStrings(for: lang), "no strings table for \(lang)")
            XCTAssertEqual(Set(table.keys).subtracting(en.keys).sorted(), [], "\(lang) has keys not in en")
            XCTAssertEqual(Set(en.keys).subtracting(table.keys).sorted(), [], "\(lang) is missing keys")
            for (key, value) in table {
                XCTAssertFalse(value.trimmingCharacters(in: .whitespaces).isEmpty && !(en[key] ?? "").trimmingCharacters(in: .whitespaces).isEmpty,
                               "\(lang) \(key) is empty")
            }
        }
    }

    func testFormatSpecifiersMatchEnglish() throws {
        let en = try XCTUnwrap(L10n.allStrings(for: "en"))
        let regex = try NSRegularExpression(pattern: "%(?:\\d+\\$)?[-+0#]*\\d*(?:\\.\\d+)?(lld|ld|d|i|u|f|g|@|s)")
        func specifiers(_ s: String) -> [String] {
            let ns = s as NSString
            return regex.matches(in: s, range: NSRange(location: 0, length: ns.length))
                .map { ns.substring(with: $0.range(at: 1)) }
                .sorted()
        }
        for lang in L10n.supportedLanguages where lang != "en" {
            let table = try XCTUnwrap(L10n.allStrings(for: lang))
            for (key, english) in en {
                guard let value = table[key] else { continue }
                XCTAssertEqual(specifiers(value), specifiers(english), "\(lang) \(key)")
            }
        }
    }

    func testDisplayNamesAreNativeAndDistinct() {
        let names = AppLanguage.allCases.filter { $0 != .system }.map(\.displayName)
        XCTAssertEqual(Set(names).count, names.count)
    }
}
