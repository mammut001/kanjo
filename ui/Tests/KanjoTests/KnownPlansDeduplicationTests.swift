#if os(macOS)
import Foundation
import XCTest
@testable import KanjoCore

final class KnownPlansDeduplicationTests: KanjoTestCase {
    private final class AtomicCounter: @unchecked Sendable {
        private let lock = NSLock()
        private var count = 0

        func increment() -> Int {
            lock.lock()
            defer { lock.unlock() }
            count += 1
            return count
        }

        var value: Int {
            lock.lock()
            defer { lock.unlock() }
            return count
        }
    }

    override func tearDown() {
        ConfigDataSource.resetCacheForTesting()
        super.tearDown()
    }

    @MainActor
    func testKnownPlansLoaderDeduplicatesConcurrentCalls() async {
        let loader = KnownPlansLoader()
        let fetchCount = AtomicCounter()
        let expected: [String: [KnownPlan]] = [
            "claude": [KnownPlan(key: "pro", label: "Claude Pro", monthlyPriceUsd: 20.0)]
        ]

        let results = await withTaskGroup(of: [String: [KnownPlan]].self) { group in
            for _ in 0..<31 {
                group.addTask { @MainActor in
                    await loader.load {
                        _ = fetchCount.increment()
                        try? await Task.sleep(nanoseconds: 50_000_000)
                        return expected
                    }
                }
            }
            var collected: [[String: [KnownPlan]]] = []
            for await r in group {
                collected.append(r)
            }
            return collected
        }

        XCTAssertEqual(fetchCount.value, 1, "Expected 31 concurrent calls to coalesce into a single fetch")
        XCTAssertEqual(results.count, 31)
        for r in results {
            XCTAssertEqual(r, expected)
        }
        XCTAssertEqual(loader.plans, expected)

        // Subsequent call after completion returns cached result immediately without fetching again.
        let cached = await loader.load {
            _ = fetchCount.increment()
            return [:]
        }
        XCTAssertEqual(cached, expected)
        XCTAssertEqual(fetchCount.value, 1)
    }

    func testConfigDataSourceStaticCacheIsThreadSafeAndReused() async throws {
        ConfigDataSource.resetCacheForTesting()

        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("kanjo-plans-cache-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let script = dir.appendingPathComponent("fake-kanjo.sh")
        let counterFile = dir.appendingPathComponent("invocations")
        try """
        #!/bin/sh
        echo x >> '\(counterFile.path)'
        printf '{"claude":[{"key":"pro","label":"Claude Pro","monthly_price_usd":20.0}]}'
        """.write(to: script, atomically: true, encoding: .utf8)

        let source = ConfigDataSource(
            cliCommand: "/bin/sh '\(script.path)' export",
            workingDirectory: dir,
            timeout: 10
        )

        // Populate cache once.
        let first = try await source.fetchKnownPlans(useCache: true)
        XCTAssertEqual(first["claude"]?.first?.key, "pro")

        // Hammer the static cache concurrently from many detached tasks.
        await withTaskGroup(of: [String: [KnownPlan]].self) { group in
            for _ in 0..<24 {
                group.addTask {
                    (try? await source.fetchKnownPlans(useCache: true)) ?? [:]
                }
            }
            for await result in group {
                XCTAssertEqual(result, first)
            }
        }

        let lines = try String(contentsOf: counterFile, encoding: .utf8)
            .split(separator: "\n")
        XCTAssertEqual(lines.count, 1, "Cached plans should not re-spawn CLI process")
    }
}
#endif
