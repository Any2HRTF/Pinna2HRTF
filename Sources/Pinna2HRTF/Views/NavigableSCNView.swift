import AppKit
import SceneKit
import simd

extension NSColor {
    static func viewportBackground(darkMode: Bool) -> NSColor {
        NSColor(calibratedWhite: darkMode ? 0.12 : 0.93, alpha: 1)
    }
}

class NavigableSCNView: SCNView {
    var navigationEnabled: Bool { allowsCameraControl }
    var resetView: (() -> Void)?
    private(set) var navigationSpan = 1.0
    private var dragButton: Int?
    private var lastDragPoint = CGPoint.zero
    private let orientationView = CoordinateOrientationView(frame: NSRect(x: 12, y: 12, width: 100, height: 100))
    private var orientationTimer: Timer?
    private var axesNode: SCNNode?
    private var axesHalfLength: Float = 0
    var showsAxes = false { didSet { if showsAxes != oldValue { updateAxes() } } }
    var axesFrameName = "Head" { didSet { orientationView.setAccessibilityLabel("\(axesFrameName) coordinate orientation: X red, Y green, Z blue") } }

    override var scene: SCNScene? {
        didSet {
            guard scene !== oldValue else { return }
            axesNode?.removeFromParentNode()
            axesNode = nil
            updateAxes()
        }
    }

    override init(frame: NSRect = .zero, options: [String: Any]? = nil) {
        super.init(frame: frame, options: options)
        orientationView.isHidden = true
        orientationView.setAccessibilityElement(true)
        orientationView.setAccessibilityRole(.image)
        orientationView.setAccessibilityLabel("\(axesFrameName) coordinate orientation: X red, Y green, Z blue")
        addSubview(orientationView)
        if #available(macOS 27, *) { addTouchNavigation() }
    }
    required init?(coder: NSCoder) { fatalError("Use init(frame:options:)") }

    static var hasTouchDisplay: Bool {
        guard #available(macOS 27, *) else { return false }
        return NSScreen.screens.contains { $0.touchCapabilities.contains(.multiTouch) }
    }

    private var touchMagnification: CGFloat = 0
    private var touchTranslation = CGPoint.zero

