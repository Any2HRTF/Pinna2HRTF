import Foundation

enum Stage: String, CaseIterable, Identifiable, Codable {
    case scanPreparation = "scan-preparation"
    case inference
    case preprocessing
    case numcalc
    case postprocessing

    var id: String { rawValue }

    /// The CLI command for this stage, named after its workflow step.
    var command: String {
        switch self {
        case .scanPreparation: "preparation"
        case .inference: "ear-model"
        case .preprocessing: "simulation-setup"
        case .numcalc: "calculation"
        case .postprocessing: "sofa-export"
        }
    }

    var title: String {
        switch self {
        case .scanPreparation: "Preparation"
        case .inference: "Parametric ear model"
        case .preprocessing: "Simulation setup"
        case .numcalc: "Calculation"
        case .postprocessing: "SOFA export"
        }
    }
}

enum StageState: String, Codable {
    case ready
    case running
    case failed
    case done
    case skipped
    case stopped
}

enum InputHandling: String, CaseIterable, Identifiable, Codable {
    case copy
    case reference

    var id: String { rawValue }

    var title: String {
        switch self {
        case .copy: "Copy into project"
        case .reference: "Reference original files"
        }
    }
}

enum EarSide: String, CaseIterable, Identifiable, Codable {
    case left
    case right

    var id: String { rawValue }
    var title: String { rawValue.capitalized }
}

struct ManualMicrophonePosition: Codable, Equatable {
    var x: Double
    var y: Double
    var z: Double
    var meshPath: String
    var meshIdentity: String
}

enum MeshIdentity {
    static func of(_ url: URL) -> String? {
        var freshURL = url
        freshURL.removeAllCachedResourceValues()
        guard let values = try? freshURL.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey]),
              let modified = values.contentModificationDate else { return nil }
        return "\(url.standardizedFileURL.path)|\(Int64(values.fileSize ?? -1))|\(modified.timeIntervalSince1970)"
    }
}

struct Artifact: Identifiable, Hashable {
    let title: String
    let url: URL

    var id: String { key ?? url.path }
    var cachedExists: Bool? = nil
    var key: String? = nil
    var group: String? = nil
    var exists: Bool { cachedExists ?? FileManager.default.fileExists(atPath: url.path) }
    var isPressure: Bool { url.lastPathComponent == "NC.inp" }
    var isHRTF: Bool { url.pathExtension.lowercased() == "sofa" }
    var isMesh: Bool { ["stl", "ply"].contains(url.pathExtension.lowercased()) }
    var isImage: Bool { ["jpeg", "jpg", "pdf", "png"].contains(url.pathExtension.lowercased()) }
    var systemImage: String { isPressure ? "waveform.path" : isHRTF ? "chart.xyaxis.line" : isImage ? "photo" : "cube" }
}

struct ViewerCameraState: Codable, Equatable {
    var target: [Double]? = nil
    var orientation: [Double]? = nil
    var x: Double
    var y: Double
    var z: Double
}

struct ProjectViewerState: Codable, Equatable {
    var selectedArtifactPath: String?
    var selectedArtifactKey: String?
    var cameraByArtifact: [String: ViewerCameraState] = [:]
}

struct EnvironmentConfig: Codable, Equatable {
    var uvExecutable: String
    var numcalcExecutable: String
    var meshGradingExecutable: String
    var externalDir: String
    var pythonExecutable: String?
    var uvIsExplicit: Bool?
    var mesh2hrtfPath: String?

    var effectiveMesh2HRTFPath: String {
        mesh2hrtfPath ?? URL(fileURLWithPath: externalDir).appendingPathComponent("src/Mesh2HRTF/mesh2hrtf").path
    }
}

