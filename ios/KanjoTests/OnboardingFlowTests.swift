import Foundation
import KanjoCore
import XCTest
@testable import Kanjo

final class OnboardingFlowTests: XCTestCase {
    private var suiteName: String!
    private var defaults: UserDefaults!

    override func setUp() {
        super.setUp()
        suiteName = "kanjo-onboarding-test-\(UUID().uuidString)"
        defaults = UserDefaults(suiteName: suiteName)!
        defaults.removePersistentDomain(forName: suiteName)
    }

    override func tearDown() {
        defaults.removePersistentDomain(forName: suiteName)
        defaults = nil
        suiteName = nil
        super.tearDown()
    }

    // MARK: - Rule a: empty & not completed

    func testRuleA_EmptyAndNotCompletedDefaultsToIntroAndPersistsStepAcrossRelaunch() {
        let fresh = OnboardingFlow.load(from: defaults)
        XCTAssertNil(fresh.savedStep)
        XCTAssertFalse(fresh.hasCompleted)

        let initial = fresh.resolving(isEmpty: true, isLoaded: false, isSampleMode: false)
        XCTAssertEqual(initial.screen, .step(.intro))
        XCTAssertNil(initial.updated.savedStep, "仅查询决策不应提前标记已展示")

        // 引导真正出现时记录当前步骤
        var flow = fresh
        flow.markShown(step: .intro)
        flow.save(to: defaults)

        // 切换到 sendToMac 后重启 App
        flow.go(to: .sendToMac)
        flow.save(to: defaults)

        let relaunched1 = OnboardingFlow.load(from: defaults)
        XCTAssertEqual(relaunched1.savedStep, .sendToMac)
        XCTAssertEqual(relaunched1.resolving(isEmpty: true, isLoaded: false, isSampleMode: false).screen, .step(.sendToMac))

        // 再前进到 waiting 后重启 App
        var flow2 = relaunched1
        flow2.go(to: .waiting)
        flow2.save(to: defaults)

        let relaunched2 = OnboardingFlow.load(from: defaults)
        XCTAssertEqual(relaunched2.savedStep, .waiting)
        XCTAssertEqual(relaunched2.resolving(isEmpty: true, isLoaded: false, isSampleMode: false).screen, .step(.waiting))
    }

    func testRuleA_InvalidSavedRawValuesFallBackToIntro() {
        let invalidValues: [Any] = [99, -1, 1.5, "sendToMac", true, false]
        for value in invalidValues {
            defaults.removePersistentDomain(forName: suiteName)
            defaults.set(value, forKey: SettingsKeys.iosOnboardingStep)
            defaults.set(false, forKey: SettingsKeys.iosOnboardingCompleted)

            let loaded = OnboardingFlow.load(from: defaults)
            XCTAssertEqual(loaded.savedStep, .intro, "非法值 \(value) 应回退到 .intro")
            XCTAssertEqual(loaded.emptyStep(), .intro, "非法值 \(value) 应展示 .intro")
        }
    }

    // MARK: - Rule b: empty & already completed

    func testRuleB_EmptyAndCompletedAlwaysShowsWaitingNeverIntro() {
        let flow = OnboardingFlow(savedStep: .intro, hasCompleted: true)
        flow.save(to: defaults)

        let relaunched = OnboardingFlow.load(from: defaults)
        XCTAssertTrue(relaunched.hasCompleted)
        XCTAssertEqual(relaunched.resolving(isEmpty: true, isLoaded: false, isSampleMode: false).screen, .step(.waiting))

        // 即便没有 savedStep，已完成用户的空状态也必须直接进 .waiting
        let noStep = OnboardingFlow(savedStep: nil, hasCompleted: true)
        XCTAssertEqual(noStep.emptyStep(), .waiting)

        // 已完成后 markShown / go 不应修改步骤或重置状态
        var locked = relaunched
        locked.markShown(step: .intro)
        locked.go(to: .intro)
        XCTAssertEqual(locked.savedStep, .intro)
        XCTAssertTrue(locked.hasCompleted)
        XCTAssertEqual(locked.emptyStep(), .waiting)
    }

    // MARK: - Rule c: real data loaded after onboarding was shown

