import KanjoCore
import SwiftUI

/// 原生矢量品牌标识：替代通用的系统 SF Symbols，确保 Claude、Antigravity、Codex、Grok、Copilot
/// 与 DeepSeek / OpenRouter / Moonshot 在主界面与小组件中都有一眼可辨的几何轮廓。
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
            switch id.lowercased() {
            case "claude":
                ClaudeLogoShape()
                    .fill(usesFullColor ? AnyShapeStyle(Color(red: 0.851, green: 0.467, blue: 0.341)) : AnyShapeStyle(.primary))
            case "antigravity":
                AntigravityLogoShape()
                    .fill(antigravityStyle)
            case "codex":
                OpenAILogoShape()
                    .stroke(
                        usesFullColor ? AnyShapeStyle(Color.primary) : AnyShapeStyle(.primary),
                        style: StrokeStyle(lineWidth: size * 0.085, lineCap: .round, lineJoin: .round)
                    )
            case "grok":
                GrokLogoShape(strokeWidth: size * 0.125)
                    .stroke(
                        .primary,
                        style: StrokeStyle(lineWidth: size * 0.125, lineCap: .round, lineJoin: .round)
                    )
            case "copilot":
                CopilotLogoShape()
                    .fill(.primary, style: FillStyle(eoFill: true))
            case "deepseek":
                DeepSeekLogoShape()
                    .fill(
                        usesFullColor ? AnyShapeStyle(Color(red: 0.302, green: 0.420, blue: 0.996)) : AnyShapeStyle(.primary),
                        style: FillStyle(eoFill: true)
                    )
            case "openrouter":
                OpenRouterLogoShape()
                    .stroke(
                        usesFullColor ? AnyShapeStyle(Color(red: 0.431, green: 0.337, blue: 0.812)) : AnyShapeStyle(.primary),
                        style: StrokeStyle(lineWidth: size * 0.105, lineCap: .round, lineJoin: .round)
                    )
            case "moonshot":
                MoonshotLogoShape()
                    .fill(usesFullColor ? AnyShapeStyle(Color(red: 0.141, green: 0.545, blue: 0.698)) : AnyShapeStyle(.primary))
            default:
                Circle()
                    .fill(usesFullColor ? AnyShapeStyle(IOSPalette.agent(id)) : AnyShapeStyle(.primary))
                    .padding(size * 0.22)
            }
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }

    private var antigravityStyle: AnyShapeStyle {
        guard usesFullColor else {
            return AnyShapeStyle(.primary)
        }
        // 还原 family_server/static/antigravity-favicon.png 的标志性四色融合：
        // 顶部暖金/珊瑚红，左侧翠绿，下摆与整体呈 Google 亮蓝。
        return AnyShapeStyle(
            LinearGradient(
                stops: [
                    .init(color: Color(red: 0.96, green: 0.62, blue: 0.16), location: 0.05),
                    .init(color: Color(red: 0.24, green: 0.72, blue: 0.45), location: 0.36),
                    .init(color: Color(red: 0.20, green: 0.53, blue: 0.97), location: 0.72),
                    .init(color: Color(red: 0.16, green: 0.46, blue: 0.95), location: 1.0),
                ],
                startPoint: .top,
                endPoint: .bottomLeading
            )
        )
    }
}

// MARK: - Claude (Anthropic 12-spoke Starburst)

