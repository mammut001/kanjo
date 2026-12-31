// Renders App Store marketing images and video caption overlays with AppKit/CoreText,
// so every script (CJK, Devanagari, Latin) shapes correctly with system font fallback.
// Usage: compose <spec.json>
import AppKit
import Foundation

struct Job: Decodable {
    var type: String                 // "shot" | "caption"
    var out: String
    var raw: String?                 // shot: path of the raw simulator screenshot
    var line1: String?
    var line2: String?
    var sub: String?
    var text: String?                // caption text
    var note: String?                // shot/caption: small disclosure line (paid feature)
    var tone: String?                // shot: spend | quota | plan
    var width: Int?
    var height: Int?
}
struct Spec: Decodable {
    var accent: String
    var jobs: [Job]
}

func color(_ hex: String, _ alpha: CGFloat = 1) -> NSColor {
    var h = hex; if h.hasPrefix("#") { h.removeFirst() }
    let v = UInt32(h, radix: 16) ?? 0
    return NSColor(srgbRed: CGFloat((v >> 16) & 255) / 255, green: CGFloat((v >> 8) & 255) / 255,
                   blue: CGFloat(v & 255) / 255, alpha: alpha)
}

func makeContext(_ w: Int, _ h: Int, opaque: Bool) -> CGContext {
    let cs = CGColorSpace(name: CGColorSpace.sRGB)!
    let info = opaque ? CGImageAlphaInfo.noneSkipLast.rawValue : CGImageAlphaInfo.premultipliedLast.rawValue
    let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0, space: cs, bitmapInfo: info)!
    ctx.translateBy(x: 0, y: CGFloat(h)); ctx.scaleBy(x: 1, y: -1)   // top-left origin
    return ctx
}

func writePNG(_ ctx: CGContext, to path: String) {
    let rep = NSBitmapImageRep(cgImage: ctx.makeImage()!)
    try! rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: path))
}

func attr(_ s: String, size: CGFloat, weight: NSFont.Weight, color c: NSColor, kern: CGFloat = 0, align: NSTextAlignment = .left, lineHeight: CGFloat? = nil) -> NSAttributedString {
    let p = NSMutableParagraphStyle(); p.alignment = align; p.lineBreakMode = .byWordWrapping
    if let lh = lineHeight { p.minimumLineHeight = lh; p.maximumLineHeight = lh }
    return NSAttributedString(string: s, attributes: [
        .font: rounded(size, weight), .foregroundColor: c, .kern: kern, .paragraphStyle: p])
}

func width(_ s: String, size: CGFloat, weight: NSFont.Weight) -> CGFloat {
    attr(s, size: size, weight: weight, color: .white).size().width
}

func fitSize(_ lines: [String], start: CGFloat, weight: NSFont.Weight, maxWidth: CGFloat) -> CGFloat {
    var size = start
    while size > 40, lines.contains(where: { width($0, size: size, weight: weight) > maxWidth }) { size *= 0.96 }
    return size
}

func withContext(_ ctx: CGContext, _ body: () -> Void) {
    let g = NSGraphicsContext(cgContext: ctx, flipped: true)
    NSGraphicsContext.saveGraphicsState(); NSGraphicsContext.current = g
    body()
    NSGraphicsContext.restoreGraphicsState()
}

/// The app's own colours (ios/Shared/Tide.swift, light mode): purple = spend, blue = quota, green = plans.
func toneColors(_ name: String?) -> (wash: NSColor, accent: NSColor) {
    switch name {
    case "quota": return (color("#D8EAFC"), color("#0069DB"))   // a darker blue than the app's, for contrast in the headline
    case "plan": return (color("#CEEDDE"), color("#1F805C"))
    default: return (color("#E6E0FB"), color("#7A48DB"))
    }
}

/// Rounded system font, as in the app; scripts without a rounded face fall back to the normal one.
func rounded(_ size: CGFloat, _ weight: NSFont.Weight) -> NSFont {
    let base = NSFont.systemFont(ofSize: size, weight: weight)
    return base.fontDescriptor.withDesign(.rounded).flatMap { NSFont(descriptor: $0, size: size) } ?? base
}