struct ScanPreparationSettings: Codable, Equatable {
    var enabled = false
    var scanPath = ""
    var rotationDegrees = SettingsCatalog.text("scan_preparation.rotation_degrees")
    var originalScanPath: String?
    var individualLeftEdit: String?
    var individualRightEdit: String?
    private func earEditPath(_ side: EarSide) -> WritableKeyPath<Self, String?> {
        enabled ? (side == .left ? \.reviewedLeftPath : \.reviewedRightPath) : (side == .left ? \.individualLeftEdit : \.individualRightEdit)
    }
    func earEdit(_ side: EarSide) -> String? { self[keyPath: earEditPath(side)] }
    mutating func setEarEdit(_ path: String?, side: EarSide) { self[keyPath: earEditPath(side)] = path }
    func prepares(_ side: EarSide) -> Bool { side == .left ? prepareLeft : prepareRight }
    var reviewedLeftPath: String?
    var reviewedRightPath: String?
    var prepareLeft = SettingsCatalog.flag("scan_preparation.prepare_left")
    var prepareRight = SettingsCatalog.flag("scan_preparation.prepare_right")
    var targetEdgeMM = SettingsCatalog.text("scan_preparation.target_edge_mm")
    var leftMarginMM = SettingsCatalog.text("scan_preparation.left_margin_mm")
    var rightMarginMM = SettingsCatalog.text("scan_preparation.right_margin_mm")
    var sideMinMM = SettingsCatalog.text("scan_preparation.side_min_mm")
    var sideMaxMM = SettingsCatalog.text("scan_preparation.side_max_mm")
    var wholeHead: Bool?
    var closeHoles: Bool?
    var preparesWholeHead: Bool {
        get { wholeHead ?? SettingsCatalog.flag("scan_preparation.whole_head") }
        set { wholeHead = newValue }
    }
    var closesHoles: Bool {
        get { closeHoles ?? SettingsCatalog.flag("scan_preparation.close_holes") }
        set { closeHoles = newValue }
    }
}

struct InferenceSettings: Codable, Equatable {
    var modelConfig: String
    var modelCheckpoint: String
    var targetLeftFolder = SettingsCatalog.text("inference.target_left_folder")
    var targetRightFolder = SettingsCatalog.text("inference.target_right_folder")
    var predictionLeftFolder = SettingsCatalog.text("inference.prediction_left_folder")
    var predictionRightFolder = SettingsCatalog.text("inference.prediction_right_folder")
    var usePredictionsForPreprocessing = false
}

struct ManualPPMFittingSettings: Codable, Equatable {
    var selectedMethod: EarModelMethod?
    var useForPreprocessing = false
    var templateBlendPath: String?
    var leftMeshPath: String?
    var rightMeshPath: String?
    var leftParametersPath: String?
    var rightParametersPath: String?
    var leftBlendPath: String?
    var rightBlendPath: String?
    var leftSourcePath: String?
    var rightSourcePath: String?
    var leftSourceIdentity: String?
    var rightSourceIdentity: String?

    private static func fitPaths(_ side: EarSide) -> [WritableKeyPath<Self, String?>] {
        side == .left ? [\.leftMeshPath, \.leftParametersPath, \.leftBlendPath, \.leftSourcePath, \.leftSourceIdentity]
            : [\.rightMeshPath, \.rightParametersPath, \.rightBlendPath, \.rightSourcePath, \.rightSourceIdentity]
    }
    func meshPath(for side: EarSide) -> String? { self[keyPath: Self.fitPaths(side)[0]] }
    func parametersPath(for side: EarSide) -> String? { self[keyPath: Self.fitPaths(side)[1]] }
    func sourcePath(for side: EarSide) -> String? { self[keyPath: Self.fitPaths(side)[3]] }
    func sourceIdentity(for side: EarSide) -> String? { self[keyPath: Self.fitPaths(side)[4]] }

    mutating func reconcileAfterOutputReset() {
        for side in EarSide.allCases where [meshPath(for: side), parametersPath(for: side)].contains(where: { $0.map { !FileManager.default.fileExists(atPath: $0) } ?? true }) {
            for path in Self.fitPaths(side) { self[keyPath: path] = nil }
        }
        if let templateBlendPath, !FileManager.default.fileExists(atPath: templateBlendPath) {
            self.templateBlendPath = nil
        }
    }

