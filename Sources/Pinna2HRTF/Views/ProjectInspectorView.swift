import SwiftUI
import AppKit

struct ProjectInspectorView: View {
    @ObservedObject var store: AppStore
    @State private var headPreviewProjectID: UUID?

    var body: some View {
        Group {
            if store.library.selectedProject == nil {
                ContentUnavailableView("No Project Selected", systemImage: "folder")
            } else {
                VStack(spacing: 0) {
                    stepList
                    Divider()
                    Form { stageContent }
                        .id(store.library.selectedProjectID)
                        .formStyle(.grouped)
                        .environment(\.fieldMessages, store.fieldMessages)
                        .environment(\.fieldCheck, FieldCheck(formValues: { store.library.selectedProject.map(ProjectValidation.formValues) ?? [:] },
                                                               scope: { store.library.selectedProjectID }))
                        .disabled(store.selectedProjectIsRunning)
                    Divider()
                    WorkflowFooter(store: store)
                }
            }
        }
        .onChange(of: headPreviewSettings) {
            store.refreshGeometry()
            if headPreviewProjectID == store.library.selectedProjectID { store.viewer.requestHeadPreview() }
        }
        .onChange(of: store.workflowStep) { _, step in if step == .head || step == .torso { showHeadPreview() } }
        .onChange(of: store.library.selectedProjectID) { if store.workflowStep == .head || store.workflowStep == .torso { showHeadPreview() } }
        .onChange(of: workflowSteps) { _, steps in if !steps.contains(store.workflowStep) { store.workflowStep = .prepare } }
        .onChange(of: store.earDistanceFocusRequest) { store.workflowStep = .head }
    }

    private var usesWholeHead: Bool { store.library.selectedProject?.usesWholeHead == true }

    private var workflowSteps: [WorkflowStep] { store.library.selectedProject?.workflowSteps ?? WorkflowStep.allCases }

    private var wholeHead: Binding<Bool> {
        Binding(get: { usesWholeHead }, set: { value in
            store.updateSelectedProject { project in
                project.scanPreparation.preparesWholeHead = value
                if value { project.settings.selectEarModel(.none) }
            }
        })
    }

    private var stepList: some View {
        List(selection: Binding<WorkflowStep?>(get: { store.workflowStep }, set: { if let step = $0 { store.workflowStep = step } })) {
            ForEach(workflowSteps) { step in
                let status = store.workflowStatus(step)
                HStack(spacing: 6) {
                    Label {
                        Text(step.title).lineLimit(1)
                    } icon: {
                        Image(systemName: status.symbol).foregroundStyle(status.color)
                    }
                    Spacer(minLength: 4)
                    Text(status.title)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                        .fixedSize()
                }
                .tag(step)
                .accessibilityElement(children: .combine)
            }
        }
        .listStyle(.inset)
        .scrollContentBackground(.hidden)
        .scrollDisabled(true)
        .frame(height: CGFloat(workflowSteps.count) * 26 + 12)
        .accessibilityLabel("Workflow")
    }

    @ViewBuilder var stageContent: some View {
        switch store.workflowStep {
        case .inputs: projectSections
        case .prepare: prepareSections
        case .earModel: earModelSections
        case .head: headSections
        case .torso: torsoSections
        case .simulation: simulationSections
        case .calculate: calculationSections
        case .results: exportSections
        }
    }

    @ViewBuilder var projectSections: some View {
        Section {
            LabeledTextField("Project name", helpID: "project.name", text: binding(\.name, default: ""))
            PathField("Save location", helpID: "project.save_location", text: binding(\.saveLocation, default: ""), mode: .directory)
            LabeledContent("Created with", value: store.library.selectedProject?.createdWithVersion.map { "Pinna2HRTF \($0)" } ?? "Unknown")
        }
    }

