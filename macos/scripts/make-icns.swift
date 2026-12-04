import AppKit

guard CommandLine.arguments.count > 1 else {
    fputs("Usage: swift make-icns.swift <output-iconset-dir>\n", stderr)
    exit(1)
}

let iconsetDir = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
try FileManager.default.createDirectory(at: iconsetDir, withIntermediateDirectories: true)

func renderIcon(px: Int, to url: URL) throws {
    let rep = NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: px,
        pixelsHigh: px,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    )!
    rep.size = NSSize(width: px, height: px)

    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: rep)

    let s = CGFloat(px)
    let pad = s * 0.08
    let badgeRect = NSRect(x: pad, y: pad, width: s - pad * 2, height: s - pad * 2)
    let radius = s * 0.22
    let path = NSBezierPath(roundedRect: badgeRect, xRadius: radius, yRadius: radius)

    let grad = NSGradient(
        starting: NSColor(red: 0.145, green: 0.388, blue: 0.922, alpha: 1.0),
        ending: NSColor(red: 0.055, green: 0.647, blue: 0.914, alpha: 1.0)
    )!
    grad.draw(in: path, angle: -45)

    NSColor.white.setStroke()
    NSColor.white.setFill()
    let cx = s * 0.5
    let cy = s * 0.33
    let strokeW = max(2.0, s * 0.075)

    for ratio in [CGFloat(0.35), CGFloat(0.215)] {
        let arc = NSBezierPath()
        arc.appendArc(withCenter: NSPoint(x: cx, y: cy), radius: s * ratio, startAngle: 42, endAngle: 138)
        arc.lineWidth = strokeW
        arc.lineCapStyle = .round
        arc.stroke()
    }
    let dotR = s * 0.062
    NSBezierPath(ovalIn: NSRect(x: cx - dotR, y: cy - dotR, width: dotR * 2, height: dotR * 2)).fill()

    NSGraphicsContext.restoreGraphicsState()

    guard let png = rep.representation(using: .png, properties: [:]) else {
        throw NSError(domain: "Icon", code: 1)
    }
    try png.write(to: url)
}

let entries: [(String, Int)] = [
    ("icon_16x16.png", 16),
    ("icon_16x16@2x.png", 32),
    ("icon_32x32.png", 32),
    ("icon_32x32@2x.png", 64),
    ("icon_128x128.png", 128),
    ("icon_128x128@2x.png", 256),
    ("icon_256x256.png", 256),
    ("icon_256x256@2x.png", 512),
    ("icon_512x512.png", 512),
    ("icon_512x512@2x.png", 1024)
]

for (name, px) in entries {
    try renderIcon(px: px, to: iconsetDir.appendingPathComponent(name))
}
print("Generated iconset at \(iconsetDir.path)")
