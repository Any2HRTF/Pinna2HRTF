struct WorkflowDefaults {
    let stored: [String: Any]

    init(_ json: String) {
        stored = (try? JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String: Any]) ?? [:]
    }

    func field(_ key: String) -> AppPreferences.WorkflowField {
        AppPreferences.workflowFields.first { $0.key == key }!
    }

    func update(_ key: String, _ value: Any) {
        var values = AppPreferences.storedWorkflow
        values[key] = value
        AppPreferences.storeWorkflow(values)
    }

    func flag(_ key: String) -> Binding<Bool> {
        Binding(get: { AppPreferences.workflowFlag(field(key), in: stored) }, set: { update(key, $0) })
    }

    func text(_ key: String) -> Binding<String> {
        Binding(get: { AppPreferences.workflowText(field(key), in: stored) }, set: { update(key, $0) })
    }

    func integer(_ key: String, fallback: Int) -> Binding<Int> {
        Binding(get: { Int(AppPreferences.workflowText(field(key), in: stored)) ?? fallback }, set: { update(key, $0) })
    }

    func numberField(_ title: String, key: String) -> some View {
        let rule = field(key).rule?.id ?? key
        return LabeledTextField(title, helpID: rule, text: text(key))
    }
}

import SwiftUI

struct ProjectDefaultsSections: View {
    @ObservedObject var store: AppStore
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""
    @State private var scanExpanded = false

    private var defaults: WorkflowDefaults { WorkflowDefaults(workflowJSON) }

    private var earModel: Binding<EarModelMethod> {
        Binding(get: { (defaults.stored["ear_model_method"] as? String).flatMap(EarModelMethod.init(rawValue:)) ?? EarModelMethod.none },
                set: { defaults.update("ear_model_method", $0.rawValue) })
    }

    private var inferenceModel: Binding<String> {
        Binding(get: { defaults.stored["inference_model"] as? String ?? AppStore.modelName(SettingsCatalog.text("inference.model_config_file")) },
                set: { defaults.update("inference_model", $0) })
    }

    private var scanEars: Binding<String> {
        Binding(get: {
            let left = defaults.flag("prepare_left").wrappedValue
            let right = defaults.flag("prepare_right").wrappedValue
            return left && right ? "both" : left ? "left" : "right"
        }, set: { choice in
            var values = AppPreferences.storedWorkflow
            values["prepare_left"] = choice != "right"
            values["prepare_right"] = choice != "left"
            AppPreferences.storeWorkflow(values)
        })
    }

    var body: some View {
        Section {
            HelpRow("Input source", helpID: "defaults.input_source") {
                Picker("Input source", selection: defaults.flag("full_head_scan")) {
                    Text("Individual ear meshes").tag(false)
                    Text("Full-head scan").tag(true)
                }
                .labelsHidden()
                .fixedSize()
            }
            HelpRow("Ears to prepare from a full-head scan", helpID: "defaults.prepared_ears") {
                Picker("Ears to prepare from a full-head scan", selection: scanEars) {
                    Text("Left and right").tag("both")
                    Text("Left only").tag("left")
                    Text("Right only").tag("right")
                }
                .labelsHidden()
                .fixedSize()
            }
            DisclosureGroup("Ear cropping & remeshing", isExpanded: $scanExpanded) {
                SettingGroupContent {
                    defaults.numberField("Target edge length (mm)", key: "target_edge_mm")
                    defaults.numberField("Left crop margin (mm)", key: "left_margin_mm")
                    defaults.numberField("Right crop margin (mm)", key: "right_margin_mm")
                    defaults.numberField("Inner crop limit (mm)", key: "side_min_mm")
                    defaults.numberField("Outer crop limit (mm)", key: "side_max_mm")
                }
            }
        } header: {
            Text("Ear preparation")
        }
        Section {
            SettingToggle(title: "Parametric ear model", helpID: "ear_model.enabled",
                          isOn: Binding(get: { earModel.wrappedValue != EarModelMethod.none }, set: { earModel.wrappedValue = $0 ? .mesh2ppm : .none }))
            if earModel.wrappedValue != EarModelMethod.none {
                HelpRow("Method", helpID: "defaults.ear_model_method") {
                    Picker("Method", selection: earModel) {
                        ForEach(EarModelMethod.parametric) { method in
                            Text(method.title).tag(method)
                        }
                    }
                    .labelsHidden()
                    .fixedSize()
                }
                if earModel.wrappedValue == .mesh2ppm {
                    ModelPicker("Mesh2PPM model", selection: inferenceModel, options: store.modelOptions, helpID: "inference.model")
                }
            }
        } header: {
            Text("Parametric ear model")
        }
        Section {
            HelpRow("Canal closure", helpID: "ear.canal_closure") {
                Picker("Canal closure", selection: defaults.text("ear_canal_closer_mode")) {
                    Text("Direct").tag("legacy")
                    Text("Interpolated").tag("interpolated")
                }
                .labelsHidden()
                .fixedSize()
            }
        } header: {
            Text("Ear canal")
        }
    }
}

