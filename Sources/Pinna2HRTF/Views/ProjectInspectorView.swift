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
                        .formStyle(.grouped)
                        .disabled(store.selectedProjectIsRunning)
                        .safeAreaInset(edge: .bottom, spacing: 0) { WorkflowFooter(store: store) }
                        .modifier(FooterScrollEdge())
                }
            }
        }
        .onChange(of: headPreviewSettings) { if headPreviewProjectID == store.library.selectedProjectID { store.viewer.requestHeadPreview() } }
        .onChange(of: store.workflowStep) { _, step in if step == .head || step == .torso { showHeadPreview() } }
        .onChange(of: store.library.selectedProjectID) { if store.workflowStep == .head || store.workflowStep == .torso { showHeadPreview() } }
        .onChange(of: store.earDistanceFocusRequest) { store.workflowStep = .head }
    }

    private var stepList: some View {
        List(selection: Binding<WorkflowStep?>(get: { store.workflowStep }, set: { if let step = $0 { store.workflowStep = step } })) {
            ForEach(WorkflowStep.allCases) { step in
                let status = store.workflowStatus(step)
                HStack(spacing: 6) {
                    Label {
                        Text(step.title).lineLimit(1)
                    } icon: {
                        Image(systemName: store.workflowSymbol(for: status)).foregroundStyle(statusColor(status))
                    }
                    Spacer(minLength: 4)
                    Text(status)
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
        .frame(height: CGFloat(WorkflowStep.allCases.count) * 26 + 12)
        .accessibilityLabel("Workflow")
    }

    private func statusColor(_ status: String) -> Color {
        if status == "Complete" { return .green }
        if status == "Failed" { return .red }
        if status == "Stopped" || status.hasPrefix("Needs") || status == "Choose method" { return .orange }
        if status == "Ready" || status.hasPrefix("Running") { return .accentColor }
        return .secondary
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
        }
    }

    @ViewBuilder var prepareSections: some View {
        Section {
            Picker("Input", selection: binding(\.scanPreparation.enabled, default: false)) {
                Text("Full-head scan").tag(true)
                Text("Ear meshes").tag(false)
            }
            .pickerStyle(.radioGroup)
        }
        Section {
            if store.library.selectedProject?.scanPreparation.enabled == true {
                PathField("Head scan", helpID: "scan.path", text: Binding(get: { store.library.selectedProject?.scanPreparation.scanPath ?? "" }, set: { store.setHeadScan($0) }), mode: .file)
            } else {
                PathField("Left ear", helpID: "project.left_ear", text: binding(\.leftEar, default: ""), mode: .file)
                PathField("Right ear", helpID: "project.right_ear", text: binding(\.rightEar, default: ""), mode: .file)
            }
        }
        if store.library.selectedProject?.scanPreparation.enabled == true {
            Section("Head Scan") {
                LabeledContent("Alignment") {
                    Button("Align Scan…") { store.beginScanAlignment() }
                }
                LabeledContent("Prepare") {
                    HStack(spacing: 12) {
                        Toggle("Left", isOn: binding(\.scanPreparation.prepareLeft, default: false))
                            .accessibilityLabel("Prepare left ear")
                        Toggle("Right", isOn: binding(\.scanPreparation.prepareRight, default: false))
                            .accessibilityLabel("Prepare right ear")
                    }
                    .toggleStyle(.checkbox)
                }
                DisclosureGroup("Ear Cropping & Remeshing") {
                    Toggle("Review ears before continuing", isOn: Binding(get: { store.library.selectedProject?.scanPreparation.requireManualReview ?? false },
                                                                          set: { value in store.updateSelectedProject { $0.scanPreparation.requireManualReview = value } }))
                    LabeledTextField("Target edge (mm)", helpID: "scan.target_edge", text: binding(\.scanPreparation.targetEdgeMM, default: ""))
                    LabeledTextField("Left crop margin (mm)", helpID: "scan.left_margin", text: binding(\.scanPreparation.leftMarginMM, default: ""))
                    LabeledTextField("Right crop margin (mm)", helpID: "scan.right_margin", text: binding(\.scanPreparation.rightMarginMM, default: ""))
                    LabeledTextField("Inner crop limit (mm)", helpID: "scan.side_min", text: binding(\.scanPreparation.sideMinMM, default: ""))
                    LabeledTextField("Outer crop limit (mm)", helpID: "scan.side_max", text: binding(\.scanPreparation.sideMaxMM, default: ""))
                }
            }
        }
        if !store.workflowSides.isEmpty {
            Section("Ears") {
                ForEach(store.workflowSides) { side in
                    earRow(side)
                }
            }
        }
    }

    @ViewBuilder var earModelSections: some View {
        Section {
            Picker("Ear model", selection: Binding(get: { store.earModelMethod }, set: { if let method = $0 { store.selectEarModelMethod(method) } })) {
                ForEach(EarModelMethod.allCases) { method in
                    Text(method.title)
                        .help(SettingHelpCatalog.entry("ear_model.\(method.rawValue)")?.description ?? "")
                        .tag(Optional(method))
                }
            }
            .pickerStyle(.radioGroup)
            if store.earModelMethod == nil {
                FieldWarning("Choose one method")
            }
            switch store.earModelMethod {
            case .manual: manualPPMRows
            case .mesh2ppm: ModelPicker(selection: modelNameBinding, options: store.modelOptions, helpID: "inference.model")
            default: EmptyView()
            }
        }
        Section("Ear Canal") {
            choiceRow("Canal closure", id: "ear.canal_closure", options: [("legacy", "Direct"), ("interpolated", "Interpolated")])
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
                Button("Inspect") {
                    if let project = store.library.selectedProject, let url = ArtifactScanner.sourceEar(for: project, side: side) {
                        store.viewer.openArtifact(Artifact(title: "\(side.title) ear", url: url))
                    }
                }
                .disabled(!fittable)
                Button("Edit…") { store.beginEarEditing(side) }
                    .disabled(!fittable)
                if hasEdit {
                    Button("Use Original") {
                        store.updateSelectedProject { $0.scanPreparation.setEarEdit(nil, side: side) }
                    }
                    .help("Discard the saved edit for the \(side.rawValue) ear")
                }
            }
            .fixedSize()
        } label: {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(side.title) ear")
                if editOutdated { FieldWarning("Edit outdated") }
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
            } label: {
                Text("\(side.title) fit")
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
            HeadGeometryControls(store: store)
            LabeledTextField("Ear-to-ear radius scale", helpID: "head.radius_scale", text: preprocessingField("head.radius_scale", previewsHead: true))
            LabeledTextField("Front-to-back scale", helpID: "head.width_scale", text: preprocessingField("head.width_scale", previewsHead: true))
            LabeledTextField("Height scale", helpID: "head.height_scale", text: preprocessingField("head.height_scale", previewsHead: true))
            LabeledTextField("Head taper (%)", helpID: "head.taper_percent", text: preprocessingField("head.taper_percent", previewsHead: true))
        }
        earAttachmentSection
    }

    @ViewBuilder var torsoSections: some View {
        Section("Torso") {
            LabeledContent {
                Picker("Torso modelling", selection: torsoMode) {
                    Text("Off").tag("off")
                    Text("Geometric").tag("geometric")
                    Text("Acoustic").tag("acoustic")
                }
                .labelsHidden()
                .fixedSize()
            } label: { SettingLabel(title: "Torso modelling", helpID: "torso.mode") }
            if torsoMode.wrappedValue == "geometric" {
                LabeledTextField("Torso width (mm)", helpID: "torso.width", text: preprocessingField("torso.width", previewsHead: true))
                LabeledTextField("Torso depth (mm)", helpID: "torso.depth", text: preprocessingField("torso.depth", previewsHead: true))
                LabeledTextField("Torso height (mm)", helpID: "torso.height", text: preprocessingField("torso.height", previewsHead: true))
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
            DisclosureGroup("Ear Attachment") {
                choiceRow("Head opening", id: "attachment.cut_mode", options: [("ellipse", "Ellipse"), ("projected_footprint", "Bounding box"), ("exact", "Ear outline")])
                if earCutMode == "ellipse" { LabeledTextField("Opening clearance", helpID: "attachment.clearance", text: preprocessingField("attachment.clearance")) }
                if earCutMode == "projected_footprint" { LabeledTextField("Opening margin (mm)", helpID: "attachment.margin", text: preprocessingField("attachment.margin")) }
                LabeledTextField("Smoothing passes", helpID: "attachment.smoothing_passes", text: preprocessingField("attachment.smoothing_passes"))
                LabeledTextField("Smoothing strength", helpID: "attachment.smoothing_strength", text: preprocessingField("attachment.smoothing_strength"))
            }
        }
    }

    @ViewBuilder var simulationSections: some View {
        Section("Microphones") {
            LabeledContent("Position") {
                HStack(spacing: 6) {
                    ForEach(store.workflowSides) { side in
                        Button("Adjust \(side.title)…") { store.viewer.beginMicrophonePlacement(side) }
                            .accessibilityLabel("Adjust \(side.title) Microphone")
                            .disabled(!(store.selectedProjectStatus?.pipelineSides.contains(side) ?? false))
                    }
                }
                .fixedSize()
            }
            numberRow("Microphone faces", helpID: "mesh2hrtf.microphone_faces", value: clampedInt(text(\.settings.preprocessing.sourceAssignmentFaceCount), rule: "mesh2hrtf.microphone_faces", config: "preprocessing.source_assignment_face_count"), range: SettingsCatalog.range("mesh2hrtf.microphone_faces"))
        }
        Section("Frequencies") {
            PathField("Evaluation grid", helpID: "mesh2hrtf.evaluation_grid", text: text(\.settings.preprocessing.evaluationGrid), mode: .directory,
                      defaultName: Defaults.evaluationGrid)
            LabeledTextField("Min frequency (Hz)", helpID: "mesh2hrtf.min_frequency", text: binding(\.settings.preprocessing.minFrequency, default: ""))
            LabeledTextField("Max frequency (Hz)", helpID: "mesh2hrtf.max_frequency", text: binding(\.settings.preprocessing.maxFrequency, default: ""), validationError: validationMessage("mesh2hrtf.max_frequency"))
            numberRow("Frequency steps", helpID: "mesh2hrtf.frequency_steps", value: clampedInt(binding(\.settings.preprocessing.frequencyStepCount, default: ""), rule: "mesh2hrtf.frequency_steps", config: "preprocessing.frequency_step_count"), range: SettingsCatalog.range("mesh2hrtf.frequency_steps"))
        }
        Section {
            DisclosureGroup("Mesh Grading") {
                LabeledTextField("Min edge length (mm)", helpID: "mesh_grading.min_edge_length", text: binding(\.settings.preprocessing.meshMinEdgeLength, default: ""))
                LabeledTextField("Max edge length (mm)", helpID: "mesh_grading.max_edge_length", text: binding(\.settings.preprocessing.meshMaxEdgeLength, default: ""), validationError: validationMessage("mesh_grading.max_edge_length"))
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
            LabeledTextField("Parallel instances", helpID: "numcalc.parallel_instances", text: binding(\.settings.numcalc.maxInstances, default: ""))
            LabeledTextField("CPU limit (%)", helpID: "numcalc.cpu_limit", text: binding(\.settings.numcalc.maxCPULoad, default: ""))
            SettingToggle(title: "Adaptive FMM expansion", helpID: "numcalc.adaptive_fmm", isOn: binding(\.settings.numcalc.adaptiveFmmLength, default: true))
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
            SettingToggle(title: "Spatial upsampling", helpID: "postprocessing.spatial_upsampling", isOn: postprocessing(\.spatialUpsampling))
            if postprocessing(\.spatialUpsampling).wrappedValue {
                numberRow("Subdivision level", helpID: "postprocessing.spatial_subdivisions", value: postprocessing(\.spatialSubdivisions), range: 0...5)
                SettingToggle(title: "Normalize to frontal reference", helpID: "postprocessing.spatial_normalize", isOn: postprocessing(\.spatialNormalize))
            }
        }
        Section {
            PathField("Output folder", helpID: "postprocessing.output_folder", text: text(\.settings.postprocessing.outputFolder), mode: .directory,
                      defaultName: "HRTF", defaultPath: store.library.selectedProject.map { ArtifactScanner.postprocessingDirectory(for: $0).path })
            LabeledContent("Results") {
                Button("Open Output Folder") {
                    if let project = store.library.selectedProject { NSWorkspace.shared.open(ArtifactScanner.postprocessingDirectory(for: project)) }
                }
            }
        }
    }

    private func numberRow(_ title: String, helpID: String, value: Binding<Int>, range: ClosedRange<Int>) -> some View {
        LabeledContent {
            VStack(alignment: .trailing, spacing: 4) {
                NumberStepperField(title: title, value: value, range: range)
                if let error = validationMessage(helpID) { FieldWarning(error) }
            }
        } label: {
            SettingLabel(title: title, helpID: helpID)
        }
    }

    private var numcalcProgress: String {
        guard let status = store.selectedProjectStatus?.numcalcStatus else { return "Checking…" }
        return status.hasPrefix("NumCalc: ") ? String(status.dropFirst("NumCalc: ".count)) : status
    }

    func validationMessage(_ id: String) -> String? {
        store.selectedValidationIssues.first { $0.id == id }?.message
    }

    func canFitManually(_ side: EarSide) -> Bool {
        (store.selectedProjectStatus?.fittableSides.contains(side) ?? false) && !store.selectedProjectIsRunning
    }

    func manualPPMStatus(for side: EarSide) -> String {
        guard let project = store.library.selectedProject,
              project.settings.manualPPMFitting.meshPath(for: side) != nil else { return "Not fitted" }
        guard let status = store.selectedProjectStatus else { return "Checking…" }
        return status.validFitSides.contains(side) ? "Fitted" : "Refit needed"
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
        Binding(
            get: { store.selectedModelName(for: store.library.selectedProject) },
            set: { value in store.setSelectedModelName(value) }
        )
    }

    func preprocessingBinding(_ keyPath: WritableKeyPath<PreprocessingSettings, String>) -> Binding<String> {
        Binding(
            get: { store.library.selectedProject?.settings.preprocessing[keyPath: keyPath] ?? "" },
            set: { value in store.updateSelectedProject { $0.settings.preprocessing[keyPath: keyPath] = value } }
        )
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

    private var torsoMode: Binding<String> {
        text(\.settings.preprocessing.torsoMode, default: SettingsCatalog.text("preprocessing.torso_mode"), previewsHead: true)
    }
}

private struct FooterScrollEdge: ViewModifier {
    @ViewBuilder func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content.scrollEdgeEffectStyle(.hard, for: .bottom)
        } else {
            content
        }
    }
}