    @available(macOS 27, *)
    private func addTouchNavigation() {
        let pinch = NSMagnificationGestureRecognizer(target: self, action: #selector(touchZoom(_:)))
        let pan = NSPanGestureRecognizer(target: self, action: #selector(touchPan(_:)))
        pan.minimumNumberOfTouches = 2
        pan.buttonMask = 0
        for recognizer in [pinch, pan] as [NSGestureRecognizer] {
            recognizer.allowedTouchTypes = .direct
            recognizer.delegate = self
            addGestureRecognizer(recognizer)
        }
    }

    @objc private func touchZoom(_ recognizer: NSMagnificationGestureRecognizer) {
        if recognizer.state == .began { touchMagnification = 0; navigationWillBegin() }
        guard recognizer.state == .began || recognizer.state == .changed else { return }
        zoomCamera(by: Double(recognizer.magnification - touchMagnification))
        touchMagnification = recognizer.magnification
    }

    @objc private func touchPan(_ recognizer: NSPanGestureRecognizer) {
        if recognizer.state == .began { touchTranslation = .zero; navigationWillBegin() }
        guard recognizer.state == .began || recognizer.state == .changed else { return }
        let translation = recognizer.translation(in: self)
        panCamera(x: -Float(translation.x - touchTranslation.x), y: Float(translation.y - touchTranslation.y))
        touchTranslation = translation
    }

    func shouldBeginTouchGesture(_ recognizer: NSGestureRecognizer) -> Bool { navigationEnabled }

    deinit { orientationTimer?.invalidate() }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        updateOrientationTimer()
    }

    override func layout() {
        super.layout()
        orientationView.frame.origin = CGPoint(x: 12, y: bounds.height - orientationView.frame.height - 12)
    }

    func updateAxes() {
        orientationView.isHidden = !showsAxes
        updateOrientationTimer()
        guard let scene else { return }
        guard showsAxes else {
            axesNode?.isHidden = true
            return
        }
        let halfLength = max(sceneExtent(scene) * 1.15, Float(navigationSpan) * 0.5)
        if let axesNode, abs(halfLength - axesHalfLength) <= axesHalfLength * 0.05 {
            axesNode.isHidden = false
            return
        }
        axesNode?.removeFromParentNode()
        let axes = CoordinateSystem.axes(halfLength: halfLength)
        scene.rootNode.addChildNode(axes)
        axesNode = axes
        axesHalfLength = halfLength
        needsDisplay = true
    }

    private func sceneExtent(_ scene: SCNScene) -> Float {
        var extent: Float = 0
        for node in scene.rootNode.childNodes where node !== axesNode {
            let (low, high) = node.boundingBox
            guard low.x < high.x || low.y < high.y || low.z < high.z else { continue }
            for corner in [low, high] {
                let point = node.convertPosition(corner, to: nil)
                extent = max(extent, abs(Float(point.x)), abs(Float(point.y)), abs(Float(point.z)))
            }
        }
        return extent
    }

    private func updateOrientationTimer() {
        guard showsAxes, window != nil else {
            orientationTimer?.invalidate()
            orientationTimer = nil
            return
        }
        guard orientationTimer == nil else { return }
        let timer = Timer(timeInterval: 1.0 / 30, repeats: true) { [weak self] _ in
            guard let self, let camera = self.pointOfView else { return }
            self.orientationView.cameraOrientation = camera.presentation.simdWorldOrientation
        }
        RunLoop.main.add(timer, forMode: .common)
        orientationTimer = timer
    }

    func configureNavigation(camera: SCNNode?, target: SCNVector3? = nil, span: Double? = nil) {
        pointOfView = camera
        guard let camera else { return }
        let aim = camera.constraints?.compactMap { $0 as? SCNLookAtConstraint }.first
        let target = target ?? aim?.target?.worldPosition
            ?? scene?.rootNode.childNode(withName: "cameraTarget", recursively: false)?.worldPosition ?? SCNVector3Zero
        camera.constraints = nil
        camera.look(at: target, up: SCNVector3(0,0,1), localFront: SCNVector3(0,0,-1))
        let controller = defaultCameraController
        controller.stopInertia()
        controller.pointOfView = camera
        controller.target = target
        controller.worldUp = SCNVector3(0,0,1)
        controller.interactionMode = .orbitTurntable
        navigationSpan = span ?? max(Double(simd_distance(camera.simdWorldPosition,
            SIMD3(Float(target.x), Float(target.y), Float(target.z)))) / 1.4, 0.001)
        updateAxes()
    }

    func navigationWillBegin() {}

    override var acceptsFirstResponder: Bool { true }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        super.mouseDown(with: event)
    }

