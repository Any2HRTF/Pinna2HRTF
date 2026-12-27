import Foundation
import AppKit

@MainActor
final class ProjectLibrary: ObservableObject {
    @Published var folders: [ProjectFolder]
    @Published var projects: [ProjectRecord] {
        didSet { store?.projectsDidChange() }
    }
    @Published var selectedProjectID: UUID? {
        didSet { if oldValue != selectedProjectID { store?.selectionDidChange() } }
    }
    @Published var environment: EnvironmentConfig
    @Published var persistenceMessage: String?
    @Published var registryRecoveryPresented = false
    @Published var projectRevealToken = UUID()
    @Published private(set) var projectsBeingRemoved = Set<UUID>()

    let rootURL: URL
    let packageURL: URL
    let registryStore: ProjectRegistryStore
    weak var store: AppStore?
    private var persistWork: DispatchWorkItem?

    init() {
        DispatchQueue.global(qos: .userInitiated).async { _ = SettingsCatalog.rules }
        rootURL = Defaults.runtimeRoot
        packageURL = Defaults.pipelineRoot
        registryStore = ProjectRegistryStore(rootURL: rootURL)
        var registry = Self.relocated(registryStore.load(), rootURL: rootURL)
        for index in registry.projects.indices {
            for (stage, outcome) in registry.projects[index].stageOutcomes ?? [:] where outcome == .running {
                registry.projects[index].stageOutcomes?[stage] = .stopped
            }
        }
        folders = registry.folders
        projects = registry.projects
        selectedProjectID = registry.selectedProjectID ?? registry.projects.first?.id
        environment = registry.environment
        registryStore.save(registry)
        persistenceMessage = registryStore.lastError ?? registryStore.recoveryMessage
        registryRecoveryPresented = registryStore.savingBlocked
    }

    var selectedProject: ProjectRecord? { projects.first { $0.id == selectedProjectID } }
    var selectedProjectIndex: Int? { projects.firstIndex { $0.id == selectedProjectID } }

    var registry: ProjectRegistry {
        ProjectRegistry(projects: projects, selectedProjectID: selectedProjectID, environment: environment, folders: folders)
    }

