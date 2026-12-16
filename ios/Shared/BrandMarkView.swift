import KanjoCore
import SwiftUI

/// 官方品牌图标视图：直接加载 `BrandIcons.xcassets` 中的官方透明 PNG，
/// 支持浅/深色外观自适应，并在 WidgetKit 非全彩模式下切换为模板渲染。
struct BrandMarkView: View {
    let id: String
    var size: CGFloat = 18
    var monochrome: Bool = false

    @Environment(\.widgetRenderingMode) private var renderingMode

    private var usesFullColor: Bool {
        if monochrome { return false }
        if case .fullColor = renderingMode { return true }
        return false
    }

    var body: some View {
        Group {
            if let assetName = Self.assetName(for: id) {
                Image(assetName)
                    .renderingMode(usesFullColor ? .original : .template)
                    .resizable()
                    .interpolation(.high)
                    .scaledToFit()
            } else {
                Circle()
                    .fill(usesFullColor ? AnyShapeStyle(IOSPalette.agent(id)) : AnyShapeStyle(.primary))
                    .padding(size * 0.24)
            }
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }

    static func hasOfficialIcon(for id: String) -> Bool {
        assetName(for: id) != nil
    }

    static func assetName(for id: String) -> String? {
        switch id.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() {
        case "claude":
            return "brand-claude"
        case "antigravity":
            return "brand-antigravity"
        case "codex", "openai":
            return "brand-codex"
        case "grok", "grok-bot":
            return "brand-grok"
        case "copilot", "github-copilot":
            return "brand-copilot"
        case "deepseek", "deepseek-harness":
            return "brand-deepseek"
        case "openrouter":
            return "brand-openrouter"
        case "moonshot", "kimi", "kimi-code":
            return "brand-moonshot"
        case "gemini", "gemini-cli":
            return "brand-gemini"
        case "qwen", "qwenwork":
            return "brand-qwen"
        case "minimax":
            return "brand-minimax"
        case "cursor":
            return "brand-cursor"
        case "trae", "trae-cn":
            return "brand-trae"
        default:
            return nil
        }
    }
}