    func testRuleC_RealDataLoadedAfterOnboardingShownShowsConnectedOnce() {
        var flow = OnboardingFlow.load(from: defaults)
        flow.markShown(step: .waiting)
        flow.save(to: defaults)

        let loadedFlow = OnboardingFlow.load(from: defaults)
        let decision = loadedFlow.resolving(isEmpty: false, isLoaded: true, isSampleMode: false)
        XCTAssertEqual(decision.screen, .connected)
        XCTAssertFalse(decision.updated.hasCompleted, "进入 Connected 屏本身不应自动标记完成")

        // 用户点「See my usage」后才标记完成
        var afterTap = decision.updated
        afterTap.complete()
        afterTap.save(to: defaults)

        let relaunched = OnboardingFlow.load(from: defaults)
        XCTAssertTrue(relaunched.hasCompleted)
        XCTAssertEqual(relaunched.resolving(isEmpty: false, isLoaded: true, isSampleMode: false).screen, .main)
    }

    func testRuleC_RealDataLoadedStillShowsConnectedEvenIfSavedAtIntro() {
        var flow = OnboardingFlow()
        flow.markShown(step: .intro)
        flow.save(to: defaults)

        let decision = OnboardingFlow.load(from: defaults)
            .resolving(isEmpty: false, isLoaded: true, isSampleMode: false)
        XCTAssertEqual(decision.screen, .connected)
        XCTAssertFalse(decision.updated.hasCompleted)
    }

    // MARK: - Rule d: existing user upgrading

    func testRuleD_RealDataLoadedWithoutOnboardingShownCompletesSilently() {
        let fresh = OnboardingFlow.load(from: defaults)
        XCTAssertNil(fresh.savedStep)
        XCTAssertFalse(fresh.hasCompleted)

        // 冷启动先经过 .loading，不应记录 savedStep
        let whileLoading = fresh.resolving(isEmpty: false, isLoaded: false, isSampleMode: false)
        XCTAssertEqual(whileLoading.screen, .main)
        XCTAssertNil(whileLoading.updated.savedStep)
        XCTAssertFalse(whileLoading.updated.hasCompleted)

        // 随后直接拿到真实数据：静默完成，不展示 Connected
        let whenLoaded = whileLoading.updated.resolving(isEmpty: false, isLoaded: true, isSampleMode: false)
        XCTAssertEqual(whenLoaded.screen, .main)
        XCTAssertTrue(whenLoaded.updated.hasCompleted)
        whenLoaded.updated.save(to: defaults)

        let relaunched = OnboardingFlow.load(from: defaults)
        XCTAssertTrue(relaunched.hasCompleted)
        XCTAssertNil(relaunched.savedStep)
    }

    // MARK: - Rule e: sample mode never completes or shows connected

    func testRuleE_SampleModeNeverMarksCompletedOrShowsConnected() {
        // 情况 1：从未展示过引导，直接进示例模式
        let neverShown = OnboardingFlow()
        let sampleDecision1 = neverShown.resolving(isEmpty: false, isLoaded: true, isSampleMode: true)
        XCTAssertEqual(sampleDecision1.screen, .main)
        XCTAssertFalse(sampleDecision1.updated.hasCompleted)
        XCTAssertNil(sampleDecision1.updated.savedStep)

        // 情况 2：已展示过引导，从引导页进入示例模式
        var shown = OnboardingFlow()
        shown.markShown(step: .sendToMac)
        let sampleDecision2 = shown.resolving(isEmpty: false, isLoaded: true, isSampleMode: true)
        XCTAssertEqual(sampleDecision2.screen, .main)
        XCTAssertFalse(sampleDecision2.updated.hasCompleted)
        XCTAssertEqual(sampleDecision2.updated.savedStep, .sendToMac)

        // 退出示例模式后，真实数据到达仍应触发 Connected
        let realDecision = sampleDecision2.updated.resolving(isEmpty: false, isLoaded: true, isSampleMode: false)
        XCTAssertEqual(realDecision.screen, .connected)
        XCTAssertFalse(realDecision.updated.hasCompleted)
    }

    // MARK: - Signed out of iCloud

