#if os(macOS)

import Foundation
import CoreServices

public final class LogWatcher: Sendable {
    private let core: Core

    public convenience init(
        paths: [String],
        interval: TimeInterval = 60,
        onChange: @escaping @Sendable () -> Void
    ) {
        self.init(
            paths: paths,
            interval: interval,
            latency: 5.0,
            fileExists: { FileManager.default.fileExists(atPath: $0) },
            onChange: onChange
        )
    }

    internal init(
        paths: [String],
        interval: TimeInterval = 60,
        latency: CFTimeInterval = 5.0,
        fileExists: @escaping @Sendable (String) -> Bool = { FileManager.default.fileExists(atPath: $0) },
        onChange: @escaping @Sendable () -> Void
    ) {
        self.core = Core(interval: interval, latency: latency, fileExists: fileExists, onChange: onChange)
        core.start(paths: paths)
    }

    deinit {
        core.invalidate()
    }

    public func update(paths: [String]) {
        core.start(paths: paths)
    }

    public func setCoalescingInterval(_ interval: TimeInterval) {
        core.setCoalescingInterval(interval)
    }

    public func stop() {
        core.stop()
    }

    internal func waitForQueueForTesting() {
        core.waitForQueueForTesting()
    }

    internal var hasActiveStreamForTesting: Bool {
        core.hasActiveStreamForTesting
    }
}

private extension LogWatcher {
    final class Core: @unchecked Sendable {
        private static let queueKey = DispatchSpecificKey<Bool>()

        private let queue = DispatchQueue(label: "com.kanjo.logwatcher", qos: .utility)
        private let lock = NSLock()
        private var generation: UInt64 = 0
        private var isInvalidated = false

        private let latency: CFTimeInterval
        private let fileExists: @Sendable (String) -> Bool
        private var onChange: (@Sendable () -> Void)?
        private var coalescer: EventCoalescer
        private var streamRef: FSEventStreamRef?
        private var streamGeneration: UInt64 = 0
        private var pending: DispatchWorkItem?
        private var pendingGeneration: UInt64 = 0

        init(
            interval: TimeInterval,
            latency: CFTimeInterval,
            fileExists: @escaping @Sendable (String) -> Bool,
            onChange: @escaping @Sendable () -> Void
        ) {
            self.latency = latency
            self.fileExists = fileExists
            self.onChange = onChange
            self.coalescer = EventCoalescer(interval: interval)
            queue.setSpecific(key: Self.queueKey, value: true)
        }

        private func isCurrent(generation target: UInt64) -> Bool {
            lock.withLock { !isInvalidated && generation == target }
        }

        func start(paths: [String]) {
            lock.withLock {
                guard !isInvalidated else { return }
                generation &+= 1
                let next = generation
                queue.async { [weak self] in
                    self?.startOnQueue(paths: paths, generation: next)
                }
            }
        }

        func setCoalescingInterval(_ interval: TimeInterval) {
            queue.async { [weak self] in
                self?.coalescer.interval = interval
            }
        }

        func stop() {
            lock.withLock {
                guard !isInvalidated else { return }
                generation &+= 1
                let stopGen = generation
                queue.async {
                    self.tearDownOnQueue(through: stopGen, clearCallback: false)
                }
            }
        }

        func invalidate() {
            lock.withLock {
                guard !isInvalidated else { return }
                isInvalidated = true
                generation &+= 1
                let stopGen = generation
                queue.async {
                    self.tearDownOnQueue(through: stopGen, clearCallback: true)
                }
            }
        }

        private func startOnQueue(paths: [String], generation target: UInt64) {
            tearDownOnQueue(through: target &- 1, clearCallback: false)

            guard isCurrent(generation: target) else { return }

            var validPaths: [String] = []
            validPaths.reserveCapacity(paths.count)
            for path in paths {
                guard isCurrent(generation: target) else { return }
                if fileExists(path) {
                    validPaths.append(path)
                }
            }

            guard isCurrent(generation: target), !validPaths.isEmpty else { return }

            var context = FSEventStreamContext(
                version: 0,
                info: Unmanaged.passUnretained(self).toOpaque(),
                retain: { info in
                    guard let info else { return nil }
                    _ = Unmanaged<Core>.fromOpaque(info).retain()
                    return info
                },
                release: { info in
                    guard let info else { return }
                    Unmanaged<Core>.fromOpaque(info).release()
                },
                copyDescription: nil
            )

            let callback: FSEventStreamCallback = { (_, clientCallBackInfo, _, _, _, _) in
                guard let info = clientCallBackInfo else { return }
                let core = Unmanaged<Core>.fromOpaque(info).takeUnretainedValue()
                core.handleEventOnQueue()
            }

            let flags = UInt32(kFSEventStreamCreateFlagWatchRoot)
            guard let stream = FSEventStreamCreate(
                kCFAllocatorDefault,
                callback,
                &context,
                validPaths as CFArray,
                FSEventStreamEventId(kFSEventStreamEventIdSinceNow),
                latency,
                flags
            ) else { return }

            FSEventStreamSetDispatchQueue(stream, queue)

            guard isCurrent(generation: target) else {
                FSEventStreamInvalidate(stream)
                FSEventStreamRelease(stream)
                return
            }

            guard FSEventStreamStart(stream) else {
                FSEventStreamInvalidate(stream)
                FSEventStreamRelease(stream)
                return
            }

            guard isCurrent(generation: target) else {
                FSEventStreamStop(stream)
                FSEventStreamInvalidate(stream)
                FSEventStreamRelease(stream)
                return
            }

            streamRef = stream
            streamGeneration = target
        }

        private func handleEventOnQueue() {
            let gen = streamGeneration
            guard streamRef != nil, isCurrent(generation: gen) else { return }

            switch coalescer.event(at: Date()) {
            case .deliver:
                pending?.cancel()
                pending = nil
                onChange?()
            case .schedule(let delay):
                pending?.cancel()
                pendingGeneration = gen
                let work = DispatchWorkItem { [weak self] in
                    guard let self,
                          self.isCurrent(generation: gen),
                          self.coalescer.fire(at: Date()) else { return }
                    self.pending = nil
                    self.onChange?()
                }
                pending = work
                queue.asyncAfter(deadline: .now() + delay, execute: work)
            case .none:
                break
            }
        }

        private func tearDownOnQueue(through target: UInt64, clearCallback: Bool) {
            var toreDown = false
            if let stream = streamRef, streamGeneration <= target {
                FSEventStreamStop(stream)
                FSEventStreamInvalidate(stream)
                FSEventStreamRelease(stream)
                streamRef = nil
                streamGeneration = 0
                toreDown = true
            }
            if pendingGeneration <= target {
                if pending != nil {
                    pending?.cancel()
                    pending = nil
                    toreDown = true
                }
                pendingGeneration = 0
            }
            if toreDown {
                coalescer = EventCoalescer(interval: coalescer.interval)
            }
            if clearCallback {
                onChange = nil
            }
        }

        func waitForQueueForTesting() {
            if DispatchQueue.getSpecific(key: Self.queueKey) != nil { return }
            queue.sync {}
        }

        var hasActiveStreamForTesting: Bool {
            if DispatchQueue.getSpecific(key: Self.queueKey) != nil {
                return streamRef != nil
            }
            return queue.sync { streamRef != nil }
        }
    }
}

#endif
