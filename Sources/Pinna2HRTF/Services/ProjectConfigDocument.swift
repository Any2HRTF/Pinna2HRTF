import Foundation

enum ProjectConfigDocument {
    struct SettingsRevisionConflict: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    struct CommandFailure: LocalizedError {
        let operation: String
        let detail: String
        let reason: String?
        var errorDescription: String? { "\(operation) failed: \(reason ?? detail)" }
    }

    static var pythonURL: URL? {
        let bundled = Defaults.pipelineRoot.appendingPathComponent(".venv/bin/python")
        if Defaults.isPackagedApp { return FileManager.default.isExecutableFile(atPath: bundled.path) ? bundled : nil }
        let source = Defaults.packageRoot().appendingPathComponent(".venv/bin/python")
        for candidate in [bundled, source] where FileManager.default.isExecutableFile(atPath: candidate.path) {
            return candidate
        }
        let installed = URL(fileURLWithPath: "/Applications/Pinna2HRTF.app/Contents/Resources/.venv/bin/python")
        guard FileManager.default.isExecutableFile(atPath: installed.path) else { return nil }
        NSLog("Pinna2HRTF: no source-tree Python environment at %@ (run Set Up Python); falling back to %@", source.path, installed.path)
        return installed
    }

    static func run(_ arguments: [String], input: Data, timeout: TimeInterval = 60, operation: String = "Python operation") throws -> Data {
        guard let pythonURL else { throw ProjectValidation.Failure(message: "The bundled Python runtime is unavailable.") }
        let fm = FileManager.default
        let temporary = fm.temporaryDirectory.appendingPathComponent("pinna-config-\(UUID().uuidString)")
        try fm.createDirectory(at: temporary, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: temporary) }
        let inputURL = temporary.appendingPathComponent("input")
        let outputURL = temporary.appendingPathComponent("output")
        let errorURL = temporary.appendingPathComponent("error")
        try input.write(to: inputURL)
        fm.createFile(atPath: outputURL.path, contents: nil)
        fm.createFile(atPath: errorURL.path, contents: nil)
        let inputHandle = try FileHandle(forReadingFrom: inputURL)
        let outputHandle = try FileHandle(forWritingTo: outputURL)
        let errorHandle = try FileHandle(forWritingTo: errorURL)
        defer { try? inputHandle.close(); try? outputHandle.close(); try? errorHandle.close() }
        let process = Process()
        process.executableURL = pythonURL
        process.arguments = ["-B"] + arguments
        process.currentDirectoryURL = Defaults.pipelineRoot
        process.standardInput = inputHandle
        process.standardOutput = outputHandle
        process.standardError = errorHandle
        let exited = DispatchSemaphore(value: 0)
        process.terminationHandler = { _ in exited.signal() }
        try ProcessLauncher.shared.launch(process)
        if exited.wait(timeout: .now() + timeout) == .timedOut {
            ProcessTreeTerminator.terminate(process)
            throw ProjectValidation.Failure(message: "\(operation) took longer than \(Int(timeout)) seconds and was stopped.")
        }
        guard process.terminationStatus == 0 else {
            let detail = (try? String(contentsOf: errorURL, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "Unknown error"
            let reply = commandError(detail)
            if reply?["error"] as? String == "SettingsRevisionConflict" {
                throw SettingsRevisionConflict(message: reply?["message"] as? String ?? detail)
            }
            throw CommandFailure(operation: operation, detail: detail, reason: reply?["message"] as? String)
        }
        return try Data(contentsOf: outputURL)
    }

    static func commandError(_ text: String) -> [String: Any]? {
        let line = text.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "\n").last
        return line.flatMap { try? JSONSerialization.jsonObject(with: Data($0.utf8)) as? [String: Any] }
    }

    static func request(_ action: String, _ payload: [String: Any], timeout: TimeInterval = 60) throws -> Data {
        try run(["-m", "HRTFCalculation", "project", action], input: JSONSerialization.data(withJSONObject: payload),
                timeout: timeout, operation: action)
    }

    static func bundledModels(_ models: [(config: String, checkpoint: String)]) -> [(config: String, checkpoint: String)] {
        struct Reply: Decodable { let models: [[String: String]] }
        let payload = models.map { ["model_config_file": $0.config, "model_checkpoint": $0.checkpoint] }
        guard let data = try? request("models", ["models": payload]), let reply = try? JSONDecoder().decode(Reply.self, from: data),
              reply.models.count == models.count else { return models }
        return zip(models, reply.models).map { ($1["model_config_file"] ?? $0.config, $1["model_checkpoint"] ?? $0.checkpoint) }
    }

