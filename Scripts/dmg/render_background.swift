import AppKit
import CoreText

let args = CommandLine.arguments
guard args.count == 4 else {
    FileHandle.standardError.write("usage: render_background.swift <assets> <out> <version>\n".data(using: .utf8)!)
    exit(2)
}
let assets = URL(fileURLWithPath: args[1])
let outDir = URL(fileURLWithPath: args[2])
let version = args[3]

let width: CGFloat = 660, height: CGFloat = 520
let margin: CGFloat = 36
let appCenter = CGPoint(x: 180, y: 222)
let linkCenter = CGPoint(x: 480, y: 222)
let stripTop: CGFloat = 352, stripHeight: CGFloat = 26

func color(_ hex: Int) -> NSColor {
    NSColor(srgbRed: CGFloat(hex >> 16 & 255) / 255, green: CGFloat(hex >> 8 & 255) / 255, blue: CGFloat(hex & 255) / 255, alpha: 1)
}
let ground = color(0xf1f1f1), ink = color(0x1b1636), soft = color(0x57536b), teal = color(0x57bbb8), yellow = color(0xf9fa56)

func fail(_ message: String) -> Never {
    FileHandle.standardError.write((message + "\n").data(using: .utf8)!)
    exit(1)
}

func image(_ name: String) -> NSImage {
    guard let image = NSImage(contentsOf: assets.appendingPathComponent(name)) else { fail("Missing image: \(name)") }
    return image
}

let fontURL = assets.appendingPathComponent("fonts/atkinson-hyperlegible-next-latin-wght-normal.woff2")
guard let fontDescriptor = (CTFontManagerCreateFontDescriptorsFromURL(fontURL as CFURL) as? [CTFontDescriptor])?.first else { fail("Missing font: \(fontURL.path)") }

func text(_ string: String, size: CGFloat, weight: Int, color: NSColor, kern: CGFloat = 0) -> NSAttributedString {
    let weightAxis = 0x77676874
    let descriptor = CTFontDescriptorCreateCopyWithAttributes(fontDescriptor, [kCTFontVariationAttribute: [weightAxis: weight]] as CFDictionary)
    return NSAttributedString(string: string, attributes: [.font: CTFontCreateWithFontDescriptor(descriptor, size, nil) as NSFont, .foregroundColor: color, .kern: kern])
}

func draw(_ image: NSImage, in rect: NSRect, interpolation: NSImageInterpolation) {
    image.draw(in: rect, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: [.interpolation: NSNumber(value: interpolation.rawValue)])
}

func drawArrow() {
    let start = appCenter.x + 88, end = linkCenter.x - 88
    let arrow = NSBezierPath()
    arrow.move(to: NSPoint(x: start, y: appCenter.y))
    arrow.line(to: NSPoint(x: end, y: appCenter.y))
    arrow.move(to: NSPoint(x: end - 15, y: appCenter.y - 15))
    arrow.line(to: NSPoint(x: end, y: appCenter.y))
    arrow.line(to: NSPoint(x: end - 15, y: appCenter.y + 15))
    arrow.lineWidth = 5
    teal.setStroke()
    arrow.stroke()
}

func drawSticker(_ name: String, center: CGPoint, width: CGFloat, degrees: CGFloat) {
    let sticker = image(name)
    let height = width * sticker.size.height / sticker.size.width
    NSGraphicsContext.saveGraphicsState()
    let transform = NSAffineTransform()
    transform.translateX(by: center.x, yBy: center.y)
    transform.rotate(byDegrees: degrees)
    transform.concat()
    let shadow = NSShadow()
    shadow.shadowColor = NSColor(srgbRed: 20 / 255, green: 15 / 255, blue: 50 / 255, alpha: 0.45)
    shadow.shadowOffset = NSSize(width: 0, height: -1)
    shadow.shadowBlurRadius = 2
    shadow.set()
    draw(sticker, in: NSRect(x: -width / 2, y: -height / 2, width: width, height: height), interpolation: .high)
    NSGraphicsContext.restoreGraphicsState()
}

func drawBackground() {
    ground.setFill()
    NSRect(x: 0, y: 0, width: width, height: height).fill()

    text("Drag the app to Applications.", size: 38, weight: 800, color: ink, kern: -0.95).draw(at: NSPoint(x: margin, y: 26))
    text("Pinna2HRTF \(version)", size: 16, weight: 400, color: soft).draw(at: NSPoint(x: margin + 1, y: 74))
    drawArrow()

    draw(image("hrtf-median.png"), in: NSRect(x: 0, y: stripTop, width: width, height: 600), interpolation: .none)
    yellow.setFill()
    NSRect(x: 0, y: stripTop + stripHeight, width: width, height: height - stripTop - stripHeight).fill()
    text("If macOS blocks the app, choose Open Anyway in", size: 15, weight: 700, color: ink).draw(at: NSPoint(x: margin, y: stripTop + stripHeight + 10))
    text("System Settings, Privacy & Security.", size: 15, weight: 700, color: ink).draw(at: NSPoint(x: margin, y: stripTop + stripHeight + 29))
    drawSticker("sticker-headphones.webp", center: CGPoint(x: 588, y: 366), width: 92, degrees: 7)
}

func render(scale: CGFloat) -> NSBitmapImageRep {
    guard let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(width * scale), pixelsHigh: Int(height * scale), bitsPerSample: 8,
                                        samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)?
        .retagging(with: .sRGB), let context = NSGraphicsContext(bitmapImageRep: bitmap) else { fail("Could not create the image.") }
    bitmap.size = NSSize(width: width, height: height)
    context.cgContext.scaleBy(x: scale, y: scale)
    context.cgContext.translateBy(x: 0, y: height)
    context.cgContext.scaleBy(x: 1, y: -1)
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(cgContext: context.cgContext, flipped: true)
    drawBackground()
    NSGraphicsContext.restoreGraphicsState()
    return bitmap
}

try FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)
for (scale, name) in [(1.0, "background.png"), (2.0, "background@2x.png")] {
    guard let data = render(scale: scale).representation(using: .png, properties: [:]) else { fail("Could not encode the image.") }
    try data.write(to: outDir.appendingPathComponent(name))
}
