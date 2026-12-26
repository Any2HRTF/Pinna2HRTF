import Foundation
import SceneKit
import ModelIO
import SceneKit.ModelIO
import AppKit

@MainActor
final class ViewerModel: ObservableObject {
    @Published var selectedPressure: URL?
    @Published var selectedHRTF: HRTFSelection?
    @Published var selectedMesh: URL?
    @Published var selectedArtifactKey: String?
    @Published var selectedImage: NSImage?
    @Published var selectedScene = SCNScene()
    var selectedCameraState: ViewerCameraState?
    @Published var microphonePlacementSide: EarSide?
    @Published var pendingMicrophonePosition: ManualMicrophonePosition?
    @Published var microphonePlacementError: String?
    @Published private var automaticMicrophoneProcesses: [String: Process] = [:]

    @Published var headPreviewMessage: String?
    var headPreviewTask: Task<Void, Never>?
    var headPreviewPendingKey: String?
    struct CachedHeadPreview {
        let key: String
        let shapeKey: String
        let earKeys: [String: String]
        var loaded: LoadedScene
        var camera: ViewerCameraState?
    }
    var headPreviewCache: [UUID: CachedHeadPreview] = [:]
    var meshLoadID = UUID()
    private var selectedCameraCenter = SCNVector3Zero
    private var selectedCameraScale: Double = 1
    private var viewerStateByProject: [UUID: ProjectViewerState]
    private var microphonePlacementSession = UUID()
    private var microphonePlacementMeshURL: URL?
    private var automaticMicrophonePositionsByMesh: [String: ManualMicrophonePosition] = [:]
    private var viewerSaveWork: DispatchWorkItem?
    private let viewerSaveQueue = DispatchQueue(label: "Pinna2HRTF.ViewerStateSave", qos: .utility)
    private nonisolated static let microphoneMarkerName = "pinna2hrtf-microphone-marker"

    weak var store: AppStore?

    init() {
        viewerStateByProject = Self.loadViewerStates()
    }

    var isPlacingMicrophone: Bool { microphonePlacementSide != nil }
    var isCalculatingAutomaticMicrophone: Bool { !automaticMicrophoneProcesses.isEmpty }

    private var selectedProjectID: UUID? { store?.library.selectedProjectID }
    private var selectedProject: ProjectRecord? { store?.library.selectedProject }
    private var selectedStatus: ProjectStatusSnapshot? { store?.status.latestStatus(for: selectedProjectID) }
    private func log(_ text: String, for projectID: UUID? = nil) { store?.activity.append(text, for: projectID) }

    func forget(_ projectID: UUID) {
        viewerStateByProject[projectID] = nil
    }

    func restoreViewer(artifacts: [Artifact]) {
        clearMicrophonePlacementSession()
        guard let project = selectedProject, let state = viewerStateByProject[project.id], let path = state.selectedArtifactPath else {
            resetViewer()
            return
        }
        let available = artifacts.filter { $0.url.path == path && $0.exists }
        if path == headPreviewURL?.path, !project.usesWholeHead { selectedArtifactKey = "head-model"; requestHeadPreview(); return }
        guard let artifact = available.first(where: { $0.id == state.selectedArtifactKey }) ?? available.first else { resetViewer(); return }
        openArtifact(artifact)
    }

    var isUpdatingHeadPreview: Bool { headPreviewPendingKey != nil }

    func cancelHeadPreview() {
        headPreviewTask?.cancel()
        headPreviewPendingKey = nil
        headPreviewMessage = nil
    }

    func resetViewer() {
        cancelHeadPreview()
        meshLoadID = UUID()
        selectedPressure = nil
        selectedHRTF = nil
        selectedMesh = nil
        selectedArtifactKey = nil
        selectedImage = nil
        selectedScene = SCNScene()
        selectedCameraState = nil
        selectedCameraCenter = SCNVector3Zero
        selectedCameraScale = 1
    }

    func openArtifact(_ artifact: Artifact) {
        defer { selectedArtifactKey = artifact.id; rememberSelectedArtifact(artifact.url) }
        if artifact.url == headPreviewURL { requestHeadPreview(); return }
        cancelHeadPreview()
        if artifact.isHRTF {
            clearMicrophonePlacementSession()
            resetViewer()
            selectedHRTF = HRTFSelection(source: artifact.url)
            selectedMesh = artifact.url
        } else if artifact.isPressure {
            clearMicrophonePlacementSession()
            resetViewer()
            selectedPressure = artifact.url
            selectedMesh = artifact.url
            rememberSelectedArtifact(artifact.url)
        } else if artifact.isMesh {
            openMesh(artifact.url)
        } else if artifact.isImage {
            openImage(artifact.url)
        } else {
            log("Could not open \(artifact.url.lastPathComponent).")
        }
    }