    func persist() {
        persistWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated { self?.persistNow() }
        }
        persistWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.3, execute: work)
    }

    func persistNow() {
        persistWork?.cancel()
        persistWork = nil
        let wasBlocked = registryStore.savingBlocked
        registryStore.saveInBackground(registry) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.persistenceMessage = self.registryStore.lastError
                if !wasBlocked && self.registryStore.savingBlocked { self.registryRecoveryPresented = true }
            }
        }
    }

    func flushPersistence() {
        persistWork?.cancel()
        persistWork = nil
        registryStore.waitForPendingSaves()
        registryStore.save(registry)
    }

    func recoverProjectRegistry() {
        registryStore.waitForPendingSaves()
        if registryStore.recover(using: registry) { persistenceMessage = nil }
        else { persistenceMessage = registryStore.lastError }
    }

    @discardableResult
    func createFolder(named name: String) -> UUID {
        let folder = ProjectFolder(name: name)
        folders.append(folder)
        persist()
        return folder.id
    }

    func renameFolder(_ id: UUID, to name: String) {
        guard let index = folders.firstIndex(where: { $0.id == id }) else { return }
        folders[index].name = name
        persist()
    }

    func removeFolder(_ id: UUID) {
        var updated = projects
        for index in updated.indices where updated[index].folderID == id {
            updated[index].folderID = nil
        }
        projects = updated
        folders.removeAll { $0.id == id }
        persist()
    }

    func moveProject(_ id: UUID, toFolder folderID: UUID?, before destinationID: UUID? = nil) {
        guard folderID == nil || folders.contains(where: { $0.id == folderID }),
              let index = projects.firstIndex(where: { $0.id == id }) else { return }
        var updated = projects
        updated[index].folderID = folderID
        if let destinationID, destinationID != id,
           updated.contains(where: { $0.id == destinationID && $0.folderID == folderID }) {
            let project = updated.remove(at: index)
            if let destinationIndex = updated.firstIndex(where: { $0.id == destinationID }) {
                updated.insert(project, at: destinationIndex)
            }
        }
        projects = updated
        if let folderIndex = folders.firstIndex(where: { $0.id == folderID }) {
            folders[folderIndex].isExpanded = true
        }
        persist()
    }

    func revealSelectedProject() {
        guard let project = selectedProject else { return }
        if let index = folders.firstIndex(where: { $0.id == project.folderID }) {
            folders[index].isExpanded = true
            persist()
        }
        projectRevealToken = UUID()
    }

    func newProject() throws -> ProjectRecord {
        guard !registryStore.savingBlocked else {
            throw ProjectValidation.Failure(message: "Restore the project list before adding a project.")
        }
        let index = projects.count + 1
        var project = Defaults.newProject(index: index)
        project.imported = false
        let defaults = UserDefaults.standard
        if let value = defaults.string(forKey: AppPreferences.inputHandling),
           let handling = InputHandling(rawValue: value) {
            project.inputHandling = handling
        }
        func preference(_ key: String, field: String, config: String) -> Int {
            AppPreferences.int(key, fallback: SettingsCatalog.integer(config), range: SettingsCatalog.range(field))
        }
        let directory = defaults.string(forKey: AppPreferences.projectDirectory).flatMap { $0.isEmpty ? nil : $0 }
        let grid = defaults.string(forKey: AppPreferences.evaluationGrid) ?? ""
        let request: [String: Any] = [
            "parent": directory ?? Defaults.appDataURL.appendingPathComponent("Projects", isDirectory: true).path,
            "index": index,
            "defaults": [
                "minimum_frequency": preference(AppPreferences.minimumFrequency, field: "mesh2hrtf.min_frequency", config: "preprocessing.min_frequency"),
                "maximum_frequency": preference(AppPreferences.maximumFrequency, field: "mesh2hrtf.max_frequency", config: "preprocessing.max_frequency"),
                "frequency_steps": preference(AppPreferences.frequencySteps, field: "mesh2hrtf.frequency_steps", config: "preprocessing.frequency_step_count"),
                "max_instances": preference(AppPreferences.maxInstances, field: "numcalc.parallel_instances", config: "numcalc.max_instances"),
                "max_cpu_load": preference(AppPreferences.maxCPULoad, field: "numcalc.cpu_limit", config: "numcalc.max_cpu_load"),
                "evaluation_grid": grid,
                "workflow": AppPreferences.workflowPayload()
            ]
        ]
        let data = try ProjectConfigDocument.request("new-defaults", request)
        guard let reply = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let location = reply["save_location"] as? String,
              let config = reply["config"] as? [String: [String: Any]] else {
            throw ProjectValidation.Failure(message: "The project defaults are incomplete.")
        }
        var created = try ProjectConfigDocument.restore(config, into: project)
        created.saveLocation = location
        created.preservedConfigJSON = nil
        if grid.isEmpty { created.settings.preprocessing.evaluationGrid = nil }
        return created
    }

    func existingProject(at folder: URL) -> ProjectRecord? {
        let target = Self.realPath(folder.path)
        return projects.first { !$0.saveLocation.isEmpty && Self.realPath($0.saveLocation) == target }
    }

    func add(_ project: ProjectRecord) {
        projects.append(project)
        selectedProjectID = project.id
        persist()
    }

    func duplicateSuggestion(for project: ProjectRecord) -> ProjectDuplicationRequest {
        let parent = project.saveLocation.isEmpty
            ? Defaults.appDataURL.appendingPathComponent("Projects", isDirectory: true)
            : URL(fileURLWithPath: project.saveLocation).deletingLastPathComponent()
        let baseName = "\(project.name) Copy"
        var name = baseName
        var suffix = 2
        while FileManager.default.fileExists(atPath: parent.appendingPathComponent(name).path) {
            name = "\(baseName) \(suffix)"
            suffix += 1
        }
        return ProjectDuplicationRequest(project: project, suggestedName: name, parentFolder: parent.path)
    }

    func duplicate(_ request: ProjectDuplicationRequest, name: String, parentFolder: String,
                   resetFrom: Stage? = nil, configData: Data? = nil) async throws -> ProjectRecord {
        guard !registryStore.savingBlocked else {
            throw ProjectValidation.Failure(message: "Restore the project list before adding a duplicate.")
        }
        let roots = projects.map(\.saveLocation)
        var duplicate = try await Task.detached(priority: .userInitiated) {
            try ProjectDuplicator.duplicate(request.project, name: name, parentFolder: parentFolder, projectRoots: roots, resetFrom: resetFrom, configData: configData)
        }.value
        duplicate.imported = false
        add(duplicate)
        return duplicate
    }

    nonisolated static func settingsFile(in folder: URL) -> URL? {
        ["Project Settings.yaml", ".pinna2hrtf_native_run.yaml", "pipeline.yaml"]
            .map { folder.appendingPathComponent($0) }.first { FileManager.default.fileExists(atPath: $0.path) }
    }

    nonisolated static func importedRecord(from folder: URL, index: Int) throws -> (project: ProjectRecord, note: String?) {
        var project = Defaults.newProject(index: index)
        project.name = folder.lastPathComponent
        project.leftEar = importedMesh(in: folder, side: "Left")
        project.rightEar = importedMesh(in: folder, side: "Right")
        project.saveLocation = folder.path
        project.inputHandling = .reference
        project.imported = true
        if let configURL = settingsFile(in: folder) {
            project = try ProjectConfigDocument.restore(project, from: configURL, folder: folder)
        }
        var note: String?
        let entries = (try? FileManager.default.contentsOfDirectory(atPath: folder.path)) ?? []
        if entries.contains("intermediates"), !FileManager.default.fileExists(atPath: folder.appendingPathComponent("Intermediates").path) {
            note = "This project has a legacy “intermediates” folder, which was left unchanged. Rename it to “Intermediates” to use its files."
        }
        return (project, note)
    }

    nonisolated static func importedMesh(in folder: URL, side: String) -> String {
        let candidates = ["Input/\(side)", "Intermediates/\(side)", "Intermediates/Prediction STL \(side)", "Intermediates/ICP STL \(side)",
                          "Target STL \(side)", "ICP STL \(side)", "Prediction STL \(side)"].map { folder.appendingPathComponent($0) }
        for candidate in candidates {
            guard let files = try? FileManager.default.contentsOfDirectory(at: candidate, includingPropertiesForKeys: nil) else { continue }
            if let exact = files.first(where: { $0.deletingPathExtension().lastPathComponent.caseInsensitiveCompare(side) == .orderedSame && ["stl", "ply"].contains($0.pathExtension.lowercased()) }) {
                return exact.path
            }
            if let mesh = files.first(where: { ["stl", "ply"].contains($0.pathExtension.lowercased()) }) {
                return mesh.path
            }
        }
        for name in [side, side.lowercased(), side.uppercased()] {
            for suffix in ["stl", "ply"] {
                let candidate = folder.appendingPathComponent("\(name).\(suffix)")
                if FileManager.default.fileExists(atPath: candidate.path) { return candidate.path }
            }
        }
        return ""
    }

    enum RemovalPlan {
        case listOnly(reason: String?)
        case trash(request: [String: Any])
    }

    func removalPlan(for project: ProjectRecord) -> RemovalPlan {
        let location = project.saveLocation.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !location.isEmpty else { return .listOnly(reason: nil) }
        let folder = Self.realPath(location)
        guard FileManager.default.fileExists(atPath: folder) else { return .listOnly(reason: nil) }
        let kept = "The folder stays at \(folder)."
        if project.imported ?? (project.inputHandling == .reference) {
            return .listOnly(reason: "Only the list entry is removed. \(kept)")
        }
        var request: [String: Any] = [
            "path": folder, "owned": Self.isAppManaged(folder),
            "protected": [rootURL, packageURL, Defaults.appDataURL, Defaults.appDataURL.appendingPathComponent("Projects")].map(\.path),
            "other_projects": projects.filter { $0.id != project.id }.map { other -> [String: Any] in
                ["name": other.name, "save_location": other.saveLocation, "config": PipelineConfigWriter.mapping(project: other, environment: environment)]
            }
        ]
        struct Plan: Decodable { let identity: String }
        do {
            request["identity"] = try JSONDecoder().decode(Plan.self, from: ProjectConfigDocument.request("recycle-plan", request)).identity
            return .trash(request: request)
        } catch {
            return .listOnly(reason: "\((error as? ProjectConfigDocument.CommandFailure)?.reason ?? error.localizedDescription) \(kept)")
        }
    }

    nonisolated static func isAppManaged(_ folder: String) -> Bool {
        path(realPath(Defaults.appDataURL.appendingPathComponent("Projects").path), contains: folder)
            && realPath(Defaults.appDataURL.appendingPathComponent("Projects").path) != folder
    }

    func beginRemoving(_ id: UUID) { projectsBeingRemoved.insert(id) }
    func endRemoving(_ id: UUID) { projectsBeingRemoved.remove(id) }

    func removeRecord(_ id: UUID) {
        projects.removeAll { $0.id == id }
        if selectedProjectID == id { selectedProjectID = projects.first?.id }
        persist()
    }

    nonisolated static func realPath(_ path: String) -> String {
        let standardized = URL(fileURLWithPath: path).standardizedFileURL.path
        guard let resolved = realpath(standardized, nil) else {
            return URL(fileURLWithPath: standardized).resolvingSymlinksInPath().path
        }
        defer { free(resolved) }
        return String(cString: resolved)
    }

    nonisolated static func path(_ parent: String, contains child: String) -> Bool {
        if parent == "/" { return child.hasPrefix("/") }
        return child == parent || child.hasPrefix(parent + "/")
    }

    static func relocated(_ registry: ProjectRegistry, rootURL: URL) -> ProjectRegistry {
        var next = registry
        let defaultEnvironment = Defaults.environment(root: rootURL)
        if Defaults.isPackagedApp { next.environment = defaultEnvironment }
        let fileManager = FileManager.default
        if !fileManager.isExecutableFile(atPath: next.environment.uvExecutable) {
            next.environment.uvExecutable = defaultEnvironment.uvExecutable
        }
        if !fileManager.isExecutableFile(atPath: next.environment.numcalcExecutable) {
            next.environment.numcalcExecutable = defaultEnvironment.numcalcExecutable
        }
        if !fileManager.isExecutableFile(atPath: next.environment.meshGradingExecutable) {
            next.environment.meshGradingExecutable = defaultEnvironment.meshGradingExecutable
        }
        if !fileManager.fileExists(atPath: next.environment.externalDir) {
            next.environment.externalDir = defaultEnvironment.externalDir
        }
        guard Defaults.isPackagedApp, !next.projects.isEmpty else { return next }
        let models = ProjectConfigDocument.bundledModels(next.projects.map { ($0.settings.inference.modelConfig, $0.settings.inference.modelCheckpoint) })
        for (index, model) in models.enumerated() {
            (next.projects[index].settings.inference.modelConfig, next.projects[index].settings.inference.modelCheckpoint) = model
        }
        return next
    }
}
