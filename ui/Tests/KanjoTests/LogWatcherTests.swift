#if os(macOS)

import Foundation
import XCTest
@testable import KanjoCore

private final class LockedBox<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var storage: Value

    init(_ value: Value) {
        self.storage = value
    }

    func withLock<R>(_ body: (inout Value) -> R) -> R {
        lock.withLock { body(&storage) }
    }

    var value: Value {
        get { lock.withLock { storage } }
        set { lock.withLock { storage = newValue } }
    }
}

private final class LifetimeToken: Sendable {}

final class LogWatcherTests: XCTestCase {
    private var tempDirs: [URL] = []

    override func tearDown() {
        for dir in tempDirs {
            try? FileManager.default.removeItem(at: dir)
        }
        tempDirs.removeAll()
        super.tearDown()
    }

    private func makeTempDirectory() throws -> URL {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-logwatcher-test-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        tempDirs.append(dir)
        return dir
    }

    func testStartFiltersPathsOffMainThreadWithoutBlockingInit() throws {
        XCTAssertTrue(Thread.isMainThread, "Test must run on main thread to verify off-main-thread execution")
        let dir = try makeTempDirectory()

        let entered = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        let ranOnMainThread = LockedBox<Bool?>(nil)

        let watcher = LogWatcher(
            paths: [dir.path],
            interval: 0.1,
            latency: 0.05,
            fileExists: { path in
                ranOnMainThread.value = Thread.isMainThread
                entered.signal()
                _ = release.wait(timeout: .now() + 5)
                return FileManager.default.fileExists(atPath: path)
            },
            onChange: {}
        )
        defer { watcher.stop() }

        // If init ran fileExists synchronously on the main thread, we would never reach this line
        // without timing out on `release`.
        XCTAssertEqual(entered.wait(timeout: .now() + 5), .success)
        release.signal()
        watcher.waitForQueueForTesting()

        XCTAssertEqual(ranOnMainThread.value, false, "fileExists must run on LogWatcher's background queue")
        XCTAssertTrue(watcher.hasActiveStreamForTesting)
    }