    func resetSelectedMeshView() {
        guard let projectID = selectedProjectID, let mesh = selectedMesh, selectedImage == nil else { return }
        viewerStateByProject[projectID]?.cameraByArtifact.removeValue(forKey: mesh.path)
        saveViewerStates()
        openMesh(mesh, resetCamera: true)
    }

    func openMesh(_ url: URL, resetCamera: Bool = false) {
        if url == headPreviewURL { requestHeadPreview(resetCamera: resetCamera); return }
        cancelHeadPreview()
        selectedPressure = nil
        selectedHRTF = nil
        guard FileManager.default.fileExists(atPath: url.path), ["stl", "ply"].contains(url.pathExtension.lowercased()) else {
            log("Could not open \(url.lastPathComponent).")
            return
        }
        let projectID = selectedProjectID
        let savedCamera = resetCamera ? nil : projectID.flatMap { viewerStateByProject[$0]?.cameraByArtifact[url.path] }
        let microphonePreview = selectedProject.map { MicrophonePreview(project: $0, status: selectedStatus, microphonePlacementMeshURL: microphonePlacementMeshURL, pendingMicrophonePosition: pendingMicrophonePosition, automaticMicrophonePositionsByMesh: automaticMicrophonePositionsByMesh) }
        let loadID = UUID()
        meshLoadID = loadID
        Task.detached(priority: .userInitiated) { [weak self] in
            let loaded = Self.loadScene(url: url, savedCamera: savedCamera, microphonePreview: microphonePreview)
            await self?.finishLoadingMesh(loaded, url: url, loadID: loadID, projectID: projectID, savedCamera: savedCamera, resetCamera: resetCamera)
        }
    }

    struct LoadedScene: @unchecked Sendable {
        let scene: SCNScene
        let center: SCNVector3
        let maximumDimension: CGFloat
        let cameraPosition: SCNVector3
    }

    func finishLoadingMesh(_ loaded: LoadedScene?, url: URL, loadID: UUID, projectID: UUID?,
                                   savedCamera: ViewerCameraState?, resetCamera: Bool) {
        guard let loaded else {
            log("Could not load \(url.lastPathComponent): no mesh objects found.")
            return
        }
        guard meshLoadID == loadID, selectedProjectID == projectID else { return }
        selectedMesh = url
        selectedImage = nil
        selectedScene = loaded.scene
        selectedCameraCenter = loaded.center
        selectedCameraScale = max(Double(loaded.maximumDimension), 1)
        let scale = selectedCameraScale
        let center = loaded.center
        let cameraPosition = loaded.cameraPosition
        selectedCameraState = savedCamera ?? ViewerCameraState(x: (Double(cameraPosition.x) - Double(center.x)) / scale, y: (Double(cameraPosition.y) - Double(center.y)) / scale, z: (Double(cameraPosition.z) - Double(center.z)) / scale)
        if resetCamera, let projectID {
            viewerStateByProject[projectID, default: ProjectViewerState(selectedArtifactPath: url.path)].cameraByArtifact[url.path] = selectedCameraState
        }
        rememberSelectedArtifact(url)
    }

