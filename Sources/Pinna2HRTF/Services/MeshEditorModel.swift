import Foundation
import SceneKit
import AppKit
import simd

@MainActor
final class MeshEditorModel: EditorDocument {
    enum Tool: String, CaseIterable, Identifiable {
        case landmarks = "Landmarks", selection = "Select Faces", plane = "Cutting Plane"
        var id: String { rawValue }
    }
    enum SelectionMode { case replace, add, subtract }
    let request: MeshEditorRequest
    let undoManager = EditorUndoManager()
    private let saved: (MeshEditorRequest) -> Void
    private let confirmSave: (MeshEditorRequest) async throws -> Bool
    let scene = SCNScene()
    let workspace = URL(fileURLWithPath: "/private/tmp/pinna-mesh-editor-\(UUID().uuidString)")
    @Published var tool: Tool
    @Published var touchSelection: SelectionMode?
    @Published var busy = false { didSet { undoManager.isSuspended = busy } }
    @Published private(set) var isSaving = false
    @Published var error: String?
    @Published var selectedFaces = Set<Int>()
    @Published var throughSelection = false
    @Published private(set) var landmarks: [SCNVector3] = []
    @Published private(set) var landmarkSlot = 0
    @Published var showCoordinateSystem = true { didSet { alignmentPlaneNode?.isHidden = !showCoordinateSystem } }
    @Published var planeNormalX = 0.0
    @Published var planeNormalY = 1.0
    @Published var planeNormalZ = 0.0
    @Published var planeOffset = 0.0
    @Published var flipPlane = false
    @Published var fitPlanePreview = true
    @Published var planePreviewWidth = 40.0
    @Published var planePreviewHeight = 40.0
    @Published var revision = 0
    private(set) var cameraRevision = 0
    private var versions: [URL] = []
    private var operations: [[String: Any]] = []
    private var currentVersion = 0
    private var versionCounter = 0
    private var originalSHA256 = ""
    private var alignmentPreview: [String: Any]?
    private(set) var vertices: [Float] = []
    private(set) var faces: [UInt32] = []
    private var vertexData = Data(), normalData = Data()
    private var boundsMin = SIMD3<Float>(repeating: -1), boundsMax = SIMD3<Float>(repeating: 1)
    private var alignmentPlaneNode: SCNNode?
    private var meshNode: SCNNode?
    private var meshEdgesNode: SCNNode?
    private var selectionNode: SCNNode?
    private var planeNode: SCNNode?
    private var cameraNode: SCNNode?
    private var targetNode: SCNNode?
    private var markerNodes: [SCNNode] = []

    init(request: MeshEditorRequest, saved: @escaping (MeshEditorRequest) -> Void,
         confirmSave: @escaping (MeshEditorRequest) async throws -> Bool) {
        self.request = request
        self.saved = saved
        self.confirmSave = confirmSave
        self.tool = request.isAlignment ? .landmarks : .selection
    }
    deinit { try? FileManager.default.removeItem(at: workspace) }

    var tools: [Tool] { request.isAlignment ? [.landmarks] : [.selection, .plane] }
    var hasAlignment: Bool { operations.prefix(currentVersion).contains { $0["action"] as? String == "align" } }
    private var hasSaveableMesh: Bool { !busy && !versions.isEmpty && (!request.isAlignment || hasAlignment) }
    var canSaveDocument: Bool { hasSaveableMesh && selectedFaces.isEmpty && tool != .plane }
    var saveBlockedReason: String? {
        guard hasSaveableMesh else { return nil }
        if tool == .plane { return "Apply the cut or switch to Select Faces to save" }
        return selectedFaces.isEmpty ? nil : "Delete or clear the selection to save"
    }
    var hasUnsavedChanges: Bool { currentVersion > 0 || !landmarks.isEmpty }
    var faceCount: Int { faces.count / 3 }
    var span: Double { max(Double(simd_length(boundsMax - boundsMin)), 1) }
    var center: SIMD3<Float> { (boundsMin + boundsMax) / 2 }
    var normal: SIMD3<Float>? {
        let vector = SIMD3<Float>(Float(planeNormalX), Float(planeNormalY), Float(planeNormalZ))
        guard vector.x.isFinite, vector.y.isFinite, vector.z.isFinite else { return nil }
        guard simd_length(vector) > 0.000001 else { return nil }
        return simd_normalize(vector) * (flipPlane ? -1 : 1)
    }
    var planeOrigin: SIMD3<Float> {
        let direction = (normal ?? SIMD3<Float>(0,1,0)) * (flipPlane ? -1 : 1)
        return center + direction * Float(planeOffset)
    }

