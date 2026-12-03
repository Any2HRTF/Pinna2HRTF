import AppKit
import SceneKit
import simd

final class EditorSCNView: NavigableSCNView {
    weak var model: MeshEditorModel?
    var lastCameraRevision = -1
    private var start: CGPoint = .zero
    private var points: [CGPoint] = []
    private var selectionMode: MeshEditorModel.SelectionMode?
    private let lasso = CAShapeLayer()

    override init(frame: NSRect = .zero, options: [String: Any]? = nil) {
        super.init(frame: frame, options: options)
        wantsLayer = true
        lasso.strokeColor = NSColor.systemRed.cgColor
        lasso.fillColor = NSColor.systemRed.withAlphaComponent(0.12).cgColor
        lasso.lineWidth = 2
        lasso.zPosition = 100
        layer?.addSublayer(lasso)
    }
    required init?(coder: NSCoder) { fatalError("Use init(frame:options:)") }

    override var navigationEnabled: Bool { model != nil && model?.busy == false }
    override func navigationWillBegin() { cancelSelection() }

    private func cancelSelection() {
        selectionMode = nil
        points.removeAll()
        lasso.path = nil
    }

    private static func selectionMode(for event: NSEvent) -> MeshEditorModel.SelectionMode? {
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        guard modifiers.contains(.option), !modifiers.contains(.control) else { return nil }
        if modifiers.contains(.command) { return .subtract }
        return modifiers.contains(.shift) ? .add : .replace
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        guard let model, !model.busy else { return }
        start = convert(event.locationInWindow, from: nil)
        if model.tool == .selection, let mode = Self.selectionMode(for: event) {
            selectionMode = mode
            points = [start]
            lasso.lineDashPattern = mode == .subtract ? [6, 4] : nil
            return
        }
        super.mouseDown(with: event)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let model, !model.busy else { return }
        guard selectionMode != nil else { return super.mouseDragged(with: event) }
        let point = convert(event.locationInWindow, from: nil)
        if let last = points.last, hypot(last.x-point.x, last.y-point.y) < 3 { return }
        points.append(point)
        let path = CGMutablePath(); path.addLines(between: points); path.closeSubpath()
        lasso.path = path
    }

    override func mouseUp(with event: NSEvent) {
        guard let model, !model.busy else { return }
        let point = convert(event.locationInWindow, from: nil)
        if let mode = selectionMode {
            if points.count >= 3 {
                model.selectPolygon(points, in: self, mode: mode)
            } else {
                let hits = hitTest(point, options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
                if let face = hits.first?.faceIndex { model.toggleFace(face) }
            }
            cancelSelection()
            return
        }
        if model.tool == .landmarks && hypot(start.x-point.x, start.y-point.y) < 4 {
            let hits = hitTest(point, options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
            if let hit = hits.first { model.pickLandmark(hit.worldCoordinates) }
        }
        super.mouseUp(with: event)
    }
}
