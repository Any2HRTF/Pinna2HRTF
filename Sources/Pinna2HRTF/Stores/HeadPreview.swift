import Foundation
import SceneKit
import AppKit
import ModelIO
import SceneKit.ModelIO

extension ViewerModel {
    var headPreviewURL: URL? {
        guard let id = store?.library.selectedProjectID else { return nil }
        return Defaults.appDataURL.appendingPathComponent("Cache/Head Preview/\(id.uuidString)/head.stl")
    }

    func requestHeadPreview(resetCamera: Bool = false) {
        guard let store, let project = store.library.selectedProject, let identity = headPreviewURL, !isPlacingMicrophone else { return }
        let previous = selectedMesh == identity
        let camera = resetCamera ? nil : previous ? selectedCameraState : headPreviewCache[project.id]?.camera
        selectedPressure = nil
        selectedHRTF = nil
        selectedImage = nil
        selectedMesh = identity
        guard let preprocessing = try? HeadGeometrySettings.preprocessing(project.settings.preprocessing, earDistance: project.settings.preprocessing.earDistance) else { return }
        let ears = store.geometryPaths(project)
        guard !ears.isEmpty else { headPreviewMessage = "Choose an ear mesh to preview the head."; return }
        guard store.geometryProjectID == project.id,
              let requestedState = try? store.geometryStateKey(project, paths: ears, preprocessing: preprocessing),
              store.resolvedGeometryKey == requestedState,
              let values = store.geometryValues, let key = values.previewKey else {
            store.refreshGeometry()
            return
        }
        if previous && headPreviewPendingKey == key { return }
        headPreviewTask?.cancel()
        headPreviewPendingKey = nil
        let loadID = UUID()
        meshLoadID = loadID
        selectedPressure = nil
        selectedHRTF = nil
        selectedImage = nil
        selectedMesh = identity
        if let cached = headPreviewCache[project.id], cached.key == key {
            if !previous || resetCamera || selectedScene !== cached.loaded.scene {
                showCachedHeadPreview(cached, identity: identity, projectID: project.id, loadID: loadID, resetCamera: resetCamera)
            }
            headPreviewMessage = nil
            return
        }
        headPreviewMessage = "Updating head preview…"
        guard !ears.isEmpty else { headPreviewMessage = "Choose an ear mesh to preview the head."; return }
        let folder = identity.deletingLastPathComponent().appendingPathComponent(UUID().uuidString, isDirectory: true)
        var payload: [String: Any] = ["folder": folder.path, "preprocessing": preprocessing]
        for (side, path) in ears { payload[side] = path }
        payload["expected_preview_key"] = key
        if let measurement = values.measurement, let data = try? JSONEncoder().encode(measurement) {
            payload["measurement"] = try? JSONSerialization.jsonObject(with: data)
        }
        let cached = headPreviewCache[project.id]
        if let cached { payload["previous"] = ["shape_key": cached.shapeKey, "ear_keys": cached.earKeys] }
        let retained: LoadedScene? = cached.map { cached in
            let scene = SCNScene()
            for node in cached.loaded.scene.rootNode.childNodes { scene.rootNode.addChildNode(node.clone()) }
            return LoadedScene(scene: scene, center: cached.loaded.center, maximumDimension: cached.loaded.maximumDimension, cameraPosition: cached.loaded.cameraPosition)
        }
        guard let input = try? JSONSerialization.data(withJSONObject: payload),
              let process = try? ProcessLauncher.shared.makeProcess(.python(["-m", "HRTFCalculation", "project", "head-preview"]), environment: store.environment) else {
            headPreviewMessage = "The head preview could not be started."
            return
        }
        headPreviewPendingKey = key
        headPreviewTask = Task { @MainActor [weak self] in
            do { try await Task.sleep(nanoseconds: 400_000_000) } catch { return }
            let result = await withTaskCancellationHandler {
                await Task.detached(priority: .userInitiated) { () -> Result<LoadedScene, Error> in
                    defer { try? FileManager.default.removeItem(at: folder) }
                    return Result {
                        let result = try ProcessLauncher.shared.runHelper(process, timeout: 120, input: input)
                        guard result.status == 0 else { throw ProjectValidation.Failure(message: ProjectConfigDocument.commandError(result.text)?["message"] as? String ?? result.text) }
                        guard let line = result.text.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "\n").last,
                              let reply = try JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: String] else {
                            throw ProjectValidation.Failure(message: "The head preview is unavailable.")
                        }
                        if let head = reply["head"], let scene = Self.loadScene(url: URL(fileURLWithPath: head), savedCamera: camera, microphonePreview: nil,
                            ears: [reply["left"], reply["right"]].compactMap { $0 }.map { URL(fileURLWithPath: $0) },
                            earNodes: retained?.scene.rootNode.childNodes.filter { node in
                                ["left", "right"].contains { side in node.name == "pinna-preview-ear-" + side && reply[side] == nil && reply[side + "_key"] != nil }
                            } ?? []) { return scene }
                        guard let retained else { throw ProjectValidation.Failure(message: "The cached head preview is unavailable.") }
                        for side in ["left", "right"] {
                            let name = "pinna-preview-ear-" + side
                            if reply[side] != nil || reply[side + "_key"] == nil {
                                retained.scene.rootNode.childNodes.filter { $0.name == name }.forEach { $0.removeFromParentNode() }
                            }
                            if let path = reply[side] {
                                let asset = MDLAsset(url: URL(fileURLWithPath: path))
                                for index in 0..<asset.count {
                                    let node = SCNNode(mdlObject: asset.object(at: index))
                                    node.name = name
                                    node.categoryBitMask = 2
                                    node.geometry?.firstMaterial?.diffuse.contents = NSColor.systemOrange
                                    node.geometry?.firstMaterial?.roughness.contents = 0.72
                                    retained.scene.rootNode.addChildNode(node)
                                }
                            }
                        }
                        return retained
                    }
                }.value
            } onCancel: { ProcessLauncher.shared.cancel(process) }
            guard let self, !Task.isCancelled, self.meshLoadID == loadID, self.store?.library.selectedProjectID == project.id, self.selectedMesh == identity else { return }
            self.headPreviewPendingKey = nil
            switch result {
            case .success(let loaded):
                let latest = resetCamera ? nil : previous ? self.selectedCameraState : camera
                var completed = loaded
                if let latest, let cameraNode = loaded.scene.rootNode.childNodes.first(where: { $0.camera != nil }) {
                    let scale = Double(loaded.maximumDimension)
                    let position = SCNVector3(CGFloat(Double(loaded.center.x) + latest.x * scale), CGFloat(Double(loaded.center.y) + latest.y * scale), CGFloat(Double(loaded.center.z) + latest.z * scale))
                    cameraNode.position = position
                    if let q = latest.orientation, q.count == 4 {
                        cameraNode.constraints = nil
                        cameraNode.orientation = SCNQuaternion(q[0], q[1], q[2], q[3])
                    }
                    if let target = latest.target, target.count == 3 {
                        loaded.scene.rootNode.childNode(withName: "cameraTarget", recursively: false)?.position = SCNVector3(target[0], target[1], target[2])
                    }
                    completed = LoadedScene(scene: loaded.scene, center: loaded.center, maximumDimension: loaded.maximumDimension, cameraPosition: position)
                }
                self.finishLoadingMesh(completed, url: identity, loadID: loadID, projectID: project.id, savedCamera: latest, resetCamera: resetCamera)
                self.headPreviewCache[project.id] = CachedHeadPreview(key: key, shapeKey: values.shapeKey ?? "", earKeys: values.earKeys ?? [:], loaded: completed, camera: self.selectedCameraState)
                self.headPreviewMessage = nil
            case .failure(let error): self.headPreviewMessage = (error as? ProjectConfigDocument.CommandFailure)?.reason ?? error.localizedDescription
            }
        }
    }

    private func showCachedHeadPreview(_ cached: CachedHeadPreview, identity: URL, projectID: UUID, loadID: UUID, resetCamera: Bool) {
        var loaded = cached.loaded
        if resetCamera, let cameraNode = loaded.scene.rootNode.childNodes.first(where: { $0.camera != nil }),
           let target = loaded.scene.rootNode.childNode(withName: "cameraTarget", recursively: false) {
            target.position = loaded.center
            let size = loaded.maximumDimension
            let position = SCNVector3(loaded.center.x + size * 1.7, loaded.center.y - size * 0.25, loaded.center.z + size * 0.2)
            cameraNode.position = position
            cameraNode.look(at: target)
            loaded = LoadedScene(scene: loaded.scene, center: loaded.center, maximumDimension: size, cameraPosition: position)
        }
        finishLoadingMesh(loaded, url: identity, loadID: loadID, projectID: projectID,
                          savedCamera: resetCamera ? nil : cached.camera, resetCamera: resetCamera)
        headPreviewCache[projectID] = CachedHeadPreview(key: cached.key, shapeKey: cached.shapeKey, earKeys: cached.earKeys, loaded: loaded, camera: selectedCameraState)
    }
}