    func testStopBeforeAsyncStartFinishesCancelsWithoutCreatingStream() throws {
        let dir = try makeTempDirectory()

        let entered = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        let changeCount = LockedBox(0)

        weak var weakWatcher: LogWatcher?
        weak var weakCoreToken: LifetimeToken?
        do {
            let token = LifetimeToken()
            weakCoreToken = token
            let watcher = LogWatcher(
                paths: [dir.path],
                interval: 0.1,
                latency: 0.05,
                fileExists: { path in
                    _ = token
                    entered.signal()
                    _ = release.wait(timeout: .now() + 5)
                    return FileManager.default.fileExists(atPath: path)
                },
                onChange: {
                    changeCount.withLock { $0 += 1 }
                }
            )
            weakWatcher = watcher

            XCTAssertEqual(entered.wait(timeout: .now() + 5), .success)

            // Stop while startOnQueue is still blocked in fileExists.
            watcher.stop()
            release.signal()
            watcher.waitForQueueForTesting()

            XCTAssertFalse(
                watcher.hasActiveStreamForTesting,
                "Cancelled async start must not create or retain an FSEventStream"
            )
        }

        XCTAssertNil(weakWatcher, "LogWatcher should deallocate cleanly without retain cycles")
        let deadline = Date().addingTimeInterval(2.0)
        while weakCoreToken != nil && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.01)
        }
        XCTAssertNil(weakCoreToken, "LogWatcher internal Core should deallocate after invalidation")
        XCTAssertEqual(changeCount.value, 0)
    }

    func testActiveStreamDeallocatesCoreCleanlyOnDeinit() throws {
        let dir = try makeTempDirectory()

        weak var weakWatcher: LogWatcher?
        weak var weakCoreToken: LifetimeToken?
        do {
            let token = LifetimeToken()
            weakCoreToken = token
            let watcher = LogWatcher(
                paths: [dir.path],
                interval: 0.1,
                latency: 0.05,
                fileExists: { path in
                    _ = token
                    return FileManager.default.fileExists(atPath: path)
                },
                onChange: {}
            )
            weakWatcher = watcher
            watcher.waitForQueueForTesting()
            XCTAssertTrue(watcher.hasActiveStreamForTesting)
            // Intentionally drop watcher without calling stop() to exercise deinit stream teardown.
        }

        XCTAssertNil(weakWatcher)
        let deadline = Date().addingTimeInterval(2.0)
        while weakCoreToken != nil && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.01)
        }
        XCTAssertNil(weakCoreToken, "Active FSEventStream must release Core on deinit without leaking")
    }

    func testRapidStartStopUpdateAndDeinitRaceSafety() throws {
        let dirA = try makeTempDirectory()
        let dirB = try makeTempDirectory()
        let missing = dirA.appendingPathComponent("missing").path

        for i in 0..<60 {
            weak var weakWatcher: LogWatcher?
            do {
                let watcher = LogWatcher(
                    paths: [missing, dirA.path],
                    interval: 0.05,
                    latency: 0.05,
                    onChange: {}
                )
                weakWatcher = watcher

                if i % 3 == 0 {
                    watcher.update(paths: [dirB.path])
                    watcher.stop()
                } else if i % 3 == 1 {
                    watcher.stop()
                    watcher.update(paths: [missing])
                } else {
                    // Drop immediately without calling stop() to exercise deinit cancellation.
                    watcher.setCoalescingInterval(0.2)
                }
            }
            XCTAssertNil(weakWatcher, "Iteration \(i) leaked LogWatcher")
        }
    }

    func testNonExistentPathsAreFilteredAndUpdateToMissingTearsDownStream() throws {
        let dir = try makeTempDirectory()
        let missingA = dir.appendingPathComponent("does-not-exist-a").path
        let missingB = dir.appendingPathComponent("does-not-exist-b").path

        let missingOnly = LogWatcher(
            paths: [missingA, missingB],
            interval: 0.1,
            latency: 0.05,
            onChange: {}
        )
        missingOnly.waitForQueueForTesting()
        XCTAssertFalse(missingOnly.hasActiveStreamForTesting)
        missingOnly.stop()

        let mixed = LogWatcher(
            paths: [missingA, dir.path, missingB],
            interval: 0.1,
            latency: 0.05,
            onChange: {}
        )
        mixed.waitForQueueForTesting()
        XCTAssertTrue(mixed.hasActiveStreamForTesting)

        mixed.update(paths: [missingA])
        mixed.waitForQueueForTesting()
        XCTAssertFalse(
            mixed.hasActiveStreamForTesting,
            "Updating to only non-existent paths must tear down the prior stream"
        )
        mixed.stop()
    }

    func testFileChangeCallbackDeliveryAndReentrantStop() throws {
        let dir = try makeTempDirectory()
        let delivered = expectation(description: "FSEvents callback delivered")

        let deliveryCount = LockedBox(0)
        let watcherBox = LockedBox<LogWatcher?>(nil)

        let watcher = LogWatcher(
            paths: [dir.path],
            interval: 0.1,
            latency: 0.05,
            onChange: {
                let isFirst = deliveryCount.withLock { count -> Bool in
                    count += 1
                    return count == 1
                }
                if isFirst {
                    // Verify stopping from inside onChange (on LogWatcher's own queue) does not deadlock.
                    watcherBox.value?.stop()
                    delivered.fulfill()
                }
            }
        )
        watcherBox.value = watcher
        defer {
            watcher.stop()
            watcherBox.value = nil
        }

        watcher.waitForQueueForTesting()
        XCTAssertTrue(watcher.hasActiveStreamForTesting)

        let fileURL = dir.appendingPathComponent("event-1.log")
        try Data("hello".utf8).write(to: fileURL)

        wait(for: [delivered], timeout: 5.0)
        watcher.waitForQueueForTesting()
        XCTAssertFalse(watcher.hasActiveStreamForTesting, "Reentrant stop() must tear down the stream")

        // Write another file after stop() and verify no further callback arrives.
        let fileURL2 = dir.appendingPathComponent("event-2.log")
        try Data("after-stop".utf8).write(to: fileURL2)
        Thread.sleep(forTimeInterval: 0.25)
        watcher.waitForQueueForTesting()

        XCTAssertEqual(deliveryCount.value, 1)
    }
}

#endif