    var fittedPlanePreview: CuttingPlanePreview? {
        guard planeOffset.isFinite, let normal else { return nil }
        return CuttingPlanePreview.fit(vertices: vertices, faces: faces, origin: planeOrigin,
                                       normal: normal * (flipPlane ? -1 : 1))
    }

    var validPlanePreviewSize: Bool {
        planePreviewWidth.isFinite && planePreviewHeight.isFinite && planePreviewWidth > 0 && planePreviewHeight > 0
    }

    func invertSelection() {
        guard !busy else { return }
        selectedFaces = Set(0..<(faces.count / 3)).subtracting(selectedFaces)
        refreshOverlays()
    }

    func updatePlanePreviewSizing() {
        if !fitPlanePreview, let fitted = fittedPlanePreview {
            planePreviewWidth = Double(fitted.width)
            planePreviewHeight = Double(fitted.height)
        }
        refreshOverlays()
    }

    private let worker = LockedValue<CLIWorker?>(nil)

    private func send(_ command: [String: Any]) async throws -> [String: Any] {
        let input = try JSONSerialization.data(withJSONObject: command)
        let worker = worker
        let response = try await Task.detached(priority: .userInitiated) {
            if worker.value?.isRunning != true {
                guard let pythonURL = ProjectConfigDocument.pythonURL else {
                    throw ProjectValidation.Failure(message: "The bundled Python runtime is unavailable.")
                }
                worker.value = try CLIWorker(pythonURL: pythonURL, workingDirectory: Defaults.pipelineRoot, command: "mesh-worker", timeout: 600)
            }
            guard let running = worker.value else { throw CancellationError() }
            return try running.execute(input)
        }.value
        guard let result = try JSONSerialization.jsonObject(with: response) as? [String: Any] else {
            throw ProjectValidation.Failure(message: "The mesh editor returned unreadable data.")
        }
        if let message = result["error"] as? String {
            throw ProjectConfigDocument.CommandFailure(operation: "Mesh editing", detail: message, reason: message)
        }
        return result
    }

    func open() async {
        guard versions.isEmpty, !busy else { return }
        busy = true
        defer { busy = false }
        do {
            try FileManager.default.createDirectory(at: workspace, withIntermediateDirectories: true)
            let first = workspace.appendingPathComponent("mesh-0.ply")
            let result = try await send(["action": "open", "source": request.source.path,
                "original_source": request.originalSource.path, "output": first.path,
                "frame": workspace.appendingPathComponent("frame").path])
            originalSHA256 = result["source_sha256"] as? String ?? ""
            versions = [first]
            try install(result)
            refreshOverlays()
        } catch { self.error = error.localizedDescription }
    }

