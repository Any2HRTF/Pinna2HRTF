import AppKit
import SwiftUI

struct HeadDimensionsView: View {
    let values: GeometryValues
    let taperPercent: Double

    private static let measurementGap: CGFloat = 26
    private static let captionHeight: CGFloat = 16

    private func millimetres(_ value: Double) -> String {
        "\(value.formatted(.number.precision(.fractionLength(1)).locale(.current))) mm"
    }

    private var summary: String {
        "Ear-to-ear \(millimetres(values.headDiameter)), front-to-back \(millimetres(values.headDepth)), vertical \(millimetres(values.headHeight))"
    }

    private func frontOutline(center: CGPoint, scale: CGFloat) -> Path {
        let radius = values.headRadius
        let heightFactor = values.headHeight / (2 * radius)
        return Path { path in
            for step in 0...180 {
                let angle = Double(step) / 180 * 2 * .pi
                let height = radius * sin(angle)
                let width = radius * cos(angle) * (1 + height * taperPercent / 10000)
                let point = CGPoint(x: center.x + CGFloat(width) * scale, y: center.y - CGFloat(height * heightFactor) * scale)
                step == 0 ? path.move(to: point) : path.addLine(to: point)
            }
            path.closeSubpath()
        }
    }

    private func ears(center: CGPoint, halfWidth: CGFloat, size: CGFloat, in context: GraphicsContext) {
        for side in [-1.0, 1.0] {
            let rect = CGRect(x: center.x + side * halfWidth - (side < 0 ? size * 0.45 : size * 0.05), y: center.y - size, width: size * 0.5, height: size * 2)
            context.fill(Path(roundedRect: rect, cornerRadius: size * 0.25), with: .color(.secondary))
        }
    }

    private func dimension(from start: CGPoint, to end: CGPoint, label: String, vertical: Bool, in context: GraphicsContext) {
        let tick: CGFloat = 3
        var line = Path()
        line.move(to: start)
        line.addLine(to: end)
        for point in [start, end] {
            line.move(to: vertical ? CGPoint(x: point.x - tick, y: point.y) : CGPoint(x: point.x, y: point.y - tick))
            line.addLine(to: vertical ? CGPoint(x: point.x + tick, y: point.y) : CGPoint(x: point.x, y: point.y + tick))
        }
        context.stroke(line, with: .color(Color(nsColor: .tertiaryLabelColor)), lineWidth: 1)
        let text = Text(label).font(.caption2.monospacedDigit()).foregroundStyle(.secondary)
        let middle = CGPoint(x: (start.x + end.x) / 2, y: (start.y + end.y) / 2)
        if vertical {
            var rotated = context
            rotated.translateBy(x: middle.x + 9, y: middle.y)
            rotated.rotate(by: .degrees(-90))
            rotated.draw(text, at: .zero, anchor: .center)
        } else {
            context.draw(text, at: CGPoint(x: middle.x, y: middle.y + 9), anchor: .center)
        }
    }

    var body: some View {
        Canvas { context, size in
            let panelWidth = (size.width - 12) / 2
            let shapeWidth = panelWidth - Self.measurementGap
            let shapeHeight = size.height - Self.captionHeight - Self.measurementGap
            let radius = values.headRadius
            let widest = 2 * radius * (1 + radius * abs(taperPercent) / 10000) * 1.08
            let scale = min(shapeWidth / widest, shapeHeight / max(values.headDepth, values.headHeight))
            let outline = Color(nsColor: .secondaryLabelColor)
            let fill = Color(nsColor: .quaternaryLabelColor).opacity(0.35)
            let halfWidth = CGFloat(radius) * scale

            let top = CGPoint(x: shapeWidth / 2, y: Self.captionHeight + shapeHeight / 2)
            let halfDepth = CGFloat(values.headDepth / 2) * scale
            let topHead = Path(ellipseIn: CGRect(x: top.x - halfWidth, y: top.y - halfDepth, width: 2 * halfWidth, height: 2 * halfDepth))
            context.fill(topHead, with: .color(fill))
            context.stroke(topHead, with: .color(outline), lineWidth: 1)
            var nose = Path()
            nose.move(to: CGPoint(x: top.x - 4, y: top.y - halfDepth + 1))
            nose.addLine(to: CGPoint(x: top.x, y: top.y - halfDepth - 5))
            nose.addLine(to: CGPoint(x: top.x + 4, y: top.y - halfDepth + 1))
            context.stroke(nose, with: .color(outline), lineWidth: 1)
            ears(center: top, halfWidth: halfWidth, size: max(halfDepth * 0.16, 4), in: context)
            dimension(from: CGPoint(x: top.x - halfWidth, y: top.y + halfDepth + 8), to: CGPoint(x: top.x + halfWidth, y: top.y + halfDepth + 8),
                      label: millimetres(values.headDiameter), vertical: false, in: context)
            dimension(from: CGPoint(x: top.x + halfWidth + 10, y: top.y - halfDepth), to: CGPoint(x: top.x + halfWidth + 10, y: top.y + halfDepth),
                      label: millimetres(values.headDepth), vertical: true, in: context)

            let front = CGPoint(x: panelWidth + 12 + shapeWidth / 2, y: Self.captionHeight + shapeHeight / 2)
            let halfHeight = CGFloat(values.headHeight / 2) * scale
            let frontHead = frontOutline(center: front, scale: scale)
            context.fill(frontHead, with: .color(fill))
            context.stroke(frontHead, with: .color(outline), lineWidth: 1)
            ears(center: front, halfWidth: halfWidth, size: max(halfHeight * 0.14, 4), in: context)
            let frontRight = frontHead.boundingRect.maxX
            dimension(from: CGPoint(x: frontRight + 10, y: front.y - halfHeight), to: CGPoint(x: frontRight + 10, y: front.y + halfHeight),
                      label: millimetres(values.headHeight), vertical: true, in: context)

            for (title, x) in [("Top", top.x), ("Front", front.x)] {
                context.draw(Text(title).font(.caption2).foregroundStyle(.tertiary), at: CGPoint(x: x, y: 0), anchor: .top)
            }
        }
        .frame(height: 170)
        .accessibilityElement()
        .accessibilityLabel("Head dimensions")
        .accessibilityValue(summary)
        .help(summary)
        .contextMenu {
            Button("Copy Dimensions") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(summary, forType: .string)
            }
        }
    }
}
