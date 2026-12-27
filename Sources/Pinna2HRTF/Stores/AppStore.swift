import Foundation
import Combine
import SceneKit
import AppKit

@MainActor
final class AppStore: ObservableObject {
    let library = ProjectLibrary()
    let runner = PipelineRunner()
    let status = ProjectStatusController()
    let viewer = ViewerModel()
    let activity = ActivityLog()
    private var subscriptions = Set<AnyCancellable>()
    private var projectsChangePending = false

    @Published private(set) var pendingImports = 0
    @Published var workflowStep: WorkflowStep = .inputs
    @Published var workflowRevealRequest = UUID()
    @Published var meshEditorRequest: MeshEditorRequest?
    @Published var alignmentCanSave = false
    @Published var meshEditorError: String?
    @Published var missingOriginalScan: String?
    @Published var ppmFittingRequest: PPMFittingRequest?
    @Published var ppmFittingError: String?
    @Published var editorRevealRequest = UUID()
    @Published var projectDuplicationRequest: ProjectDuplicationRequest? {
        didSet { if projectDuplicationRequest == nil { duplicateSettingChange = nil } }
    }
    private var duplicateSettingChange: (stage: Stage, apply: (inout ProjectRecord) -> Void, completion: (() -> Void)?)?

    @Published var earDistanceFocusRequest: UUID?
    @Published private(set) var isShowingProjectAlert = false
    private var queuedProjectAlerts: [(alert: NSAlert, completion: (NSApplication.ModalResponse) -> Void)] = []
    @Published var geometryValues: GeometryValues?
    @Published var geometryMessage = "Load an ear mesh to calculate geometry."
    @Published var geometryEditing = false
    var geometryCache: [String: GeometryValues] = [:]
    var geometryMeasurements: [UUID: GeometryMeasurement] = [:]
    var geometrySources: [String: String] = [:]
    var geometryProjectID: UUID?
    var resolvedGeometryKey = ""
    var geometryRequests = Set<String>()
    var geometryKey = ""
    var isRefreshingGeometry = false
    let updates = UpdateChecker()

    init() {
        library.store = self
        runner.store = self
        status.store = self
        viewer.store = self
        updates.store = self
        for publisher in [library.objectWillChange, runner.objectWillChange, status.objectWillChange,
                          viewer.objectWillChange, activity.objectWillChange] {
            publisher.sink { [weak self] _ in self?.objectWillChange.send() }.store(in: &subscriptions)
        }
        activity.discoverExistingLogs(for: library.projects)
        activity.select(library.selectedProject)
        status.refreshSummaries(for: library.projects)
        refreshArtifacts(restoringViewer: true)
    }

    func projectsDidChange() {
        guard !projectsChangePending else { return }
        projectsChangePending = true
        Task { @MainActor [weak self] in
            guard let self else { return }
            self.projectsChangePending = false
            self.status.refreshSummaries(for: self.library.projects)
            self.refreshArtifacts()
            if self.viewer.selectedMesh == self.viewer.headPreviewURL { self.viewer.requestHeadPreview() }
        }
    }

    func selectionDidChange() {
        library.persist()
        activity.select(library.selectedProject)
        refreshArtifacts(restoringViewer: true)
    }

    func refreshArtifacts(restoringViewer: Bool = false) {
        status.refresh(restoringViewer: restoringViewer)
    }

    func refreshSolverResultsIfPending() {
        guard let project = library.selectedProject,
              let current = selectedProjectStatus,
              !current.completed.contains(.numcalc),
              !current.checkingSolverResults,
              !status.isCheckingProjectFiles,
              !runner.isBusy(project.id),
              meshEditorRequest == nil,
              ppmFittingRequest == nil else { return }
        refreshArtifacts()
    }

    var environment: EnvironmentConfig { AppPreferences.effectiveEnvironment(library.environment) }
    var artifacts: [Artifact] {
        status.artifacts.compactMap { artifact in
            guard artifact.key == "head-model" else { return artifact }
            return viewer.headPreviewURL.map { Artifact(title: artifact.title, url: $0, cachedExists: artifact.exists, key: artifact.key, group: artifact.group) }
        }
    }
    var selectedProjectStatus: ProjectStatusSnapshot? { status.status(for: library.selectedProject, environment: environment) }
    var selectedValidationIssues: [(id: String, message: String)] { selectedProjectStatus?.issues ?? [] }
    var fieldMessages: [String: String] {
        Dictionary((status.latestStatus(for: library.selectedProjectID)?.issues ?? []).map { ($0.id, $0.message) }, uniquingKeysWith: { first, _ in first })
    }

    func canShowProjectInFinder(_ id: UUID) -> Bool {
        guard let project = library.projects.first(where: { $0.id == id }) else { return false }
        return FileManager.default.fileExists(atPath: project.saveLocation)
    }

