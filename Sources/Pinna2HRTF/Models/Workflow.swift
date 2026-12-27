import SwiftUI

enum WorkflowStep: Int, CaseIterable, Identifiable {
    case inputs, prepare, earModel, head, torso, simulation, calculate, results
    var id: Int { rawValue }
    var title: String { ["Project setup", "Preparation", "Parametric ear model", "Head model", "Torso model", "Simulation setup", "Calculation", "SOFA export"][rawValue] }
    var stage: Stage? {
        switch self {
        case .inputs, .head, .torso: nil
        case .prepare: .scanPreparation
        case .earModel: .inference
        case .simulation: .preprocessing
        case .calculate: .numcalc
        case .results: .postprocessing
        }
    }
}

enum EarModelMethod: String, Codable, Identifiable {
    case mesh2ppm, manual, none
    static let parametric: [EarModelMethod] = [.mesh2ppm, .manual]
    var id: String { rawValue }
    var title: String {
        switch self { case .mesh2ppm: "Automatic with Mesh2PPM"; case .manual: "Manual PPM fitting"; case .none: "Off" }
    }
}

extension ProjectSettings {
    mutating func selectEarModel(_ method: EarModelMethod) {
        manualPPMFitting.selectedMethod = method
        inference.usePredictionsForPreprocessing = method == .mesh2ppm
        manualPPMFitting.useForPreprocessing = method == .manual
    }
}

extension ProjectRecord {
    var includedEars: [EarSide] {
        EarSide.allCases.filter { side in
            scanPreparation.enabled ? scanPreparation.prepares(side) : !self[ear: side].isEmpty
        }
    }

    var usesWholeHead: Bool { scanPreparation.enabled && scanPreparation.preparesWholeHead }

    var workflowSteps: [WorkflowStep] {
        guard usesWholeHead else { return WorkflowStep.allCases }
        return WorkflowStep.allCases.filter { $0 != .head && ($0 != .earModel || workflowMethod != EarModelMethod.none) }
    }

    var workflowMethod: EarModelMethod? {
        let manual = settings.manualPPMFitting
        if let method = manual.selectedMethod { return method }
        if !manual.useForPreprocessing { return settings.inference.usePredictionsForPreprocessing ? .mesh2ppm : EarModelMethod.none }
        if settings.inference.usePredictionsForPreprocessing || includedEars.contains(where: { manual.meshPath(for: $0) == nil }) { return nil }
        return .manual
    }
}

extension Stage {
    var workflowRunTitle: String {
        switch self {
        case .scanPreparation: "Run Preparation"
        case .inference: "Run Mesh2PPM"
        case .preprocessing: "Run Simulation Setup"
        case .numcalc: "Run Calculation"
        case .postprocessing: "Run SOFA Export"
        }
    }
}

enum WorkflowStatus: Equatable {
    case complete, failed, stopped, running, ready, needsInput, needsRerun, chooseMethod, needsFit, awaitingPreparation, waiting

    var title: String {
        switch self {
        case .complete: "Complete"
        case .failed: "Failed"
        case .stopped: "Stopped"
        case .running: "Running…"
        case .ready: "Ready"
        case .needsInput: "Needs input"
        case .needsRerun: "Needs rerun"
        case .chooseMethod: "Choose method"
        case .needsFit: "Needs fit"
        case .awaitingPreparation: "Awaiting preparation"
        case .waiting: "Waiting"
        }
    }

    var symbol: String {
        switch self {
        case .complete: "checkmark.circle"
        case .failed, .needsRerun: "exclamationmark.triangle"
        case .ready, .running: "play.circle"
        default: "circle"
        }
    }

    var color: Color {
        switch self {
        case .complete: .green
        case .failed: .red
        case .stopped, .needsInput, .needsRerun, .needsFit, .chooseMethod: .orange
        case .ready, .running: .accentColor
        case .awaitingPreparation, .waiting: .secondary
        }
    }
}

