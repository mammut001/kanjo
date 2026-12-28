import Foundation

/// 手机快照导出要几秒，这期间用户可能改了同步设置。导出完、上传前按现在的设置再定一次。
public enum SyncExportDecision: Equatable, Sendable {
    /// 设置没变：上传。
    case upload
    /// 同步已经关掉：这份不上传。
    case stop
    /// 「隐藏项目名」变了：这份可能带着真名，扔掉，按新设置重新导出。
    case exportAgain

    public static func make(enabledNow: Bool, hidNames: Bool, hideNamesNow: Bool) -> SyncExportDecision {
        guard enabledNow else { return .stop }
        return hidNames == hideNamesNow ? .upload : .exportAgain
    }
}
