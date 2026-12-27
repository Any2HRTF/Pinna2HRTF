import Foundation

enum AppPreferences {
    static let projectDirectory = "preferences.projectDirectory"
    static let inputHandling = "preferences.inputHandling"
    static let evaluationGrid = "preferences.evaluationGrid"
    static let minimumFrequency = "preferences.minimumFrequency"
    static let maximumFrequency = "preferences.maximumFrequency"
    static let frequencySteps = "preferences.frequencySteps"
    static let maxInstances = "preferences.maxInstances"
    static let maxCPULoad = "preferences.maxCPULoad"
    static let notifyAll = "preferences.notifyAll"
    static let notifyCompletion = "preferences.notifyCompletion"
    static let notifyFailure = "preferences.notifyFailure"
    static let checkForUpdates = "preferences.checkForUpdates"
    static let updateChannel = "preferences.updateChannel"
    static let skippedUpdate = "preferences.skippedUpdate"
    static let lastUpdateCheck = "preferences.lastUpdateCheck"
    static let developerMode = "preferences.developerMode"
    static let developerNumCalc = "preferences.developerNumCalc"
    static let developerMeshGrading = "preferences.developerMeshGrading"
    static let developerUV = "preferences.developerUV"
    static let developerPython = "preferences.developerPython"
    static let developerExternalDir = "preferences.developerExternalDir"
    static let developerModelConfig = "preferences.developerModelConfig"
    static let developerModelCheckpoint = "preferences.developerModelCheckpoint"
    static let developerMesh2HRTF = "preferences.developerMesh2HRTF"
    static let workflow = "preferences.workflow"
    static let showAxes = "preferences.showAxes"
    static let hrtfViewer = "preferences.hrtfViewer"
    static let hrtfViewerUpsampled = "preferences.hrtfViewerUpsampled"
    static let pressureViewer = "preferences.pressureViewer"

    static func stored<Value: Decodable>(_ type: Value.Type, forKey key: String) -> Value? {
        UserDefaults.standard.data(forKey: key).flatMap { try? JSONDecoder().decode(type, from: $0) }
    }

    static func store<Value: Encodable>(_ value: Value, forKey key: String) {
        if let data = try? JSONEncoder().encode(value) { UserDefaults.standard.set(data, forKey: key) }
    }

    struct WorkflowField {
        let key: String
        let config: String
        var rule: SettingsCatalog.Rule? { SettingsCatalog.rules.fields.first { $0.config == config } }
    }

    static let workflowFields: [WorkflowField] = [
        .init(key: "full_head_scan", config: "scan_preparation.enabled"),
        .init(key: "prepare_left", config: "scan_preparation.prepare_left"),
        .init(key: "prepare_right", config: "scan_preparation.prepare_right"),
        .init(key: "target_edge_mm", config: "scan_preparation.target_edge_mm"),
        .init(key: "left_margin_mm", config: "scan_preparation.left_margin_mm"),
        .init(key: "right_margin_mm", config: "scan_preparation.right_margin_mm"),
        .init(key: "side_min_mm", config: "scan_preparation.side_min_mm"),
        .init(key: "side_max_mm", config: "scan_preparation.side_max_mm"),
        .init(key: "source_assignment_face_count", config: "preprocessing.source_assignment_face_count"),
        .init(key: "mesh_min_edge_length", config: "preprocessing.mesh_min_edge_length"),
        .init(key: "mesh_max_edge_length", config: "preprocessing.mesh_max_edge_length"),
        .init(key: "mesh_max_error", config: "preprocessing.mesh_max_error"),
        .init(key: "mesh_gamma", config: "preprocessing.mesh_gamma"),
        .init(key: "mesh_gamma_opposite", config: "preprocessing.mesh_gamma_opposite"),
        .init(key: "skip_mesh_grading", config: "preprocessing.skip_mesh_grading"),
        .init(key: "head_width_factor", config: "preprocessing.head_width_factor"),
        .init(key: "head_height_factor", config: "preprocessing.head_height_factor"),
        .init(key: "head_taper_percent", config: "preprocessing.head_taper_percent"),
        .init(key: "torso_mode", config: "preprocessing.torso_mode"),
        .init(key: "ear_canal_closer_mode", config: "preprocessing.ear_canal_closer_mode"),
        .init(key: "ear_cut_mode", config: "preprocessing.ear_cut_mode"),
        .init(key: "ear_cut_clearance_scale", config: "preprocessing.ear_cut_clearance_scale"),
        .init(key: "projected_cut_margin", config: "preprocessing.projected_cut_margin"),
        .init(key: "seam_smoothing_iterations", config: "preprocessing.seam_smoothing_iterations"),
        .init(key: "seam_smoothing_factor", config: "preprocessing.seam_smoothing_factor"),
        .init(key: "torso_width_mm", config: "preprocessing.torso_width_mm"),
        .init(key: "torso_depth_mm", config: "preprocessing.torso_depth_mm"),
        .init(key: "torso_height_mm", config: "preprocessing.torso_height_mm"),
        .init(key: "automatic_instances", config: "numcalc.automatic_instances"),
        .init(key: "keep_computer_awake", config: "numcalc.keep_computer_awake"),
        .init(key: "adaptive_fmm_length", config: "numcalc.adaptive_fmm_length"),
        .init(key: "normalize", config: "postprocessing.normalize"),
        .init(key: "level_offset_db", config: "postprocessing.level_offset_db"),
        .init(key: "resample_hrirs", config: "postprocessing.resample_hrirs"),
        .init(key: "sampling_rate", config: "postprocessing.sampling_rate"),
        .init(key: "spatial_upsampling", config: "postprocessing.spatial_upsampling"),
        .init(key: "spatial_subdivisions", config: "postprocessing.spatial_subdivisions"),
        .init(key: "spatial_normalize", config: "postprocessing.spatial_normalize")
    ]