/// One layer of water across the whole image, like TideWater in the app. `shift` is a fraction of a wave.
func water(top: CGFloat, width W: CGFloat, height H: CGFloat, shift: CGFloat) -> NSBezierPath {
    let path = NSBezierPath()
    path.move(to: NSPoint(x: 0, y: H))
    for step in 0...96 {
        let x = CGFloat(step) / 96
        path.line(to: NSPoint(x: W * x, y: top + 26 * sin((x + shift) * 2 * .pi)))
    }
    path.line(to: NSPoint(x: W, y: H))
    path.close()
    return path
}

func renderShot(_ job: Job) {
    let W = job.width ?? 1320, H = job.height ?? 2868
    let ctx = makeContext(W, H, opaque: true)
    withContext(ctx) {
        // Background: the app's colour wash with two layers of water behind the phone.
        let (wash, accent) = toneColors(job.tone)
        let ink = color("#082128"), secondary = color("#37545C")
        wash.setFill(); NSRect(x: 0, y: 0, width: W, height: H).fill()
        accent.withAlphaComponent(0.13).setFill()
        water(top: 1230, width: CGFloat(W), height: CGFloat(H), shift: 0).fill()
        water(top: 1230, width: CGFloat(W), height: CGFloat(H), shift: 0.42).fill()

        let margin: CGFloat = 100, maxW = CGFloat(W) - margin * 2
        let l1 = job.line1 ?? "", l2 = job.line2 ?? ""
        let size = fitSize([l1, l2], start: 132, weight: .heavy, maxWidth: maxW)
        let lh = size * 1.18
        attr(l1, size: size, weight: .heavy, color: ink, kern: -1.5, lineHeight: lh)
            .draw(in: NSRect(x: margin, y: 150, width: maxW + 40, height: lh * 1.4))
        attr(l2, size: size, weight: .heavy, color: accent, kern: -1.5, lineHeight: lh)
            .draw(in: NSRect(x: margin, y: 150 + lh, width: maxW + 40, height: lh * 1.4))
        let subSize: CGFloat = 52
        let subY = 150 + lh * 2 + 34
        let subText = attr(job.sub ?? "", size: subSize, weight: .medium, color: secondary, lineHeight: subSize * 1.3)
        subText.draw(in: NSRect(x: margin, y: subY, width: maxW, height: subSize * 1.3 * 2.2))
        var screenY: CGFloat = 690
        if let note = job.note {
            let padX: CGFloat = 28, padY: CGFloat = 13
            let noteSize = min(38, fitSize([note], start: 38, weight: .semibold, maxWidth: maxW - padX * 2))
            let subH = ceil(subText.boundingRect(with: NSSize(width: maxW, height: 400), options: [.usesLineFragmentOrigin]).height)
            let tw = ceil(width(note, size: noteSize, weight: .semibold)), nlh = noteSize * 1.3
            let box = NSRect(x: margin, y: subY + subH + 18, width: tw + padX * 2, height: nlh + padY * 2)
            let pill = NSBezierPath(roundedRect: box, xRadius: box.height / 2, yRadius: box.height / 2)
            NSColor.white.withAlphaComponent(0.6).setFill(); pill.fill()
            accent.withAlphaComponent(0.45).setStroke(); pill.lineWidth = 2.5; pill.stroke()
            attr(note, size: noteSize, weight: .semibold, color: ink, lineHeight: nlh)
                .draw(in: NSRect(x: box.minX + padX, y: box.minY + padY, width: tw + 6, height: nlh + 4))
            screenY = max(screenY, box.maxY + 34)
        }

        // Real screen, rounded like the device display, running off the bottom edge.
        if let raw = job.raw, let img = NSImage(contentsOfFile: raw) {
            let sw: CGFloat = 1130
            let sh = sw * img.size.height / img.size.width
            let rect = NSRect(x: (CGFloat(W) - sw) / 2, y: screenY, width: sw, height: sh)
            let radius: CGFloat = 118
            let path = NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
            NSGraphicsContext.saveGraphicsState()
            let shadow = NSShadow(); shadow.shadowColor = ink.withAlphaComponent(0.28)
            shadow.shadowBlurRadius = 70; shadow.shadowOffset = NSSize(width: 0, height: 0)
            shadow.set(); NSColor.white.setFill(); path.fill()
            NSGraphicsContext.restoreGraphicsState()
            NSGraphicsContext.saveGraphicsState()
            path.addClip()
            img.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: [.interpolation: NSImageInterpolation.high])
            NSGraphicsContext.restoreGraphicsState()
            ink.withAlphaComponent(0.12).setStroke()
            let border = NSBezierPath(roundedRect: rect.insetBy(dx: 1.5, dy: 1.5), xRadius: radius, yRadius: radius)
            border.lineWidth = 3; border.stroke()
        }
    }
    writePNG(ctx, to: job.out)
}

