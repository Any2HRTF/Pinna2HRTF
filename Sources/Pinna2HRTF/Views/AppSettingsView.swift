import SwiftUI
import AppKit
import UserNotifications

struct AppSettingsView: View {
    enum Pane: Hashable, CaseIterable {
        case projects, notifications, updates, tools

        var title: String {
            switch self {
            case .projects: "Project Defaults"
            case .notifications: "Notifications"
            case .updates: "Updates"
            case .tools: "Tools"
            }
        }

        var symbol: String {
            switch self {
            case .projects: "folder.badge.plus"
            case .notifications: "bell.badge"
            case .updates: "arrow.triangle.2.circlepath"
            case .tools: "wrench.and.screwdriver"
            }
        }
    }

    static let paneWidth: CGFloat = 540
    static let projectsPaneHeight: CGFloat = 640

    @ObservedObject var store: AppStore

    var body: some View {
        TabView {
            ForEach(Pane.allCases, id: \.self) { pane in
                SettingsPaneView(pane: pane, store: store)
                    .tabItem { Label(pane.title, systemImage: pane.symbol) }
                    .tag(pane)
            }
        }
    }
}

struct SettingsPaneView: View {
    let pane: AppSettingsView.Pane
    @ObservedObject var store: AppStore
    @AppStorage(AppPreferences.projectDirectory) private var projectDirectory = ""
    @AppStorage(AppPreferences.inputHandling) private var inputHandling = InputHandling.copy.rawValue
    @AppStorage(AppPreferences.evaluationGrid) private var evaluationGrid = ""
    @AppStorage(AppPreferences.maximumFrequency) private var maximumFrequency = SettingsCatalog.integer("preprocessing.max_frequency")
    @AppStorage(AppPreferences.frequencySteps) private var frequencySteps = SettingsCatalog.integer("preprocessing.frequency_step_count")
    @AppStorage(AppPreferences.maxInstances) private var maxInstances = SettingsCatalog.integer("numcalc.max_instances")
    @AppStorage(AppPreferences.maxCPULoad) private var maxCPULoad = SettingsCatalog.integer("numcalc.max_cpu_load")
    @AppStorage(AppPreferences.notifyAll) private var notifyAll = true
    @AppStorage(AppPreferences.notifyCompletion) private var notifyCompletion = true
    @AppStorage(AppPreferences.notifyFailure) private var notifyFailure = true
    @AppStorage(AppPreferences.checkForUpdates) private var checkForUpdates = true
    @AppStorage(AppPreferences.updateChannel) private var updateChannel = UpdateChannel.installed.rawValue
    @AppStorage(AppPreferences.developerMode) private var developerMode = false
    @AppStorage(AppPreferences.developerNumCalc) private var developerNumCalc = ""
    @AppStorage(AppPreferences.developerMeshGrading) private var developerMeshGrading = ""
    @AppStorage(AppPreferences.developerUV) private var developerUV = ""
    @AppStorage(AppPreferences.developerPython) private var developerPython = ""
    @AppStorage(AppPreferences.developerExternalDir) private var developerExternalDir = ""
    @AppStorage(AppPreferences.developerModelConfig) private var developerModelConfig = ""
    @AppStorage(AppPreferences.developerModelCheckpoint) private var developerModelCheckpoint = ""
    @AppStorage(AppPreferences.developerMesh2HRTF) private var developerMesh2HRTF = ""
    @AppStorage(AppPreferences.workflow) private var workflowJSON = ""
    @State private var invalidGrid = false

    var body: some View {
        Form {
            switch pane {
            case .projects: projects
            case .notifications: notifications
            case .updates: updates
            case .tools: tools
            }
        }
        .formStyle(.grouped)
        .validatingFields(pane == .projects ? AppPreferences.workflowFormValues(WorkflowDefaults(workflowJSON).stored) : [:])
        .scrollDisabled(pane != .projects)
        .fixedSize(horizontal: false, vertical: pane != .projects)
        .frame(width: AppSettingsView.paneWidth, height: pane == .projects ? AppSettingsView.projectsPaneHeight : nil)
        .animation(.default, value: developerMode)
        .onChange(of: developerMode) { store.environmentPreferencesDidChange() }
        .onChange(of: developerNumCalc) { store.environmentPreferencesDidChange() }
        .onChange(of: developerMeshGrading) { store.environmentPreferencesDidChange() }
        .onChange(of: developerUV) { store.environmentPreferencesDidChange() }
        .onChange(of: developerPython) { store.environmentPreferencesDidChange() }
        .onChange(of: developerExternalDir) { store.environmentPreferencesDidChange() }
        .onChange(of: developerModelConfig) { store.environmentPreferencesDidChange() }
        .onChange(of: developerModelCheckpoint) { store.environmentPreferencesDidChange() }
        .onChange(of: developerMesh2HRTF) { store.environmentPreferencesDidChange() }
        .onChange(of: updateChannel) { store.updates.channelDidChange() }
        .onChange(of: notifyAll) { _, enabled in
            if !enabled { UNUserNotificationCenter.current().removeAllPendingNotificationRequests() }
        }
        .alert("The folder isn’t an evaluation grid.", isPresented: $invalidGrid) {
            Button("OK", role: .cancel) {}
        } message: {
            Text("Choose a folder with Nodes.txt and Elements.txt.")
        }
    }

