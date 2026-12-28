import Foundation

struct ProjectStatusSnapshot {
    struct Reply: Decodable {
        struct StageStatus: Decodable {
            let state: StageState
            let complete: Bool
            let outdated: Bool
            let blockedReason: String?
        }
        struct Progress: Decodable { let done: Int; let total: Int }
        struct SideStatus: Decodable {
            let included: Bool
            let sourceEar: String?
            let preprocessingMesh: String?
            let earEditCurrent: Bool
            let fittable: Bool
            let fitCurrent: Bool
            let microphonePositionCurrent: Bool
            let numcalc: Progress?
        }
        struct Issue: Decodable { let id: String; let message: String; let stages: [String] }
        struct Entry: Decodable { let id: String?; let group: String?; let title: String; let path: String; let exists: Bool }

        let summary: String?
        let stages: [String: StageStatus]
        let sides: [String: SideStatus]
        let issues: [Issue]
        let numcalcStatus: String
        let artifacts: [Entry]
        let outputFolder: String?
        let outputLocationConflict: String?
        let scanPreparationCurrent: Bool
        let preprocessingNeedsRerun: Bool
        let evaluationGridMissing: Bool
        let checkingSolverResults: Bool
    }

    struct Verification: Decodable { let valid: Bool; let message: String? }

    let project: ProjectRecord
    let environment: EnvironmentConfig
    let reply: Reply

    var summary: String { reply.summary ?? "" }
    var numcalcStatus: String { reply.numcalcStatus }
    var preprocessingNeedsRerun: Bool { reply.preprocessingNeedsRerun }
    var evaluationGridMissing: Bool { reply.evaluationGridMissing }
    var checkingSolverResults: Bool { reply.checkingSolverResults }
    var scanPreparationCurrent: Bool { reply.scanPreparationCurrent }
    var outputLocationConflict: String? { reply.outputLocationConflict }
    var outputFolder: URL? { reply.outputFolder.map { URL(fileURLWithPath: $0, isDirectory: true) } }
    var issues: [(id: String, message: String)] { reply.issues.map { ($0.id, $0.message) } }
    var artifacts: [Artifact] { reply.artifacts.map { Artifact(title: $0.title, url: URL(fileURLWithPath: $0.path), cachedExists: $0.exists, key: $0.id, group: $0.group) } }
    var completed: Set<Stage> { Set(Stage.allCases.filter { reply.stages[$0.rawValue]?.complete == true }) }
    var states: [Stage: StageState] { Dictionary(uniqueKeysWithValues: Stage.allCases.map { ($0, reply.stages[$0.rawValue]?.state ?? .ready) }) }
    var unavailableReasons: [Stage: String] { Dictionary(uniqueKeysWithValues: Stage.allCases.compactMap { stage in reply.stages[stage.rawValue]?.blockedReason.map { (stage, $0) } }) }

    func side(_ side: EarSide) -> Reply.SideStatus? { reply.sides[side.rawValue] }
    func sides(where included: (Reply.SideStatus) -> Bool) -> Set<EarSide> { Set(EarSide.allCases.filter { side($0).map(included) ?? false }) }
    var fittableSides: Set<EarSide> { sides { $0.fittable } }
    var validFitSides: Set<EarSide> { sides { $0.fitCurrent } }
    var currentEarEdits: Set<EarSide> { sides { $0.earEditCurrent } }
    var pipelineSides: Set<EarSide> { sides { $0.sourceEar != nil } }
    func sourceEar(_ side: EarSide) -> URL? { self.side(side)?.sourceEar.map { URL(fileURLWithPath: $0) } }
    func pipelineEar(_ side: EarSide) -> String { self.side(side)?.sourceEar ?? "" }
    func preprocessingMesh(_ side: EarSide) -> URL? { self.side(side)?.preprocessingMesh.map { URL(fileURLWithPath: $0) } }
    func microphonePosition(_ side: EarSide) -> ManualMicrophonePosition? {
        self.side(side)?.microphonePositionCurrent == true ? project.settings.preprocessing[sourcePosition: side] : nil
    }

    static func configuredPreviewArtifacts(for project: ProjectRecord) -> [Artifact] {
        var files: [Artifact] = []
        if project.scanPreparation.enabled {
            if !project.scanPreparation.scanPath.isEmpty {
                files.append(Artifact(title: "Head scan", url: URL(fileURLWithPath: project.scanPreparation.scanPath, isDirectory: false), cachedExists: true, key: "scan", group: "scan"))
            }
        } else {
            for (side, path) in [(EarSide.left, project.leftEar), (.right, project.rightEar)] where !path.isEmpty {
                files.append(Artifact(title: "\(side.rawValue.capitalized) input ear", url: URL(fileURLWithPath: path, isDirectory: false), cachedExists: true, key: "input-\(side.rawValue)", group: "input"))
            }
        }
        for side in EarSide.allCases where project.workflowMethod == .manual {
            if let path = project.settings.manualPPMFitting.meshPath(for: side), !path.isEmpty {
                files.append(Artifact(title: "\(side.rawValue.capitalized) parametric ear model", url: URL(fileURLWithPath: path, isDirectory: false), cachedExists: true, key: "parametric-\(side.rawValue)", group: "parametric"))
            }
        }
        return files
    }

    static func request(project: ProjectRecord, environment: EnvironmentConfig, projects: [ProjectRecord]) -> [String: Any] {
        var meshes: [String: Any] = [:]
        for side in EarSide.allCases {
            if let position = project.settings.preprocessing[sourcePosition: side] {
                meshes[side.rawValue] = ["path": position.meshPath, "identity": position.meshIdentity]
            }
        }
        return [
            "config": PipelineConfigWriter.mapping(project: project, environment: environment),
            "stage_outcomes": (project.stageOutcomes ?? [:]).mapValues(\.rawValue),
            "microphone_meshes": meshes,
            "form_values": ProjectValidation.formValues(for: project),
            "other_projects": projects.filter { $0.id != project.id }.map { ["name": $0.name, "save_location": $0.saveLocation] }
        ]
    }

    static func load(project: ProjectRecord, environment: EnvironmentConfig, projects: [ProjectRecord], includeSolverResults: Bool = true) throws -> Self {
        let payload = request(project: project, environment: environment, projects: projects)
        let data = try StatusService.shared.status(payload, includeSolverResults: includeSolverResults)
        return Self(project: project, environment: environment, reply: try decoder.decode(Reply.self, from: data))
    }

    static func verifyOutputs(stage: Stage, project: ProjectRecord, environment: EnvironmentConfig) throws {
        var payload = request(project: project, environment: environment, projects: [])
        payload["stage"] = stage.rawValue
        let verification = try decoder.decode(Verification.self, from: ProjectConfigDocument.request("verify-outputs", payload, timeout: 600))
        if !verification.valid { throw ProjectValidation.Failure(message: verification.message ?? "The stage outputs are incomplete.") }
    }

    private static var decoder: JSONDecoder {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }
}