    static func restore(_ project: ProjectRecord, from url: URL, folder: URL) throws -> ProjectRecord {
        let data = try request("load", ["path": url.path, "folder": folder.path, "as_saved": true])
        guard let reply = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let config = reply["config"] as? [String: Any], let revision = reply["revision"] as? String else {
            throw ProjectValidation.Failure(message: "Project settings must contain a mapping.")
        }
        var restored = try restore(config, into: project)
        restored.settingsRevision = url.lastPathComponent == "Project Settings.yaml" ? revision : nil
        return restored
    }

    static func restore(_ config: [String: Any], into original: ProjectRecord) throws -> ProjectRecord {
        var project = original
        project.settings = Defaults.settings
        project.scanPreparation = ScanPreparationSettings()
        func section(_ name: String) -> [String: Any] { config[name] as? [String: Any] ?? [:] }
        func text(_ name: String, _ key: String) -> String? { ProjectSettingField.text(section(name)[key]) }
        for field in ProjectSettingField.all {
            if let value = section(field.section)[field.key] { field.restore(value, into: &project) }
        }
        let paths = section("paths"), inference = section("inference")
        if inference["use_predictions_for_preprocessing"] == nil, let enabled = inference["enabled"] as? Bool {
            project.settings.inference.usePredictionsForPreprocessing = enabled
        }
        if let name = text("preprocessing", "title"), !name.isEmpty { project.name = name }
        for side in EarSide.allCases {
            if paths["\(side.rawValue)_ear"] is NSNull {
                project[ear: side] = ""
            } else if let path = text("paths", "\(side.rawValue)_ear"), FileManager.default.fileExists(atPath: path) || project[ear: side].isEmpty {
                project[ear: side] = path
            }
        }
        if let method = (section("ui")["ear_model_method"] as? String).flatMap(EarModelMethod.init(rawValue:)) {
            project.settings.selectEarModel(method)
        }
        for field in PreprocessingSettings.settingFields {
            project.settings.preprocessing[keyPath: field.keyPath] = text("preprocessing", field.config)
        }
        project.settings.preprocessing.torsoMode = text("preprocessing", "torso_mode") ?? SettingsCatalog.text("preprocessing.torso_mode")
        project.settings.acousticTorso = AcousticTorsoSettings(config: section("acoustic_torso"))
        let placed = EarSide.allCases.compactMap { side -> (EarSide, [NSNumber])? in
            guard let coordinates = section("preprocessing")["source_position_input_\(side.rawValue)"] as? [NSNumber], coordinates.count == 3 else { return nil }
            return (side, coordinates)
        }
        if !placed.isEmpty, let status = try? ProjectStatusSnapshot.load(project: project, environment: Defaults.environment(root: Defaults.runtimeRoot),
                                                                         projects: [], includeSolverResults: false) {
            for (side, coordinates) in placed {
                guard let mesh = status.preprocessingMesh(side), let identity = MeshIdentity.of(mesh) else { continue }
                project.settings.preprocessing[sourcePosition: side] = ManualMicrophonePosition(x: coordinates[0].doubleValue, y: coordinates[1].doubleValue, z: coordinates[2].doubleValue, meshPath: mesh.standardizedFileURL.path, meshIdentity: identity)
            }
        }
        project.automaticMicrophoneSides = nil
        project.preservedConfigJSON = String(data: try JSONSerialization.data(withJSONObject: config, options: [.sortedKeys]), encoding: .utf8)
        return project
    }
}

struct ProjectSettingField {
    enum Value {
        case number(WritableKeyPath<ProjectRecord, String>)
        case optionalNumber(WritableKeyPath<ProjectRecord, String?>)
        case text(WritableKeyPath<ProjectRecord, String>)
        case path(WritableKeyPath<ProjectRecord, String>)
        case optionalText(WritableKeyPath<ProjectRecord, String?>)
        case flag(WritableKeyPath<ProjectRecord, Bool>)
        case integer(WritableKeyPath<ProjectRecord, Int>)
    }

    let section: String
    let key: String
    let value: Value

    init(_ config: String, _ value: Value) {
        let parts = config.split(separator: ".").map(String.init)
        (section, key, self.value) = (parts[0], parts[1], value)
    }

