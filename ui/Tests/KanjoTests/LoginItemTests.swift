import Foundation
import XCTest
@testable import KanjoCore

private final class FakeLoginItemService: LoginItemServicing {
    var current: LoginItemStatus
    var registerError: Error?
    var unregisterError: Error?
    var statusAfterRegister: LoginItemStatus = .enabled
    var statusAfterUnregister: LoginItemStatus = .disabled
    private(set) var registerCalls = 0
    private(set) var unregisterCalls = 0
    private(set) var openSettingsCalls = 0

    init(status: LoginItemStatus) {
        self.current = status
    }

    func status() -> LoginItemStatus { current }

    func register() throws {
        registerCalls += 1
        if let registerError { throw registerError }
        current = statusAfterRegister
    }

    func unregister() throws {
        unregisterCalls += 1
        if let unregisterError { throw unregisterError }
        current = statusAfterUnregister
    }

    func openSystemSettings() {
        openSettingsCalls += 1
    }
}

private enum FakeLoginItemError: LocalizedError {
    case denied
    var errorDescription: String? { "permission denied" }
}

final class LoginItemTests: XCTestCase {
    func testInitialStateAndRefreshReflectSystem() {
        let fake = FakeLoginItemService(status: .requiresApproval)
        let controller = LoginItemController(service: fake)

        XCTAssertEqual(controller.state.status, .requiresApproval)
        XCTAssertTrue(controller.state.isAvailable)
        XCTAssertTrue(controller.state.isOn)

        fake.current = .enabled
        controller.refresh()
        XCTAssertEqual(controller.state.status, .enabled)
        XCTAssertTrue(controller.state.isOn)
    }

    func testRegisterAndUnregisterSuccess() {
        let fake = FakeLoginItemService(status: .disabled)
        let controller = LoginItemController(service: fake)

        XCTAssertFalse(controller.state.isOn)

        controller.setEnabled(true)
        XCTAssertEqual(fake.registerCalls, 1)
        XCTAssertEqual(controller.state.status, .enabled)
        XCTAssertNil(controller.state.errorMessage)

        controller.setEnabled(false)
        XCTAssertEqual(fake.unregisterCalls, 1)
        XCTAssertEqual(controller.state.status, .disabled)
        XCTAssertNil(controller.state.errorMessage)
    }

    func testRegisterErrorRevertsToggleAndExposesMessage() {
        let fake = FakeLoginItemService(status: .disabled)
        fake.registerError = FakeLoginItemError.denied
        let controller = LoginItemController(service: fake)

        controller.setEnabled(true)
        XCTAssertEqual(fake.registerCalls, 1)
        XCTAssertEqual(controller.state.status, .disabled)
        XCTAssertFalse(controller.state.isOn)
        XCTAssertEqual(controller.state.errorMessage, "permission denied")
    }

    func testUnregisterErrorRevertsToggleAndExposesMessage() {
        let fake = FakeLoginItemService(status: .enabled)
        fake.unregisterError = FakeLoginItemError.denied
        let controller = LoginItemController(service: fake)

        controller.setEnabled(false)
        XCTAssertEqual(fake.unregisterCalls, 1)
        XCTAssertEqual(controller.state.status, .enabled)
        XCTAssertTrue(controller.state.isOn)
        XCTAssertEqual(controller.state.errorMessage, "permission denied")
    }

    func testUnavailableDoesNotTouchService() {
        let fake = FakeLoginItemService(status: .unavailable)
        let controller = LoginItemController(service: fake)

        XCTAssertFalse(controller.state.isAvailable)
        XCTAssertFalse(controller.state.isOn)

        controller.setEnabled(true)
        controller.setEnabled(false)
        XCTAssertEqual(fake.registerCalls, 0)
        XCTAssertEqual(fake.unregisterCalls, 0)
    }

    func testReadOnlyWelcomeModeNeverRegistersOrOpensSettings() {
        let fake = FakeLoginItemService(status: .disabled)
        let controller = LoginItemController(service: fake, isReadOnly: true)

        controller.setEnabled(true)
        controller.setEnabled(false)
        controller.openSystemSettings()

        XCTAssertEqual(fake.registerCalls, 0)
        XCTAssertEqual(fake.unregisterCalls, 0)
        XCTAssertEqual(fake.openSettingsCalls, 0)
        XCTAssertEqual(controller.state.status, .disabled)
    }

    func testRefreshClearsErrorWhenStatusChangesOrIsEnabled() {
        let fake = FakeLoginItemService(status: .disabled)
        fake.registerError = FakeLoginItemError.denied
        let controller = LoginItemController(service: fake)

        controller.setEnabled(true)
        XCTAssertEqual(controller.state.errorMessage, "permission denied")

        // Same .disabled status keeps errorMessage
        controller.refresh()
        XCTAssertEqual(controller.state.status, .disabled)
        XCTAssertEqual(controller.state.errorMessage, "permission denied")

        // Changing status clears errorMessage
        fake.current = .requiresApproval
        controller.refresh()
        XCTAssertEqual(controller.state.status, .requiresApproval)
        XCTAssertNil(controller.state.errorMessage)

        // Unchanged .enabled status still clears errorMessage after failed unregister
        fake.current = .enabled
        fake.unregisterError = FakeLoginItemError.denied
        controller.refresh()
        controller.setEnabled(false)
        XCTAssertEqual(controller.state.status, .enabled)
        XCTAssertEqual(controller.state.errorMessage, "permission denied")

        controller.refresh()
        XCTAssertEqual(controller.state.status, .enabled)
        XCTAssertNil(controller.state.errorMessage)
    }

    func testFailedRegisterLeavingRequiresApprovalClearsError() {
        final class ApprovalOnErrorService: LoginItemServicing {
            var current: LoginItemStatus = .disabled
            func status() -> LoginItemStatus { current }
            func register() throws {
                current = .requiresApproval
                throw FakeLoginItemError.denied
            }
            func unregister() throws {}
            func openSystemSettings() {}
        }

        let controller = LoginItemController(service: ApprovalOnErrorService())
        controller.setEnabled(true)

        XCTAssertEqual(controller.state.status, .requiresApproval)
        XCTAssertTrue(controller.state.isOn)
        XCTAssertNil(controller.state.errorMessage)
    }
}
