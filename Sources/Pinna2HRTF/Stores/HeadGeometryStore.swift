import Foundation
import AppKit

extension AppStore {
    func geometryPaths(_ project: ProjectRecord) -> [String: String] {
        let snapshot = status.latestStatus(for: project.id)
        return Dictionary(uniqueKeysWithValues: project.includedEars.compactMap { side in
            (snapshot?.preprocessingMesh(side) ?? snapshot?.sourceEar(side)).map { (side.rawValue, $0.path) }
        })
    }

    func geometryStateKey(_ project: ProjectRecord, paths: [String: String], preprocessing: [String: Any]) throws -> String {
        let parameters = try JSONSerialization.data(withJSONObject: preprocessing, options: [.sortedKeys]).base64EncodedString()
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        let tools = try encoder.encode(environment).base64EncodedString()
        let sources = paths.keys.sorted().map { side in side + "=" + paths[side]! + ":" + (MeshIdentity.of(URL(fileURLWithPath: paths[side]!)) ?? "missing") }
        return ([project.id.uuidString, tools, parameters] + sources).joined(separator: "|")
    }

    func refreshGeometry() {
        guard !isRefreshingGeometry else { return }
        isRefreshingGeometry = true
        defer { isRefreshingGeometry = false }
        guard let project = library.selectedProject, !project.usesWholeHead else { geometryValues = nil; geometryProjectID = nil; return }
        do {
            let paths = geometryPaths(project)
            let preprocessing = try HeadGeometrySettings.preprocessing(project.settings.preprocessing, earDistance: project.settings.preprocessing.earDistance)
            let key = try geometryStateKey(project, paths: paths, preprocessing: preprocessing)
            geometryKey = key
            geometrySources = paths
            if geometryProjectID != project.id { geometryValues = nil; resolvedGeometryKey = "" }
            geometryProjectID = project.id
            guard !paths.isEmpty else { geometryValues = nil; geometryMessage = "Load an ear mesh to calculate geometry."; return }
            if let values = geometryCache[key] {
                applyResolvedGeometry(values, key: key)
                return
            }
            geometryMessage = "Calculating ear distance…"
            guard !geometryRequests.contains(key) else { return }
            geometryRequests.insert(key)
            let environment = environment
            let measurement = geometryMeasurements[project.id]
            Task { @MainActor [weak self] in
                guard let self else { return }
                defer { self.geometryRequests.remove(key) }
                do {
                    let values = try await Self.resolveGeometry(paths: paths, preprocessing: preprocessing, measurement: measurement, environment: environment)
                    self.geometryCache[key] = values
                    self.geometryMeasurements[project.id] = values.measurement
                    if self.geometryKey == key && self.library.selectedProjectID == project.id {
                        self.applyResolvedGeometry(values, key: key)
                    }
                } catch {
                    if self.geometryKey == key { self.geometryMessage = error.localizedDescription }
                }
            }
        } catch { geometryMessage = error.localizedDescription }
    }

    private func applyResolvedGeometry(_ values: GeometryValues, key: String) {
        if geometryValues != values { geometryValues = values }
        resolvedGeometryKey = key
        geometryMessage = ""
        if viewer.selectedMesh == viewer.headPreviewURL { viewer.requestHeadPreview() }
    }

    private static func resolveGeometry(paths: [String: String], preprocessing: [String: Any], measurement: GeometryMeasurement?, environment: EnvironmentConfig) async throws -> GeometryValues {
        var payload: [String: Any] = ["preprocessing": preprocessing]
        for (side, path) in paths { payload[side] = path }
        if let measurement { payload["measurement"] = try JSONSerialization.jsonObject(with: JSONEncoder().encode(measurement)) }
        let data = try await Task.detached(priority: .userInitiated) {
            try GeometryService.shared.request("geometry-state", payload: payload, environment: environment)
        }.value
        return try JSONDecoder().decode(GeometryValues.self, from: data)
    }

    func editGeometry(ear: Bool, text: String, reset: Bool = false) {
        guard let project = library.selectedProject, !selectedProjectIsRunning, !geometryEditing else { return }
        if (reset || text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty) && project.settings.preprocessing.earDistance == nil { return }
        Task { @MainActor in
            do {
                var desired: String?
                if !reset && !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                    let value = try HeadGeometrySettings.number(text)
                    if value == geometryValues?.distance { return }
                    desired = String(value)
                    geometryEditing = true
                    defer { geometryEditing = false }
                    let paths = geometryPaths(project)
                    let preprocessing = try HeadGeometrySettings.preprocessing(project.settings.preprocessing, earDistance: desired)
                    let key = try geometryStateKey(project, paths: paths, preprocessing: preprocessing)
                    if geometryCache[key] == nil {
                        let values = try await Self.resolveGeometry(paths: paths, preprocessing: preprocessing, measurement: geometryMeasurements[project.id], environment: environment)
                        geometryCache[key] = values
                        geometryMeasurements[project.id] = values.measurement
                    }
                }
                guard self.library.selectedProjectID == project.id else { return }
                let distance = desired
                self.updateSelectedProject(completion: { self.viewer.requestHeadPreview() }) {
                    $0.settings.preprocessing.earDistance = distance
                }
            } catch { geometryMessage = error.localizedDescription; activity.append("Geometry: \(error.localizedDescription)") }
        }
    }

    func geometry(_ project: ProjectRecord, earDistance: String?) async throws -> GeometryValues {
        let paths = geometryPaths(project)
        let preprocessing = try HeadGeometrySettings.preprocessing(project.settings.preprocessing, earDistance: earDistance)
        return try await Self.resolveGeometry(paths: paths, preprocessing: preprocessing, measurement: nil, environment: environment)
    }

    func checkEarDistanceAndRun(_ project: ProjectRecord) {
        runner.beginOutputOperation(project.id)
        geometryEditing = true
        Task { @MainActor in
            var ownsPreflightGuard = true
            defer {
                if ownsPreflightGuard { runner.endOutputOperation(project.id) }
                geometryEditing = false
                refreshArtifacts()
            }
            do {
                let values = try await geometry(project, earDistance: project.settings.preprocessing.earDistance)
                guard library.selectedProjectID == project.id, library.selectedProject == project else {
                    activity.append("The project changed while measuring ear distance. Run Simulation setup again.", for: project.id)
                    return
                }
                if HeadGeometrySettings.needsWarning(values.distance) {
                    let alert = NSAlert()
                    alert.messageText = "Ear meshes are close to the head center"
                    alert.informativeText = "The ear distance from the head center is \(String(format: "%.2f", locale: .posix, values.distance)) mm. Check the ear placement and head size before proceeding."
                    alert.addButton(withTitle: "Cancel and Adjust")
                    alert.addButton(withTitle: "Proceed Anyway")
                    guard alert.runModal() == .alertSecondButtonReturn else {
                        earDistanceFocusRequest = UUID()
                        return
                    }
                }
                runner.endOutputOperation(project.id)
                ownsPreflightGuard = false
                geometryEditing = false
                runner.prepareAndRun(stage: .preprocessing, project: project)
            } catch { activity.append("Could not measure ear distance: \(error.localizedDescription)", for: project.id) }
        }
    }
}