    func edit(_ action: String, actionName: String, arguments: [String: Any] = [:]) async {
        guard !busy, !versions.isEmpty else { return }
        busy = true
        error = nil
        defer { busy = false }
        do {
            versionCounter += 1
            let next = workspace.appendingPathComponent("mesh-\(versionCounter).ply")
            var command = arguments
            command["action"] = action
            command["source"] = versions[currentVersion].path
            command["output"] = next.path
            command["frame"] = workspace.appendingPathComponent("frame").path
            let result = try await send(command)
            try install(result)
            let discarded = versions.dropFirst(currentVersion + 1)
            versions = Array(versions.prefix(currentVersion + 1)) + [next]
            if !discarded.isEmpty {
                DispatchQueue.global(qos: .utility).async {
                    for url in discarded { try? FileManager.default.removeItem(at: url) }
                }
            }
            var operation = arguments
            operation["action"] = action
            for key in ["transform", "alignment_method", "landmark_labels", "aligned_points"] {
                if let value = result[key] { operation[key] = value }
            }
            operations = Array(operations.prefix(currentVersion)) + [operation]
            registerVersionChange(restoring: currentVersion, actionName: actionName)
            currentVersion += 1
            selectedFaces.removeAll()
            if action == "align" {
                alignmentPreview = result["alignment_preview"] as? [String: Any]
                refreshMarkers()
                resetCamera()
            }
            if action == "cut" { tool = .selection; planeOffset = 0 }
            refreshOverlays()
            revision += 1
        } catch { self.error = error.localizedDescription }
    }

    private func registerVersionChange(restoring version: Int, actionName: String) {
        undoManager.registerUndo(withTarget: self) { model in
            model.registerVersionChange(restoring: model.currentVersion, actionName: actionName)
            model.busy = true
            Task { await model.showVersion(version) }
        }
        undoManager.setActionName(actionName)
    }

    private func showVersion(_ index: Int) async {
        busy = true
        error = nil
        defer { busy = false }
        guard versions.indices.contains(index) else { return }
        do {
            let result = try await send(["action": "inspect", "source": versions[index].path,
                                             "frame": workspace.appendingPathComponent("frame").path])
            try install(result)
            currentVersion = index
            selectedFaces.removeAll()
            refreshMarkers()
            tool = request.isAlignment ? .landmarks : .selection
            refreshOverlays()
            revision += 1
        } catch { self.error = error.localizedDescription }
    }

    func saveDocument() async -> Bool {
        guard canSaveDocument else { return false }
        busy = true
        isSaving = true
        error = nil
        defer { busy = false; isSaving = false }
        do {
            var command: [String: Any] = ["action": "save", "kind": request.isAlignment ? "alignment" : "ear",
                "source": versions[currentVersion].path, "original_source": request.originalSource.path,
                "original_sha256": originalSHA256, "destination": request.destination.path,
                "operations": Array(operations.prefix(currentVersion))]
            if request.isAlignment, let alignmentPreview { command["alignment_preview"] = alignmentPreview }
            if let side = request.side { command["side"] = side.rawValue }
            if let report = request.preparedReport, let generation = request.preparedGeneration, request.side != nil {
                command["prepared_report"] = report.path
                command["prepared_generation"] = generation
            }
            if !request.isAlignment {
                _ = try await send(command.merging(["destination": workspace.appendingPathComponent("saved-ear.stl").path]) { $1 })
            }
            guard try await confirmSave(request) else { return false }
            _ = try await send(command)
            saved(request)
            return true
        } catch { self.error = (error as? ProjectConfigDocument.CommandFailure)?.reason ?? error.localizedDescription; return false }
    }