    static let all: [ProjectSettingField] = [
        .init("paths.edited_left_ear", .optionalText(\.scanPreparation.individualLeftEdit)),
        .init("paths.edited_right_ear", .optionalText(\.scanPreparation.individualRightEdit)),
        .init("paths.evaluation_grid", .optionalText(\.settings.preprocessing.evaluationGrid)),
        .init("scan_preparation.enabled", .flag(\.scanPreparation.enabled)),
        .init("scan_preparation.scan_path", .path(\.scanPreparation.scanPath)),
        .init("scan_preparation.original_scan_path", .optionalText(\.scanPreparation.originalScanPath)),
        .init("scan_preparation.rotation_degrees", .number(\.scanPreparation.rotationDegrees)),
        .init("scan_preparation.reviewed_left", .optionalText(\.scanPreparation.reviewedLeftPath)),
        .init("scan_preparation.reviewed_right", .optionalText(\.scanPreparation.reviewedRightPath)),
        .init("scan_preparation.prepare_left", .flag(\.scanPreparation.prepareLeft)),
        .init("scan_preparation.prepare_right", .flag(\.scanPreparation.prepareRight)),
        .init("scan_preparation.whole_head", .flag(\.scanPreparation.preparesWholeHead)),
        .init("scan_preparation.close_holes", .flag(\.scanPreparation.closesHoles)),
        .init("scan_preparation.target_edge_mm", .number(\.scanPreparation.targetEdgeMM)),
        .init("scan_preparation.left_margin_mm", .number(\.scanPreparation.leftMarginMM)),
        .init("scan_preparation.right_margin_mm", .number(\.scanPreparation.rightMarginMM)),
        .init("scan_preparation.side_min_mm", .number(\.scanPreparation.sideMinMM)),
        .init("scan_preparation.side_max_mm", .number(\.scanPreparation.sideMaxMM)),
        .init("inference.model_config_file", .text(\.settings.inference.modelConfig)),
        .init("inference.model_checkpoint", .text(\.settings.inference.modelCheckpoint)),
        .init("inference.target_left_folder", .text(\.settings.inference.targetLeftFolder)),
        .init("inference.target_right_folder", .text(\.settings.inference.targetRightFolder)),
        .init("inference.prediction_left_folder", .text(\.settings.inference.predictionLeftFolder)),
        .init("inference.prediction_right_folder", .text(\.settings.inference.predictionRightFolder)),
        .init("inference.use_predictions_for_preprocessing", .flag(\.settings.inference.usePredictionsForPreprocessing)),
        .init("manual_ppm.enabled", .flag(\.settings.manualPPMFitting.useForPreprocessing)),
        .init("manual_ppm.left_mesh", .optionalText(\.settings.manualPPMFitting.leftMeshPath)),
        .init("manual_ppm.right_mesh", .optionalText(\.settings.manualPPMFitting.rightMeshPath)),
        .init("manual_ppm.left_parameters", .optionalText(\.settings.manualPPMFitting.leftParametersPath)),
        .init("manual_ppm.right_parameters", .optionalText(\.settings.manualPPMFitting.rightParametersPath)),
        .init("manual_ppm.left_blend", .optionalText(\.settings.manualPPMFitting.leftBlendPath)),
        .init("manual_ppm.right_blend", .optionalText(\.settings.manualPPMFitting.rightBlendPath)),
        .init("manual_ppm.left_source", .optionalText(\.settings.manualPPMFitting.leftSourcePath)),
        .init("manual_ppm.right_source", .optionalText(\.settings.manualPPMFitting.rightSourcePath)),
        .init("manual_ppm.left_source_identity", .optionalText(\.settings.manualPPMFitting.leftSourceIdentity)),
        .init("manual_ppm.right_source_identity", .optionalText(\.settings.manualPPMFitting.rightSourceIdentity)),
        .init("manual_ppm.template_blend", .optionalText(\.settings.manualPPMFitting.templateBlendPath)),
        .init("preprocessing.min_frequency", .number(\.settings.preprocessing.minFrequency)),
        .init("preprocessing.max_frequency", .number(\.settings.preprocessing.maxFrequency)),
        .init("preprocessing.frequency_step_count", .number(\.settings.preprocessing.frequencyStepCount)),
        .init("preprocessing.source_assignment_face_count", .optionalNumber(\.settings.preprocessing.sourceAssignmentFaceCount)),
        .init("preprocessing.ear_distance", .optionalNumber(\.settings.preprocessing.earDistance)),
        .init("preprocessing.head_radius_mm", .optionalNumber(\.settings.preprocessing.headRadiusMM)),
        .init("preprocessing.head_radius_factor", .optionalNumber(\.settings.preprocessing.headRadiusFactor)),
        .init("preprocessing.mesh_min_edge_length", .number(\.settings.preprocessing.meshMinEdgeLength)),
        .init("preprocessing.mesh_max_edge_length", .number(\.settings.preprocessing.meshMaxEdgeLength)),
        .init("preprocessing.mesh_max_error", .number(\.settings.preprocessing.meshMaxError)),
        .init("preprocessing.mesh_gamma", .number(\.settings.preprocessing.meshGamma)),
        .init("preprocessing.mesh_gamma_opposite", .number(\.settings.preprocessing.meshGammaOpposite)),
        .init("preprocessing.skip_mesh_grading", .flag(\.settings.preprocessing.meshGradingSkipped)),
        .init("numcalc.max_instances", .number(\.settings.numcalc.maxInstances)),
        .init("numcalc.max_cpu_load", .number(\.settings.numcalc.maxCPULoad)),
        .init("numcalc.automatic_instances", .flag(\.settings.numcalc.automaticInstances)),
        .init("numcalc.keep_computer_awake", .flag(\.settings.numcalc.keepComputerAwake)),
        .init("numcalc.adaptive_fmm_length", .flag(\.settings.numcalc.adaptiveFmmLength)),
        .init("postprocessing.output_sofa_dir", .optionalText(\.settings.postprocessing.outputFolder)),
        .init("postprocessing.normalize", .flag(\.settings.postprocessing.normalize)),
        .init("postprocessing.level_offset_db", .number(\.settings.postprocessing.levelOffsetDB)),
        .init("postprocessing.resample_hrirs", .flag(\.settings.postprocessing.resampleHrirs)),
        .init("postprocessing.sampling_rate", .number(\.settings.postprocessing.samplingRate)),
        .init("postprocessing.spatial_upsampling", .flag(\.settings.postprocessing.spatialUpsampling)),
        .init("postprocessing.spatial_subdivisions", .integer(\.settings.postprocessing.spatialSubdivisions)),
        .init("postprocessing.spatial_normalize", .flag(\.settings.postprocessing.spatialNormalize)),
        .init("project.created_with_version", .optionalText(\.createdWithVersion))
    ]

