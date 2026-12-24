import XCTest
@testable import KanjoCore

final class InkContrastTests: KanjoTestCase {
    func testBlackAndWhiteEndpoints() {
        XCTAssertEqual(InkContrast.relativeLuminance(0x000000), 0.0, accuracy: 1e-9)
        XCTAssertEqual(InkContrast.relativeLuminance(0xFFFFFF), 1.0, accuracy: 1e-9)
        XCTAssertEqual(InkContrast.contrastRatio(0x000000, 0xFFFFFF), 21.0, accuracy: 1e-9)
        XCTAssertEqual(InkContrast.contrastRatio(0xFFFFFF, 0x000000), 21.0, accuracy: 1e-9)
        XCTAssertEqual(InkContrast.contrastRatio(0x123456, 0x123456), 1.0, accuracy: 1e-9)
        XCTAssertEqual(InkContrast.inkHex(on: 0x000000), InkContrast.whiteHex)
        XCTAssertEqual(InkContrast.inkHex(on: 0xFFFFFF), InkContrast.blackHex)
    }

    func testChosenInkMeetsWCAGAAOnAllAgentColorsLightAndDark() {
        for (agent, pair) in AgentColors.all.sorted(by: { $0.key < $1.key }) {
            let lightInk = InkContrast.inkHex(on: pair.light)
            let lightRatio = InkContrast.contrastRatio(lightInk, pair.light)
            XCTAssertTrue(lightInk == InkContrast.blackHex || lightInk == InkContrast.whiteHex)
            XCTAssertGreaterThanOrEqual(
                lightRatio, 4.5,
                "\(agent) light #\(String(format: "%06X", pair.light)) ink #\(String(format: "%06X", lightInk)) contrast \(lightRatio)"
            )

            let darkInk = InkContrast.inkHex(on: pair.dark)
            let darkRatio = InkContrast.contrastRatio(darkInk, pair.dark)
            XCTAssertTrue(darkInk == InkContrast.blackHex || darkInk == InkContrast.whiteHex)
            XCTAssertGreaterThanOrEqual(
                darkRatio, 4.5,
                "\(agent) dark #\(String(format: "%06X", pair.dark)) ink #\(String(format: "%06X", darkInk)) contrast \(darkRatio)"
            )
        }
    }

    func testChosenInkMeetsWCAGAAOnNeutralLightAndDark() {
        let lightInk = InkContrast.inkHex(on: AgentColors.neutral.light)
        XCTAssertGreaterThanOrEqual(InkContrast.contrastRatio(lightInk, AgentColors.neutral.light), 4.5)

        let darkInk = InkContrast.inkHex(on: AgentColors.neutral.dark)
        XCTAssertGreaterThanOrEqual(InkContrast.contrastRatio(darkInk, AgentColors.neutral.dark), 4.5)
    }
}
