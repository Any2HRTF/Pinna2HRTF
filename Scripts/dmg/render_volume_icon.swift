import AppKit

let args = CommandLine.arguments
guard args.count == 3, let ear = NSImage(contentsOfFile: args[1]) else {
    FileHandle.standardError.write("usage: render_volume_icon.swift <ear.png> <out.iconset>\n".data(using: .utf8)!)
    exit(2)
}
let output = URL(fileURLWithPath: args[2])
let canvas: CGFloat = 1024

func color(_ hex: Int, _ alpha: CGFloat = 1) -> NSColor {
    NSColor(srgbRed: CGFloat(hex >> 16 & 255) / 255, green: CGFloat(hex >> 8 & 255) / 255, blue: CGFloat(hex & 255) / 255, alpha: alpha)
}

func drawDrive() {
    let body = NSRect(x: 142, y: 92, width: 740, height: 852)
    let shape = NSBezierPath(roundedRect: body, xRadius: 112, yRadius: 112)
    NSGraphicsContext.saveGraphicsState()
    let shadow = NSShadow()
    shadow.shadowColor = color(0x000000, 0.35)
    shadow.shadowOffset = NSSize(width: 0, height: -12)
    shadow.shadowBlurRadius = 26
    shadow.set()
    color(0xc3c6ce).setFill()
    shape.fill()
    NSGraphicsContext.restoreGraphicsState()

    NSGraphicsContext.saveGraphicsState()
    shape.addClip()
    NSGradient(starting: color(0xfafafc), ending: color(0xd3d5dc))!.draw(in: body, angle: -90)
    let front = NSRect(x: body.minX, y: body.minY, width: body.width, height: 150)
    NSGradient(starting: color(0xb9bcc6), ending: color(0x9a9eab))!.draw(in: front, angle: -90)
    color(0xffffff, 0.8).setFill()
    NSRect(x: body.minX, y: front.maxY, width: body.width, height: 6).fill()
    color(0x57bbb8).setFill()
    NSBezierPath(ovalIn: NSRect(x: body.maxX - 128, y: front.midY - 20, width: 40, height: 40)).fill()
    color(0x1b1636, 0.45).setFill()
    NSBezierPath(roundedRect: NSRect(x: body.minX + 88, y: front.midY - 9, width: 250, height: 18), xRadius: 9, yRadius: 9).fill()
    NSGraphicsContext.restoreGraphicsState()

    let label = NSRect(x: 222, y: 304, width: 580, height: 580)
    let labelShape = NSBezierPath(roundedRect: label, xRadius: 76, yRadius: 76)
    color(0x052166).setFill()
    labelShape.fill()
    NSGraphicsContext.saveGraphicsState()
    labelShape.addClip()
    ear.draw(in: label.insetBy(dx: 26, dy: 26), from: .zero, operation: .sourceOver, fraction: 1)
    NSGraphicsContext.restoreGraphicsState()
}

try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
for points in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        let pixels = points * scale
        guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8, samplesPerPixel: 4,
                                            hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)?
            .retagging(with: .sRGB), let context = NSGraphicsContext(bitmapImageRep: bitmap) else { fatalError("Could not create the icon.") }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = context
        context.imageInterpolation = .high
        context.cgContext.scaleBy(x: CGFloat(pixels) / canvas, y: CGFloat(pixels) / canvas)
        drawDrive()
        NSGraphicsContext.restoreGraphicsState()
        guard let data = bitmap.representation(using: .png, properties: [:]) else { fatalError("Could not encode the icon.") }
        try data.write(to: output.appendingPathComponent("icon_\(points)x\(points)\(scale == 2 ? "@2x" : "").png"))
    }
}