private struct ClaudeLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let cx = rect.midX
        let cy = rect.midY
        var path = Path()

        // 中心圆核
        let coreR = s * 0.115
        path.addEllipse(in: CGRect(x: cx - coreR, y: cy - coreR, width: coreR * 2, height: coreR * 2))

        // 12 道不等长微错落射线，还原 Anthropic 星芒质感
        let anglesDeg: [Double] = [
            -90, -58, -28, 2, 33, 62, 92, 122, 152, 182, 212, 241
        ]
        let outerFractions: [CGFloat] = [
            0.44, 0.38, 0.43, 0.39, 0.44, 0.37, 0.43, 0.39, 0.44, 0.38, 0.43, 0.37
        ]

        for (i, deg) in anglesDeg.enumerated() {
            let rad = CGFloat(deg * .pi / 180.0)
            let dx = cos(rad)
            let dy = sin(rad)
            let nx = -dy
            let ny = dx

            let rInner = s * 0.06
            let rOuter = s * outerFractions[i]
            let wInner = s * 0.036
            let wOuter = s * 0.022

            let p0 = CGPoint(x: cx + dx * rInner + nx * wInner, y: cy + dy * rInner + ny * wInner)
            let p1 = CGPoint(x: cx + dx * rOuter + nx * wOuter, y: cy + dy * rOuter + ny * wOuter)
            let p2 = CGPoint(x: cx + dx * rOuter - nx * wOuter, y: cy + dy * rOuter - ny * wOuter)
            let p3 = CGPoint(x: cx + dx * rInner - nx * wInner, y: cy + dy * rInner - ny * wInner)

            path.move(to: p0)
            path.addLine(to: p1)
            path.addQuadCurve(
                to: p2,
                control: CGPoint(x: cx + dx * (rOuter + wOuter * 1.15), y: cy + dy * (rOuter + wOuter * 1.15))
            )
            path.addLine(to: p3)
            path.closeSubpath()
        }
        return path
    }
}

// MARK: - Antigravity (Curved Arch-A matching antigravity-favicon.png)

private struct AntigravityLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let ox = rect.midX - s * 0.5
        let oy = rect.midY - s * 0.5
        func pt(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
            CGPoint(x: ox + x * s, y: oy + y * s)
        }

        var path = Path()
        // 顶部圆拱向右腿外侧下摆至右脚圆角
        path.move(to: pt(0.50, 0.14))
        path.addCurve(to: pt(0.68, 0.44), control1: pt(0.59, 0.14), control2: pt(0.64, 0.28))
        path.addCurve(to: pt(0.84, 0.80), control1: pt(0.73, 0.62), control2: pt(0.81, 0.72))
        // 右脚底圆头
        path.addCurve(to: pt(0.74, 0.85), control1: pt(0.87, 0.86), control2: pt(0.80, 0.90))
        // 右腿内侧上升到中央拱腹
        path.addCurve(to: pt(0.50, 0.50), control1: pt(0.66, 0.74), control2: pt(0.60, 0.50))
        // 中央拱腹向左腿内侧下降到左脚圆头
        path.addCurve(to: pt(0.26, 0.85), control1: pt(0.40, 0.50), control2: pt(0.34, 0.74))
        // 左脚底圆头
        path.addCurve(to: pt(0.16, 0.80), control1: pt(0.20, 0.90), control2: pt(0.13, 0.86))
        // 左腿外侧沿优雅弧线回到顶拱
        path.addCurve(to: pt(0.32, 0.44), control1: pt(0.19, 0.72), control2: pt(0.27, 0.62))
        path.addCurve(to: pt(0.50, 0.14), control1: pt(0.36, 0.28), control2: pt(0.41, 0.14))
        path.closeSubpath()
        return path
    }
}

// MARK: - Codex / OpenAI (6-Petal Interlocking Rosette)

private struct OpenAILogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let cx = rect.midX
        let cy = rect.midY
        let r = s * 0.156

        func polar(_ radius: CGFloat, _ deg: Double) -> CGPoint {
            let rad = CGFloat(deg * .pi / 180.0)
            return CGPoint(x: cx + radius * cos(rad), y: cy + radius * sin(rad))
        }
        func step(_ from: CGPoint, len: CGFloat, deg: Double) -> CGPoint {
            let rad = CGFloat(deg * .pi / 180.0)
            return CGPoint(x: from.x + len * cos(rad), y: from.y + len * sin(rad))
        }

        var path = Path()
        for k in 0..<6 {
            let a = Double(k) * 60.0 - 90.0
            let v0 = polar(r, a)
            let v1 = polar(r, a + 60.0)
            let p1 = step(v1, len: r, deg: a + 120.0)
            let p2 = step(p1, len: r, deg: a + 60.0)
            let p3 = step(p2, len: r, deg: a)
            let p4 = step(p3, len: r, deg: a - 60.0)

            path.move(to: v0)
            path.addLine(to: p1)
            path.addLine(to: p2)
            path.addLine(to: p3)
            path.addLine(to: p4)
        }
        return path
    }
}