struct SimulationDefaultsRows: View {
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""

    private var defaults: WorkflowDefaults { WorkflowDefaults(workflowJSON) }

    private var meshGrading: Binding<Bool> {
        let skipped = defaults.flag("skip_mesh_grading")
        return Binding(get: { !skipped.wrappedValue }, set: { skipped.wrappedValue = !$0 })
    }

    var body: some View {
        HelpRow("Microphone faces", helpID: "mesh2hrtf.microphone_faces") {
            NumberStepperField(title: "Microphone faces", helpID: "mesh2hrtf.microphone_faces", value: defaults.integer("source_assignment_face_count", fallback: SettingsCatalog.range("mesh2hrtf.microphone_faces").lowerBound),
                               range: SettingsCatalog.range("mesh2hrtf.microphone_faces"))
        }
        ToggleDisclosureGroup(title: "Mesh grading", helpID: "mesh_grading.skip", isOn: meshGrading) {
            defaults.numberField("Minimum edge length (mm)", key: "mesh_min_edge_length")
            defaults.numberField("Maximum edge length (mm)", key: "mesh_max_edge_length")
            defaults.numberField("Maximum error (mm)", key: "mesh_max_error")
            defaults.numberField("Gamma", key: "mesh_gamma")
            defaults.numberField("Gamma opposite", key: "mesh_gamma_opposite")
        }
    }
}

struct HeadTorsoDefaultsSections: View {
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""

    private var defaults: WorkflowDefaults { WorkflowDefaults(workflowJSON) }

    var body: some View {
        Section("Head model") {
            defaults.numberField("Front-to-back factor", key: "head_width_factor")
            defaults.numberField("Height scaling factor", key: "head_height_factor")
            defaults.numberField("Head taper (%)", key: "head_taper_percent")
        }
        Section {
            DisclosureGroup("Ear attachment") {
                SettingGroupContent {
                    HelpRow("Head opening", helpID: "attachment.cut_mode") {
                        Picker("Head opening", selection: defaults.text("ear_cut_mode")) {
                            Text("Ellipse").tag("ellipse")
                            Text("Bounding box").tag("projected_footprint")
                            Text("Ear outline").tag("exact")
                        }
                        .labelsHidden()
                        .fixedSize()
                    }
                    if defaults.text("ear_cut_mode").wrappedValue == "ellipse" { defaults.numberField("Opening clearance", key: "ear_cut_clearance_scale") }
                    if defaults.text("ear_cut_mode").wrappedValue == "projected_footprint" { defaults.numberField("Opening margin (mm)", key: "projected_cut_margin") }
                    defaults.numberField("Smoothing passes", key: "seam_smoothing_iterations")
                    defaults.numberField("Smoothing strength", key: "seam_smoothing_factor")
                }
            }
        }
        Section("Torso model") {
            LabeledContent {
                Picker("Torso modelling", selection: defaults.text("torso_mode")) {
                    Text("Off").tag("off")
                    Text("Geometric").tag("geometric")
                    Text("Acoustic").tag("acoustic")
                }
                .labelsHidden()
                .fixedSize()
            } label: { SettingLabel(title: "Torso modelling", helpID: "torso.mode") }
            if defaults.text("torso_mode").wrappedValue == "geometric" {
                defaults.numberField("Torso width (mm)", key: "torso_width_mm")
                defaults.numberField("Torso depth (mm)", key: "torso_depth_mm")
                defaults.numberField("Torso height (mm)", key: "torso_height_mm")
                TorsoDimensionsView(width: Double(defaults.text("torso_width_mm").wrappedValue) ?? 0, depth: Double(defaults.text("torso_depth_mm").wrappedValue) ?? 0, height: Double(defaults.text("torso_height_mm").wrappedValue) ?? 0)
            }
            if defaults.text("torso_mode").wrappedValue == "acoustic" { AcousticTorsoDefaultsControls() }
        }
    }
}