struct WorkflowAction {
    var title: String
    var step: WorkflowStep
    var stage: Stage? = nil
    var fit: EarSide? = nil
    var placeMicrophone: EarSide? = nil
    var editEar: EarSide? = nil
    var enabled = true
}

@MainActor
extension AppStore {
    var earModelMethod: EarModelMethod? { library.selectedProject?.workflowMethod }

    func selectEarModelMethod(_ method: EarModelMethod) {
        guard !selectedProjectIsRunning else { return }
        updateSelectedProject { $0.settings.selectEarModel(method) }
    }

    var workflowSides: [EarSide] { library.selectedProject?.includedEars ?? [] }

    var workflowInputIssue: String? {
        guard let p = library.selectedProject else { return "Create or Select a Project" }
        if p.saveLocation.isEmpty { return "Choose Save Location" }
        if p.scanPreparation.enabled && !FileManager.default.fileExists(atPath: p.scanPreparation.scanPath) { return "Choose Full-Head Scan" }
        if workflowSides.isEmpty { return p.usesWholeHead ? "Select Ears to Simulate" : p.scanPreparation.enabled ? "Select Ears to Prepare" : "Choose an Ear Mesh" }
        if !p.scanPreparation.enabled && workflowSides.contains(where: { !FileManager.default.fileExists(atPath: p[ear: $0]) }) {
            return "Locate Missing Ear Mesh"
        }
        return nil
    }

    var missingMicrophoneSide: EarSide? {
        workflowSides.first { side in selectedValidationIssues.contains { $0.id == "microphone.\(side.rawValue)" } }
    }

    var activeWorkflowAlignment: MeshEditorRequest? {
        guard let request = meshEditorRequest, request.isAlignment, request.projectID == library.selectedProjectID else { return nil }
        return request
    }

