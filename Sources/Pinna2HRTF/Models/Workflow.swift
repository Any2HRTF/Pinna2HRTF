import Foundation
import AppKit

enum WorkflowStep: Int, CaseIterable, Identifiable {
    case inputs, prepare, earModel, head, torso, simulation, calculate, results
    var id: Int { rawValue }
    var title: String { ["Project setup", "Preparation", "Ear model", "Head model", "Torso model", "Simulation setup", "Calculation", "SOFA export"][rawValue] }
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

enum EarModelMethod: String, Codable, CaseIterable, Identifiable {
    case mesh2ppm, manual, none
    var id: String { rawValue }
    var title: String {
        switch self { case .mesh2ppm: "Mesh2PPM"; case .manual: "Manual PPM fitting"; case .none: "No ear model" }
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
            scanPreparation.enabled ? (side == .left ? scanPreparation.prepareLeft : scanPreparation.prepareRight)
                : !(side == .left ? leftEar : rightEar).isEmpty
        }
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
        case .scanPreparation: "Prepare Ears"
        case .inference: "Run Mesh2PPM"
        case .preprocessing: "Set Up Simulation"
        case .numcalc: "Calculate"
        case .postprocessing: "Export SOFA"
        }
    }
}

struct WorkflowAction {
    var title: String
    var step: WorkflowStep
    var stage: Stage? = nil
    var fit: EarSide? = nil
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
        guard let p = library.selectedProject else { return "Create or select a project" }
        if p.saveLocation.isEmpty { return "Choose save location" }
        if p.scanPreparation.enabled {
            if p.scanPreparation.scanPath.isEmpty { return "Choose full-head scan" }
            if !FileManager.default.fileExists(atPath: p.scanPreparation.scanPath) { return "Locate missing head scan" }
        }
        if workflowSides.isEmpty { return p.scanPreparation.enabled ? "Select ears to prepare" : "Choose an ear mesh" }
        if !p.scanPreparation.enabled {
            for side in workflowSides where !FileManager.default.fileExists(atPath: side == .left ? p.leftEar : p.rightEar) {
                return "Locate missing \(side.rawValue) ear"
            }
        }
        return nil
    }

    var activeWorkflowAlignment: MeshEditorRequest? {
        guard let request = meshEditorRequest, request.isAlignment, request.projectID == library.selectedProjectID else { return nil }
        return request
    }

    var workflowNextAction: WorkflowAction {
        if activeWorkflowAlignment != nil {
            return .init(title: "Save Alignment", step: .prepare, enabled: alignmentCanSave)
        }
        if let issue = workflowInputIssue { return .init(title: issue, step: library.selectedProject?.saveLocation.isEmpty == false ? .prepare : .inputs) }
        if viewer.isPlacingMicrophone { return .init(title: "Finish Microphone Placement", step: .simulation) }
        if status.isCheckingProjectFiles { return .init(title: "Checking project files…", step: workflowStep, enabled: false) }
        if let p = library.selectedProject, p.scanPreparation.enabled,
           !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false) {
            return .init(title: Stage.scanPreparation.workflowRunTitle, step: .prepare, stage: .scanPreparation, enabled: canRun(stage: .scanPreparation))
        }
        if let issue = selectedValidationIssues.first(where: { $0.id.hasPrefix("ear_edit.") }) {
            return .init(title: issue.message, step: .prepare)
        }
        if earModelMethod == nil { return .init(title: "Choose an Ear Modelling Method", step: .earModel) }
        if earModelMethod == .manual,
           let side = workflowSides.first(where: { !(selectedProjectStatus?.validFitSides.contains($0) ?? false) }) {
            return .init(title: "Fit \(side.title) Ear", step: .earModel, fit: side)
        }
        if let stage = nextStage, let step = WorkflowStep.allCases.first(where: { $0.stage == stage }) {
            return .init(title: stage.workflowRunTitle, step: step, stage: stage, enabled: canRun(stage: stage))
        }
        return .init(title: "Open Results", step: .results)
    }

    func performWorkflowAction() {
        if let id = library.selectedProjectID, runner.runningProcesses[id] != nil { stopRunningProcess(); return }
        guard !selectedProjectIsRunning else { return }
        let action = workflowNextAction
        workflowStep = action.step
        workflowRevealRequest = UUID()
        guard action.enabled else { return }
        if let request = activeWorkflowAlignment {
            EditorWindowController.saveEditor(requestID: request.id)
            return
        }
        if action.step == .results && action.stage == nil, let project = library.selectedProject {
            NSWorkspace.shared.open(ArtifactScanner.postprocessingDirectory(for: project))
        } else if let side = action.fit { beginManualPPMFitting(side) }
        else if let stage = action.stage, canRun(stage: stage) { run(stage: stage) }
    }

    func workflowSymbol(for state: String) -> String {
        if state == "Complete" { return "checkmark.circle" }
        if state == "Failed" || state == "Needs rerun" { return "exclamationmark.triangle" }
        if state.hasPrefix("Not needed") || state.hasPrefix("Optional") { return "minus.circle" }
        if state == "Ready" || state.hasPrefix("Running") { return "play.circle" }
        return "circle"
    }

    func workflowStatus(_ step: WorkflowStep) -> String {
        guard let project = library.selectedProject else { return "Needs input" }
        if step == .inputs { return project.saveLocation.isEmpty ? "Needs input" : "Complete" }
        if step == .head || step == .torso {
            if workflowSides.isEmpty { return "Awaiting preparation" }
            let values = ProjectValidation.formValues(for: project)
            let prefixes = step == .head ? ["head.", "attachment."] : ["torso.", "acoustic_torso."]
            let invalid = values.keys.contains { id in
                (prefixes.contains { id.hasPrefix($0) } || (step == .head && id == "mesh2hrtf.ear_distance")) && SettingsCatalog.check(values, id: id) != nil
            }
            return invalid ? "Needs input" : "Complete"
        }
        if step == .prepare {
            if workflowInputIssue != nil { return "Needs input" }
            if project.scanPreparation.enabled {
                let scanState = status.stageStates[.scanPreparation] ?? .ready
                if scanState == .running { return "Running…" }
                if scanState == .failed { return "Failed" }
                if scanState == .stopped { return "Stopped" }
                if !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false) {
                    return canRun(stage: .scanPreparation) ? "Ready" : "Needs input"
                }
            }
            return "Complete"
        }
        if step == .earModel {
            if workflowInputIssue != nil || (project.scanPreparation.enabled && !(selectedProjectStatus?.completed.contains(.scanPreparation) ?? false)) {
                return "Awaiting preparation"
            }
            if earModelMethod == nil { return "Choose method" }
            if earModelMethod == EarModelMethod.none { return "Complete" }
            if earModelMethod == .manual {
                let count = workflowSides.filter { selectedProjectStatus?.validFitSides.contains($0) ?? false }.count
                return !workflowSides.isEmpty && count == workflowSides.count ? "Complete" : "Needs fit · \(count)/\(workflowSides.count)"
            }
            let inferenceState = status.stageStates[.inference] ?? .ready
            if inferenceState == .running { return "Running…" }
            if inferenceState == .failed { return "Failed" }
            if inferenceState == .stopped { return "Stopped" }
            if selectedProjectStatus?.completed.contains(.inference) == true { return "Complete" }
            return canRun(stage: .inference) ? "Ready" : "Needs input"
        }
        guard let stage = step.stage else { return "Ready" }
        let state = status.stageStates[stage] ?? .ready
        if state == .running { return "Running…" }
        if state == .failed { return "Failed" }
        if state == .stopped { return "Stopped" }
        if step.rawValue >= WorkflowStep.simulation.rawValue && preprocessingNeedsRerun(for: project) { return "Needs rerun" }
        if selectedProjectStatus?.completed.contains(stage) ?? false { return "Complete" }
        if canRun(stage: stage) { return "Ready" }
        if let awaited = awaitedStep(before: stage) { return "Awaiting \(awaited.title.prefix(1).lowercased() + awaited.title.dropFirst())" }
        return "Needs input"
    }

    func awaitedStep(before stage: Stage) -> WorkflowStep? {
        guard let project = library.selectedProject else { return nil }
        let completed = selectedProjectStatus?.completed ?? []
        switch stage {
        case .postprocessing:
            return completed.contains(.numcalc) ? nil : .calculate
        case .numcalc:
            return completed.contains(.preprocessing) ? nil : .simulation
        case .preprocessing:
            if project.scanPreparation.enabled && !completed.contains(.scanPreparation) { return .prepare }
            if earModelMethod == .mesh2ppm && !completed.contains(.inference) { return .earModel }
            if earModelMethod == .manual && !workflowSides.allSatisfy({ selectedProjectStatus?.validFitSides.contains($0) ?? false }) { return .earModel }
            return nil
        case .scanPreparation, .inference:
            return nil
        }
    }
}