    private func install(_ result: [String: Any]) throws {
        guard let v = result["vertices"] as? String, let n = result["normals"] as? String,
              let f = result["faces"] as? String, let bounds = result["bounds"] as? [[Double]], bounds.count == 2 else {
            throw ProjectValidation.Failure(message: "The mesh frame is incomplete.")
        }
        let newVertices = try Data(contentsOf: URL(fileURLWithPath: v))
        let newNormals = try Data(contentsOf: URL(fileURLWithPath: n))
        let newFaces = try Data(contentsOf: URL(fileURLWithPath: f))
        guard newVertices.count % 12 == 0, newNormals.count == newVertices.count, newFaces.count % 12 == 0 else {
            throw ProjectValidation.Failure(message: "Invalid mesh buffers.")
        }
        vertexData = newVertices; normalData = newNormals
        vertices = vertexData.withUnsafeBytes { Array($0.bindMemory(to: Float.self)) }
        faces = newFaces.withUnsafeBytes { Array($0.bindMemory(to: UInt32.self)) }
        boundsMin = SIMD3<Float>(Float(bounds[0][0]), Float(bounds[0][1]), Float(bounds[0][2]))
        boundsMax = SIMD3<Float>(Float(bounds[1][0]), Float(bounds[1][1]), Float(bounds[1][2]))
        meshNode?.removeFromParentNode()
        meshEdgesNode?.removeFromParentNode()
        let geometry = geometry(indices: newFaces)
        let material = SCNMaterial()
        material.diffuse.contents = NSColor(calibratedRed: 0.81, green: 0.77, blue: 0.72, alpha: 1)
        material.roughness.contents = 0.8
        material.isDoubleSided = true
        geometry.materials = [material]
        let node = SCNNode(geometry: geometry)
        node.categoryBitMask = 1
        scene.rootNode.addChildNode(node)
        meshNode = node
        if !request.isAlignment {
            let edges = self.geometry(indices: newFaces)
            let edgeMaterial = SCNMaterial()
            edgeMaterial.diffuse.contents = NSColor(calibratedRed: 0.015, green: 0.025, blue: 0.04, alpha: 1)
            edgeMaterial.lightingModel = .constant
            edgeMaterial.fillMode = .lines
            edgeMaterial.cullMode = .back
            edgeMaterial.isDoubleSided = false
            edgeMaterial.readsFromDepthBuffer = false
            edgeMaterial.writesToDepthBuffer = false
            edges.materials = [edgeMaterial]
            let edgeNode = SCNNode(geometry: edges)
            edgeNode.renderingOrder = 20
            edgeNode.categoryBitMask = 2
            edgeNode.castsShadow = false
            scene.rootNode.addChildNode(edgeNode)
            meshEdgesNode = edgeNode
        }
        if cameraNode == nil { configureCamera() }
        selectedFaces.removeAll()
    }

    private func geometry(indices: Data) -> SCNGeometry {
        let vertex = SCNGeometrySource(data: vertexData, semantic: .vertex, vectorCount: vertices.count / 3,
                                      usesFloatComponents: true, componentsPerVector: 3, bytesPerComponent: 4, dataOffset: 0, dataStride: 12)
        let normal = SCNGeometrySource(data: normalData, semantic: .normal, vectorCount: vertices.count / 3,
                                      usesFloatComponents: true, componentsPerVector: 3, bytesPerComponent: 4, dataOffset: 0, dataStride: 12)
        let element = SCNGeometryElement(data: indices, primitiveType: .triangles, primitiveCount: indices.count / 12, bytesPerIndex: 4)
        return SCNGeometry(sources: [vertex, normal], elements: [element])
    }

    func closeDocument() {
        worker.value?.cancel()
        try? FileManager.default.removeItem(at: workspace)
    }

    private func configureCamera() {
        let target = SCNNode(); target.simdPosition = center
        scene.rootNode.addChildNode(target); targetNode = target
        cameraNode = SCNNode.camera(in: scene, zFar: max(span * 30, 10000), zNear: 0.05)
        resetCamera()
    }

    func resetCamera() {
        setCameraView(request.isAlignment ? .front : CameraView(side: request.side))
    }

    func setCameraView(_ view: CameraView) {
        cameraRevision += 1
        targetNode?.simdPosition = center
        if let cameraNode { view.aim(cameraNode, at: center, distance: Float(span * 1.4)) }
        revision += 1
    }
    var pointOfView: SCNNode? { cameraNode }

    static let landmarkNames = ["Left orbital rim", "Right orbital rim", "Left ear canal", "Right ear canal", "Nose tip"]
    static let landmarkInstructions = [
        "Click the lowest point on the lower orbital rim (the bone just below the left eye).",
        "Click the lowest point on the lower orbital rim (the bone just below the right eye).",
        "Click the entrance to the left ear canal.",
        "Click the entrance to the right ear canal.",
        "Click the tip of the nose (its most forward point)."
    ]

