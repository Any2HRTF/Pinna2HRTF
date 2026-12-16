import AppKit
import SwiftUI

struct HRTFDirectionSphere: View {
    let directions: HRTFDirections
    @ObservedObject var model: HRTFViewerModel
    let highlightedX: Double?
    let selectedDirection: Int?
    @State private var cameraAzimuth = 35.0
    @State private var cameraElevation = 20.0
    @State private var dragStart: (azimuth: Double, elevation: Double)?
    @State private var hovered: Int?
    @State private var zoom = 1.0
    @State private var zoomStart: Double?
    @State private var turnStart: Double?
    @State private var pointerInside = false
    @State private var scrollMonitor: Any?

    static let pinColors: [Color] = [.orange, .pink, .purple, .mint, .brown, .cyan]

    private struct Projection {
        let right: SIMD3<Double>
        let up: SIMD3<Double>
        let toward: SIMD3<Double>
        let center: CGPoint
        let radius: Double

        func point(_ vector: SIMD3<Double>) -> (CGPoint, Double) {
            (CGPoint(x: center.x + (vector * right).sum() * radius, y: center.y - (vector * up).sum() * radius), (vector * toward).sum())
        }
    }

    private func projection(in size: CGSize) -> Projection {
        let azimuth = cameraAzimuth * .pi / 180, elevation = cameraElevation * .pi / 180
        let toward = SIMD3(cos(elevation) * cos(azimuth), cos(elevation) * sin(azimuth), sin(elevation))
        let right = SIMD3(-sin(azimuth), cos(azimuth), 0)
        let up = SIMD3(-sin(elevation) * cos(azimuth), -sin(elevation) * sin(azimuth), cos(elevation))
        return Projection(right: right, up: up, toward: toward, center: CGPoint(x: size.width / 2, y: size.height / 2),
                          radius: max(min(size.width, size.height) / 2 - 16, 10) * zoom)
    }

    private func unitVector(_ index: Int) -> SIMD3<Double> {
        let azimuth = directions.azimuth[index] * .pi / 180, elevation = directions.elevation[index] * .pi / 180
        return SIMD3(cos(elevation) * cos(azimuth), cos(elevation) * sin(azimuth), sin(elevation))
    }

    private var column: Int? { highlightedX.flatMap { directions.column(nearest: $0) } }

    private var broadband: [Double] {
        directions.values.map { row in
            let power = row.reduce(0) { $0 + pow(10, $1 / 10) } / Double(max(row.count, 1))
            return 10 * log10(max(power, 1e-30))
        }
    }

    private func level(_ index: Int, broadband: [Double]) -> Double {
        if let column, column < directions.values[index].count { return directions.values[index][column] }
        return broadband[index]
    }

    private func color(_ index: Int, broadband: [Double]) -> Color {
        if column != nil { return model.color(level(index, broadband: broadband)) }
        guard let low = broadband.min(), let high = broadband.max(), high > low else { return model.color(model.scale.upperBound) }
        let fraction = (broadband[index] - low) / (high - low)
        return model.color(model.scale.lowerBound + fraction * (model.scale.upperBound - model.scale.lowerBound))
    }

    private func pointRadius(_ count: Int) -> Double { min(max(42 / Double(count).squareRoot(), 1.3), 5.5) }

    private func nearest(to location: CGPoint, in size: CGSize) -> Int? {
        let view = projection(in: size)
        return directions.azimuth.indices
            .map { index -> (Int, CGPoint, Double) in let (point, depth) = view.point(unitVector(index)); return (index, point, depth) }
            .filter { $0.2 > -0.15 && hypot($0.1.x - location.x, $0.1.y - location.y) < 10 }
            .max { $0.2 < $1.2 }?.0
    }

    private func drawHead(view: Projection, context: GraphicsContext) {
        let head = view.radius * 0.34
        let headRect = CGRect(x: view.center.x - head, y: view.center.y - head, width: 2 * head, height: 2 * head)
        context.fill(Path(ellipseIn: headRect), with: .radialGradient(Gradient(colors: [Color(white: 0.82), Color(white: 0.55)]),
                                                                      center: CGPoint(x: headRect.midX - head * 0.3, y: headRect.midY - head * 0.3),
                                                                      startRadius: 0, endRadius: head * 1.4))
        let (nose, noseDepth) = view.point(SIMD3(0.4, 0, 0))
        let (headCenter, _) = view.point(.zero)
        if noseDepth > -0.2 {
            let angle = atan2(nose.y - headCenter.y, nose.x - headCenter.x)
            let base = CGPoint(x: headCenter.x + cos(angle) * head * 0.82, y: headCenter.y + sin(angle) * head * 0.82)
            let tip = CGPoint(x: headCenter.x + cos(angle) * head * 1.18, y: headCenter.y + sin(angle) * head * 1.18)
            let normal = CGPoint(x: -sin(angle) * head * 0.16, y: cos(angle) * head * 0.16)
            context.fill(Path { path in
                path.move(to: CGPoint(x: base.x + normal.x, y: base.y + normal.y)); path.addLine(to: tip); path.addLine(to: CGPoint(x: base.x - normal.x, y: base.y - normal.y))
            }, with: .color(Color(white: 0.6)))
        }
        for side in [1.0, -1.0] {
            let (ear, depth) = view.point(SIMD3(0, side * 0.34, 0))
            let earSize = head * 0.22
            context.fill(Path(ellipseIn: CGRect(x: ear.x - earSize / 2, y: ear.y - earSize, width: earSize, height: 2 * earSize)),
                         with: .color(((side == 1) == (model.ear == "left") ? Color.accentColor : Color(white: 0.45)).opacity(depth < -0.05 ? 0.35 : 0.9)))
        }
    }