    mutating func setFit(meshPath: String, parametersPath: String, blendPath: String, sourcePath: String,
                         sourceIdentity: String, for side: EarSide) {
        for (path, value) in zip(Self.fitPaths(side), [meshPath, parametersPath, blendPath, sourcePath, sourceIdentity]) {
            self[keyPath: path] = value
        }
    }
}

struct PreprocessingSettings: Codable, Equatable {
    var minFrequency: String {
        get { "0" }
        set {}
    }
    var maxFrequency = SettingsCatalog.text("preprocessing.max_frequency")
    var frequencyStepCount = SettingsCatalog.text("preprocessing.frequency_step_count")
    var evaluationGrid: String?
    var earDistance: String?
    var earLateralOffsetMM: String?
    var meshMinEdgeLength = SettingsCatalog.text("preprocessing.mesh_min_edge_length")
    var meshMaxEdgeLength = SettingsCatalog.text("preprocessing.mesh_max_edge_length")
    var meshMaxError = SettingsCatalog.text("preprocessing.mesh_max_error")
    var meshGamma = SettingsCatalog.text("preprocessing.mesh_gamma")
    var meshGammaOpposite = SettingsCatalog.text("preprocessing.mesh_gamma_opposite")
    var skipMeshGrading: Bool?
    var meshGradingSkipped: Bool {
        get { skipMeshGrading ?? SettingsCatalog.flag("preprocessing.skip_mesh_grading") }
        set { skipMeshGrading = newValue }
    }
    var sourceAssignmentFaceCount: String? = SettingsCatalog.text("preprocessing.source_assignment_face_count")
    var sourcePositionInputLeft: ManualMicrophonePosition?
    var sourcePositionInputRight: ManualMicrophonePosition?
    subscript(sourcePosition side: EarSide) -> ManualMicrophonePosition? {
        get { side == .left ? sourcePositionInputLeft : sourcePositionInputRight }
        set { if side == .left { sourcePositionInputLeft = newValue } else { sourcePositionInputRight = newValue } }
    }
    var headRadiusFactor: String?
    var headRadiusMM: String?
    var headWidthFactor: String?
    var headHeightFactor: String?
    var headTaperPercent: String?
    var torsoMode: String?
    var torsoWidthMM: String?
    var torsoDepthMM: String?
    var torsoHeightMM: String?
    var earCanalCloserMode: String?
    var earCutMode: String?
    var earCutClearanceScale: String?
    var projectedCutMargin: String?
    var seamSmoothingIterations: String?
    var seamSmoothingFactor: String?

    static let choiceFields: [(keyPath: WritableKeyPath<PreprocessingSettings, String?>, config: String, id: String)] = [
        (\.earCanalCloserMode, "ear_canal_closer_mode", "ear.canal_closure"),
        (\.earCutMode, "ear_cut_mode", "attachment.cut_mode")
    ]

    static let attachmentFields: [(keyPath: WritableKeyPath<PreprocessingSettings, String?>, config: String, id: String)] = [
        (\.earCutClearanceScale, "ear_cut_clearance_scale", "attachment.clearance"),
        (\.projectedCutMargin, "projected_cut_margin", "attachment.margin"),
        (\.seamSmoothingIterations, "seam_smoothing_iterations", "attachment.smoothing_passes"),
        (\.seamSmoothingFactor, "seam_smoothing_factor", "attachment.smoothing_strength")
    ]

    static let geometryFields: [(keyPath: WritableKeyPath<PreprocessingSettings, String?>, config: String, id: String)] = [
        (\.headRadiusFactor, "head_radius_factor", "head.radius_factor"),
        (\.headRadiusMM, "head_radius_mm", "head.radius_mm"),
        (\.headWidthFactor, "head_width_factor", "head.width_factor"),
        (\.headHeightFactor, "head_height_factor", "head.height_factor"),
        (\.headTaperPercent, "head_taper_percent", "head.taper_percent"),
        (\.earLateralOffsetMM, "ear_lateral_offset_mm", "head.ear_offset"),
        (\.torsoWidthMM, "torso_width_mm", "torso.width"),
        (\.torsoDepthMM, "torso_depth_mm", "torso.depth"),
        (\.torsoHeightMM, "torso_height_mm", "torso.height")
    ]