struct CalculationDefaultsRows: View {
    @Binding var maxInstances: Int
    @Binding var maxCPULoad: Int
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""

    private var defaults: WorkflowDefaults { WorkflowDefaults(workflowJSON) }

    var body: some View {
        SettingToggle(title: "Choose instances automatically", helpID: "numcalc.automatic_instances", isOn: defaults.flag("automatic_instances"))
        if !defaults.flag("automatic_instances").wrappedValue {
            HelpRow("Parallel NumCalc instances", helpID: "numcalc.parallel_instances") {
                NumberStepperField(title: "Parallel NumCalc instances", helpID: "numcalc.parallel_instances", value: $maxInstances, range: SettingsCatalog.range("numcalc.parallel_instances"))
            }
            HelpRow("CPU load limit (%)", helpID: "numcalc.cpu_limit") {
                NumberStepperField(title: "CPU load limit (%)", helpID: "numcalc.cpu_limit", value: $maxCPULoad, range: SettingsCatalog.range("numcalc.cpu_limit"))
            }
        }
        SettingToggle(title: "Keep computer awake", helpID: "numcalc.keep_computer_awake", isOn: defaults.flag("keep_computer_awake"))
        SettingToggle(title: "Adaptive FMM expansion length", helpID: "numcalc.adaptive_fmm", isOn: defaults.flag("adaptive_fmm_length"))
    }
}

struct ExportDefaultsSections: View {
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""

    private var defaults: WorkflowDefaults { WorkflowDefaults(workflowJSON) }

    var body: some View {
        Section {
            ToggleDisclosureGroup(title: "Apply level offset", helpID: "postprocessing.normalize", isOn: defaults.flag("normalize")) {
                LabeledTextField("Level offset (dB)", helpID: "postprocessing.level_offset", text: defaults.text("level_offset_db"))
            }
            ToggleDisclosureGroup(title: "Resample HRIRs", helpID: "postprocessing.resample_hrirs", isOn: defaults.flag("resample_hrirs")) {
                LabeledTextField("Sampling rate (Hz)", helpID: "postprocessing.sampling_rate", text: defaults.text("sampling_rate"))
            }
            ToggleDisclosureGroup(title: "Spatially upsample HRTFs", helpID: "postprocessing.spatial_upsampling", isOn: defaults.flag("spatial_upsampling")) {
                LabeledContent {
                    NumberStepperField(title: "Subdivision level (0–5)", helpID: "postprocessing.spatial_subdivisions", value: defaults.integer("spatial_subdivisions", fallback: 0), range: SettingsCatalog.range("postprocessing.spatial_subdivisions"))
                } label: { SettingLabel(title: "Subdivision level (0–5)", helpID: "postprocessing.spatial_subdivisions") }
                SettingToggle(title: "Normalize to frontal reference", helpID: "postprocessing.spatial_normalize", isOn: defaults.flag("spatial_normalize"))
            }
        } header: { Text("SOFA export") }
    }
}

struct ToggleDisclosureGroup<Content: View>: View {
    let title: String
    let helpID: String
    @Binding var isOn: Bool
    @State private var expanded: Bool
    let content: Content

    init(title: String, helpID: String, isOn: Binding<Bool>, @ViewBuilder content: () -> Content) {
        self.title = title
        self.helpID = helpID
        self._isOn = isOn
        self._expanded = State(initialValue: isOn.wrappedValue)
        self.content = content()
    }

    var body: some View {
        DisclosureGroup(isExpanded: $expanded) { SettingGroupContent { content }.environment(\.settingInputsEnabled, isOn) } label: {
            SettingToggle(title: title, helpID: helpID, isOn: $isOn)
        }
        .onChange(of: isOn) { expanded = $1 }
    }
}