    @ViewBuilder var prepareSections: some View {
        Section {
            Picker("Input source", selection: binding(\.scanPreparation.enabled, default: false)) {
                Text("Full-head scan").tag(true)
                Text("Individual ear meshes").tag(false)
            }
            .pickerStyle(.radioGroup)
        }
        Section {
            if store.library.selectedProject?.scanPreparation.enabled == true {
                PathField("Full-head scan", helpID: "scan.path", text: Binding(get: { store.library.selectedProject?.scanPreparation.scanPath ?? "" }, set: { store.setHeadScan($0) }), mode: .file)
            } else {
                PathField("Left ear (optional)", helpID: "project.left_ear", text: binding(\.leftEar, default: ""), mode: .file)
                PathField("Right ear (optional)", helpID: "project.right_ear", text: binding(\.rightEar, default: ""), mode: .file)
            }
        }
        if store.library.selectedProject?.scanPreparation.enabled == true {
            Section("Head scan") {
                SettingToggle(title: "Simulate whole head", helpID: "scan.whole_head", isOn: wholeHead)
                if usesWholeHead {
                    SettingToggle(title: "Close holes", helpID: "scan.close_holes", isOn: binding(\.scanPreparation.closesHoles, default: true))
                }
                LabeledContent("Alignment") {
                    Button("Align Head Scan…") { store.beginScanAlignment() }
                }
                LabeledContent(usesWholeHead ? "Ears" : "Prepare") {
                    HStack(spacing: 12) {
                        Toggle("Left", isOn: binding(\.scanPreparation.prepareLeft, default: false))
                            .accessibilityLabel(usesWholeHead ? "Simulate left ear" : "Prepare left ear")
                        Toggle("Right", isOn: binding(\.scanPreparation.prepareRight, default: false))
                            .accessibilityLabel(usesWholeHead ? "Simulate right ear" : "Prepare right ear")
                    }
                    .toggleStyle(.checkbox)
                }
                if !usesWholeHead {
                    DisclosureGroup("Ear cropping & remeshing") {
                        SettingGroupContent {
                            LabeledTextField("Target edge length (mm)", helpID: "scan.target_edge", text: binding(\.scanPreparation.targetEdgeMM, default: ""))
                            LabeledTextField("Left crop margin (mm)", helpID: "scan.left_margin", text: binding(\.scanPreparation.leftMarginMM, default: ""))
                            LabeledTextField("Right crop margin (mm)", helpID: "scan.right_margin", text: binding(\.scanPreparation.rightMarginMM, default: ""))
                            LabeledTextField("Inner crop limit (mm)", helpID: "scan.side_min", text: binding(\.scanPreparation.sideMinMM, default: ""))
                            LabeledTextField("Outer crop limit (mm)", helpID: "scan.side_max", text: binding(\.scanPreparation.sideMaxMM, default: ""))
                        }
                    }
                }
            }
        }
        if !usesWholeHead, !store.workflowSides.isEmpty {
            Section("Ears") {
                ForEach(store.workflowSides) { side in
                    earRow(side)
                }
            }
        }
    }

    @ViewBuilder var earModelSections: some View {
        Section {
            SettingToggle(title: "Parametric ear model", helpID: "ear_model.enabled",
                          isOn: Binding(get: { store.earModelMethod != EarModelMethod.none }, set: { store.selectEarModelMethod($0 ? .mesh2ppm : .none) }))
            if store.earModelMethod != EarModelMethod.none {
                Picker("Method", selection: Binding(get: { store.earModelMethod }, set: { if let method = $0 { store.selectEarModelMethod(method) } })) {
                    ForEach(EarModelMethod.parametric) { method in
                        Text(method.title)
                            .help(SettingHelpCatalog.entry("ear_model.\(method.rawValue)")?.description ?? "")
                            .tag(Optional(method))
                    }
                }
                .pickerStyle(.radioGroup)
                if store.earModelMethod == nil {
                    FieldWarning("Choose one method")
                }
            }
            switch store.earModelMethod {
            case .manual: manualPPMRows
            case .mesh2ppm: ModelPicker(selection: modelNameBinding, options: store.modelOptions, helpID: "inference.model")
            default: EmptyView()
            }
        }
        if !usesWholeHead {
            Section("Ear canal") {
                choiceRow("Canal closure", id: "ear.canal_closure", options: [("legacy", "Direct"), ("interpolated", "Interpolated")])
            }
        }
    }

    func choiceRow(_ title: String, id: String, options: [(value: String, title: String)]) -> some View {
        HelpRow(title, helpID: id) {
            Picker(title, selection: preprocessingField(id)) {
                ForEach(options, id: \.value) { option in Text(option.title).tag(option.value) }
            }
            .labelsHidden()
            .fixedSize()
        }
    }

    private var earCutMode: String {
        store.library.selectedProject?.settings.preprocessing.earCutMode ?? SettingsCatalog.text("preprocessing.ear_cut_mode")
    }