    @ViewBuilder private var projects: some View {
        Section {
            locationPicker("Project location", helpID: "defaults.project_location", path: $projectDirectory,
                           defaultTitle: "Projects", choose: { chooseDirectory(selection: $projectDirectory) })
            HelpRow("Input files", helpID: "defaults.input_handling") {
                Picker("Input files", selection: $inputHandling) {
                    ForEach(InputHandling.allCases) { handling in
                        Text(handling.title).tag(handling.rawValue)
                    }
                }
                .labelsHidden()
                .fixedSize()
            }
        } header: {
            Text("Project Setup")
        }
        ProjectDefaultsSections(store: store)
        HeadTorsoDefaultsSections()
        Section {
            locationPicker("Evaluation grid", helpID: "mesh2hrtf.evaluation_grid", path: $evaluationGrid,
                           defaultTitle: "ARI Grid (91 directions)", choose: chooseGrid)
            HelpRow("Highest frequency (Hz)", helpID: "mesh2hrtf.max_frequency") {
                NumberStepperField(title: "Highest frequency (Hz)", helpID: "mesh2hrtf.max_frequency", value: $maximumFrequency,
                                   range: SettingsCatalog.range("mesh2hrtf.max_frequency").clamped(to: 1...Int.max), step: 100)
            }
            HelpRow("Frequency steps (including 0 Hz)", helpID: "mesh2hrtf.frequency_steps") {
                NumberStepperField(title: "Frequency steps (including 0 Hz)", helpID: "mesh2hrtf.frequency_steps", value: $frequencySteps, range: SettingsCatalog.range("mesh2hrtf.frequency_steps"))
            }
            FrequencySpacingRow(maximumFrequency: maximumFrequency, steps: frequencySteps)
            SimulationDefaultsRows()
        } header: {
            Text("Simulation Setup")
        }
        Section {
            HelpRow("Parallel NumCalc instances", helpID: "numcalc.parallel_instances") {
                NumberStepperField(title: "Parallel NumCalc instances", helpID: "numcalc.parallel_instances", value: $maxInstances, range: SettingsCatalog.range("numcalc.parallel_instances"))
            }
            HelpRow("CPU load limit (%)", helpID: "numcalc.cpu_limit") {
                NumberStepperField(title: "CPU load limit (%)", helpID: "numcalc.cpu_limit", value: $maxCPULoad, range: SettingsCatalog.range("numcalc.cpu_limit"))
            }
            AdaptiveFMMDefaultToggle()
        } header: {
            Text("Calculation")
        }
        ExportDefaultsSections()
        Section {
            ProjectDefaultsActions()
        }
    }

    @ViewBuilder private var notifications: some View {
        Section {
            Toggle("Allow notifications", isOn: $notifyAll)
        }
        Section {
            Toggle("When a workflow step completes", isOn: $notifyCompletion)
            Toggle("When a workflow step fails", isOn: $notifyFailure)
        }
        .disabled(!notifyAll)
    }

    @ViewBuilder private var updates: some View {
        Section {
            Toggle("Check for updates automatically", isOn: $checkForUpdates)
            Picker("Update channel", selection: $updateChannel) {
                ForEach(UpdateChannel.allCases) { channel in
                    Text(channel.title).tag(channel.rawValue)
                }
            }
            .help("Stable has finished versions only. Beta adds beta versions. Alpha adds all test versions.")
        }
        Section {
            LabeledContent("Pinna2HRTF \(AboutInfo(externalDirectory: "").version)") {
                Button("Check Now") { store.updates.check(reportingResult: true) }
            }
        }
    }