func renderCaption(_ job: Job, accent: NSColor) {
    let W = job.width ?? 886, H = job.height ?? 1920
    let ctx = makeContext(W, H, opaque: false)
    withContext(ctx) {
        let text = job.text ?? ""
        let size: CGFloat = 50
        let maxTextW = CGFloat(W) - 2 * 70 - 2 * 44 - 40
        let a = attr(text, size: size, weight: .semibold, color: .white, align: .left, lineHeight: size * 1.25)
        let bound = a.boundingRect(with: NSSize(width: maxTextW, height: 400), options: [.usesLineFragmentOrigin])
        var note: NSAttributedString? = nil
        var noteW: CGFloat = 0, noteH: CGFloat = 0
        if let n = job.note {
            let ns = attr(n, size: 30, weight: .medium, color: color("#E0A893"), lineHeight: 39)
            let nb = ns.boundingRect(with: NSSize(width: maxTextW, height: 200), options: [.usesLineFragmentOrigin])
            note = ns; noteW = ceil(nb.width); noteH = ceil(nb.height) + 8
        }
        let textH = ceil(bound.height)
        let tw = ceil(min(max(bound.width, noteW), maxTextW)), th = textH + noteH
        let padX: CGFloat = 44, padY: CGFloat = 30, dot: CGFloat = 20, gap: CGFloat = 22
        let pw = tw + padX * 2 + dot + gap, ph = th + padY * 2
        let px = (CGFloat(W) - pw) / 2, py = CGFloat(H) - 210 - ph
        let pill = NSBezierPath(roundedRect: NSRect(x: px, y: py, width: pw, height: ph), xRadius: min(ph / 2, 52), yRadius: min(ph / 2, 52))
        color("#1B1411", 0.90).setFill(); pill.fill()
        color("#FFFFFF", 0.12).setStroke(); pill.lineWidth = 2; pill.stroke()
        accent.setFill()
        NSBezierPath(ovalIn: NSRect(x: px + padX, y: py + ph / 2 - dot / 2, width: dot, height: dot)).fill()
        a.draw(in: NSRect(x: px + padX + dot + gap, y: py + padY, width: tw + 4, height: textH + 4))
        note?.draw(in: NSRect(x: px + padX + dot + gap, y: py + padY + textH + 8, width: tw + 4, height: noteH))
    }
    writePNG(ctx, to: job.out)
}

guard CommandLine.arguments.count == 2,
      let data = FileManager.default.contents(atPath: CommandLine.arguments[1]),
      let spec = try? JSONDecoder().decode(Spec.self, from: data) else {
    FileHandle.standardError.write(Data("usage: compose <spec.json>\n".utf8)); exit(2)
}
let accent = color(spec.accent)
for job in spec.jobs {
    switch job.type {
    case "shot": renderShot(job)
    case "caption": renderCaption(job, accent: accent)
    default: FileHandle.standardError.write(Data("unknown job type \(job.type)\n".utf8)); exit(2)
    }
}