    private func earRow(_ side: EarSide) -> some View {
        let fittable = store.selectedProjectStatus?.fittableSides.contains(side) ?? false
        let hasEdit = store.library.selectedProject?.scanPreparation.earEdit(side) != nil
        let editOutdated = hasEdit && store.selectedProjectStatus.map { !$0.currentEarEdits.contains(side) } == true
        return LabeledContent {
            HStack(spacing: 6) {
                Button("Edit…") { store.beginEarEditing(side) }
                    .disabled(!fittable)
                if hasEdit {
                    Button("Use Original Ear") {
                        store.updateSelectedProject { $0.scanPreparation.setEarEdit(nil, side: side) }
                    }
                    .help("Discard the saved edit for the \(side.rawValue) ear")
                }
            }
            .fixedSize()
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(side.title) ear")
                if editOutdated { FieldWarning("Saved edit outdated") }
            }
        }
    }

    @ViewBuilder var manualPPMRows: some View {
        ForEach(store.workflowSides) { side in
            LabeledContent {
                HStack(spacing: 8) {
                    Text(manualPPMStatus(for: side))
                        .foregroundStyle(.secondary)
                    Button("Fit…") { store.beginManualPPMFitting(side) }
                        .disabled(!canFitManually(side))
                }
                .fixedSize()
            } label: {
                Text("\(side.title) ear")
            }
        }
        if let issue = store.selectedValidationIssues.first(where: { $0.id.hasPrefix("manual_ppm") }) {
            FieldWarning(issue.message)
        }
    }

    private func showHeadPreview() {
        headPreviewProjectID = store.library.selectedProjectID
        store.viewer.requestHeadPreview()
    }

    @ViewBuilder var headSections: some View {
        Section("Head") {
            HeadGeometryControls(store: store, offset: preprocessingField("head.ear_offset", previewsHead: true))
            LabeledTextField("Head radius (mm)", helpID: "head.radius_mm", text: headRadius)
            LabeledTextField("Front-to-back factor", helpID: "head.width_factor", text: preprocessingField("head.width_factor", previewsHead: true))
            LabeledTextField("Height scaling factor", helpID: "head.height_factor", text: preprocessingField("head.height_factor", previewsHead: true))
            LabeledTextField("Head taper (%)", helpID: "head.taper_percent", text: preprocessingField("head.taper_percent", previewsHead: true))
            if let values = store.geometryValues, values.headRadius > 0 {
                HeadDimensionsView(values: values, taperPercent: (try? HeadGeometrySettings.number(preprocessingField("head.taper_percent").wrappedValue)) ?? 0)
            }
        }
        earAttachmentSection
    }

    @ViewBuilder var torsoSections: some View {
        Section("Torso") {
            LabeledContent {
                Picker("Torso modelling", selection: torsoMode) {
                    Text("Off").tag("off")
                    if !usesWholeHead || torsoMode.wrappedValue == "geometric" { Text("Geometric").tag("geometric") }
                    Text("Acoustic").tag("acoustic")
                }
                .labelsHidden()
                .fixedSize()
            } label: { SettingLabel(title: "Torso modelling", helpID: "torso.mode") }
            if torsoMode.wrappedValue == "geometric" {
                LabeledTextField("Torso width (mm)", helpID: "torso.width", text: preprocessingField("torso.width", previewsHead: true))
                LabeledTextField("Torso depth (mm)", helpID: "torso.depth", text: preprocessingField("torso.depth", previewsHead: true))
                LabeledTextField("Torso height (mm)", helpID: "torso.height", text: preprocessingField("torso.height", previewsHead: true))
                TorsoDimensionsView(width: Double(preprocessingField("torso.width").wrappedValue) ?? 0, depth: Double(preprocessingField("torso.depth").wrappedValue) ?? 0, height: Double(preprocessingField("torso.height").wrappedValue) ?? 0, neckDiameter: store.geometryValues?.neckDiameter, neckHeight: store.geometryValues?.neckHeight)
            }
            if torsoMode.wrappedValue == "acoustic" {
                AcousticTorsoControls(settings: acousticTorsoBinding)
                AcousticTorsoGridStatus(request: acousticGridStatusRequest)
                    .id(String(store.selectedProjectIsRunning))
            }
        }
    }

    @ViewBuilder var earAttachmentSection: some View {
        Section {
            DisclosureGroup("Ear attachment") {
                SettingGroupContent {
                    choiceRow("Head opening", id: "attachment.cut_mode", options: [("ellipse", "Ellipse"), ("projected_footprint", "Bounding box"), ("exact", "Ear outline")])
                    if earCutMode == "ellipse" { LabeledTextField("Opening clearance", helpID: "attachment.clearance", text: preprocessingField("attachment.clearance")) }
                    if earCutMode == "projected_footprint" { LabeledTextField("Opening margin (mm)", helpID: "attachment.margin", text: preprocessingField("attachment.margin")) }
                    LabeledTextField("Smoothing passes", helpID: "attachment.smoothing_passes", text: preprocessingField("attachment.smoothing_passes"))
                    LabeledTextField("Smoothing strength", helpID: "attachment.smoothing_strength", text: preprocessingField("attachment.smoothing_strength"))
                }
            }
        }
    }

    @ViewBuilder var simulationSections: some View {
        Section("Microphones") {
            LabeledContent("Position") {
                HStack(spacing: 6) {
                    ForEach(store.workflowSides) { side in
                        Button("\(usesWholeHead ? "Place" : "Adjust") \(side.title)…") { store.viewer.beginMicrophonePlacement(side) }
                            .accessibilityLabel("\(usesWholeHead ? "Place" : "Adjust") \(side.title) Microphone")
                            .disabled(store.viewer.isPlacingMicrophone || !(store.selectedProjectStatus?.pipelineSides.contains(side) ?? false))
                    }
                }
                .fixedSize()
            }
            numberRow("Microphone faces", helpID: "mesh2hrtf.microphone_faces", value: clampedInt(text(\.settings.preprocessing.sourceAssignmentFaceCount), rule: "mesh2hrtf.microphone_faces", config: "preprocessing.source_assignment_face_count"), range: SettingsCatalog.range("mesh2hrtf.microphone_faces"))
        }
        Section("Frequencies") {
            PathField("Evaluation grid", helpID: "mesh2hrtf.evaluation_grid", text: text(\.settings.preprocessing.evaluationGrid), mode: .directory,
                      defaultName: Defaults.evaluationGrid)
            if store.selectedProjectStatus?.evaluationGridMissing == true { FieldWarning("Evaluation grid not found") }
            LabeledTextField("Max frequency (Hz)", helpID: "mesh2hrtf.max_frequency", text: binding(\.settings.preprocessing.maxFrequency, default: ""))
            numberRow("Frequency steps (including 0 Hz)", helpID: "mesh2hrtf.frequency_steps", value: clampedInt(binding(\.settings.preprocessing.frequencyStepCount, default: ""), rule: "mesh2hrtf.frequency_steps", config: "preprocessing.frequency_step_count"), range: SettingsCatalog.range("mesh2hrtf.frequency_steps"))
            if let settings = store.library.selectedProject?.settings.preprocessing {
                FrequencySpacingRow(maximumFrequency: Int(settings.maxFrequency), steps: Int(settings.frequencyStepCount))
            }
        }
        Section {
            ToggleDisclosureGroup(title: "Mesh grading", helpID: "mesh_grading.skip", isOn: meshGrading) {
                LabeledTextField("Min edge length (mm)", helpID: "mesh_grading.min_edge_length", text: binding(\.settings.preprocessing.meshMinEdgeLength, default: ""))
                LabeledTextField("Max edge length (mm)", helpID: "mesh_grading.max_edge_length", text: binding(\.settings.preprocessing.meshMaxEdgeLength, default: ""))
                LabeledTextField("Max error (mm)", helpID: "mesh_grading.max_error", text: binding(\.settings.preprocessing.meshMaxError, default: ""))
                LabeledTextField("Gamma", helpID: "mesh_grading.gamma", text: binding(\.settings.preprocessing.meshGamma, default: ""))
                LabeledTextField("Gamma opposite", helpID: "mesh_grading.gamma_opposite", text: binding(\.settings.preprocessing.meshGammaOpposite, default: ""))
            }
        }
    }

    @ViewBuilder var calculationSections: some View {
        Section {
            LabeledContent("Progress") {
                Text(numcalcProgress).monospacedDigit()
            }
        }
        Section {
            SettingToggle(title: "Choose instances automatically", helpID: "numcalc.automatic_instances", isOn: binding(\.settings.numcalc.automaticInstances, default: false))
            if store.library.selectedProject?.settings.numcalc.automaticInstances != true {
                LabeledTextField("Parallel instances", helpID: "numcalc.parallel_instances", text: binding(\.settings.numcalc.maxInstances, default: ""))
                LabeledTextField("CPU limit (%)", helpID: "numcalc.cpu_limit", text: binding(\.settings.numcalc.maxCPULoad, default: ""))
            }
            SettingToggle(title: "Keep computer awake", helpID: "numcalc.keep_computer_awake", isOn: binding(\.settings.numcalc.keepComputerAwake, default: true))
            SettingToggle(title: "Adaptive FMM expansion length", helpID: "numcalc.adaptive_fmm", isOn: binding(\.settings.numcalc.adaptiveFmmLength, default: true))
        }
    }

    @ViewBuilder var exportSections: some View {
        Section {
            SettingToggle(title: "Apply level offset", helpID: "postprocessing.normalize", isOn: postprocessing(\.normalize))
            if postprocessing(\.normalize).wrappedValue {
                LabeledTextField("Level offset (dB)", helpID: "postprocessing.level_offset", text: postprocessing(\.levelOffsetDB))
            }
            SettingToggle(title: "Resample HRIRs", helpID: "postprocessing.resample_hrirs", isOn: postprocessing(\.resampleHrirs))
            if postprocessing(\.resampleHrirs).wrappedValue {
                LabeledTextField("Sampling rate (Hz)", helpID: "postprocessing.sampling_rate", text: postprocessing(\.samplingRate))
            }
        }
        Section {
            SettingToggle(title: "Spatially upsample HRTFs", helpID: "postprocessing.spatial_upsampling", isOn: postprocessing(\.spatialUpsampling))
            if postprocessing(\.spatialUpsampling).wrappedValue {
                numberRow("Subdivision level (0–5)", helpID: "postprocessing.spatial_subdivisions", value: postprocessing(\.spatialSubdivisions), range: SettingsCatalog.range("postprocessing.spatial_subdivisions"))
                SettingToggle(title: "Normalize to frontal reference", helpID: "postprocessing.spatial_normalize", isOn: postprocessing(\.spatialNormalize))
            }
        }
        Section {
            PathField("SOFA output folder", helpID: "postprocessing.output_folder", text: text(\.settings.postprocessing.outputFolder), mode: .directory,
                      defaultName: store.selectedProjectStatus?.outputFolder?.lastPathComponent, defaultPath: store.selectedProjectStatus?.outputFolder?.path)
            LabeledContent("Results") {
                Button("Open Output Folder") {
                    if let folder = store.selectedProjectStatus?.outputFolder { NSWorkspace.shared.open(folder) }
                }
                .disabled(store.selectedProjectStatus?.outputFolder.map { !FileManager.default.fileExists(atPath: $0.path) } ?? true)
            }
        }
    }

    private func numberRow(_ title: String, helpID: String, value: Binding<Int>, range: ClosedRange<Int>) -> some View {
        LabeledContent {
            NumberStepperField(title: title, helpID: helpID, value: value, range: range)
        } label: {
            SettingLabel(title: title, helpID: helpID)
        }
    }

    private var numcalcProgress: String {
        guard let status = store.selectedProjectStatus?.numcalcStatus else { return "Checking…" }
        return status.hasPrefix("NumCalc: ") ? String(status.dropFirst("NumCalc: ".count)) : status
    }

    func canFitManually(_ side: EarSide) -> Bool {
        (store.selectedProjectStatus?.fittableSides.contains(side) ?? false) && !store.selectedProjectIsRunning
    }

    func manualPPMStatus(for side: EarSide) -> String {
        guard let status = store.selectedProjectStatus else { return "Checking…" }
        return status.validFitSides.contains(side) ? "Current fit saved" : "Current fit required"
    }

    private func binding<Value>(_ keyPath: WritableKeyPath<ProjectRecord, Value>, default fallback: Value, previewsHead: Bool = false) -> Binding<Value> {
        Binding(get: { store.library.selectedProject?[keyPath: keyPath] ?? fallback }, set: { value in
            if previewsHead { headPreviewProjectID = store.library.selectedProjectID }
            store.updateSelectedProject { $0[keyPath: keyPath] = value }
        })
    }

    private func text(_ keyPath: WritableKeyPath<ProjectRecord, String?>, default fallback: String? = nil, previewsHead: Bool = false) -> Binding<String> {
        let value = binding(keyPath, default: nil, previewsHead: previewsHead)
        return Binding(get: { value.wrappedValue ?? fallback ?? "" }, set: { value.wrappedValue = fallback == nil && $0.isEmpty ? nil : $0 })
    }

    private func preprocessingField(_ id: String, previewsHead: Bool = false) -> Binding<String> {
        let field = PreprocessingSettings.settingFields.first { $0.id == id }!
        return text((\ProjectRecord.settings.preprocessing).appending(path: field.keyPath),
                    default: SettingsCatalog.text("preprocessing." + field.config), previewsHead: previewsHead)
    }

    private var headRadius: Binding<String> {
        Binding(get: {
            if let saved = store.library.selectedProject?.settings.preprocessing.headRadiusMM,
               let radius = try? HeadGeometrySettings.number(saved) {
                return String(format: "%.2f", locale: .posix, radius)
            }
            if let value = store.geometryValues?.headRadius {
                return String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), value)
            }
            return store.library.selectedProject?.settings.preprocessing.headRadiusMM ?? ""
        }, set: { text in
            if text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { applyHeadRadius(nil); return }
            guard let value = try? HeadGeometrySettings.number(text), value > 0,
                  value != (try? HeadGeometrySettings.number(headRadius.wrappedValue)) else { return }
            applyHeadRadius(String(value))
        })
    }

    private func applyHeadRadius(_ radius: String?) {
        store.updateSelectedProject(completion: showHeadPreview) {
            $0.settings.preprocessing.headRadiusMM = radius
            $0.settings.preprocessing.headRadiusFactor = nil
        }
    }

    private func clampedInt(_ text: Binding<String>, rule: String, config: String) -> Binding<Int> {
        let range = SettingsCatalog.range(rule)
        func clamped(_ value: Int) -> Int { min(max(value, range.lowerBound), range.upperBound) }
        return Binding(get: { clamped(Int(text.wrappedValue) ?? Int(SettingsCatalog.text(config)) ?? range.lowerBound) },
                       set: { text.wrappedValue = "\(clamped($0))" })
    }

    private func postprocessing<Value>(_ keyPath: WritableKeyPath<PostprocessingSettings, Value>) -> Binding<Value> {
        binding((\ProjectRecord.settings.postprocessing).appending(path: keyPath), default: PostprocessingSettings()[keyPath: keyPath])
    }

    var modelNameBinding: Binding<String> {
        Binding(get: { store.selectedModelName(for: store.library.selectedProject) }, set: store.setSelectedModelName)
    }

    private var headPreviewSettings: [String: String] {
        guard let settings = store.library.selectedProject?.settings.preprocessing else { return [:] }
        var values = Dictionary(uniqueKeysWithValues: PreprocessingSettings.geometryFields.map { ($0.id, settings[keyPath: $0.keyPath] ?? "") })
        values["distance"] = settings.earDistance ?? ""
        values["torso.mode"] = settings.torsoMode ?? "off"
        return values
    }

    var acousticTorsoBinding: Binding<AcousticTorsoSettings> {
        Binding(get: { store.library.selectedProject.map(AcousticTorsoSettings.effective) ?? AcousticTorsoSettings() },
                set: { value in store.updateSelectedProject { $0.settings.acousticTorso = value } })
    }

    var acousticGridStatusRequest: String {
        guard let project = store.library.selectedProject,
              let data = try? JSONSerialization.data(withJSONObject: ["config": PipelineConfigWriter.mapping(project: project, environment: store.environment)], options: .sortedKeys) else { return "{}" }
        return String(decoding: data, as: UTF8.self)
    }

    private var meshGrading: Binding<Bool> {
        let skipped = binding(\.settings.preprocessing.meshGradingSkipped, default: false)
        return Binding(get: { !skipped.wrappedValue }, set: { skipped.wrappedValue = !$0 })
    }

    private var torsoMode: Binding<String> {
        text(\.settings.preprocessing.torsoMode, default: SettingsCatalog.text("preprocessing.torso_mode"), previewsHead: true)
    }
}