    static let settingFields = geometryFields + attachmentFields + choiceFields
}

struct NumCalcSettings: Codable, Equatable {
    var maxInstances = SettingsCatalog.text("numcalc.max_instances")
    var maxCPULoad = SettingsCatalog.text("numcalc.max_cpu_load")
    var automaticInstances = SettingsCatalog.flag("numcalc.automatic_instances")
    var keepComputerAwake = SettingsCatalog.flag("numcalc.keep_computer_awake")
    var adaptiveFmmLength = SettingsCatalog.flag("numcalc.adaptive_fmm_length")

    enum CodingKeys: String, CodingKey {
        case maxInstances
        case maxCPULoad
        case automaticInstances
        case keepComputerAwake
        case adaptiveFmmLength
    }

    init() {}

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        if let value = try container.decodeIfPresent(String.self, forKey: .maxInstances) { maxInstances = value }
        if let value = try container.decodeIfPresent(String.self, forKey: .maxCPULoad) { maxCPULoad = value }
        if let value = try container.decodeIfPresent(Bool.self, forKey: .automaticInstances) { automaticInstances = value }
        if let value = try container.decodeIfPresent(Bool.self, forKey: .keepComputerAwake) { keepComputerAwake = value }
        if let value = try container.decodeIfPresent(Bool.self, forKey: .adaptiveFmmLength) { adaptiveFmmLength = value }
    }
}

struct PostprocessingSettings: Codable, Equatable {
    var normalize = SettingsCatalog.flag("postprocessing.normalize")
    var levelOffsetDB = SettingsCatalog.text("postprocessing.level_offset_db")
    var resampleHrirs = SettingsCatalog.flag("postprocessing.resample_hrirs")
    var samplingRate = SettingsCatalog.text("postprocessing.sampling_rate")
    var outputFolder: String?
    var spatialUpsampling = SettingsCatalog.flag("postprocessing.spatial_upsampling")
    var spatialSubdivisions = SettingsCatalog.integer("postprocessing.spatial_subdivisions")
    var spatialNormalize = SettingsCatalog.flag("postprocessing.spatial_normalize")

    enum CodingKeys: String, CodingKey {
        case normalize, levelOffsetDB, resampleHrirs, samplingRate, outputFolder
        case spatialUpsampling, spatialSubdivisions, spatialNormalize
    }

    init() {}

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        if let value = try values.decodeIfPresent(Bool.self, forKey: .normalize) { normalize = value }
        if let value = try values.decodeIfPresent(String.self, forKey: .levelOffsetDB) { levelOffsetDB = value }
        if let value = try values.decodeIfPresent(Bool.self, forKey: .resampleHrirs) { resampleHrirs = value }
        if let value = try values.decodeIfPresent(String.self, forKey: .samplingRate) { samplingRate = value }
        outputFolder = try values.decodeIfPresent(String.self, forKey: .outputFolder)
        if let value = try values.decodeIfPresent(Bool.self, forKey: .spatialUpsampling) { spatialUpsampling = value }
        if let value = try values.decodeIfPresent(Int.self, forKey: .spatialSubdivisions) { spatialSubdivisions = value }
        if let value = try values.decodeIfPresent(Bool.self, forKey: .spatialNormalize) { spatialNormalize = value }
    }
}

struct ProjectSettings: Codable, Equatable {
    var inference: InferenceSettings
    var manualPPMFitting = ManualPPMFittingSettings()
    var scanPreparation: ScanPreparationSettings?
    var preprocessing = PreprocessingSettings()
    var acousticTorso: AcousticTorsoSettings?
    var numcalc = NumCalcSettings()
    var postprocessing = PostprocessingSettings()

    private enum CodingKeys: String, CodingKey {
        case inference, manualPPMFitting, scanPreparation, preprocessing, acousticTorso, numcalc, postprocessing
    }