// MARK: - Grok (Diagonal Slash through Open Ring)

private struct GrokLogoShape: Shape {
    let strokeWidth: CGFloat

    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let center = CGPoint(x: rect.midX, y: rect.midY)
        let radius = s * 0.34
        var path = Path()

        // 开口圆环（右上方留出斜杠穿出的缺口）
        path.addArc(
            center: center,
            radius: radius,
            startAngle: .degrees(-24),
            endAngle: .degrees(302),
            clockwise: false
        )

        // 贯穿对角斜杠
        let d = s * 0.36
        path.move(to: CGPoint(x: center.x - d, y: center.y + d))
        path.addLine(to: CGPoint(x: center.x + d, y: center.y - d))
        return path
    }
}

// MARK: - GitHub Copilot (Visor + Twin Eyes)

private struct CopilotLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let ox = rect.midX - s * 0.5
        let oy = rect.midY - s * 0.5
        func r(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat) -> CGRect {
            CGRect(x: ox + x * s, y: oy + y * s, width: w * s, height: h * s)
        }

        var path = Path()
        // 顶部头盔弧 + 主体护目镜轮廓
        path.addRoundedRect(in: r(0.18, 0.24, 0.64, 0.52), cornerSize: CGSize(width: s * 0.22, height: s * 0.22))
        // 两侧耳罩
        path.addRoundedRect(in: r(0.08, 0.41, 0.13, 0.22), cornerSize: CGSize(width: s * 0.06, height: s * 0.06))
        path.addRoundedRect(in: r(0.79, 0.41, 0.13, 0.22), cornerSize: CGSize(width: s * 0.06, height: s * 0.06))
        // 中央鼻梁分隔与护目镜镂空（奇偶填充）
        path.addRoundedRect(in: r(0.27, 0.36, 0.18, 0.29), cornerSize: CGSize(width: s * 0.08, height: s * 0.08))
        path.addRoundedRect(in: r(0.55, 0.36, 0.18, 0.29), cornerSize: CGSize(width: s * 0.08, height: s * 0.08))
        // 护目镜内小瞳孔
        path.addRoundedRect(in: r(0.33, 0.43, 0.065, 0.15), cornerSize: CGSize(width: s * 0.03, height: s * 0.03))
        path.addRoundedRect(in: r(0.605, 0.43, 0.065, 0.15), cornerSize: CGSize(width: s * 0.03, height: s * 0.03))
        return path
    }
}

// MARK: - DeepSeek (Stylized Whale)

private struct DeepSeekLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let ox = rect.midX - s * 0.5
        let oy = rect.midY - s * 0.5
        func pt(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
            CGPoint(x: ox + x * s, y: oy + y * s)
        }

        var path = Path()
        // 鲸鱼主体：圆润额头 -> 拱背 -> 尾柄 -> 双叉尾鳍 -> 腹部回弧
        path.move(to: pt(0.11, 0.54))
        path.addCurve(to: pt(0.45, 0.24), control1: pt(0.10, 0.32), control2: pt(0.26, 0.22))
        path.addCurve(to: pt(0.75, 0.44), control1: pt(0.61, 0.26), control2: pt(0.69, 0.42))
        // 上尾鳍
        path.addCurve(to: pt(0.87, 0.25), control1: pt(0.81, 0.40), control2: pt(0.85, 0.32))
        path.addCurve(to: pt(0.91, 0.38), control1: pt(0.90, 0.27), control2: pt(0.92, 0.33))
        // 尾鳍内凹至下尾鳍
        path.addCurve(to: pt(0.83, 0.49), control1: pt(0.88, 0.43), control2: pt(0.86, 0.46))
        path.addCurve(to: pt(0.92, 0.59), control1: pt(0.88, 0.52), control2: pt(0.92, 0.55))
        path.addCurve(to: pt(0.76, 0.62), control1: pt(0.89, 0.64), control2: pt(0.82, 0.65))
        // 圆润腹部回到头部下方
        path.addCurve(to: pt(0.38, 0.78), control1: pt(0.67, 0.74), control2: pt(0.54, 0.79))
        path.addCurve(to: pt(0.11, 0.54), control1: pt(0.21, 0.77), control2: pt(0.11, 0.68))
        path.closeSubpath()

        // 眼睛镂空
        let eyeR = s * 0.045
        let eyeCenter = pt(0.28, 0.46)
        path.addEllipse(in: CGRect(x: eyeCenter.x - eyeR, y: eyeCenter.y - eyeR, width: eyeR * 2, height: eyeR * 2))
        return path
    }
}