    func selectLandmark(_ index: Int) async {
        guard !busy, !versions.isEmpty, Self.landmarkNames.indices.contains(index), index <= landmarks.count else { return }
        if hasAlignment {
            await showVersion(0)
            guard !hasAlignment else { return }
            undoManager.removeAllActions()
            resetCamera()
        }
        landmarkSlot = index
        error = nil
    }

    static let landmarkColors: [NSColor] = [.systemRed, .systemOrange, .systemBlue, .systemGreen, .systemPurple]
    static let landmarkImages: [NSImage?] = ["left_orbitale", "right_orbitale", "left_ear_canal_entrance", "right_ear_canal_entrance", "nose_tip"].map {
        NSImage(contentsOf: Defaults.pipelineRoot.appendingPathComponent("AlignmentLandmarks/\($0).png"))
    }

    func pickLandmark(_ point: SCNVector3) {
        guard !busy, !hasAlignment, !versions.isEmpty, tool == .landmarks else { return }
        if landmarkSlot < landmarks.count { landmarks[landmarkSlot] = point }
        else { landmarks.append(point) }
        if landmarks.count < Self.landmarkNames.count { landmarkSlot = landmarks.count }
        refreshMarkers()
        if landmarks.count == Self.landmarkNames.count {
            let points = landmarks.map { [Double($0.x), Double($0.y), Double($0.z)] }
            Task {
                guard !hasAlignment, landmarks.map({ [Double($0.x), Double($0.y), Double($0.z)] }) == points else { return }
                await edit("align", actionName: "Alignment", arguments: ["points": points])
            }
        }
    }

    func restartLandmarks() async {
        guard !busy, !versions.isEmpty else { return }
        if currentVersion > 0 { await showVersion(0) }
        guard currentVersion == 0 else { return }
        landmarks.removeAll()
        landmarkSlot = 0
        error = nil
        undoManager.removeAllActions()
        refreshMarkers()
    }
    private func refreshMarkers() {
        markerNodes.forEach { $0.removeFromParentNode() }; markerNodes.removeAll()
        let colors = Self.landmarkColors
        alignmentPlaneNode?.removeFromParentNode()
        alignmentPlaneNode = nil
        var points = landmarks
        if hasAlignment, let aligned = operations[currentVersion - 1]["aligned_points"] as? [[Double]] {
            points = aligned.map { SCNVector3(Float($0[0]), Float($0[1]), Float($0[2])) }
            let size = CGFloat(span * 1.3)
            let plane = SCNPlane(width: size, height: size)
            let material = SCNMaterial()
            material.diffuse.contents = NSColor.lightGray.withAlphaComponent(0.17)
            material.lightingModel = .constant
            material.isDoubleSided = true
            material.writesToDepthBuffer = false
            plane.materials = [material]
            let node = SCNNode(geometry: plane)
            node.categoryBitMask = 16
            node.castsShadow = false
            node.renderingOrder = 10
            node.isHidden = !showCoordinateSystem
            scene.rootNode.addChildNode(node)
            alignmentPlaneNode = node
        }
        for (index, point) in points.enumerated() {
            let sphere = SCNSphere(radius: CGFloat(span * 0.006))
            sphere.firstMaterial?.diffuse.contents = colors[index]
            sphere.firstMaterial?.lightingModel = .constant
            let node = SCNNode(geometry: sphere); node.position = point; node.categoryBitMask = 16
            scene.rootNode.addChildNode(node); markerNodes.append(node)
        }
    }

    func toggleFace(_ face: Int) {
        guard !busy, tool == .selection else { return }
        if selectedFaces.contains(face) { selectedFaces.remove(face) } else { selectedFaces.insert(face) }
        refreshOverlays()
    }