    @ViewBuilder private var tools: some View {
        Section {
            toolStatus("NumCalc", path: store.environment.numcalcExecutable)
            toolStatus("Mesh grading", path: store.environment.meshGradingExecutable)
            toolStatus("Python", path: store.environment.pythonExecutable ?? ProcessLauncher.runtimePythonURL.path)
            if !Defaults.isPackagedApp || developerMode {
                toolStatus("uv", path: store.environment.uvExecutable)
            }
            toolStatus("Mesh2HRTF", path: store.environment.effectiveMesh2HRTFPath, directory: true)
        } header: {
            Text("Components")
        }
        Section {
            Toggle("Developer mode", isOn: $developerMode)
            if developerMode {
                pathSetting("NumCalc", path: $developerNumCalc, defaultPath: store.library.environment.numcalcExecutable)
                pathSetting("Mesh grading", path: $developerMeshGrading, defaultPath: store.library.environment.meshGradingExecutable)
                pathSetting("Python", path: $developerPython, defaultPath: ProcessLauncher.runtimePythonURL.path)
                pathSetting("uv", path: $developerUV, defaultPath: store.library.environment.uvExecutable)
                pathSetting("External dependencies", path: $developerExternalDir,
                            defaultPath: store.library.environment.externalDir, directory: true)
                pathSetting("Mesh2HRTF", path: $developerMesh2HRTF,
                            defaultPath: store.library.environment.effectiveMesh2HRTFPath, directory: true)
                pathSetting("Model configuration", path: $developerModelConfig, defaultPath: "Bundled models (.yaml)")
                pathSetting("Model checkpoint", path: $developerModelCheckpoint,
                            defaultPath: "Bundled models (.pth needs a Python with PyTorch)")
            }
        }
    }

    private func locationPicker(_ title: String, helpID: String, path: Binding<String>, defaultTitle: String, choose: @escaping () -> Void) -> some View {
        let selection = Binding<String>(
            get: { path.wrappedValue.isEmpty ? "default" : "custom" },
            set: { choice in
                if choice == "default" { path.wrappedValue = "" }
                if choice == "other" { DispatchQueue.main.async(execute: choose) }
            })
        return HelpRow(title, helpID: helpID) { Picker(title, selection: selection) {
            Text(defaultTitle).tag("default")
            if !path.wrappedValue.isEmpty {
                Label {
                    Text(FileManager.default.displayName(atPath: path.wrappedValue))
                } icon: {
                    Image(nsImage: Self.menuIcon(forPath: path.wrappedValue))
                }
                .labelStyle(.titleAndIcon)
                .tag("custom")
            }
            Divider()
            Text("Other…").tag("other")
        }
        .labelsHidden()
        .fixedSize()
        .help(path.wrappedValue.isEmpty ? defaultTitle : path.wrappedValue) }
    }

    private static func menuIcon(forPath path: String) -> NSImage {
        let icon = NSWorkspace.shared.icon(forFile: path)
        icon.size = NSSize(width: 16, height: 16)
        return icon
    }

    private func toolStatus(_ title: String, path: String, directory: Bool = false) -> some View {
        var isDirectory: ObjCBool = false
        let ready = directory
            ? FileManager.default.fileExists(atPath: path, isDirectory: &isDirectory) && isDirectory.boolValue
            : FileManager.default.isExecutableFile(atPath: path)
        return LabeledContent {
            HStack(spacing: 8) {
                HStack(spacing: 4) {
                    Image(systemName: ready ? "checkmark.circle.fill" : "exclamationmark.triangle.fill")
                        .foregroundStyle(ready ? Color.green : Color.orange)
                        .accessibilityHidden(true)
                    Text(ready ? "Available" : "Missing")
                        .foregroundStyle(.secondary)
                }
                Button {
                    NSWorkspace.shared.selectFile(path, inFileViewerRootedAtPath: "")
                } label: {
                    Image(systemName: "arrow.forward.circle.fill")
                }
                .buttonStyle(.borderless)
                .foregroundStyle(.secondary)
                .disabled(!ready)
                .help("Show in Finder")
                .accessibilityLabel("Show \(title) in Finder")
            }
        } label: {
            Text(title)
        }
        .help(path)
    }

    private func pathSetting(_ title: String, path: Binding<String>, defaultPath: String, directory: Bool = false) -> some View {
        LabeledContent(title) {
            HStack(spacing: 6) {
                TextField(title, text: path, prompt: Text("Default"))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 190)
                    .help(path.wrappedValue.isEmpty ? defaultPath : path.wrappedValue)
                    .accessibilityLabel("\(title) path")
                Button("Choose…") {
                    if directory {
                        chooseDirectory(selection: path)
                    } else {
                        chooseFile(selection: path)
                    }
                }
                Button {
                    path.wrappedValue = ""
                } label: {
                    Image(systemName: "arrow.uturn.backward")
                }
                .buttonStyle(.borderless)
                .disabled(path.wrappedValue.isEmpty)
                .help("Use the default")
                .accessibilityLabel("Reset \(title) path")
            }
        }
    }

    private func chooseFile(selection: Binding<String>) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url {
            selection.wrappedValue = url.path
        }
    }

    private func chooseDirectory(selection: Binding<String>) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url {
            selection.wrappedValue = url.path
        }
    }

    private func chooseGrid() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.message = "Choose an evaluation grid folder."
        guard panel.runModal() == .OK, let url = panel.url else { return }
        guard ["Nodes.txt", "Elements.txt"].allSatisfy({
            FileManager.default.fileExists(atPath: url.appendingPathComponent($0).path)
        }) else {
            invalidGrid = true
            return
        }
        evaluationGrid = url.path
    }
}