    nonisolated static func loadScene(url: URL, savedCamera: ViewerCameraState?,
                                      microphonePreview: MicrophonePreview?, ears: [URL] = [], earNodes: [SCNNode] = []) -> LoadedScene? {
        let microphone = microphonePreview?.microphonePosition(for: url)
        let asset = MDLAsset(url: url)
        guard asset.count > 0 else { return nil }
        let scene = SCNScene()
        for index in 0..<asset.count {
            let object = asset.object(at: index)
            let node = SCNNode(mdlObject: object)
            node.categoryBitMask = 1
            node.geometry?.firstMaterial?.roughness.contents = 0.72
            scene.rootNode.addChildNode(node)
        }
        for ear in ears {
            let earAsset = MDLAsset(url: ear)
            for index in 0..<earAsset.count {
                let node = SCNNode(mdlObject: earAsset.object(at: index))
                node.categoryBitMask = 2
                node.name = "pinna-preview-ear-" + ear.deletingPathExtension().lastPathComponent
                node.geometry?.firstMaterial?.diffuse.contents = NSColor.systemOrange
                node.geometry?.firstMaterial?.roughness.contents = 0.72
                scene.rootNode.addChildNode(node)
            }
        }
        for node in earNodes { scene.rootNode.addChildNode(node) }
        let bounds = scene.rootNode.boundingBox
        let center = SCNVector3((bounds.min.x + bounds.max.x) / 2, (bounds.min.y + bounds.max.y) / 2, (bounds.min.z + bounds.max.z) / 2)
        let maximumDimension = max(bounds.max.x - bounds.min.x, bounds.max.y - bounds.min.y, bounds.max.z - bounds.min.z)
        if let microphone {
            let markerNode = microphoneMarkerNode()
            markerNode.position = microphone
            scene.rootNode.addChildNode(markerNode)
        }
        let distance = max(maximumDimension * 1.7, 1)
        let targetNode = SCNNode()
        targetNode.name = "cameraTarget"
        targetNode.position = savedCamera?.target.flatMap { $0.count == 3 ? SCNVector3($0[0], $0[1], $0[2]) : nil } ?? center
        scene.rootNode.addChildNode(targetNode)
        let cameraNode = SCNNode.camera(in: scene, zFar: 10_000)
        let frontDirection: CGFloat = url.path.lowercased().contains("left") ? 1 : -1
        let defaultPosition = ears.isEmpty ? SCNVector3(center.x, center.y + frontDirection * distance, center.z + maximumDimension * 0.12) : SCNVector3(center.x + distance, center.y - maximumDimension * 0.25, center.z + maximumDimension * 0.2)
        let cameraPosition: SCNVector3
        if let savedCamera {
            let scale = Double(maximumDimension)
            cameraPosition = SCNVector3(CGFloat(Double(center.x) + savedCamera.x * scale), CGFloat(Double(center.y) + savedCamera.y * scale), CGFloat(Double(center.z) + savedCamera.z * scale))
        } else {
            cameraPosition = defaultPosition
        }
        cameraNode.position = cameraPosition
        cameraNode.look(at: targetNode)
        if let q = savedCamera?.orientation, q.count == 4 {
            cameraNode.constraints = nil
            cameraNode.orientation = SCNQuaternion(q[0], q[1], q[2], q[3])
        }
        return LoadedScene(scene: scene, center: center, maximumDimension: maximumDimension, cameraPosition: cameraPosition)
    }

    func openImage(_ url: URL) {
        cancelHeadPreview()
        meshLoadID = UUID()
        selectedPressure = nil
        selectedHRTF = nil
        guard FileManager.default.fileExists(atPath: url.path), let image = NSImage(contentsOf: url) else {
            log("Could not open \(url.lastPathComponent).")
            return
        }
        selectedMesh = url
        selectedImage = image
        selectedScene = SCNScene()
        selectedCameraState = nil
        rememberSelectedArtifact(url)
    }

    func updateCameraPosition(_ position: SCNVector3, target: SCNVector3, orientation: SCNQuaternion) {
        guard let projectID = selectedProjectID, let selectedMesh, selectedMesh.isFileURL, ["stl", "ply"].contains(selectedMesh.pathExtension.lowercased()), selectedCameraScale > 0 else { return }
        let state = ViewerCameraState(target: [Double(target.x), Double(target.y), Double(target.z)], orientation: [Double(orientation.x), Double(orientation.y), Double(orientation.z), Double(orientation.w)], x: (Double(position.x) - Double(selectedCameraCenter.x)) / selectedCameraScale, y: (Double(position.y) - Double(selectedCameraCenter.y)) / selectedCameraScale, z: (Double(position.z) - Double(selectedCameraCenter.z)) / selectedCameraScale)
        guard state != selectedCameraState else { return }
        selectedCameraState = state
        viewerStateByProject[projectID, default: ProjectViewerState(selectedArtifactPath: selectedMesh.path)].cameraByArtifact[selectedMesh.path] = state
        if selectedMesh == headPreviewURL { headPreviewCache[projectID]?.camera = state }
        saveViewerStates()
    }

    private func rememberSelectedArtifact(_ url: URL) {
        guard let projectID = selectedProjectID else { return }
        viewerStateByProject[projectID, default: ProjectViewerState(selectedArtifactPath: nil)].selectedArtifactPath = url.path
        viewerStateByProject[projectID]?.selectedArtifactKey = selectedArtifactKey
        saveViewerStates()
    }

    func selectedArtifact(in artifacts: [Artifact]) -> Artifact? {
        guard let url = selectedMesh else { return nil }
        return artifacts.first { $0.id == selectedArtifactKey && $0.url == url } ?? artifacts.first { $0.url == url }
    }