    private func drawMesh(_ mesh: HRTFMesh, view: Projection, context: GraphicsContext) {
        let scale = view.radius * 0.4 / mesh.extent
        let light = view.toward * 0.8 + view.up * 0.45 - view.right * 0.35
        let lightDirection = light / (light * light).sum().squareRoot()
        let earSign = (mesh.side ?? model.ear) == "right" ? -1.0 : 1.0
        let pinna = mesh.vertices.map { -$0.y * earSign }.max() ?? mesh.extent
        let points = mesh.vertices.map { vertex in
            CGPoint(x: view.center.x + (vertex * view.right).sum() * scale, y: view.center.y - (vertex * view.up).sum() * scale)
        }
        let visible = mesh.faces.indices
            .filter { (mesh.normals[$0] * view.toward).sum() > 0 }
            .map { index -> (Int, Double) in
                let face = mesh.faces[index]
                return (index, ((mesh.vertices[face.x] + mesh.vertices[face.y] + mesh.vertices[face.z]) * view.toward).sum())
            }
            .sorted { $0.1 < $1.1 }
        for (index, _) in visible {
            let face = mesh.faces[index]
            let triangle = Path { path in
                path.move(to: points[face.x]); path.addLine(to: points[face.y]); path.addLine(to: points[face.z]); path.closeSubpath()
            }
            let shade = 0.32 + 0.6 * max((mesh.normals[index] * lightDirection).sum(), 0)
            context.fill(triangle, with: .color(Color(white: shade)))
            context.stroke(triangle, with: .color(Color(white: shade)), lineWidth: 0.5)
            let lateral = (mesh.vertices[face.x].y + mesh.vertices[face.y].y + mesh.vertices[face.z].y) / 3 * earSign
            if lateral > pinna {
                context.fill(triangle, with: .color(.accentColor.opacity(0.45)))
            }
        }
    }

