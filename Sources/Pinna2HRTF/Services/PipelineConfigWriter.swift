import Foundation

enum PipelineConfigWriter {
    struct PreparedSettings: Sendable {
        let url: URL
        let revision: String
    }

    static func prepare(project: ProjectRecord, environment: EnvironmentConfig, stage: Stage? = nil) throws -> PreparedSettings {
        let status = try ProjectStatusSnapshot.load(project: project, environment: environment, projects: [], includeSolverResults: false)
        if let issue = status.reply.issues.first(where: { stage == nil || $0.stages.contains(stage!.rawValue) }) {
            throw ProjectValidation.Failure(message: issue.message)
        }
        let output = URL(fileURLWithPath: project.saveLocation)
        let manualPositions = Dictionary(uniqueKeysWithValues: EarSide.allCases.compactMap { side in status.microphonePosition(side).map { (side, $0) } })
        var prepared = project
        if project.inputHandling == .copy && project.scanPreparation.enabled {
            prepared.scanPreparation.scanPath = try copyInput(project.scanPreparation.scanPath, to: output.appendingPathComponent("Input/Scan"))
        }
        if project.inputHandling == .copy && !project.scanPreparation.enabled {
            if !project.leftEar.isEmpty {
                prepared.leftEar = try copyInput(project.leftEar, to: output.appendingPathComponent("Input/Left"))
            }
            if !project.rightEar.isEmpty {
                prepared.rightEar = try copyInput(project.rightEar, to: output.appendingPathComponent("Input/Right"))
            }
        }
        let configURL = output.appendingPathComponent("Project Settings.yaml")
        let generated = mapping(project: prepared, environment: environment, manualPositions: manualPositions)
        var request: [String: Any] = ["config": generated, "path": configURL.path, "preserve_fields": true, "merge": true]
        if let stage { request["stage"] = stage.rawValue }
        if let revision = project.settingsRevision {
            request["revision"] = revision
        } else if !FileManager.default.fileExists(atPath: configURL.path) {
            request["revision"] = NSNull()
        }
        if let preserved = project.preservedConfigJSON {
            request["preserved"] = try JSONSerialization.jsonObject(with: Data(preserved.utf8))
        }
        struct Reply: Decodable { let revision: String }
        let reply = try JSONDecoder().decode(Reply.self, from: ProjectConfigDocument.request("save", request))
        return PreparedSettings(url: configURL, revision: reply.revision)
    }

    static func copyInput(_ path: String, to folder: URL) throws -> String {
        struct Reply: Decodable { let path: String }
        let response = try ProjectConfigDocument.request("copy-input", ["source": path, "folder": folder.path], timeout: 600)
        return try JSONDecoder().decode(Reply.self, from: response).path
    }


    static func mapping(project: ProjectRecord, environment: EnvironmentConfig, manualPositions: [EarSide: ManualMicrophonePosition]? = nil) -> [String: Any] {
        let pre = project.settings.preprocessing
        var config: [String: [String: Any]] = [
            "paths": [
                "left_ear": project.leftEar.isEmpty ? NSNull() : project.leftEar, "right_ear": project.rightEar.isEmpty ? NSNull() : project.rightEar,
                "output_dir": project.saveLocation, "external_deps_dir": environment.externalDir, "mesh2hrtf_path": environment.mesh2hrtfPath ?? NSNull(),
                "numcalc_executable": environment.numcalcExecutable, "mesh_grading_executable": environment.meshGradingExecutable
            ],
            "scan_preparation": ["require_manual_review": project.scanPreparation.requireManualReview ?? false],
            "inference": ["enabled": project.settings.inference.usePredictionsForPreprocessing],
            "ui": ["ear_model_method": project.settings.manualPPMFitting.selectedMethod?.rawValue ?? NSNull()],
            "preprocessing": ["title": project.name, "skip_mesh_grading": false, "torso_mode": pre.torsoMode ?? SettingsCatalog.text("preprocessing.torso_mode")],
            "acoustic_torso": AcousticTorsoSettings.effective(project).payload,
            "numcalc": ["enabled": false],
            "postprocessing": ["enabled": false, "overwrite": true]
        ]
        for field in ProjectSettingField.all { config[field.section, default: [:]][field.key] = field.configValue(project) }
        let grid = pre.evaluationGrid?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        config["paths"]?["evaluation_grid"] = grid.isEmpty ? Defaults.evaluationGrid : grid
        for field in PreprocessingSettings.settingFields {
            guard let value = pre[keyPath: field.keyPath] else { continue }
            config["preprocessing"]?[field.config] = PreprocessingSettings.choiceFields.contains { $0.config == field.config } ? value : ProjectSettingField.number(value)
        }
        let positions = manualPositions ?? Dictionary(uniqueKeysWithValues: EarSide.allCases.compactMap { side in pre[sourcePosition: side].map { (side, $0) } })
        for side in EarSide.allCases {
            if let position = positions[side] {
                config["preprocessing"]?["source_position_input_\(side.rawValue)"] = [position.x, position.y, position.z]
            } else if pre[sourcePosition: side] == nil, project.automaticMicrophoneSides?.contains(side) == true {
                config["preprocessing"]?["source_position_input_\(side.rawValue)"] = NSNull()
            }
        }
        return config
    }
}