    func testSignedOutWhileEmptyShowsWaitingWithoutOverwritingStep() {
        for saved: OnboardingStep? in [nil, .intro, .sendToMac, .waiting] {
            defaults.removePersistentDomain(forName: suiteName)
            let flow = OnboardingFlow(savedStep: saved, hasCompleted: false)
            flow.save(to: defaults)

            let signedOut = flow.resolving(isEmpty: true, isLoaded: false, isSampleMode: false, isSignedOut: true)
            XCTAssertEqual(signedOut.screen, .step(.waiting))
            XCTAssertEqual(signedOut.updated.savedStep, saved)
            XCTAssertFalse(signedOut.updated.hasCompleted)

            // Confirm via State overload as well
            let viaState = flow.resolving(state: .empty, isSampleMode: false, isSignedOut: true)
            XCTAssertEqual(viaState.screen, .step(.waiting))
            XCTAssertEqual(viaState.updated.savedStep, saved)

            // Saved step in UserDefaults must be untouched
            let reloaded = OnboardingFlow.load(from: defaults)
            XCTAssertEqual(reloaded.savedStep, saved)

            // Once iCloud works again, the saved step is used
            let recovered = reloaded.resolving(isEmpty: true, isLoaded: false, isSampleMode: false, isSignedOut: false)
            XCTAssertEqual(recovered.screen, .step(saved ?? .intro))
            XCTAssertEqual(recovered.updated.savedStep, saved)
        }

        // Signed-out flag does not hijack loaded state
        let loadedFlow = OnboardingFlow(savedStep: .intro, hasCompleted: true)
        XCTAssertEqual(
            loadedFlow.resolving(isEmpty: false, isLoaded: true, isSampleMode: false, isSignedOut: true).screen,
            .main
        )
    }

    func testSignedOutMarkShownRecordsIntroWhenUnsetAndPreservesExistingStep() {
        // 新用户未登录 iCloud 且无 savedStep：展示后应记为 .intro
        var fresh = OnboardingFlow.load(from: defaults)
        XCTAssertNil(fresh.savedStep)
        fresh.markShown(step: .waiting, isSignedOut: true)
        XCTAssertEqual(fresh.savedStep, .intro)
        fresh.save(to: defaults)

        let reloaded = OnboardingFlow.load(from: defaults)
        // 登录后仍为空 → .step(.intro)
        let emptyAfterSignIn = reloaded.resolving(isEmpty: true, isLoaded: false, isSampleMode: false, isSignedOut: false)
        XCTAssertEqual(emptyAfterSignIn.screen, .step(.intro))
        XCTAssertEqual(emptyAfterSignIn.updated.savedStep, .intro)

        // 随后拿到真实数据 → .connected（不误判为老用户升级）
        let loadedAfterSignIn = emptyAfterSignIn.updated.resolving(isEmpty: false, isLoaded: true, isSampleMode: false, isSignedOut: false)
        XCTAssertEqual(loadedAfterSignIn.screen, .connected)
        XCTAssertFalse(loadedAfterSignIn.updated.hasCompleted)

        // 已有 savedStep（.sendToMac）在未登录时展示不应被覆盖
        var existing = OnboardingFlow(savedStep: .sendToMac, hasCompleted: false)
        existing.markShown(step: .waiting, isSignedOut: true)
        XCTAssertEqual(existing.savedStep, .sendToMac)
        XCTAssertFalse(existing.hasCompleted)

        // 已完成引导的用户在未登录时展示也不应被修改
        var completed = OnboardingFlow(savedStep: nil, hasCompleted: true)
        completed.markShown(step: .waiting, isSignedOut: true)
        XCTAssertNil(completed.savedStep)
        XCTAssertTrue(completed.hasCompleted)
    }

    // MARK: - Debug launch arguments

    #if DEBUG
    func testDebugLaunchArgumentParsing() {
        XCTAssertNil(OnboardingDebugLaunch.parse(arguments: ["Kanjo"]))

        XCTAssertEqual(
            OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingStep", "intro"]),
            OnboardingDebugLaunch(step: .intro, showsConnected: false, signedOut: false)
        )
        XCTAssertEqual(
            OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingStep", "sendToMac"]),
            OnboardingDebugLaunch(step: .sendToMac, showsConnected: false, signedOut: false)
        )
        XCTAssertEqual(
            OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingStep", "waiting", "-onboardingSignedOut"]),
            OnboardingDebugLaunch(step: .waiting, showsConnected: false, signedOut: true)
        )
        XCTAssertEqual(
            OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingConnected"]),
            OnboardingDebugLaunch(step: nil, showsConnected: true, signedOut: false)
        )
        XCTAssertEqual(
            OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingStep=waiting"]),
            OnboardingDebugLaunch(step: .waiting, showsConnected: false, signedOut: false)
        )
        XCTAssertNil(OnboardingDebugLaunch.parse(arguments: ["Kanjo", "-onboardingStep", "unknown"]))
    }
    #endif
}