    var body: some View {
        GeometryReader { geometry in
            let size = geometry.size
            Canvas { context, _ in
                let view = projection(in: size)
                let broadband = broadband
                let projected = directions.azimuth.indices.map { index in view.point(unitVector(index)) }
                let radius = pointRadius(projected.count)
                let outline = Path(ellipseIn: CGRect(x: view.center.x - view.radius, y: view.center.y - view.radius, width: 2 * view.radius, height: 2 * view.radius))
                context.stroke(outline, with: .color(.secondary.opacity(0.35)), lineWidth: 1)
                for latitude in stride(from: -60.0, through: 60, by: 30) {
                    let ring = Path { path in
                        for step in 0...72 {
                            let azimuth = Double(step) * 5 * .pi / 180, elevation = latitude * .pi / 180
                            let (point, _) = view.point(SIMD3(cos(elevation) * cos(azimuth), cos(elevation) * sin(azimuth), sin(elevation)))
                            step == 0 ? path.move(to: point) : path.addLine(to: point)
                        }
                    }
                    context.stroke(ring, with: .color(.secondary.opacity(latitude == 0 ? 0.3 : 0.12)), lineWidth: 0.75)
                }
                let order = projected.indices.sorted { projected[$0].1 < projected[$1].1 }
                func drawPoint(_ index: Int) {
                    let (point, depth) = projected[index]
                    let rect = CGRect(x: point.x - radius, y: point.y - radius, width: 2 * radius, height: 2 * radius)
                    let front = projected.count > 500 ? 0.55 : 1
                    context.fill(Path(ellipseIn: rect), with: .color(color(index, broadband: broadband).opacity(depth < 0 ? 0.25 : front)))
                }
                func drawPlane(front: Bool) {
                    let plane = directions.plane
                    guard plane.count > 1 else { return }
                    for (first, second) in zip(plane, plane.dropFirst()) where (projected[first].1 + projected[second].1 >= 0) == front {
                        let gap = acos(min(max((unitVector(first) * unitVector(second)).sum(), -1), 1)) * 180 / .pi
                        guard gap < 45 else { continue }
                        context.stroke(Path { $0.move(to: projected[first].0); $0.addLine(to: projected[second].0) },
                                       with: .color(.accentColor.opacity(front ? 1 : 0.35)), lineWidth: front ? 2.5 : 1.5)
                    }
                }
                order.filter { projected[$0].1 < 0 }.forEach(drawPoint)
                drawPlane(front: false)
                if let mesh = model.mesh, mesh.extent > 0, !mesh.faces.isEmpty {
                    drawMesh(mesh, view: view, context: context)
                } else if model.meshEar != nil {
                    drawHead(view: view, context: context)
                }
                order.filter { projected[$0].1 >= 0 }.forEach(drawPoint)
                drawPlane(front: true)
                if let selectedDirection, selectedDirection < projected.count {
                    let (point, _) = projected[selectedDirection]
                    context.stroke(Path(ellipseIn: CGRect(x: point.x - radius - 3, y: point.y - radius - 3, width: 2 * radius + 6, height: 2 * radius + 6)),
                                   with: .color(.primary), lineWidth: 1.5)
                }
                for (slot, index) in model.pinned.enumerated() where index < projected.count {
                    let (point, _) = projected[index]
                    let ring = CGRect(x: point.x - radius - 4, y: point.y - radius - 4, width: 2 * radius + 8, height: 2 * radius + 8)
                    context.stroke(Path(ellipseIn: ring), with: .color(Self.pinColors[slot % Self.pinColors.count]), lineWidth: 2.5)
                }
                if let hovered, hovered < projected.count {
                    let (point, _) = projected[hovered]
                    context.stroke(Path(ellipseIn: CGRect(x: point.x - radius - 2, y: point.y - radius - 2, width: 2 * radius + 4, height: 2 * radius + 4)),
                                   with: .color(.primary.opacity(0.7)), lineWidth: 1)
                }
                for (label, vector) in [("Front", SIMD3(1.12, 0, 0)), ("Left", SIMD3(0, 1.12, 0)), ("Up", SIMD3(0, 0, 1.12))] {
                    let (point, depth) = view.point(vector)
                    context.draw(Text(label).font(.caption2).foregroundStyle(.secondary.opacity(depth < 0 ? 0.4 : 1)), at: point)
                }
            }
            .contentShape(Rectangle())
            .onContinuousHover { phase in
                if case .active(let location) = phase { pointerInside = true; hovered = nearest(to: location, in: size) } else { pointerInside = false; hovered = nil }
            }
            .gesture(DragGesture(minimumDistance: 3)
                .onChanged { drag in
                    let start = dragStart ?? (cameraAzimuth, cameraElevation)
                    dragStart = start
                    cameraAzimuth = start.azimuth - drag.translation.width * 0.5
                    cameraElevation = min(max(start.elevation + drag.translation.height * 0.5, -89), 89)
                }
                .onEnded { _ in dragStart = nil })
            .simultaneousGesture(MagnifyGesture()
                .onChanged { value in
                    let start = zoomStart ?? zoom
                    zoomStart = start
                    zoom = min(max(start * value.magnification, 0.6), 3)
                }
                .onEnded { _ in zoomStart = nil })
            .simultaneousGesture(RotateGesture()
                .onChanged { value in
                    let start = turnStart ?? cameraAzimuth
                    turnStart = start
                    cameraAzimuth = start - value.rotation.degrees
                }
                .onEnded { _ in turnStart = nil })
            .onAppear {
                scrollMonitor = NSEvent.addLocalMonitorForEvents(matching: .scrollWheel) { event in
                    guard pointerInside else { return event }
                    if event.hasPreciseScrollingDeltas {
                        cameraAzimuth -= event.scrollingDeltaX * 0.4
                        cameraElevation = min(max(cameraElevation + event.scrollingDeltaY * 0.4, -89), 89)
                    } else {
                        zoom = min(max(zoom * pow(1.1, event.scrollingDeltaY), 0.6), 3)
                    }
                    return nil
                }
            }
            .onDisappear {
                if let scrollMonitor { NSEvent.removeMonitor(scrollMonitor) }
                scrollMonitor = nil
            }
            .simultaneousGesture(SpatialTapGesture().onEnded { tap in
                if let index = nearest(to: tap.location, in: size) { model.togglePin(index) }
            })
            .overlay(alignment: .bottom) {
                if let hovered, hovered < directions.azimuth.count {
                    Text("\(directions.title(hovered)) · \(level(hovered, broadband: broadband), format: .number.precision(.fractionLength(1))) dB")
                        .font(.caption.monospacedDigit())
                        .padding(.horizontal, 8).padding(.vertical, 4)
                        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 6))
                        .padding(8)
                }
            }
            .overlay(alignment: .top) {
                Text(highlightedX.map { HRTFHeatmap.label($0, frequency: directions.xLabel.hasPrefix("Frequency")) } ?? "Broadband")
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                    .padding(8)
            }
        }
        .help("Drag or scroll to rotate, pinch to zoom. Click a direction to compare its spectrum.")
        .accessibilityElement()
        .accessibilityLabel("\(directions.azimuth.count) directions around the head")
    }
}