    func selectPolygon(_ points: [CGPoint], in view: SCNView, mode: SelectionMode) {
        guard !busy, tool == .selection, points.count >= 3 else { return }
        let path = CGMutablePath(); path.addLines(between: points); path.closeSubpath()
        let rectangle = path.boundingBox
        let occlusion = throughSelection ? nil : FaceOcclusion(vertices: (0..<(vertices.count / 3)).map(vertex), faces: faces, view: view, region: rectangle)
        var chosen = Set<Int>()
        for face in 0..<(faces.count / 3) {
            let p = (vertex(Int(faces[face*3])) + vertex(Int(faces[face*3+1])) + vertex(Int(faces[face*3+2]))) / 3
            let projected = view.projectPoint(SCNVector3(p))
            let point = CGPoint(x: CGFloat(projected.x), y: CGFloat(projected.y))
            guard projected.z >= 0, projected.z <= 1, rectangle.contains(point), path.contains(point) else { continue }
            let visibility = occlusion?.visibility(of: face, centroid: p, at: point) ?? .uncertain
            if visibility == .hidden { continue }
            if !throughSelection, visibility == .uncertain {
                let hits = view.hitTest(point, options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
                guard hits.first?.faceIndex == face else { continue }
            }
            chosen.insert(face)
        }
        switch mode {
        case .replace: selectedFaces = chosen
        case .add: selectedFaces.formUnion(chosen)
        case .subtract: selectedFaces.subtract(chosen)
        }
        refreshOverlays()
    }

    private func vertex(_ index: Int) -> SIMD3<Float> { SIMD3(vertices[index*3], vertices[index*3+1], vertices[index*3+2]) }

    func refreshOverlays() {
        selectionNode?.removeFromParentNode(); selectionNode = nil
        planeNode?.removeFromParentNode(); planeNode = nil
        var highlighted = selectedFaces
        if tool == .plane, planeOffset.isFinite, let normal {
            let origin = planeOrigin
            highlighted = Set((0..<(faces.count / 3)).filter { face in
                let p = (vertex(Int(faces[face*3])) + vertex(Int(faces[face*3+1])) + vertex(Int(faces[face*3+2]))) / 3
                return simd_dot(p - origin, normal) < 0
            })
            if let preview = fittedPlanePreview {
                let custom = !fitPlanePreview && validPlanePreviewSize
                let plane = SCNPlane(width: custom ? CGFloat(planePreviewWidth) : CGFloat(preview.width),
                                     height: custom ? CGFloat(planePreviewHeight) : CGFloat(preview.height))
                plane.firstMaterial?.diffuse.contents = NSColor.systemCyan.withAlphaComponent(0.18)
                plane.firstMaterial?.isDoubleSided = true
                plane.firstMaterial?.writesToDepthBuffer = false
                plane.firstMaterial?.lightingModel = .constant
                let node = SCNNode(geometry: plane); node.categoryBitMask = 8
                node.simdPosition = preview.center
                node.simdOrientation = preview.orientation
                scene.rootNode.addChildNode(node); planeNode = node
            }
        }
        if !highlighted.isEmpty {
            let selectedIndices: [UInt32] = highlighted.sorted().flatMap { face in Array(faces[face*3..<face*3+3]) }
            let data = selectedIndices.withUnsafeBytes { Data($0) }
            let selectedGeometry = geometry(indices: data)
            let material = SCNMaterial()
            material.diffuse.contents = NSColor.systemRed.withAlphaComponent(0.8)
            material.isDoubleSided = true; material.lightingModel = .constant
            material.writesToDepthBuffer = false
            selectedGeometry.materials = [material]
            selectedGeometry.shaderModifiers = [.geometry: "_geometry.position.xyz += _geometry.normal * 0.015;"]
            let node = SCNNode(geometry: selectedGeometry); node.renderingOrder = 10; node.categoryBitMask = 4
            scene.rootNode.addChildNode(node); selectionNode = node
        }
        revision += 1
    }
}