    override func rightMouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        beginCameraDrag(event)
    }
    override func otherMouseDown(with event: NSEvent) {
        if event.buttonNumber == 2 { beginCameraDrag(event) } else { super.otherMouseDown(with: event) }
    }
    override func rightMouseDragged(with event: NSEvent) { dragCamera(event) }
    override func otherMouseDragged(with event: NSEvent) {
        if event.buttonNumber == 2 { dragCamera(event) } else { super.otherMouseDragged(with: event) }
    }
    override func rightMouseUp(with event: NSEvent) { dragButton = nil }
    override func otherMouseUp(with event: NSEvent) {
        if event.buttonNumber == 2 { dragButton = nil } else { super.otherMouseUp(with: event) }
    }

    private func beginCameraDrag(_ event: NSEvent) {
        guard navigationEnabled else { return }
        navigationWillBegin()
        dragButton = event.buttonNumber
        lastDragPoint = convert(event.locationInWindow, from: nil)
    }

    private func dragCamera(_ event: NSEvent) {
        guard navigationEnabled, dragButton == event.buttonNumber else { return }
        let point = convert(event.locationInWindow, from: nil)
        let x = Float(point.x - lastDragPoint.x), y = Float(lastDragPoint.y - point.y)
        lastDragPoint = point
        if event.buttonNumber == 2 || event.modifierFlags.contains(.shift) {
            panCamera(x: -x, y: -y)
        } else {
            orbitCamera(x: -x * 0.5, y: -y * 0.5)
        }
    }

    override func scrollWheel(with event: NSEvent) {
        guard navigationEnabled else { return }
        navigationWillBegin()
        if event.modifierFlags.contains(.command) {
            zoomCamera(by: Double(event.scrollingDeltaY) * (event.hasPreciseScrollingDeltas ? 0.01 : 0.08))
        } else if event.hasPreciseScrollingDeltas {
            if event.modifierFlags.contains(.option) {
                orbitCamera(x: -Float(event.scrollingDeltaX) * 0.5, y: -Float(event.scrollingDeltaY) * 0.5)
            } else {
                panCamera(x: Float(event.scrollingDeltaX), y: Float(event.scrollingDeltaY))
            }
            needsDisplay = true
        } else {
            zoomCamera(by: Double(event.scrollingDeltaY) * 0.08)
        }
    }

    override func magnify(with event: NSEvent) {
        guard navigationEnabled else { return }
        navigationWillBegin()
        zoomCamera(by: Double(event.magnification))
    }

    override func smartMagnify(with event: NSEvent) {
        guard navigationEnabled, let resetView else { return super.smartMagnify(with: event) }
        navigationWillBegin()
        resetView()
    }

    override func keyDown(with event: NSEvent) {
        let modifiers = event.modifierFlags.intersection([.command, .option, .control, .shift])
        guard navigationEnabled, !modifiers.contains(.command), !modifiers.contains(.control) else {
            return super.keyDown(with: event)
        }
        let step: Float = 20
        let panning = modifiers.contains(.shift)
        let movement: (x: Float, y: Float)?
        switch event.specialKey {
        case .leftArrow?: movement = (-step, 0)
        case .rightArrow?: movement = (step, 0)
        case .upArrow?: movement = (0, step)
        case .downArrow?: movement = (0, -step)
        default: movement = nil
        }
        if let movement {
            navigationWillBegin()
            if panning {
                panCamera(x: -movement.x, y: movement.y)
            } else {
                orbitCamera(x: -movement.x * 0.5, y: movement.y * 0.5)
            }
            return
        }
        switch event.charactersIgnoringModifiers {
        case "+", "=":
            navigationWillBegin()
            zoomCamera(by: 0.2)
        case "-", "_":
            navigationWillBegin()
            zoomCamera(by: -0.2)
        default:
            super.keyDown(with: event)
        }
    }

    func orbitCamera(x: Float, y: Float) {
        guard navigationEnabled else { return }
        defaultCameraController.rotateBy(x: x, y: y)
        needsDisplay = true
    }

    func panCamera(x: Float, y: Float) {
        guard navigationEnabled, let camera = pointOfView, bounds.height > 0 else { return }
        let controller = defaultCameraController
        let target = controller.target
        let position = camera.simdWorldPosition
        let distance = simd_length(position - SIMD3(Float(target.x), Float(target.y), Float(target.z)))
        let scale = distance * 2 * tan(Float(camera.camera?.fieldOfView ?? 38) * .pi / 360) / Float(bounds.height)
        controller.translateInCameraSpaceBy(x: -x * scale, y: y * scale, z: 0)
        let shift = camera.simdWorldPosition - position
        controller.target = SCNVector3(SIMD3(Float(target.x), Float(target.y), Float(target.z)) + shift)
        needsDisplay = true
    }

    func zoomCamera(by amount: Double) {
        guard navigationEnabled, let camera = pointOfView, amount.isFinite else { return }
        let target = defaultCameraController.target
        let distance = simd_length(camera.simdWorldPosition - SIMD3(Float(target.x), Float(target.y), Float(target.z)))
        let next = min(Float(navigationSpan * 100), max(Float(navigationSpan * 0.01), distance * Float(exp(-min(2, max(-2, amount))))))
        defaultCameraController.dolly(toTarget: next - distance)
        needsDisplay = true
    }
}

extension NavigableSCNView: NSGestureRecognizerDelegate {
    func gestureRecognizer(_ gestureRecognizer: NSGestureRecognizer, shouldAttemptToRecognizeWith event: NSEvent) -> Bool {
        event.type == .directTouch
    }

    func gestureRecognizer(_ gestureRecognizer: NSGestureRecognizer, shouldReceive touch: NSTouch) -> Bool {
        touch.type == .direct
    }

    func gestureRecognizerShouldBegin(_ gestureRecognizer: NSGestureRecognizer) -> Bool {
        shouldBeginTouchGesture(gestureRecognizer)
    }

    func gestureRecognizer(_ gestureRecognizer: NSGestureRecognizer, shouldRecognizeSimultaneouslyWith otherGestureRecognizer: NSGestureRecognizer) -> Bool {
        true
    }
}
