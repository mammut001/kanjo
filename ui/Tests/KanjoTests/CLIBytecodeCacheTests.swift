#if os(macOS)
import Foundation
import XCTest
@testable import KanjoCore

final class CLIBytecodeCacheTests: KanjoTestCase {
    /// 字节码写到用户缓存目录，不写进 .app 里的签名资源。
    func testCommandsKeepPythonBytecodeInTheUserCache() throws {
        let cache = try XCTUnwrap(CLIDataSource.bytecodeCache)
        XCTAssertTrue(cache.path.contains("/Library/Caches/"), cache.path)
        XCTAssertEqual(cache.lastPathComponent, "pycache")

        let (status, output, _, timedOut) = try CLIDataSource.run(
            command: "printf %s \"$PYTHONPYCACHEPREFIX\"", cwd: nil, timeout: 10)
        XCTAssertFalse(timedOut)
        XCTAssertEqual(status, 0)
        XCTAssertEqual(String(decoding: output, as: UTF8.self), cache.path)
    }
}
#endif
