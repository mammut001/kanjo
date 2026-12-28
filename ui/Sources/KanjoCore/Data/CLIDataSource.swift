#if os(macOS)

import Foundation
import Darwin

/// 执行外部命令（默认 `python3 -m kanjo export`），把 stdout 当契约 JSON 解码。
/// 命令经 `/bin/zsh -l -c` 执行，以便拿到用户 shell 的 PATH（从 Finder 启动的应用 PATH 很短）。
public struct CLIDataSource: UsageDataSource {
    public static let defaultCommand = "python3 -m kanjo export"

    public let command: String
    public let workingDirectory: URL?
    public let timeout: TimeInterval

    public init(command: String = CLIDataSource.defaultCommand, workingDirectory: URL? = nil, timeout: TimeInterval = 300) {
        self.command = command
        self.workingDirectory = workingDirectory
        self.timeout = timeout
    }

    public func load() async throws -> UsageReport {
        try await load(qualityOfService: .background)
    }

    public func load(qualityOfService: QualityOfService) async throws -> UsageReport {
        let command = self.command
        let cwd = self.workingDirectory
        let timeout = self.timeout
        // 被更新的刷新取代（任务取消）时终止子进程，不让它白跑到结束。
        let canceller = ProcessCanceller()
        let (status, out, err, timedOut) = try await withTaskCancellationHandler {
            try await Task.detached(priority: .utility) {
                try Self.run(command: command, cwd: cwd, timeout: timeout, qualityOfService: qualityOfService,
                             canceller: canceller)
            }.value
        } onCancel: {
            canceller.cancel()
        }
        try Task.checkCancellation()
        if timedOut { throw DataSourceError.commandTimedOut(command: command, seconds: Int(timeout)) }
        guard status == 0 else {
            throw DataSourceError.commandFailed(command: command, status: status,
                                                stderr: String(decoding: err, as: UTF8.self))
        }
        if out.isEmpty { throw DataSourceError.emptyInput("Command output") }
        return try ReportDecoder.decode(out)
    }

    public static func pathsCommand(_ command: String) -> String {
        let base = command.trimmingCharacters(in: .whitespacesAndNewlines)
        return DiskCommand.replacingExport(in: base, with: "paths --json")
    }

    public func loadPaths(qualityOfService: QualityOfService = .background) async throws -> [String: [String]] {
        let cmd = Self.pathsCommand(self.command)
        let cwd = self.workingDirectory
        let timeout = self.timeout
        let (status, out, err, timedOut) = try await Task.detached(priority: .utility) {
            try Self.run(command: cmd, cwd: cwd, timeout: timeout, qualityOfService: qualityOfService)
        }.value
        if timedOut { throw DataSourceError.commandTimedOut(command: cmd, seconds: Int(timeout)) }
        guard status == 0 else {
            throw DataSourceError.commandFailed(command: cmd, status: status,
                                                stderr: String(decoding: err, as: UTF8.self))
        }
        if out.isEmpty { return [:] }
        return try JSONDecoder().decode([String: [String]].self, from: out)
    }

    public static func mobileExportCommand(_ command: String, hideProjectNames: Bool) -> String {
        let base = command.trimmingCharacters(in: .whitespacesAndNewlines)
        let flags = hideProjectNames
            ? " --mobile --gzip --hide-project-names --reuse-within 300"
            : " --mobile --gzip --reuse-within 300"
        return base + flags
    }

    public func loadMobileSnapshot(hideProjectNames: Bool, qualityOfService: QualityOfService = .background) async throws -> Data {
        let command = Self.mobileExportCommand(self.command, hideProjectNames: hideProjectNames)
        let cwd = self.workingDirectory
        let timeout = self.timeout
        let (status, out, err, timedOut) = try await Task.detached(priority: .utility) {
            try Self.run(command: command, cwd: cwd, timeout: timeout, qualityOfService: qualityOfService)
        }.value
        if timedOut { throw DataSourceError.commandTimedOut(command: command, seconds: Int(timeout)) }
        guard status == 0 else {
            throw DataSourceError.commandFailed(command: command, status: status,
                                                stderr: String(decoding: err, as: UTF8.self))
        }
        if out.isEmpty { throw DataSourceError.emptyInput("Mobile export output") }
        return out
    }

