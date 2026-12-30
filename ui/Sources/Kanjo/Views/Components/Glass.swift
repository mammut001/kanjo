import SwiftUI

// 面板、浮层和马赛克的底，都是实色，不透出桌面：水格的颜色要在任何壁纸上都一样。

extension View {
    /// 面板和独立窗口的根背景：画布色加三级文字色。
    func panelBackground() -> some View {
        tideInk().background(Tide.canvas.ignoresSafeArea())
    }

    func cardSurface(cornerRadius: CGFloat = 12) -> some View {
        background(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous).fill(Tide.card))
    }
}

/// 马赛克方块的底：agent 色调淡后铺在卡片色上，深色文字压得住；悬停时颜色加深一点。
struct MosaicWash: View {
    var color: Color
    var hover: Bool
    static let cornerRadius: CGFloat = 10

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: Self.cornerRadius, style: .continuous)
        shape.fill(Tide.card).overlay(shape.fill(color.opacity(hover ? 0.56 : 0.42)))
    }
}

/// 列表行的按钮样式：悬停一层中性高亮，按下略深。分组里的行圆角由分组裁切（cornerRadius 0）；
/// 直接放在面板上的行（总览列表）自带圆角。
/// `highlighted` 由外部强制高亮（行上叠了悬停按钮时，鼠标在按钮上也保持整行高亮）。
struct RowButtonStyle: ButtonStyle {
    var highlighted = false
    var cornerRadius: CGFloat = 0

    func makeBody(configuration: Configuration) -> some View {
        RowBody(configuration: configuration, highlighted: highlighted, cornerRadius: cornerRadius)
    }

    private struct RowBody: View {
        let configuration: ButtonStyleConfiguration
        let highlighted: Bool
        let cornerRadius: CGFloat
        @State private var hover = false

        var body: some View {
            configuration.label
                .scaleEffect(configuration.isPressed ? 0.98 : (hover || highlighted ? 1.01 : 1.0))
                .background(RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                    .fill(configuration.isPressed ? AgentPalette.rowPressed
                          : hover || highlighted ? AgentPalette.rowHover : Color.clear)
                    .overlay(
                        RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                            .stroke(hover || highlighted ? Tide.accent.opacity(0.35) : Color.clear, lineWidth: 1)
                    )
                    .shadow(color: .black.opacity(hover || highlighted ? 0.1 : 0), radius: 3, x: 0, y: 1)
                )
                .animation(.easeOut(duration: 0.1), value: hover)
                .animation(.spring(response: 0.2, dampingFraction: 0.7, blendDuration: 0), value: configuration.isPressed)
                .onHover { hover = $0 }
        }
    }
}

/// 底栏里的图标按钮：无底，悬停出现圆形淡底。`active` 时用强调色，表示当前页。
struct IconButtonStyle: ButtonStyle {
    var active = false

    func makeBody(configuration: Configuration) -> some View {
        IconBody(configuration: configuration, active: active)
    }

    private struct IconBody: View {
        let configuration: ButtonStyleConfiguration
        let active: Bool
        @Environment(\.isEnabled) private var enabled
        @State private var hover = false

        var body: some View {
            configuration.label
                .font(.system(size: 12.5, weight: .regular))
                .foregroundStyle(active ? Tide.accent : Tide.secondary)
                .frame(width: 26, height: 26)
                .background(Circle().fill(configuration.isPressed ? AgentPalette.rowPressed
                                          : (hover && enabled) || active ? AgentPalette.rowHover : Color.clear))
                .contentShape(Circle())
                .opacity(enabled ? 1 : 0.45)
                .onHover { hover = $0 }
        }
    }
}