    var workflowNextAction: WorkflowAction {
        if activeWorkflowAlignment != nil {
            return .init(title: "Save Alignment", step: .prepare, enabled: alignmentCanSave)
        }
        if viewer.isPlacingMicrophone {
            return .init(title: "Finish Microphone Placement", step: .simulation, enabled: viewer.pendingMicrophonePosition != nil)
        }
        if let issue = workflowInputIssue { return .init(title: issue, step: library.selectedProject?.saveLocation.isEmpty == false ? .prepare : .inputs) }
        if status.isCheckingProjectFiles { return .init(title: "Checking project files…", step: workflowStep, enabled: false) }
        if let p = library.selectedProject, p.scanPreparation.enabled,
           !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false) {
            return .init(title: Stage.scanPreparation.workflowRunTitle, step: .prepare, stage: .scanPreparation, enabled: canRun(stage: .scanPreparation))
        }
        if let side = workflowSides.first(where: { side in selectedValidationIssues.contains { $0.id == "ear_edit.\(side.rawValue)" } }) {
            return .init(title: "Edit \(side.title) Ear", step: .prepare, editEar: side)
        }
        if earModelMethod == nil { return .init(title: "Choose a Parametric Ear Model Method", step: .earModel) }
        if earModelMethod == .manual,
           let side = workflowSides.first(where: { !(selectedProjectStatus?.validFitSides.contains($0) ?? false) }) {
            return .init(title: "Fit \(side.title) Ear", step: .earModel, fit: side)
        }
        if let side = missingMicrophoneSide {
            return .init(title: "Place \(side.title) Microphone", step: .simulation, placeMicrophone: side)
        }
        if let stage = nextStage, let step = WorkflowStep.allCases.first(where: { $0.stage == stage }) {
            return .init(title: stage.workflowRunTitle, step: step, stage: stage, enabled: canRun(stage: stage))
        }
        return .init(title: "Open Results", step: .results)
    }

    func performWorkflowAction() {
        if let id = library.selectedProjectID, runner.runningProcesses[id] != nil { stopRunningProcess(); return }
        guard !selectedProjectIsRunning || activeWorkflowAlignment != nil else { return }
        let action = workflowNextAction
        workflowStep = action.step
        workflowRevealRequest = UUID()
        guard action.enabled else { return }
        if let request = activeWorkflowAlignment {
            EditorWindowController.saveEditor(requestID: request.id)
            return
        }
        if viewer.isPlacingMicrophone {
            viewer.completeMicrophonePlacement()
        } else if action.step == .results && action.stage == nil, let folder = selectedProjectStatus?.outputFolder {
            NSWorkspace.shared.open(folder)
        } else if let side = action.fit { beginManualPPMFitting(side) }
        else if let side = action.editEar { beginEarEditing(side) }
        else if let side = action.placeMicrophone { viewer.beginMicrophonePlacement(side) }
        else if let stage = action.stage, canRun(stage: stage) { run(stage: stage) }
    }

    private func runStatus(_ stage: Stage) -> WorkflowStatus? {
        switch status.stageStates[stage] ?? .ready {
        case .running: .running
        case .failed: .failed
        case .stopped: .stopped
        default: nil
        }
    }

    func workflowStatus(_ step: WorkflowStep) -> WorkflowStatus {
        guard let project = library.selectedProject else { return .needsInput }
        if step == .inputs { return project.saveLocation.isEmpty ? .needsInput : .complete }
        if step == .head || step == .torso {
            guard workflowStatus(.prepare) == .complete, !workflowSides.isEmpty else { return .awaitingPreparation }
            guard workflowStatus(.earModel) == .complete else { return .waiting }
            let prefixes = step == .head ? ["head.", "attachment."] : ["torso.", "acoustic_torso."]
            let invalid = fieldMessages.keys.contains { id in prefixes.contains { id.hasPrefix($0) } || (step == .head && id == "mesh2hrtf.ear_distance") }
            return invalid ? .needsInput : .complete
        }
        if step == .prepare {
            if workflowInputIssue != nil { return .needsInput }
            if project.scanPreparation.enabled {
                if let state = runStatus(.scanPreparation) { return state }
                if !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false) {
                    return canRun(stage: .scanPreparation) ? .ready : .needsInput
                }
            }
            return .complete
        }
        if step == .earModel {
            if workflowInputIssue != nil || (project.scanPreparation.enabled && !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false)) {
                return .awaitingPreparation
            }
            if earModelMethod == nil { return .chooseMethod }
            if earModelMethod == EarModelMethod.none { return .complete }
            if earModelMethod == .manual {
                let fitted = workflowSides.allSatisfy { selectedProjectStatus?.validFitSides.contains($0) ?? false }
                return !workflowSides.isEmpty && fitted ? .complete : .needsFit
            }
            if let state = runStatus(.inference) { return state }
            if selectedProjectStatus?.completed.contains(.inference) == true { return .complete }
            return canRun(stage: .inference) ? .ready : .needsInput
        }
        guard let stage = step.stage else { return .ready }
        if let state = runStatus(stage) { return state }
        if step.rawValue >= WorkflowStep.simulation.rawValue && preprocessingNeedsRerun(for: project) { return .needsRerun }
        if selectedProjectStatus?.completed.contains(stage) ?? false { return .complete }
        if canRun(stage: stage) { return .ready }
        if waitsForEarlierStep(stage) { return .waiting }
        return .needsInput
    }

    private func waitsForEarlierStep(_ stage: Stage) -> Bool {
        guard let project = library.selectedProject else { return false }
        let completed = selectedProjectStatus?.completed ?? []
        switch stage {
        case .postprocessing:
            return !completed.contains(.numcalc)
        case .numcalc:
            return !completed.contains(.preprocessing)
        case .preprocessing:
            if project.scanPreparation.enabled && !completed.contains(.scanPreparation) { return true }
            if earModelMethod == .mesh2ppm && !completed.contains(.inference) { return true }
            return earModelMethod == .manual && !workflowSides.allSatisfy({ selectedProjectStatus?.validFitSides.contains($0) ?? false })
        case .scanPreparation, .inference:
            return false
        }
    }
}