    /// Python 字节码的缓存目录。内置的 CLI 属于签名资源，不能在旁边写 __pycache__；
    /// 完全不缓存的话，每次调用都要把整个 CLI 重新编译一遍。
    static let bytecodeCache: URL? = FileManager.default.urls(for: .cachesDirectory, in: .userDomainMask).first?
        .appendingPathComponent(Bundle.main.bundleIdentifier ?? "com.lanshuagent.kanjo", isDirectory: true)
        .appendingPathComponent("pycache", isDirectory: true)

    public static func run(
        command: String,
        cwd: URL?,
        timeout: TimeInterval,
        qualityOfService: QualityOfService = .background,
        extraEnvironment: [String: String] = [:],
        stdin: Data? = nil,
        canceller: ProcessCanceller? = nil
    ) throws -> (Int32, Data, Data, Bool) {
        // 登录 shell 会先跑用户的 .zprofile；它打印的内容排在标记之前，读完后整段丢掉。
        let marker = "kanjo-output-\(UUID().uuidString)"
        let command = "print -r -- \(marker)\n\(command)"
        let p = Process()
        p.qualityOfService = qualityOfService
        p.executableURL = URL(fileURLWithPath: "/bin/zsh")
        p.arguments = ["-l", "-c", command]
        var environment = ProcessInfo.processInfo.environment
        if let bytecodeCache {
            environment["PYTHONPYCACHEPREFIX"] = bytecodeCache.path
        } else {
            environment["PYTHONDONTWRITEBYTECODE"] = "1"
        }
        for (k, v) in extraEnvironment {
            environment[k] = v
        }
        p.environment = environment
        if let cwd {
            var isDir: ObjCBool = false
            guard FileManager.default.fileExists(atPath: cwd.path, isDirectory: &isDir), isDir.boolValue else {
                throw DataSourceError.launchFailed("working directory does not exist: \(cwd.path)")
            }
            p.currentDirectoryURL = cwd
        }
        let outPipe = Pipe(), errPipe = Pipe()
        p.standardOutput = outPipe
        p.standardError = errPipe
        let inputPipe = stdin == nil ? nil : Pipe()
        if let inputPipe {
            _ = fcntl(inputPipe.fileHandleForWriting.fileDescriptor, F_SETNOSIGPIPE, 1)
        }
        p.standardInput = inputPipe ?? FileHandle.nullDevice

        // 两路管道并发读，避免输出过大时子进程写满管道而死锁。
        let group = DispatchGroup()
        let outBox = PipeDataBox()
        let errBox = PipeDataBox()
        // .zprofile 启动的后台进程可能一直占着管道，所以不能只等 EOF：命令已退出且管道读空就算读完。
        let exited = ExitFlag()
        p.terminationHandler = { _ in exited.set() }
        for (pipe, box) in [(outPipe, outBox), (errPipe, errBox)] {
            group.enter()
            DispatchQueue.global().async {
                box.data = readOutput(of: pipe.fileHandleForReading, until: exited)
                group.leave()
            }
        }

        do {
            try p.run()
        } catch {
            exited.set()
            try? outPipe.fileHandleForWriting.close()
            try? errPipe.fileHandleForWriting.close()
            throw DataSourceError.launchFailed(error.localizedDescription)
        }
        canceller?.attach(p)

        if let inputPipe, let stdin {
            group.enter()
            DispatchQueue.global().async {
                try? inputPipe.fileHandleForWriting.write(contentsOf: stdin)
                try? inputPipe.fileHandleForWriting.close()
                group.leave()
            }
        }

        var timedOut = false
        var groupFinished = true
        if group.wait(timeout: .now() + timeout) == .timedOut {
            timedOut = true
            let signaledPIDs = ProcessCanceller.terminateTree(p, signal: SIGTERM)
            if group.wait(timeout: .now() + 1) == .timedOut {
                _ = ProcessCanceller.terminateTree(p, signal: SIGKILL, extraPIDs: signaledPIDs)
                groupFinished = (group.wait(timeout: .now() + 3) == .success)
            }
        }
        if timedOut, p.isRunning {
            let root = p.processIdentifier
            if root > 0 { kill(root, SIGKILL) }
        }
        p.waitUntilExit()
        // Never read outBox/errBox unless the reader DispatchGroup finished (prevents Data data race).
        let outData = groupFinished ? output(in: outBox.data, after: marker) : Data()
        let errData = groupFinished ? errBox.data : Data()
        return (p.terminationStatus, outData, errData, timedOut)
    }
}