    init(inference: InferenceSettings) {
        self.inference = inference
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        inference = try values.decode(InferenceSettings.self, forKey: .inference)
        manualPPMFitting = try values.decodeIfPresent(ManualPPMFittingSettings.self, forKey: .manualPPMFitting) ?? ManualPPMFittingSettings()
        scanPreparation = try values.decodeIfPresent(ScanPreparationSettings.self, forKey: .scanPreparation)
        preprocessing = try values.decodeIfPresent(PreprocessingSettings.self, forKey: .preprocessing) ?? PreprocessingSettings()
        acousticTorso = try values.decodeIfPresent(AcousticTorsoSettings.self, forKey: .acousticTorso)
        numcalc = try values.decodeIfPresent(NumCalcSettings.self, forKey: .numcalc) ?? NumCalcSettings()
        postprocessing = try values.decodeIfPresent(PostprocessingSettings.self, forKey: .postprocessing) ?? PostprocessingSettings()
    }
}

struct ProjectRecord: Identifiable, Codable, Equatable {
    subscript(ear side: EarSide) -> String {
        get { side == .left ? leftEar : rightEar }
        set { if side == .left { leftEar = newValue } else { rightEar = newValue } }
    }
    var id = UUID()
    var name: String
    var leftEar: String
    var rightEar: String
    var saveLocation: String
    var inputHandling: InputHandling = .copy
    var imported: Bool?
    var folderID: UUID?
    var preservedConfigJSON: String?
    var settingsRevision: String?
    var automaticMicrophoneSides: [EarSide]?
    var stageOutcomes: [String: StageState]?
    var createdWithVersion: String?
    var settings: ProjectSettings
}

extension ProjectRecord {
    mutating func reconcileAfterOutputReset() {
        settings.manualPPMFitting.reconcileAfterOutputReset()
        if var scan = settings.scanPreparation {
            if let path = scan.individualLeftEdit, !FileManager.default.fileExists(atPath: path) { scan.individualLeftEdit = nil }
            if let path = scan.individualRightEdit, !FileManager.default.fileExists(atPath: path) { scan.individualRightEdit = nil }
            if let path = scan.reviewedLeftPath, !FileManager.default.fileExists(atPath: path) { scan.reviewedLeftPath = nil }
            if let path = scan.reviewedRightPath, !FileManager.default.fileExists(atPath: path) { scan.reviewedRightPath = nil }
            if !FileManager.default.fileExists(atPath: scan.scanPath), let original = scan.originalScanPath {
                scan.scanPath = original
                scan.originalScanPath = nil
            }
            settings.scanPreparation = scan
        }
    }

    var scanPreparation: ScanPreparationSettings {
        get { settings.scanPreparation ?? ScanPreparationSettings() }
        set { settings.scanPreparation = newValue }
    }
}

struct ProjectFolder: Identifiable, Codable, Equatable {
    var id = UUID()
    var name: String
    var isExpanded = true
}

struct ProjectRegistry: Codable, Equatable {
    var projects: [ProjectRecord]
    var selectedProjectID: UUID?
    var environment: EnvironmentConfig
    var folders: [ProjectFolder] = []

    init(projects: [ProjectRecord], selectedProjectID: UUID?, environment: EnvironmentConfig, folders: [ProjectFolder] = []) {
        self.projects = projects
        self.selectedProjectID = selectedProjectID
        self.environment = environment
        self.folders = folders
    }

    private enum CodingKeys: String, CodingKey {
        case projects, selectedProjectID, environment, folders
    }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        projects = try values.decode([ProjectRecord].self, forKey: .projects)
        selectedProjectID = try values.decodeIfPresent(UUID.self, forKey: .selectedProjectID)
        environment = try values.decode(EnvironmentConfig.self, forKey: .environment)
        folders = try values.decodeIfPresent([ProjectFolder].self, forKey: .folders) ?? []
        let folderIDs = Set(folders.map(\.id))
        for index in projects.indices {
            if let id = projects[index].folderID, !folderIDs.contains(id) {
                projects[index].folderID = nil
            }
        }
    }
}