    func text(_ project: ProjectRecord) -> String {
        switch value {
        case .number(let path), .text(let path), .path(let path): project[keyPath: path]
        case .optionalNumber(let path), .optionalText(let path): project[keyPath: path] ?? ""
        case .flag(let path): String(project[keyPath: path])
        case .integer(let path): String(project[keyPath: path])
        }
    }

    func configValue(_ project: ProjectRecord) -> Any {
        switch value {
        case .number(let path): Self.number(project[keyPath: path])
        case .optionalNumber(let path): Self.number(project[keyPath: path])
        case .text(let path): project[keyPath: path]
        case .path(let path): project[keyPath: path].isEmpty ? NSNull() : project[keyPath: path]
        case .optionalText(let path): project[keyPath: path] ?? NSNull()
        case .flag(let path): project[keyPath: path]
        case .integer(let path): project[keyPath: path]
        }
    }

    func restore(_ configValue: Any, into project: inout ProjectRecord) {
        let text = Self.text(configValue)
        switch value {
        case .number(let path), .text(let path): if let text { project[keyPath: path] = text }
        case .path(let path): project[keyPath: path] = text ?? ""
        case .optionalNumber(let path), .optionalText(let path): project[keyPath: path] = text
        case .flag(let path): if let flag = configValue as? Bool { project[keyPath: path] = flag }
        case .integer(let path): if let integer = text.flatMap({ Int($0) }) { project[keyPath: path] = integer }
        }
    }

    static func text(_ value: Any?) -> String? {
        switch value {
        case let string as String: string
        case let number as NSNumber: number.stringValue
        default: nil
        }
    }

    static func number(_ value: String?) -> Any {
        let text = value?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if let integer = Int(text) { return integer }
        if let number = Double(text), number.isFinite { return number }
        return NSNull()
    }
}