    private func saveViewerStates() {
        viewerSaveWork?.cancel()
        let states = viewerStateByProject
        let destination = Defaults.appDataURL.appendingPathComponent("viewer-state.json")
        let work = DispatchWorkItem {
            self.viewerSaveQueue.async {
                guard let data = try? JSONEncoder.pretty.encode(states) else { return }
                try? data.write(to: destination, options: .atomic)
            }
        }
        viewerSaveWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.4, execute: work)
    }

    private static func loadViewerStates() -> [UUID: ProjectViewerState] {
        let url = Defaults.appDataURL.appendingPathComponent("viewer-state.json")
        guard let data = try? Data(contentsOf: url), let states = try? JSONDecoder().decode([UUID: ProjectViewerState].self, from: data) else { return [:] }
        return states
    }

    func beginMicrophonePlacement(_ side: EarSide) {
        guard let store, let project = selectedProject, !store.selectedProjectIsRunning else { return }
        microphonePlacementSession = UUID()
        let sourcePath = selectedStatus?.pipelineEar(side) ?? ""
        guard !sourcePath.isEmpty else {
            microphonePlacementError = "Select a \(side.rawValue) ear mesh before placing its microphone."
            return
        }
        guard let meshURL = selectedStatus?.preprocessingMesh(side), let identity = MeshIdentity.of(meshURL) else {
            let inferenceRequired = project.settings.inference.usePredictionsForPreprocessing && selectedStatus?.pipelineSides.count == 2
            microphonePlacementError = inferenceRequired ? "Run Mesh2PPM before placing the \(side.rawValue) microphone." : "The \(side.rawValue) ear mesh for Simulation setup could not be opened."
            return
        }
        microphonePlacementSide = side
        microphonePlacementMeshURL = meshURL
        pendingMicrophonePosition = selectedStatus?.microphonePosition(side)
        if let pendingMicrophonePosition, pendingMicrophonePosition.meshIdentity != identity {
            self.pendingMicrophonePosition = nil
        }
        if selectedMesh?.standardizedFileURL.path != meshURL.standardizedFileURL.path {
            openMesh(meshURL)
        }
    }

    func previewMicrophonePosition(_ position: SCNVector3) {
        guard let meshURL = microphonePlacementMeshURL, let identity = MeshIdentity.of(meshURL), selectedMesh?.standardizedFileURL.path == meshURL.standardizedFileURL.path else { return }
        let placement = ManualMicrophonePosition(x: Double(position.x), y: Double(position.y), z: Double(position.z), meshPath: meshURL.standardizedFileURL.path, meshIdentity: identity)
        pendingMicrophonePosition = placement
        updateMicrophoneMarker(position)
    }

    func completeMicrophonePlacement() {
        guard let side = microphonePlacementSide, let placement = pendingMicrophonePosition, let meshURL = microphonePlacementMeshURL, placement.meshPath == meshURL.standardizedFileURL.path, placement.meshIdentity == MeshIdentity.of(meshURL) else {
            microphonePlacementError = "Click the mesh or find an automatic position first."
            return
        }
        guard let store, selectedProject != nil, !store.selectedProjectIsRunning,
              selectedStatus?.preprocessingMesh(side)?.standardizedFileURL == meshURL.standardizedFileURL else { return }
        store.updateSelectedProject(completion: {
            self.clearMicrophonePlacementSession()
            self.log("\(side.title) microphone saved.")
        }) { project in
            project.settings.preprocessing[sourcePosition: side] = placement
            project.automaticMicrophoneSides?.removeAll { $0 == side }
        }
    }

    func cancelMicrophonePlacement() {
        guard microphonePlacementSide != nil else { return }
        let meshURL = microphonePlacementMeshURL
        clearMicrophonePlacementSession()
        if let meshURL, selectedMesh?.standardizedFileURL.path == meshURL.standardizedFileURL.path {
            openMesh(meshURL)
        }
    }

    func useAutomaticMicrophonePosition(_ side: EarSide) {
        guard let store, let project = selectedProject else { return }
        let meshURL = selectedStatus?.preprocessingMesh(side)
        guard !store.selectedProjectIsRunning, !isCalculatingAutomaticMicrophone else { return }
        let session = microphonePlacementSession
        let keepingPlacement = microphonePlacementSide == side
        if keepingPlacement {
            pendingMicrophonePosition = nil
            updateMicrophoneMarker(nil)
        } else {
            store.updateSelectedProject { project in
                project.settings.preprocessing[sourcePosition: side] = nil
                if project.automaticMicrophoneSides?.contains(side) != true {
                    project.automaticMicrophoneSides = (project.automaticMicrophoneSides ?? []) + [side]
                }
            }
            clearMicrophonePlacementSession()
        }
        if !keepingPlacement, let meshURL, selectedMesh?.standardizedFileURL.path == meshURL.standardizedFileURL.path {
            openMesh(meshURL)
        }
        guard let meshURL else {
            log("\(side.title) microphone mesh unavailable.")
            return
        }
        log(keepingPlacement ? "Finding \(side.rawValue) microphone position. Select Done to save." : "Finding \(side.rawValue) microphone position.")
        calculateAutomaticMicrophonePosition(for: meshURL, side: side, environment: store.environment) { [weak self] position in
            guard let self, self.selectedProjectID == project.id, self.microphonePlacementSession == session,
                  !keepingPlacement || self.microphonePlacementSide == side else { return }
            if let position {
                self.automaticMicrophonePositionsByMesh[position.meshIdentity] = position
                if keepingPlacement {
                    self.pendingMicrophonePosition = position
                    self.microphonePlacementMeshURL = meshURL
                    self.updateMicrophoneMarker(SCNVector3(Float(position.x), Float(position.y), Float(position.z)))
                } else if self.selectedMesh?.standardizedFileURL.path == meshURL.standardizedFileURL.path {
                    self.openMesh(meshURL)
                }
                if keepingPlacement { self.log("Position found. Select Done to save.", for: project.id) }
                self.log("\(side.title) microphone: [\(String(format: "%.3f", position.x)), \(String(format: "%.3f", position.y)), \(String(format: "%.3f", position.z))] mm.")
            } else {
                self.log("\(side.title) microphone calculation failed.")
            }
        }
    }

    private func calculateAutomaticMicrophonePosition(for meshURL: URL, side: EarSide, environment: EnvironmentConfig,
                                                      completion: @escaping @MainActor (ManualMicrophonePosition?) -> Void) {
        guard let identity = MeshIdentity.of(meshURL) else {
            completion(nil)
            return
        }
        let landmarkURL = Defaults.appDataURL.appendingPathComponent("Cache/automatic-landmark-\(UUID().uuidString).json")
        try? FileManager.default.createDirectory(at: landmarkURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        let process: Process
        do {
            process = try ProcessLauncher.shared.makeProcess(.python(["-m", "HRTFCalculation", "ear-canal", "--ear_path", meshURL.path, "--landmark_path", landmarkURL.path, "--side", side.rawValue, "--estimate-only"]), environment: environment)
        } catch {
            completion(nil)
            return
        }
        automaticMicrophoneProcesses[landmarkURL.path] = process
        Task { @MainActor [weak self] in
            let succeeded = (try? await ProcessLauncher.shared.runHelperAsync(process, timeout: 600))?.status == 0
            let result: ManualMicrophonePosition?
            if succeeded, let data = try? Data(contentsOf: landmarkURL), let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let values = object["position"] as? [NSNumber], values.count == 3 {
                result = ManualMicrophonePosition(x: values[0].doubleValue, y: values[1].doubleValue, z: values[2].doubleValue, meshPath: meshURL.standardizedFileURL.path, meshIdentity: identity)
            } else {
                result = nil
            }
            try? FileManager.default.removeItem(at: landmarkURL)
            self?.automaticMicrophoneProcesses[landmarkURL.path] = nil
            completion(result)
        }
    }

    func clearMicrophonePlacementSession() {
        microphonePlacementSession = UUID()
        microphonePlacementSide = nil
        pendingMicrophonePosition = nil
        microphonePlacementMeshURL = nil
    }

    func updateMicrophoneMarker(_ position: SCNVector3?) {
        selectedScene.rootNode.childNode(withName: Self.microphoneMarkerName, recursively: true)?.removeFromParentNode()
        guard let position else { return }
        let markerNode = Self.microphoneMarkerNode()
        markerNode.position = position
        selectedScene.rootNode.addChildNode(markerNode)
    }

    private nonisolated static func microphoneMarkerNode() -> SCNNode {
        let marker = SCNSphere(radius: 0.8)
        marker.segmentCount = 32
        let material = SCNMaterial()
        material.lightingModel = .physicallyBased
        material.diffuse.contents = NSColor(calibratedRed: 0.957, green: 0.478, blue: 0.086, alpha: 1)
        material.metalness.contents = 0.82
        material.roughness.contents = 0.14
        material.specular.contents = NSColor.white
        marker.firstMaterial = material
        let markerNode = SCNNode(geometry: marker)
        markerNode.name = microphoneMarkerName
        markerNode.categoryBitMask = 2
        return markerNode
    }
}