private final class PipeDataBox: @unchecked Sendable {
    var data = Data()
}

private final class ExitFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var value = false

    var isSet: Bool { lock.lock(); defer { lock.unlock() }; return value }
    func set() { lock.lock(); value = true; lock.unlock() }
}

/// 读到 EOF；或者进程已退出、管道又空了 200 毫秒（写端被别的进程占着，不会再有 EOF）。
private func readOutput(of handle: FileHandle, until exited: ExitFlag) -> Data {
    let fd = handle.fileDescriptor
    var data = Data()
    var buffer = [UInt8](repeating: 0, count: 65_536)
    while true {
        // 先看退出标志再 poll：退出前写进管道的内容，这次 poll 一定看得到。
        let hadExited = exited.isSet
        var descriptor = pollfd(fd: fd, events: Int16(POLLIN), revents: 0)
        let ready = poll(&descriptor, 1, 200)
        if ready == 0 {
            if hadExited { return data }
            continue
        }
        if ready < 0 {
            if errno == EINTR { continue }
            return data
        }
        let count = read(fd, &buffer, buffer.count)
        if count > 0 {
            data.append(contentsOf: buffer[0..<count])
        } else if count == 0 || errno != EINTR {
            return data
        }
    }
}

/// 标记行之后的输出。没有标记说明命令没跑到（例如 .zprofile 里 exit 了），原样返回。
private func output(in data: Data, after marker: String) -> Data {
    guard let line = data.range(of: Data("\(marker)\n".utf8)) else { return data }
    return Data(data[line.upperBound...])
}

/// 运行中命令的取消句柄：取消时向 zsh 及其所有子孙进程发 SIGTERM（`zsh -c` 不一定 exec 到 python）。
public final class ProcessCanceller: @unchecked Sendable {
    private let lock = NSLock()
    private var process: Process?
    private var cancelled = false

    public init() {}

    public var isCancelled: Bool {
        lock.lock(); defer { lock.unlock() }
        return cancelled
    }

    /// 进程启动后登记；若此前已取消，立即终止。
    func attach(_ p: Process) {
        lock.lock()
        process = p
        let terminateNow = cancelled
        lock.unlock()
        if terminateNow { _ = Self.terminateTree(p) }
    }

    public func cancel() {
        lock.lock()
        cancelled = true
        let p = process
        lock.unlock()
        if let p { _ = Self.terminateTree(p) }
    }

    static func collectDescendants(of roots: [pid_t]) -> [pid_t] {
        var all: [pid_t] = []
        var visited = Set<pid_t>(roots.filter { $0 > 0 })
        var queue = roots.filter { $0 > 0 }
        while let pid = queue.popLast() {
            var buf = [pid_t](repeating: 0, count: 256)
            let n = proc_listchildpids(pid, &buf, Int32(buf.count * MemoryLayout<pid_t>.size))
            if n > 0 {
                let count = min(Int(n), buf.count)
                for child in buf.prefix(count) where child > 0 && !visited.contains(child) {
                    visited.insert(child)
                    all.append(child)
                    queue.append(child)
                }
            }
        }
        return all
    }

    @discardableResult
    static func terminateTree(_ p: Process, signal: Int32 = SIGTERM, extraPIDs: [pid_t] = []) -> [pid_t] {
        let root = p.processIdentifier
        var seedRoots: [pid_t] = extraPIDs.filter { $0 > 0 }
        if p.isRunning, root > 0 {
            seedRoots.append(root)
        }
        let descendants = collectDescendants(of: seedRoots)
        var seen = Set<pid_t>()
        var targets: [pid_t] = []
        for pid in descendants.reversed() + extraPIDs.reversed() where pid > 0 && pid != root {
            if seen.insert(pid).inserted {
                targets.append(pid)
            }
        }
        for pid in targets {
            kill(pid, signal)
        }
        if p.isRunning {
            if signal == SIGTERM {
                p.terminate()
            } else if root > 0 {
                kill(root, signal)
            }
        }
        return targets
    }
}

#endif
