import XCTest

/// Drives the already-installed Kanjo iOS app (sample data) through the App Store storyline.
/// Everything is parameterised by environment variables handed over by `capture.sh`
/// (xcodebuild forwards `TEST_RUNNER_<NAME>` as `<NAME>`).
final class CaptureTests: XCTestCase {
    let appID = "com.lanshuagent.kanjo.ios"
    let springboard = XCUIApplication(bundleIdentifier: "com.apple.springboard")

    var env: [String: String] { ProcessInfo.processInfo.environment }
    var lang: String { env["KANJO_LANG"] ?? "en" }
    var langName: String { env["KANJO_LANG_NAME"] ?? "English" }
    var outDir: URL { URL(fileURLWithPath: env["KANJO_CAPTURE_OUT"] ?? "/tmp/kanjo-capture") }
    var app: XCUIApplication!

    override func setUp() {
        continueAfterFailure = false
        try? FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)
    }

    // MARK: helpers

    func launchApp(tab: String? = "-startTabOverview", extra: [String] = []) {
        app = XCUIApplication(bundleIdentifier: appID)
        app.terminate()
        // -unlockPro: Debug-only switch added with the Kanjo Pro paywall (PR #219), ignored by builds without it.
        app.launchArguments = ["-useSampleSnapshot", "-unlockPro"] + (tab.map { [$0] } ?? []) + extra
        app.launch()
        sleep(2)
    }

    func shot(_ name: String) {
        let png = XCUIScreen.main.screenshot().pngRepresentation
        try? png.write(to: outDir.appendingPathComponent("\(name).png"))
    }

    func mark(_ name: String) {
        try? "\(Date().timeIntervalSince1970)".write(to: outDir.appendingPathComponent("\(name).marker"), atomically: true, encoding: .utf8)
    }

    /// A sync point for the screen recording, whose clock is not wall clock: note the time and flash dark mode.
    /// compose.py finds the two flashes (before and after the take) and maps marker times onto the video.
    func sync(_ name: String) {
        mark(name)
        XCUIDevice.shared.appearance = .dark
        sleep(3)                                   // long enough even when the Home Screen is slow to repaint
        XCUIDevice.shared.appearance = .light
        sleep(2)
    }

    func dump(_ name: String, _ element: XCUIElement) {
        try? element.debugDescription.write(to: outDir.appendingPathComponent("\(name).txt"), atomically: true, encoding: .utf8)
    }

    func at(_ x: Double, _ y: Double) -> XCUICoordinate {
        let w = XCUIApplication(bundleIdentifier: appID).windows.firstMatch
        return w.coordinate(withNormalizedOffset: CGVector(dx: x, dy: y))
    }

    /// One-finger drag with a slow, steady speed so SwiftUI scroll views follow it.
    func drag(from a: (Double, Double), to b: (Double, Double), velocity: CGFloat = 450, hold: TimeInterval = 0.05, settle: TimeInterval = 0.4) {
        // Resting the finger for `settle` before lifting kills the fling, so the scroll stops where we drag to.
        at(a.0, a.1).press(forDuration: hold, thenDragTo: at(b.0, b.1), withVelocity: XCUIGestureVelocity(velocity), thenHoldForDuration: settle)
    }

    /// Language through the app's own Settings screen (same preference the user changes).
    func chooseLanguageInApp() {
        let settings = app.buttons["toolbar.settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        settings.tap()
        sleep(1)
        let languageRow = app.buttons["settings.language"]
        XCTAssertTrue(languageRow.waitForExistence(timeout: 4))
        languageRow.tap()
        sleep(1)
        let item = app.buttons[langName]
        if !item.waitForExistence(timeout: 4) { dump("lang-menu", app); XCTFail("language item \(langName) not found") }
        item.tap()
        sleep(2)
        // Re-picking the current language leaves the picker pushed: go back before tapping Done.
        at(0.095, 171.0 / 1568).tap(); sleep(1)   // back chevron; empty space if already popped
        tapDone()
        sleep(1)
    }

    // MARK: scenes

    var tabs: XCUIElementQuery { app.segmentedControls.firstMatch.buttons }
    func openQuotasTab() { tabs.element(boundBy: 0).tap() }
    func openOverviewTab() { tabs.element(boundBy: 1).tap() }
    func tapDone() { at(0.87, 171.0 / 1568).tap() }
    func openWidgetOrder() {
        let settings = app.buttons["toolbar.settings"]
        XCTAssertTrue(settings.waitForExistence(timeout: 10))
        settings.tap()
        sleep(1)
        let widgetRow = app.buttons["settings.widgetLayout"]
        XCTAssertTrue(widgetRow.waitForExistence(timeout: 4))
        widgetRow.tap()
        sleep(2)
    }
    /// Cells of the Widget order list: header, the subscription rows, then "Reset to default" last.
    /// Looked up as elements, because the intro text wraps differently per language.
    var orderCells: XCUIElementQuery { app.collectionViews.cells }
    func back() { app.navigationBars.buttons.element(boundBy: 0).tap() }

    /// Moves the 3rd subscription (Codex) to slot 1 with a long-press drag on its handle.
    func dragThirdToFirst() {
        // By agent name (brand names, same in every language): the section header is a cell too, so indices lie.
        func row(_ agent: String) -> XCUIElement {
            orderCells.containing(NSPredicate(format: "label CONTAINS %@", agent)).firstMatch
        }
        let first = row("Claude"), third = row("Codex")
        XCTAssertTrue(third.waitForExistence(timeout: 5))
        func handle(_ cell: XCUIElement, dy: CGFloat) -> XCUICoordinate {
            cell.coordinate(withNormalizedOffset: CGVector(dx: 1, dy: 0.5)).withOffset(CGVector(dx: -32, dy: dy))
        }
        handle(third, dy: 0).press(forDuration: 0.8, thenDragTo: handle(first, dy: -11),
                                   withVelocity: 260, thenHoldForDuration: 0.6)
        sleep(1)
        XCTAssertLessThan(third.frame.midY, first.frame.midY, "Codex did not move to slot 1")
    }

    func prepare() {
        launchApp()
        chooseLanguageInApp()
        openWidgetOrder()
        if !orderCells.firstMatch.waitForExistence(timeout: 5) { dump("order-sheet", app); XCTFail("Widget order list not found") }
        orderCells.element(boundBy: orderCells.count - 1).tap()   // "Reset to default"
        sleep(1)
        tapDone()
        sleep(1)
    }

    // MARK: setup (once per fresh simulator): real Kanjo widgets on Home Screen page 1

    func homeEditMode() {
        XCUIDevice.shared.press(.home)
        sleep(1)
        XCUIDevice.shared.press(.home)
        sleep(1)
        springboard.coordinate(withNormalizedOffset: CGVector(dx: 0.5, dy: 0.62)).press(forDuration: 2.5)
        sleep(2)
    }

    func addKanjoWidget(page: Int) {
        springboard.buttons["Edit"].tap()
        sleep(1)
        springboard.buttons["Add Widget"].tap()
        sleep(2)
        let search = springboard.searchFields.firstMatch
        XCTAssertTrue(search.waitForExistence(timeout: 5))
        search.tap()
        search.typeText("Kanjo")
        sleep(2)
        springboard.cells["Kanjo"].tap()
        sleep(2)
        for _ in 0..<page {
            let a = springboard.coordinate(withNormalizedOffset: CGVector(dx: 0.85, dy: 0.58))
            let b = springboard.coordinate(withNormalizedOffset: CGVector(dx: 0.15, dy: 0.58))
            a.press(forDuration: 0.05, thenDragTo: b, withVelocity: 600, thenHoldForDuration: 0)
            sleep(1)
        }
        let add = springboard.buttons.matching(NSPredicate(format: "label CONTAINS 'Add Widget'")).firstMatch
        XCTAssertTrue(add.waitForExistence(timeout: 5))
        add.tap()
        sleep(2)
    }

    func testSetupHomeScreen() {
        // Run the app once so the widget extension is registered and sample mode is on.
        launchApp()
        sleep(2)
        homeEditMode()
        // Remove the two stock widgets on page 1 (Maps, Calendar) if present.
        for x in [0.543, 0.086] {
            springboard.coordinate(withNormalizedOffset: CGVector(dx: x, dy: 0.104)).tap()
            sleep(1)
            let remove = springboard.buttons["Remove"]
            if remove.waitForExistence(timeout: 2) { remove.tap(); sleep(1) }
        }
        shot("setup-0-cleared")
        addKanjoWidget(page: 0)   // Today (small)
        addKanjoWidget(page: 2)   // Quota (small)
        addKanjoWidget(page: 5)   // Quotas & Balances (medium)
        shot("setup-1-added")
        springboard.buttons["Done"].tap()
        sleep(2)
        shot("setup-2-done")
    }

    // MARK: screenshots

    func testScreenshots() {
        prepare()
        launchApp()
        shot("01-overview")
        drag(from: (0.5, 0.70), to: (0.5, 0.545), velocity: 400)
        sleep(1)
        shot("01b-projects")
        app.buttons.matching(NSPredicate(format: "label == 'PocketTimer' AND value != nil")).firstMatch.tap()
        sleep(2)
        shot("01c-project")
        back()
        sleep(1)
        launchApp()
        app.buttons["overview.recap"].tap()
        sleep(2)
        shot("06-recap")
        back(); sleep(1)
        openQuotasTab(); sleep(2)
        shot("02-quotas")
        openOverviewTab(); sleep(2)
        let agentsButton = app.buttons["overview.agents"]
        for _ in 0..<8 {
            if agentsButton.exists && agentsButton.isHittable { break }
            drag(from: (0.5, 0.78), to: (0.5, 0.30), velocity: 600, settle: 0.2)
        }
        XCTAssertTrue(agentsButton.waitForExistence(timeout: 2) && agentsButton.isHittable, "overview.agents did not become hittable")
        agentsButton.tap()
        sleep(2)
        shot("05-agents")
        back(); sleep(1)
        openWidgetOrder()
        shot("04a-order-default")
        dragThirdToFirst()
        shot("04-order")
        tapDone(); sleep(1)
        XCUIDevice.shared.press(.home)
        sleep(1)
        XCUIDevice.shared.press(.home)
        sleep(5)
        shot("03-home")
    }

    // MARK: preview take

    /// The take is timed for ~30 s of wall clock (XCUITest adds ~1 s per interaction); compose.py trims it
    /// between the `start` and `end` markers and speeds it up slightly if needed to land inside 15-30 s.
    func testPreviewTake() {
        prepare()
        // Leave SpringBoard on Home Screen page 1 so the take ends on the widgets, not on the app library page.
        XCUIDevice.shared.press(.home); sleep(1)
        XCUIDevice.shared.press(.home); sleep(3)
        sync("sync-start")                         // on the Home Screen: the app itself stays light in dark mode
        launchApp()
        mark("start")
        sleep(1)                                   // overview: the total
        mark("map")                                // markers sit right BEFORE each action; XCUITest adds ~1 s of lead time
        drag(from: (0.5, 0.72), to: (0.5, 0.36), velocity: 260)   // scroll to the project map
        sleep(1)
        app.buttons.matching(NSPredicate(format: "label == 'PocketTimer' AND value != nil")).firstMatch.tap()
        sleep(1)
        back()
        drag(from: (0.5, 0.40), to: (0.5, 0.76), velocity: 700, settle: 0.1)    // back to the top bar (no overscroll: that would trigger pull-to-refresh)
        mark("recap")
        app.buttons["overview.recap"].tap()
        sleep(1)
        back()
        mark("quotas")
        openQuotasTab(); sleep(1)
        drag(from: (0.5, 0.78), to: (0.5, 0.42), velocity: 200)
        drag(from: (0.5, 0.42), to: (0.5, 0.76), velocity: 600, settle: 0.1)    // back to the top bar
        mark("order")
        openWidgetOrder()
        dragThirdToFirst()
        tapDone()
        mark("widgets")
        XCUIDevice.shared.press(.home)
        sleep(3)
        mark("end")
        sync("sync-end")
    }
}