    func showSelectedProjectInFinder() {
        guard let project = library.selectedProject, !project.saveLocation.isEmpty else { return }
        NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: project.saveLocation, isDirectory: true)])
    }

    func stopRunningProcess() { if let id = library.selectedProjectID { runner.stop(id) } }
    func stopAllRunningProcesses(completion: @escaping @MainActor () -> Void) {
        GeometryService.shared.stop()
        StatusService.shared.stop()
        viewer.headPreviewTask?.cancel()
        runner.stopAll(completion: completion)
    }

    func openTechnicalLog() {
        guard let url = activity.selectedTechnicalLogURL, FileManager.default.fileExists(atPath: url.path) else { return }
        NSWorkspace.shared.open(url)
    }

    func prepareForTermination() {
        GeometryService.shared.stop()
        StatusService.shared.stop()
        library.flushPersistence()
        ProcessLauncher.shared.terminateAll()
    }

    var isEditingSelectedProject: Bool {
        guard let id = library.selectedProjectID, !runner.isBusy(id) else { return false }
        return meshEditorRequest?.projectID == id || ppmFittingRequest?.projectID == id
    }

    var selectedProjectIsRunning: Bool {
        guard let id = library.selectedProjectID else { return false }
        return runner.isBusy(id)
            || meshEditorRequest?.projectID == id
            || ppmFittingRequest?.projectID == id
            || library.projectsBeingRemoved.contains(id)
    }

    var inferenceResourceURL: URL {
        library.packageURL.appendingPathComponent("HRTFCalculation/Inference/resources")
    }

    var modelOptions: [String] {
        let available = Set(resourceOptions(extensions: ["yaml", "yml"]).map(Self.modelName))
        var options = ["1 Views", "3 Views", "9 Views", "25 Views"].filter { available.contains($0) }
        if AppPreferences.developerModel != nil || selectedModelName(for: library.selectedProject) == Self.customModelName {
            options.append(Self.customModelName)
        }
        return options
    }

    func setStageOutcome(_ stage: Stage, for id: UUID, to outcome: StageState) {
        setStageOutcomes([stage], for: id, to: outcome)
    }

    func setStageOutcomes(_ stages: [Stage], for id: UUID, to outcome: StageState) {
        guard let index = library.projects.firstIndex(where: { $0.id == id }) else { return }
        var project = library.projects[index]
        var outcomes = project.stageOutcomes ?? [:]
        var failed = runner.failedStagesByProject[id, default: []]
        for stage in stages {
            outcomes[stage.rawValue] = outcome
            if outcome == .failed { failed.insert(stage) } else { failed.remove(stage) }
        }
        project.stageOutcomes = outcomes
        library.projects[index] = project
        runner.failedStagesByProject[id] = failed
        library.persist()
    }

    func mutateProject(_ id: UUID, _ update: (inout ProjectRecord) -> Void) {
        guard let index = library.projects.firstIndex(where: { $0.id == id }) else { return }
        var project = library.projects[index]
        update(&project)
        if project.saveLocation != library.projects[index].saveLocation { project.settingsRevision = nil }
        library.projects[index] = project
        library.persist()
    }

    func updateSelectedProject(completion: (() -> Void)? = nil, _ update: @escaping (inout ProjectRecord) -> Void) {
        guard let original = library.selectedProject, !selectedProjectIsRunning else { return }
        var proposed = original
        update(&proposed)
        guard proposed != original else { completion?(); return }
        if proposed.saveLocation != original.saveLocation {
            guard ProjectLibrary.realPath(proposed.saveLocation) != ProjectLibrary.realPath(original.saveLocation) else { return }
            let folder = URL(fileURLWithPath: proposed.saveLocation, isDirectory: true)
            if ProjectLibrary.settingsFile(in: folder) != nil || library.existingProject(at: folder) != nil {
                showProjectError("Couldn’t change the save location.", ProjectValidation.Failure(message: "This folder already contains a project. Import it or choose another folder."))
                return
            }
        }
        guard !original.saveLocation.isEmpty, FileManager.default.fileExists(atPath: original.saveLocation) else {
            mutateProject(original.id, update)
            completion?()
            return
        }
        let before = PipelineConfigWriter.mapping(project: original, environment: environment)
        let after = PipelineConfigWriter.mapping(project: proposed, environment: environment)
        let relevant = ["paths", "scan_preparation", "inference", "ui", "preprocessing", "acoustic_torso", "postprocessing"]
        if relevant.allSatisfy({ (before[$0] as? NSDictionary) == (after[$0] as? NSDictionary) }) {
            mutateProject(original.id, update)
            completion?()
            return
        }
        runner.beginOutputOperation(original.id)
        Task { @MainActor in
            var applied = false
            defer {
                runner.endOutputOperation(original.id)
                if applied { completion?() }
            }
            do {
                struct Impact: Decodable { let stage: Stage? }
                let impact = try await Task.detached {
                    let result = try StatusService.shared.project("setting-reset", ["before": before, "after": after], operation: "Check setting change")
                    return try JSONDecoder().decode(Impact.self, from: result)
                }.value
                guard library.selectedProjectID == original.id else { return }
                guard let stage = impact.stage, let index = Stage.allCases.firstIndex(of: stage) else {
                    mutateProject(original.id, update)
                    applied = true
                    return
                }
                let boundary = GeneratedOutputManifest.OutputStage.allCases[index]
                let outputs = try runner.outputsFor(original, resettingOutputs: true)
                let hasOutputs = try await Task.detached { try outputs.hasOutputs(from: boundary) }.value
                guard library.selectedProjectID == original.id else { return }
                if !hasOutputs {
                    mutateProject(original.id, update)
                    applied = true
                    return
                }
                let step = WorkflowStep.allCases.first { $0.stage == stage }?.title ?? stage.title
                let alert = NSAlert()
                alert.messageText = "Reset workflow outputs?"
                alert.informativeText = stage == .postprocessing ? "Changing this setting resets outputs from \(step)."
                    : "Changing this setting resets outputs from \(step) and all following steps."
                alert.alertStyle = .warning
                let reset = alert.addButton(withTitle: "Reset Outputs")
                reset.hasDestructiveAction = true
                reset.keyEquivalent = ""
                alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
                alert.addButton(withTitle: "Duplicate Project…")
                let choice = await withCheckedContinuation { continuation in
                    presentProjectAlert(alert) { continuation.resume(returning: $0) }
                }
                guard library.selectedProjectID == original.id else { return }
                if choice == .alertThirdButtonReturn {
                    duplicateSettingChange = (stage, update, completion)
                    projectDuplicationRequest = library.duplicateSuggestion(for: original)
                    return
                }
                guard choice == .alertFirstButtonReturn else { return }
                let result = await Task.detached { await outputs.reset(from: boundary) }.value
                guard result.cancelled != true else { return }
                reportOutputReset(result, for: original.id)
                mutateProject(original.id) { project in
                    project.reconcileAfterOutputReset()
                    if result.success { update(&project) }
                }
                if result.success {
                    applied = true
                    let stages = Stage.allCases.dropFirst(boundary.order)
                    setStageOutcomes(Array(stages), for: original.id, to: .ready)
                }
                if let mesh = viewer.selectedMesh, !FileManager.default.fileExists(atPath: mesh.path) { viewer.resetViewer() }
                refreshArtifacts()
            } catch {
                activity.append("Could not change the setting: \(error.localizedDescription)", for: original.id)
                showProjectError("Could not change the setting", error)
            }
        }
    }

    func environmentPreferencesDidChange() {
        geometryKey = ""
        resolvedGeometryKey = ""
        geometryCache.removeAll()
        geometryMeasurements.removeAll()
        viewer.cancelHeadPreview()
        viewer.headPreviewCache.removeAll()
        objectWillChange.send()
        refreshArtifacts()
    }

    func resourceOptions(extensions allowedExtensions: Set<String>) -> [String] {
        guard let files = try? FileManager.default.contentsOfDirectory(at: inferenceResourceURL, includingPropertiesForKeys: nil) else { return [] }
        return files
            .filter { allowedExtensions.contains($0.pathExtension.lowercased()) }
            .sorted { $0.lastPathComponent < $1.lastPathComponent }
            .map(\.path)
    }

    func selectedModelName(for project: ProjectRecord?) -> String {
        let config = project?.settings.inference.modelConfig ?? ""
        if !config.isEmpty, !config.contains("HRTFCalculation/Inference/resources/") { return Self.customModelName }
        return Self.modelName(config)
    }

    static let customModelName = "Custom"

    func setSelectedModelName(_ name: String) {
        let stem = inferenceResourceURL.appendingPathComponent("Local \(name)").path
        let custom = name == Self.customModelName ? AppPreferences.developerModel : nil
        guard let projectID = library.selectedProjectID, name != Self.customModelName || custom != nil else { return }
        Task { @MainActor in
            let checkpoint = await Task.detached { custom?.checkpoint ?? ProjectConfigDocument.bundledModels([(stem + ".yaml", stem + ".pth")])[0].checkpoint }.value
            if library.selectedProjectID == projectID {
                updateSelectedProject {
                    $0.settings.inference.modelConfig = custom?.config ?? stem + ".yaml"
                    $0.settings.inference.modelCheckpoint = checkpoint
                }
            }
        }
    }

    nonisolated static func modelName(_ path: String) -> String {
        let stem = URL(fileURLWithPath: path).deletingPathExtension().lastPathComponent
        return stem.hasPrefix("Local ") ? String(stem.dropFirst("Local ".count)) : stem
    }

    func clearStaleMicrophonePositions(for projectID: UUID) {
        guard let project = library.projects.first(where: { $0.id == projectID }),
              EarSide.allCases.contains(where: { project.settings.preprocessing[sourcePosition: $0] != nil }) else { return }
        let environment = environment, projects = library.projects
        Task { @MainActor in
            guard let status = try? await Task.detached(priority: .userInitiated, operation: {
                try ProjectStatusSnapshot.load(project: project, environment: environment, projects: projects, includeSolverResults: false)
            }).value, library.projects.first(where: { $0.id == projectID }) == project else { return }
            var updated = project
            for side in EarSide.allCases where status.microphonePosition(side) == nil {
                updated.settings.preprocessing[sourcePosition: side] = nil
            }
            if updated != project {
                mutateProject(projectID) { $0 = updated }
                activity.append("Previous microphone positions cleared.", for: projectID)
            }
        }
    }

    func createProject() {
        createProject(in: nil)
    }

    func createProject(in folder: UUID?) {
        do {
            let project = try library.newProject()
            runner.failedStagesByProject[project.id] = []
            library.add(project)
            if let folder { library.moveProject(project.id, toFolder: folder) }
        } catch {
            showProjectError("Couldn’t create the project.", error)
        }
    }

    func canDuplicateProject(_ id: UUID) -> Bool {
        canRemoveProject(id) && meshEditorRequest == nil && ppmFittingRequest == nil && projectDuplicationRequest == nil
    }

    var canDuplicateSelectedProject: Bool { library.selectedProjectID.map(canDuplicateProject) ?? false }

    func duplicateSelectedProject() {
        guard canDuplicateSelectedProject, let project = library.selectedProject else { return }
        projectDuplicationRequest = library.duplicateSuggestion(for: project)
    }

    func duplicateProject(_ request: ProjectDuplicationRequest, name: String, parentFolder: String) async throws {
        let change = duplicateSettingChange
        let configData = try change.map { _ in
            try JSONSerialization.data(withJSONObject: PipelineConfigWriter.mapping(project: request.project, environment: environment))
        }
        guard !runner.isBusy(request.project.id) else { throw ProjectValidation.Failure(message: "Wait for the project to finish its current operation.") }
        runner.beginOutputOperation(request.project.id)
        defer { runner.endOutputOperation(request.project.id) }
        var source = request.project
        if let folder = source.settings.postprocessing.outputFolder, folder.hasPrefix("/"), !folder.hasPrefix(source.saveLocation + "/") {
            source.settings.postprocessing.outputFolder = nil
        }
        change?.apply(&source)
        let copy = ProjectDuplicationRequest(project: source, suggestedName: request.suggestedName, parentFolder: request.parentFolder)
        let duplicate = try await library.duplicate(copy, name: name, parentFolder: parentFolder, resetFrom: change?.stage, configData: configData)
        runner.failedStagesByProject[duplicate.id] = []
        if let change {
            mutateProject(duplicate.id) { $0.reconcileAfterOutputReset() }
            change.completion?()
        }
    }

    func importProject() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "Import"
        panel.message = "Choose an existing Pinna2HRTF project folder."
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        importProject(from: folder)
    }

    func importProject(from folder: URL) {
        if showExistingProject(at: folder) { return }
        let index = library.projects.count + 1
        pendingImports += 1
        Task { @MainActor in
            defer { pendingImports -= 1 }
            do {
                let imported = try await Task.detached(priority: .userInitiated) {
                    try ProjectLibrary.importedRecord(from: folder, index: index)
                }.value
                if showExistingProject(at: folder) { return }
                guard !library.registryStore.savingBlocked else {
                    throw ProjectValidation.Failure(message: "Restore the project list before importing a project.")
                }
                runner.failedStagesByProject[imported.project.id] = []
                library.add(imported.project)
                activity.append("Imported. Checking project files…")
                if let note = imported.note { activity.append(note) }
            } catch {
                showProjectError("Couldn’t import the project.", error)
            }
        }
    }

    private func showExistingProject(at folder: URL) -> Bool {
        guard let existing = library.existingProject(at: folder) else { return false }
        library.selectedProjectID = existing.id
        library.revealSelectedProject()
        activity.append("This project is already in the list.")
        return true
    }

    func canRemoveProject(_ id: UUID) -> Bool {
        library.projects.contains { $0.id == id }
            && !runner.isBusy(id)
            && meshEditorRequest?.projectID != id
            && ppmFittingRequest?.projectID != id
            && !library.projectsBeingRemoved.contains(id)
    }
    var canRemoveSelectedProject: Bool { library.selectedProjectID.map(canRemoveProject) ?? false }

    func removeSelectedProject() {
        guard let project = library.selectedProject else { return }
        let projectID = project.id
        guard canRemoveProject(projectID) else {
            activity.append("Close the ear editor or wait for running tasks and output checks before removing this project.")
            return
        }

        switch library.removalPlan(for: project) {
        case .listOnly(let reason):
            let alert = NSAlert()
            alert.messageText = "Remove “\(project.name)” from the list?"
            alert.informativeText = reason ?? "The project has no folder on disk."
            alert.alertStyle = .warning
            alert.addButton(withTitle: "Remove").hasDestructiveAction = true
            alert.addButton(withTitle: "Cancel")
            presentProjectAlert(alert) { [self] response in
                guard response == .alertFirstButtonReturn, canRemoveProject(projectID) else { return }
                finishRemovingProject(projectID)
            }
        case .trash(let request):
            let alert = NSAlert()
            alert.messageText = "Move “\(project.name)” to the Trash?"
            alert.informativeText = "The project folder and its contents move to the Trash."
            alert.alertStyle = .warning
            alert.addButton(withTitle: "Move to Trash").hasDestructiveAction = true
            alert.addButton(withTitle: "Cancel")
            presentProjectAlert(alert) { [self] response in
                guard response == .alertFirstButtonReturn, canRemoveProject(projectID) else { return }
                library.beginRemoving(projectID)
                Task {
                    defer { library.endRemoving(projectID) }
                    do {
                        let payload = request
                        _ = try await Task.detached { try ProjectConfigDocument.request("recycle", payload) }.value
                        finishRemovingProject(projectID)
                    } catch { showProjectError("Could not remove project", error) }
                }
            }
        }
    }

    private func finishRemovingProject(_ id: UUID) {
        runner.forget(id)
        activity.forget(id)
        viewer.forget(id)
        library.removeRecord(id)
    }

    func showProjectError(_ title: String, _ error: Error) {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = (error as? ProjectConfigDocument.CommandFailure)?.reason ?? error.localizedDescription
        alert.alertStyle = .warning
        alert.addButton(withTitle: "OK")
        presentProjectAlert(alert) { _ in }
    }

    func offerSettingsReload(for projectID: UUID) {
        guard let project = library.projects.first(where: { $0.id == projectID }) else { return }
        let alert = NSAlert()
        alert.messageText = "Project settings changed for “\(project.name)”"
        alert.informativeText = "Project Settings.yaml was added, changed or removed. Reloading replaces the settings in the app if the file exists."
        alert.addButton(withTitle: "Reload")
        alert.addButton(withTitle: "Cancel")
        presentProjectAlert(alert) { [self] response in
            if response == .alertFirstButtonReturn { reloadProjectSettings(projectID) }
        }
    }

    func reloadProjectSettings(_ projectID: UUID) {
        guard let project = library.projects.first(where: { $0.id == projectID }), !runner.isBusy(projectID) else {
            activity.append("Wait for the running task to finish, then reload the project settings.", for: projectID)
            return
        }
        let folder = URL(fileURLWithPath: project.saveLocation, isDirectory: true)
        Task { @MainActor in
            do {
                let reloaded = try await Task.detached(priority: .userInitiated) {
                    let settingsURL = folder.appendingPathComponent("Project Settings.yaml")
                    guard FileManager.default.fileExists(atPath: settingsURL.path) else {
                        var reloaded = project
                        reloaded.settingsRevision = nil
                        return reloaded
                    }
                    return try ProjectConfigDocument.restore(project, from: settingsURL, folder: folder)
                }.value
                guard !runner.isBusy(projectID) else { return }
                mutateProject(projectID) { $0 = reloaded }
                activity.append("Reloaded project settings.", for: projectID)
            } catch {
                showProjectError("Couldn’t reload settings for “\(project.name)”.", error)
            }
        }
    }

    func presentProjectAlert(_ alert: NSAlert, completion: @escaping (NSApplication.ModalResponse) -> Void) {
        guard !isShowingProjectAlert else { queuedProjectAlerts.append((alert, completion)); return }
        isShowingProjectAlert = true
        let finish: (NSApplication.ModalResponse) -> Void = { [self] response in
            isShowingProjectAlert = false
            completion(response)
            if !isShowingProjectAlert, !queuedProjectAlerts.isEmpty {
                let next = queuedProjectAlerts.removeFirst()
                presentProjectAlert(next.alert, completion: next.completion)
            }
        }
        if let window = NSApp.mainWindow, window.attachedSheet == nil {
            alert.beginSheetModal(for: window, completionHandler: finish)
        } else {
            RunLoop.main.perform { MainActor.assumeIsolated { finish(alert.runModal()) } }
        }
    }

    func beginScanAlignment() {
        guard meshEditorRequest == nil else { editorRevealRequest = UUID(); return }
        guard let project = library.selectedProject, !selectedProjectIsRunning else { return }
        let destination = URL(fileURLWithPath: project.saveLocation).appendingPathComponent("MeshEdits/AlignedScan.ply")
        var source = project.scanPreparation.originalScanPath ?? project.scanPreparation.scanPath
        if !source.isEmpty, Self.samePath(source, destination.path) {
            let report = destination.deletingPathExtension().appendingPathExtension("json")
            guard let data = try? Data(contentsOf: report),
                  let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let original = object["source_path"] as? String,
                  !Self.samePath(original, destination.path),
                  FileManager.default.fileExists(atPath: original) else {
                meshEditorError = "The original scan for this alignment is missing. Choose the full-head scan again."; return
            }
            source = original
        }
        guard !source.isEmpty else { meshEditorError = "Choose a full-head scan first."; return }
        guard FileManager.default.fileExists(atPath: source) else {
            missingOriginalScan = source; return
        }
        if let conflict = outputLocationConflict(for: project) {
            meshEditorError = conflict; return
        }
        let url = URL(fileURLWithPath: source)
        meshEditorRequest = MeshEditorRequest(projectID: project.id, source: url, originalSource: url,
            destination: destination,
            side: nil, preparedGeneration: nil, preparedReport: nil,
            prepareLeft: project.scanPreparation.prepareLeft, prepareRight: project.scanPreparation.prepareRight)
    }

    func setHeadScan(_ path: String, align: Bool = false) {
        updateSelectedProject(completion: align ? { self.beginScanAlignment() } : nil) { project in
            guard project.scanPreparation.scanPath != path else { return }
            project.scanPreparation.scanPath = path
            project.scanPreparation.originalScanPath = nil
            project.scanPreparation.rotationDegrees = "0"
            project.scanPreparation.reviewedLeftPath = nil
            project.scanPreparation.reviewedRightPath = nil
        }
    }

    func chooseHeadScanAndAlign() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        setHeadScan(url.path, align: true)
    }

    private static func samePath(_ lhs: String, _ rhs: String) -> Bool {
        URL(fileURLWithPath: lhs).standardizedFileURL.resolvingSymlinksInPath().path
            == URL(fileURLWithPath: rhs).standardizedFileURL.resolvingSymlinksInPath().path
    }

    func beginEarEditing(_ side: EarSide) {
        guard meshEditorRequest == nil else { editorRevealRequest = UUID(); return }
        guard let project = library.selectedProject, !selectedProjectIsRunning else { return }
        guard !project.saveLocation.isEmpty else { meshEditorError = "Choose a save location first."; return }
        if let conflict = outputLocationConflict(for: project) { meshEditorError = conflict; return }
        if !project.scanPreparation.enabled {
            let path = project[ear: side]
            guard !path.isEmpty, FileManager.default.fileExists(atPath: path) else {
                meshEditorError = "Choose an existing ear mesh first."; return
            }
            let base = URL(fileURLWithPath: path)
            let source = status.latestStatus(for: project.id)?.sourceEar(side) ?? base
            meshEditorRequest = MeshEditorRequest(projectID: project.id, source: source, originalSource: base,
                destination: URL(fileURLWithPath: project.saveLocation).appendingPathComponent("MeshEdits/Individual\(side.title).stl"),
                side: side, preparedGeneration: nil, preparedReport: nil)
            return
        }
        guard let snapshot = status.latestStatus(for: project.id), snapshot.scanPreparationCurrent else {
            meshEditorError = "Run Preparation first."; return
        }
        let root = URL(fileURLWithPath: project.saveLocation)
        let reportURL = root.appendingPathComponent("Prepared/mesh_preparation.json")
        guard let data = try? Data(contentsOf: reportURL),
              let report = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let generation = report["generation"] as? String else {
            meshEditorError = "The report from Preparation is missing. Run Preparation again."; return
        }
        let base = root.appendingPathComponent("Prepared/\(side.title).stl")
        let reviewed = project.scanPreparation.earEdit(side)
        let source = snapshot.side(side)?.earEditCurrent == true ? reviewed.map { URL(fileURLWithPath: $0) } ?? base : base
        meshEditorRequest = MeshEditorRequest(projectID: project.id, source: source, originalSource: base,
            destination: root.appendingPathComponent("MeshEdits/\(side.title).stl"), side: side,
            preparedGeneration: generation, preparedReport: reportURL)
    }

    func beginManualPPMFitting(_ side: EarSide) {
        guard ppmFittingRequest == nil else { editorRevealRequest = UUID(); return }
        guard let project = library.selectedProject, !selectedProjectIsRunning else { return }
        guard !project.saveLocation.isEmpty else {
            ppmFittingError = "Choose a project save location first."; return
        }
        let snapshot = status.latestStatus(for: project.id)
        if project.scanPreparation.enabled && snapshot?.scanPreparationCurrent != true {
            ppmFittingError = "Run Preparation first."; return
        }
        guard let target = snapshot?.sourceEar(side),
              FileManager.default.fileExists(atPath: target.path),
              let identity = MeshIdentity.of(target) else {
            ppmFittingError = "Choose or prepare a valid \(side.rawValue) ear mesh first."; return
        }
        guard ["stl", "ply"].contains(target.pathExtension.lowercased()) else {
            ppmFittingError = "Manual PPM fitting requires an STL or PLY ear mesh."; return
        }
        if let conflict = outputLocationConflict(for: project) {
            ppmFittingError = conflict; return
        }
        let folder = URL(fileURLWithPath: project.saveLocation).appendingPathComponent("Manual PPM", isDirectory: true)
        let desktopBlend = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Desktop/PPM.blend")
        let current = project.settings.manualPPMFitting
        let savedParameters = current.parametersPath(for: side).map { URL(fileURLWithPath: $0) }
        let template = current.templateBlendPath.map { URL(fileURLWithPath: $0) }
        let initialTemplate = template.flatMap { FileManager.default.fileExists(atPath: $0.path) ? $0 : nil }
            ?? (FileManager.default.fileExists(atPath: desktopBlend.path) ? desktopBlend : nil)
        ppmFittingRequest = PPMFittingRequest(
            projectID: project.id,
            side: side,
            targetMesh: target,
            sourceIdentity: identity,
            destinationMesh: folder.appendingPathComponent("\(side.title).stl"),
            destinationParameters: folder.appendingPathComponent("\(side.title).json"),
            destinationBlend: folder.appendingPathComponent("\(side.title).blend"),
            savedParameters: savedParameters.flatMap { FileManager.default.fileExists(atPath: $0.path) ? $0 : nil },
            initialTemplateBlend: initialTemplate
        )
    }

    func finishManualPPMFitting(_ request: PPMFittingRequest, templateBlendPath: String) {
        guard let index = library.projects.firstIndex(where: { $0.id == request.projectID }) else { return }
        var project = library.projects[index]
        var fitting = project.settings.manualPPMFitting
        fitting.setFit(meshPath: request.destinationMesh.path,
                       parametersPath: request.destinationParameters.path,
                       blendPath: request.destinationBlend.path,
                       sourcePath: request.targetMesh.path,
                       sourceIdentity: request.sourceIdentity,
                       for: request.side)
        if !templateBlendPath.isEmpty { fitting.templateBlendPath = templateBlendPath }
        fitting.selectedMethod = .manual
        fitting.useForPreprocessing = true
        project.settings.manualPPMFitting = fitting
        project.settings.inference.usePredictionsForPreprocessing = false
        library.projects[index] = project
        runner.recordEditorOutputs(for: project, urls: [request.destinationMesh, request.destinationParameters,
            request.destinationBlend] + (templateBlendPath.isEmpty ? [] : [URL(fileURLWithPath: templateBlendPath)]))
        library.persist()
        activity.append("Saved the manual \(request.side.rawValue) PPM fit. Simulation setup uses it until the source ear changes.", for: request.projectID)
    }

    func confirmEarInputChange(_ request: MeshEditorRequest) async throws -> Bool {
        guard request.side != nil, let project = library.projects.first(where: { $0.id == request.projectID }) else { return true }
        guard !runner.isBusy(project.id) else {
            activity.append("Stop the running task before saving the ear.", for: project.id)
            return false
        }
        do {
            let outputs = try runner.outputsFor(project, resettingOutputs: true)
            guard try await Task.detached(operation: { try outputs.hasOutputs(from: .inference) }).value else { return true }
            let alert = NSAlert()
            alert.messageText = "Reset workflow outputs?"
            alert.informativeText = "Changing the ear mesh resets generated ear models, simulation results, and SOFA exports. Prepared ears and saved editor work are kept."
            alert.alertStyle = .warning
            let reset = alert.addButton(withTitle: "Reset and Apply")
            reset.hasDestructiveAction = true
            reset.keyEquivalent = ""
            alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
            let choice: NSApplication.ModalResponse
            if let window = EditorWindowController.window(requestID: request.id), window.attachedSheet == nil {
                choice = await alert.beginSheetModal(for: window)
            } else {
                choice = alert.runModal()
            }
            guard choice == .alertFirstButtonReturn, !runner.isBusy(project.id) else { return false }
            runner.beginOutputOperation(project.id)
            defer { runner.endOutputOperation(project.id) }
            let result = await Task.detached { await outputs.reset(from: .inference) }.value
            guard result.cancelled != true else { return false }
            await withCheckedContinuation { continuation in
                reportOutputReset(result, for: project.id) { continuation.resume() }
            }
            mutateProject(project.id) { $0.reconcileAfterOutputReset() }
            if result.success {
                runner.failedStagesByProject[project.id]?.subtract(Stage.allCases.dropFirst(GeneratedOutputManifest.OutputStage.inference.order))
            }
            if let mesh = viewer.selectedMesh, !FileManager.default.fileExists(atPath: mesh.path) { viewer.resetViewer() }
            refreshArtifacts()
            return result.success
        } catch {
            activity.append("Could not check workflow outputs: \(error.localizedDescription)", for: project.id)
            throw error
        }
    }

    func finishMeshEditing(_ request: MeshEditorRequest) {
        guard let index = library.projects.firstIndex(where: { $0.id == request.projectID }) else { return }
        var project = library.projects[index]
        if let side = request.side {
            project.scanPreparation.setEarEdit(request.destination.path, side: side)
        } else {
            project.scanPreparation.prepareLeft = request.prepareLeft
            project.scanPreparation.prepareRight = request.prepareRight
            project.scanPreparation.originalScanPath = request.originalSource.path
            project.scanPreparation.scanPath = request.destination.path
            project.scanPreparation.rotationDegrees = "0"
            project.scanPreparation.reviewedLeftPath = nil
            project.scanPreparation.reviewedRightPath = nil
        }
        project.settings.preprocessing.sourcePositionInputLeft = nil
        project.settings.preprocessing.sourcePositionInputRight = nil
        runner.recordEditorOutputs(for: project, urls: [request.destination,
            request.destination.deletingPathExtension().appendingPathExtension("json")])
        library.projects[index] = project
        let resetStages = request.isAlignment ? Stage.allCases : Stage.allCases.filter { $0 != .scanPreparation }
        setStageOutcomes(resetStages, for: request.projectID, to: .ready)
        activity.append("Saved \(request.isAlignment ? "Frankfurt-aligned scan" : "reviewed ear"): \(request.destination.lastPathComponent)", for: request.projectID)
        if library.selectedProjectID == request.projectID { viewer.openMesh(request.destination, resetCamera: true) }
    }

    var nextStage: Stage? {
        guard let project = library.selectedProject else { return nil }
        return Stage.allCases.filter { ($0 != .scanPreparation || project.scanPreparation.enabled) && ($0 != .inference || project.settings.inference.usePredictionsForPreprocessing) }.first {
            ($0 == .preprocessing && preprocessingNeedsRerun(for: project)) || [.failed, .stopped].contains(project.stageOutcomes?[$0.rawValue] ?? .ready) || !(selectedProjectStatus?.completed.contains($0) ?? false)
        }
    }

    func stageBlocked(_ stage: Stage) -> Bool {
        guard let project = library.selectedProject else { return false }
        return stage == .preprocessing && project.settings.inference.usePredictionsForPreprocessing && !(selectedProjectStatus?.completed.contains(.inference) ?? false)
    }

    func canRun(stage: Stage) -> Bool { runUnavailableReason(stage: stage) == nil }

    func runUnavailableReason(stage: Stage) -> String? {
        guard let project = library.selectedProject else { return "Select a project first." }
        if meshEditorRequest != nil || ppmFittingRequest != nil { return "Finish editing before running a step." }
        if selectedProjectIsRunning { return runner.stoppingProjects.contains(project.id) ? "Waiting for the task to stop." : "Wait for the current task and output checks to finish." }
        if stage == .preprocessing && viewer.isPlacingMicrophone { return "Finish microphone placement first." }
        guard let snapshot = selectedProjectStatus, !status.isCheckingProjectFiles else { return "Checking project files…" }
        if let reason = snapshot.unavailableReasons[stage] { return reason }
        if stage == .inference, Defaults.isPackagedApp, project.settings.inference.modelCheckpoint.lowercased().hasSuffix(".pth"),
           AppPreferences.developerOverride(AppPreferences.developerPython) == nil {
            return "PyTorch checkpoints need a Python with PyTorch. Choose one in Settings > Tools > Developer mode, or select a bundled model."
        }
        return nil
    }

    func outputLocationConflict(for project: ProjectRecord) -> String? {
        guard let snapshot = status.latestStatus(for: project.id) else { return "Checking project files…" }
        return snapshot.outputLocationConflict
    }

    func preprocessingNeedsRerun(for project: ProjectRecord) -> Bool {
        selectedProjectStatus?.project == project && selectedProjectStatus?.preprocessingNeedsRerun == true
    }

    func run(stage: Stage) {
        guard let project = library.selectedProject else {
            activity.append("Create or select a project before running.")
            return
        }
        guard !runner.isBusy(project.id) else {
            activity.append("A task is already running.")
            return
        }
        if [.numcalc, .postprocessing].contains(stage), preprocessingNeedsRerun(for: project) {
            confirmRerunPreprocessing { [self] in run(stage: .preprocessing) }
            return
        }
        guard !stageBlocked(stage) else {
            activity.append("Run Mesh2PPM first.")
            return
        }
        if stage == .preprocessing, viewer.isPlacingMicrophone {
            activity.append("Finish microphone placement first.")
            return
        }
        if let reason = runUnavailableReason(stage: stage) {
            activity.append(reason)
            return
        }
        if stage == .preprocessing, !project.usesWholeHead { checkEarDistanceAndRun(project); return }
        if stage == .scanPreparation, selectedProjectStatus?.currentEarEdits.isEmpty == false {
            confirmRerunPreparation { [self] in runner.prepareAndRun(stage: stage, project: project) }
            return
        }
        runner.prepareAndRun(stage: stage, project: project)
    }

    func confirmResetSelectedProjectOutputs() {
        guard library.selectedProject != nil, !selectedProjectIsRunning, !isShowingProjectAlert else { return }
        let projectID = library.selectedProjectID
        confirmResetOutputs { [self] in
            guard library.selectedProjectID == projectID, !selectedProjectIsRunning else { return }
            resetSelectedProjectOutputs()
        }
    }

    private func confirmRerunPreparation(then run: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = "Run Preparation again?"
        alert.informativeText = "Running Preparation again replaces the prepared ears. You may need to edit them again."
        alert.alertStyle = .warning
        let rerun = alert.addButton(withTitle: "Run Preparation")
        rerun.hasDestructiveAction = true
        rerun.keyEquivalent = ""
        alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
        presentProjectAlert(alert) { response in
            if response == .alertFirstButtonReturn { run() }
        }
    }

    private func confirmRerunPreprocessing(then run: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = "Run simulation setup again?"
        alert.informativeText = "The simulation setup is out of date."
        alert.addButton(withTitle: "Run Setup")
        alert.addButton(withTitle: "Cancel")
        presentProjectAlert(alert) { response in
            if response == .alertFirstButtonReturn { run() }
        }
    }

    func confirmSimulationReset(for projectName: String) async -> Bool {
        let alert = NSAlert()
        alert.messageText = "Reset workflow outputs for “\(projectName)”?"
        alert.informativeText = "Running Simulation setup again resets outputs from Simulation setup and all following steps."
        alert.alertStyle = .warning
        let reset = alert.addButton(withTitle: "Reset Outputs")
        reset.hasDestructiveAction = true
        reset.keyEquivalent = ""
        alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
        return await withCheckedContinuation { continuation in
            presentProjectAlert(alert) { continuation.resume(returning: $0 == .alertFirstButtonReturn) }
        }
    }

    private func confirmResetOutputs(then reset: @escaping () -> Void) {
        let alert = NSAlert()
        alert.messageText = "Reset workflow outputs?"
        alert.informativeText = "Remove generated outputs from all stages? Input meshes, microphone positions, settings and project logs will be kept."
        alert.alertStyle = .warning
        alert.addButton(withTitle: "Reset Outputs").hasDestructiveAction = true
        alert.addButton(withTitle: "Cancel")
        presentProjectAlert(alert) { response in
            if response == .alertFirstButtonReturn { reset() }
        }
    }

    func resetSelectedProjectOutputs(completion: ((Bool) -> Void)? = nil) {
        guard let project = library.selectedProject else { return }
        guard !selectedProjectIsRunning else {
            activity.append("Stop the running task before resetting outputs.")
            return
        }
        do {
            let outputs = try runner.outputsFor(project, resettingOutputs: true)
            runner.beginOutputOperation(project.id)
            Task { @MainActor in
                let result = await Task.detached(priority: .userInitiated) { await outputs.reset() }.value
                runner.endOutputOperation(project.id)
                guard result.cancelled != true else { return }
                if result.success { runner.failedStagesByProject[project.id] = [] }
                mutateProject(project.id) { record in
                    record.reconcileAfterOutputReset()
                    if result.success { record.stageOutcomes = nil }
                }
                if library.selectedProjectID == project.id {
                    if result.success {
                        viewer.clearMicrophonePlacementSession()
                        viewer.resetViewer()
                    }
                    refreshArtifacts()
                }
                reportOutputReset(result, for: project.id)
                completion?(result.success)
            }
        } catch {
            reportOutputReset(.init(failure: error.localizedDescription), for: project.id)
            completion?(false)
        }
    }

    private func reportOutputReset(_ result: GeneratedOutputManifest.ResetResult, for projectID: UUID, completion: @escaping () -> Void = {}) {
        activity.append(result.summary, for: projectID)
        guard !result.success || result.modified > 0 else { completion(); return }
        let alert = NSAlert()
        alert.messageText = result.success || result.deleted > 0 ? "Some outputs were kept" : "Outputs weren’t reset"
        alert.informativeText = result.summary
        alert.alertStyle = .warning
        alert.addButton(withTitle: "OK")
        presentProjectAlert(alert) { _ in completion() }
    }
}
