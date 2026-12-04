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
        if #available(macOS 27, *) { addTouchSelection() }
    }
    required init?(coder: NSCoder) { fatalError("Use init(frame:options:)") }

    private var touchSelectionRecognizers: [NSGestureRecognizer] = []

    @available(macOS 27, *)
    private func addTouchSelection() {
        let drag = NSPanGestureRecognizer(target: self, action: #selector(touchLasso(_:)))
        drag.maximumNumberOfTouches = 1
        drag.buttonMask = 0
        let tap = NSClickGestureRecognizer(target: self, action: #selector(touchTap(_:)))
        tap.buttonMask = 0
        for recognizer in [drag, tap] as [NSGestureRecognizer] {
            recognizer.allowedTouchTypes = .direct
            recognizer.delaysPrimaryMouseButtonEvents = true
            recognizer.isEnabled = false
            recognizer.delegate = self
            addGestureRecognizer(recognizer)
        }
        touchSelectionRecognizers = [drag, tap]
    }

    func updateTouchSelection() {
        let active = model?.tool == .selection && model?.touchSelection != nil
        for recognizer in touchSelectionRecognizers where recognizer.isEnabled != active {
            recognizer.isEnabled = active
            if !active { cancelSelection() }
        }
    }

    override func shouldBeginTouchGesture(_ recognizer: NSGestureRecognizer) -> Bool {
        guard touchSelectionRecognizers.contains(recognizer) else { return super.shouldBeginTouchGesture(recognizer) }
        return model?.busy == false && model?.tool == .selection && model?.touchSelection != nil
    }

    @objc private func touchLasso(_ recognizer: NSPanGestureRecognizer) {
        let point = recognizer.location(in: self)
        switch recognizer.state {
        case .began:
            guard let mode = model?.touchSelection else { return }
            beginSelection(mode, at: point)
        case .changed: extendSelection(to: point)
        case .ended: finishSelection(at: point)
        default: cancelSelection()
        }
    }

    @objc private func touchTap(_ recognizer: NSClickGestureRecognizer) {
        guard recognizer.state == .ended, let model, !model.busy else { return }
        toggleFace(at: recognizer.location(in: self), in: model)
    }

    private func beginSelection(_ mode: MeshEditorModel.SelectionMode, at point: CGPoint) {
        selectionMode = mode
        points = [point]
        lasso.lineDashPattern = mode == .subtract ? [6, 4] : nil
    }

    private func extendSelection(to point: CGPoint) {
        if let last = points.last, hypot(last.x-point.x, last.y-point.y) < 3 { return }
        points.append(point)
        let path = CGMutablePath(); path.addLines(between: points); path.closeSubpath()
        lasso.path = path
    }

    private func finishSelection(at point: CGPoint) {
        guard let model, let mode = selectionMode else { return cancelSelection() }
        if points.count >= 3 {
            model.selectPolygon(points, in: self, mode: mode)
        } else {
            toggleFace(at: point, in: model)
        }
        cancelSelection()
    }

    private func toggleFace(at point: CGPoint, in model: MeshEditorModel) {
        let hits = hitTest(point, options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
        if let face = hits.first?.faceIndex { model.toggleFace(face) }
    }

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
            beginSelection(mode, at: start)
            return
        }
        super.mouseDown(with: event)
    }

    override func mouseDragged(with event: NSEvent) {
        guard let model, !model.busy else { return }
        guard selectionMode != nil else { return super.mouseDragged(with: event) }
        extendSelection(to: convert(event.locationInWindow, from: nil))
    }

    override func mouseUp(with event: NSEvent) {
        guard let model, !model.busy else { return }
        let point = convert(event.locationInWindow, from: nil)
        if selectionMode != nil {
            finishSelection(at: point)
            return
        }
        if model.tool == .landmarks && hypot(start.x-point.x, start.y-point.y) < 4 {
            let hits = hitTest(point, options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
            if let hit = hits.first { model.pickLandmark(hit.worldCoordinates) }
        }
        super.mouseUp(with: event)
    }
}