// MARK: - OpenRouter (Branching Nodes)

private struct OpenRouterLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let ox = rect.midX - s * 0.5
        let oy = rect.midY - s * 0.5
        func pt(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
            CGPoint(x: ox + x * s, y: oy + y * s)
        }

        var path = Path()
        // 左起点分叉至上下右节点
        path.move(to: pt(0.16, 0.50))
        path.addLine(to: pt(0.45, 0.50))
        path.addCurve(to: pt(0.80, 0.24), control1: pt(0.58, 0.50), control2: pt(0.62, 0.24))
        path.move(to: pt(0.45, 0.50))
        path.addCurve(to: pt(0.80, 0.76), control1: pt(0.58, 0.50), control2: pt(0.62, 0.76))

        // 三个末端圆点
        let dotR = s * 0.065
        for p in [pt(0.16, 0.50), pt(0.80, 0.24), pt(0.80, 0.76)] {
            path.addEllipse(in: CGRect(x: p.x - dotR, y: p.y - dotR, width: dotR * 2, height: dotR * 2))
        }
        return path
    }
}

// MARK: - Moonshot (Crescent + Star)

private struct MoonshotLogoShape: Shape {
    func path(in rect: CGRect) -> Path {
        let s = min(rect.width, rect.height)
        let ox = rect.midX - s * 0.5
        let oy = rect.midY - s * 0.5
        func pt(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
            CGPoint(x: ox + x * s, y: oy + y * s)
        }

        var path = Path()
        // 弯月
        path.move(to: pt(0.56, 0.14))
        path.addCurve(to: pt(0.18, 0.52), control1: pt(0.34, 0.15), control2: pt(0.18, 0.32))
        path.addCurve(to: pt(0.76, 0.76), control1: pt(0.18, 0.74), control2: pt(0.50, 0.90))
        path.addCurve(to: pt(0.44, 0.54), control1: pt(0.58, 0.76), control2: pt(0.44, 0.66))
        path.addCurve(to: pt(0.56, 0.14), control1: pt(0.44, 0.36), control2: pt(0.49, 0.22))
        path.closeSubpath()

        // 右上四角星
        let sc = pt(0.72, 0.30)
        let arm = s * 0.11
        let mid = s * 0.03
        path.move(to: CGPoint(x: sc.x, y: sc.y - arm))
        path.addQuadCurve(to: CGPoint(x: sc.x + arm, y: sc.y), control: CGPoint(x: sc.x + mid, y: sc.y - mid))
        path.addQuadCurve(to: CGPoint(x: sc.x, y: sc.y + arm), control: CGPoint(x: sc.x + mid, y: sc.y + mid))
        path.addQuadCurve(to: CGPoint(x: sc.x - arm, y: sc.y), control: CGPoint(x: sc.x - mid, y: sc.y + mid))
        path.addQuadCurve(to: CGPoint(x: sc.x, y: sc.y - arm), control: CGPoint(x: sc.x - mid, y: sc.y - mid))
        path.closeSubpath()
        return path
    }
}