    static var storedWorkflow: [String: Any] {
        guard let text = UserDefaults.standard.string(forKey: workflow),
              let object = try? JSONSerialization.jsonObject(with: Data(text.utf8)) as? [String: Any] else { return [:] }
        return object
    }

    static func storeWorkflow(_ values: [String: Any]) {
        guard let data = try? JSONSerialization.data(withJSONObject: values, options: [.sortedKeys]) else { return }
        UserDefaults.standard.set(String(data: data, encoding: .utf8), forKey: workflow)
    }

    static func workflowText(_ field: WorkflowField, in stored: [String: Any] = storedWorkflow) -> String {
        switch stored[field.key] {
        case let text as String: return text
        case let number as NSNumber where CFGetTypeID(number) != CFBooleanGetTypeID(): return number.stringValue
        default: return SettingsCatalog.text(field.config)
        }
    }

    static func workflowFlag(_ field: WorkflowField, in stored: [String: Any] = storedWorkflow) -> Bool {
        (stored[field.key] as? Bool) ?? SettingsCatalog.flag(field.config)
    }

    static func workflowFormValues(_ stored: [String: Any] = storedWorkflow) -> [String: String] {
        var values: [String: String] = [:]
        for field in workflowFields {
            if let rule = field.rule { values[rule.id] = workflowText(field, in: stored) }
            else if let rule = SettingsCatalog.rules.switches.first(where: { $0.config == field.config }) { values[rule.id] = String(workflowFlag(field, in: stored)) }
        }
        values["scan.enabled"] = "true"
        for key in AcousticTorsoSettings.keys { values["acoustic_torso." + key] = AcousticTorsoSettings(config: stored["acoustic_torso"] as? [String: Any] ?? [:]).text(key) }
        return values
    }

    static func workflowPayload() -> [String: Any] {
        let stored = storedWorkflow
        let messages = SettingsCatalog.fieldMessages(workflowFormValues(stored))
        var payload: [String: Any] = [:]
        if let method = stored["ear_model_method"] as? String { payload["ear_model_method"] = method }
        if let model = stored["inference_model"] as? String { payload["inference_model"] = model }
        for field in workflowFields {
            guard stored[field.key] != nil else { continue }
            guard let rule = field.rule else {
                payload[field.key] = workflowFlag(field, in: stored)
                continue
            }
            let text = workflowText(field, in: stored).trimmingCharacters(in: .whitespacesAndNewlines)
            guard messages[rule.id] == nil else { continue }
            if rule.kind == "text" { payload[field.key] = text; continue }
            payload[field.key] = Int(text).map { $0 as Any } ?? Double(text).map { $0 as Any }
        }
        payload["acoustic_torso"] = AcousticTorsoSettings(config: stored["acoustic_torso"] as? [String: Any] ?? [:]).payload
        return payload.compactMapValues { $0 }
    }

    static var developerModel: (config: String, checkpoint: String)? {
        guard let config = developerOverride(developerModelConfig),
              let checkpoint = developerOverride(developerModelCheckpoint) else { return nil }
        return (config, checkpoint)
    }

    static func int(_ key: String, fallback: Int, range: ClosedRange<Int>) -> Int {
        let defaults = UserDefaults.standard
        guard defaults.object(forKey: key) != nil else { return fallback }
        return min(max(defaults.integer(forKey: key), range.lowerBound), range.upperBound)
    }

    static func enabled(_ key: String) -> Bool {
        UserDefaults.standard.object(forKey: key) as? Bool ?? true
    }

    static func notificationEnabled(_ key: String) -> Bool {
        enabled(notifyAll) && enabled(key)
    }

    static func developerOverride(_ key: String) -> String? {
        let defaults = UserDefaults.standard
        guard defaults.bool(forKey: developerMode),
              let value = defaults.string(forKey: key)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !value.isEmpty else { return nil }
        return (value as NSString).expandingTildeInPath
    }

    static func effectiveEnvironment(_ base: EnvironmentConfig) -> EnvironmentConfig {
        var environment = base
        if let value = developerOverride(developerNumCalc) { environment.numcalcExecutable = value }
        if let value = developerOverride(developerMeshGrading) { environment.meshGradingExecutable = value }
        if let value = developerOverride(developerUV) {
            environment.uvExecutable = value
            environment.uvIsExplicit = true
        }
        if let value = developerOverride(developerExternalDir) { environment.externalDir = value }
        if let value = developerOverride(developerPython) { environment.pythonExecutable = value }
        if let value = developerOverride(developerMesh2HRTF) {
            let nested = URL(fileURLWithPath: value).appendingPathComponent("mesh2hrtf")
            let isRoot = FileManager.default.fileExists(atPath: nested.appendingPathComponent("Mesh2Input/mesh2input.py").path)
            environment.mesh2hrtfPath = isRoot ? nested.path : value
        }
        return environment
    }
}
