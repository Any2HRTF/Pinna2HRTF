import SwiftUI

struct ContentView: View {
    @ObservedObject var store: AppStore
    @SceneStorage("logExpanded.v2") private var logExpanded = false
    @SceneStorage("inspectorPresented") private var inspectorPresented = true
    @State private var selectedFolderID: UUID?
    @State private var folderEditor: FolderEditorRequest?

    var body: some View {
        workspace
        .disabled(store.projectDuplicationRequest != nil)
        .navigationTitle(store.library.selectedProject?.name ?? "Pinna2HRTF")
        .toolbar(id: "main") {
            ToolbarItem(id: "activity", placement: .primaryAction) {
                Button {
                    withAnimation { logExpanded.toggle() }
                } label: {
                    Label(logExpanded ? "Hide Activity" : "Show Activity", systemImage: "terminal")
                }
                .help(logExpanded ? "Hide Activity" : "Show Activity")
            }
            ToolbarItem(id: "run", placement: .primaryAction) {
                RunToolbarButton(store: store, canRun: commandContext.canRunProject)
            }
            .withOwnBackground()
            ToolbarItem(id: "inspector", placement: .primaryAction) {
                Button {
                    withAnimation { inspectorPresented.toggle() }
                } label: {
                    Label(inspectorPresented ? "Hide Inspector" : "Show Inspector", systemImage: "sidebar.trailing")
                }
                .help(inspectorPresented ? "Hide Inspector" : "Show Inspector")
            }
        }
        .modifier(ProjectToolbar(
            title: store.library.selectedProject?.name ?? "Pinna2HRTF",
            menu: PreviewToolbarMenu(viewer: store.viewer, artifacts: commandContext.artifacts, canPreview: commandContext.canPreview)
        ))
        .modifier(UpdateToolbar(updates: store.updates))
        .alert("Restore the project list?", isPresented: Binding(get: { store.library.registryRecoveryPresented }, set: { store.library.registryRecoveryPresented = $0 })) {
            Button("Restore") { store.library.recoverProjectRegistry() }
            Button("Keep Original", role: .cancel) {}
        } message: {
            Text(store.library.registryStore.recoveryMessage ?? store.library.persistenceMessage ?? "The original file is kept.")
        }
        .onChange(of: store.workflowRevealRequest) { inspectorPresented = true }
        .sheet(item: $store.projectDuplicationRequest) { request in
            ProjectDuplicationView(store: store, request: request)
        }
        .onChange(of: store.meshEditorRequest?.id) {
            if let request = store.meshEditorRequest { MeshEditorView.present(request, store: store) }
        }
        .onChange(of: store.ppmFittingRequest?.id) {
            if let request = store.ppmFittingRequest { PPMFittingView.present(request, store: store) }
        }
        .onChange(of: store.editorRevealRequest) { EditorWindowController.revealOpenEditors() }
        .modifier(SolverResultsRefresh(store: store))
        .alert("Original head scan needed", isPresented: Binding(get: { store.missingOriginalScan != nil }, set: { if !$0 { store.missingOriginalScan = nil } })) {
            Button("Choose Scan…") { store.missingOriginalScan = nil; store.chooseHeadScanAndAlign() }
            Button("Cancel", role: .cancel) { store.missingOriginalScan = nil }
        } message: {
            Text("Could not find the original scan: \(store.missingOriginalScan ?? "")")
        }
        .alert("Cannot Edit Mesh", isPresented: Binding(get: { store.meshEditorError != nil }, set: { if !$0 { store.meshEditorError = nil } })) {
            Button("OK") { store.meshEditorError = nil }
        } message: { Text(store.meshEditorError ?? "") }
        .alert("Cannot Open Manual PPM Fitting", isPresented: Binding(get: { store.ppmFittingError != nil }, set: { if !$0 { store.ppmFittingError = nil } })) {
            Button("OK") { store.ppmFittingError = nil }
        } message: { Text(store.ppmFittingError ?? "") }
        .focusedSceneValue(\.pipelineCommands, commandContext)
    }

    private var workspace: some View {
        NavigationSplitView {
            ProjectSidebarView(store: store, selectedFolderID: $selectedFolderID, folderEditor: $folderEditor)
                .navigationSplitViewColumnWidth(min: 180, ideal: 240, max: 320)
        } detail: {
            meshViewer
                .inspector(isPresented: $inspectorPresented) {
                    ProjectInspectorView(store: store)
                        .inspectorColumnWidth(min: 320, ideal: 340, max: 560)
                }
        }
    }

    private var meshViewer: some View {
        MeshViewerView(store: store, logExpanded: $logExpanded)
            .frame(minWidth: PressureFieldView.minimumViewerWidth, maxWidth: .infinity, minHeight: 0, maxHeight: .infinity)
    }

    var commandContext: PipelineCommandContext {
        let selectedProject = store.library.selectedProject
        let selectedProjectIsRunning = selectedProject.map { store.runner.runningProcesses[$0.id] != nil } ?? false
        return PipelineCommandContext(
            canRemoveProject: store.canRemoveSelectedProject,
            canDuplicateProject: selectedFolderID == nil && store.canDuplicateSelectedProject,
            canShowProjectInFinder: selectedFolderID == nil && selectedProject.map { store.canShowProjectInFinder($0.id) } == true,
            folderSelected: selectedFolderID != nil,
            canRunProject: selectedProject != nil && (!store.selectedProjectIsRunning || store.activeWorkflowAlignment != nil) && store.workflowNextAction.enabled,
            nextActionTitle: store.workflowNextAction.title,
            canRunStage: { stage in store.canRun(stage: stage) },
            canStopProject: selectedProjectIsRunning,
            canResetProject: selectedProject != nil && !store.selectedProjectIsRunning && !store.isShowingProjectAlert,
            artifacts: store.artifacts.filter(\.exists),
            selectedArtifactID: store.viewer.selectedArtifact(in: store.artifacts.filter(\.exists))?.id,
            canPreview: selectedProject != nil && !store.viewer.isPlacingMicrophone,
            canPlaceMicrophone: { side in
                !store.selectedProjectIsRunning && !store.viewer.isPlacingMicrophone && (store.selectedProjectStatus?.pipelineSides.contains(side) ?? false)
            },
            isLogExpanded: logExpanded,
            isInspectorPresented: inspectorPresented,
            createProject: { store.createProject() },
            createFolder: { folderEditor = FolderEditorRequest() },
            importProject: { store.importProject() },
            duplicateProject: { store.duplicateSelectedProject() },
            removeProject: { store.removeSelectedProject() },
            removeFolder: {
                guard let id = selectedFolderID else { return }
                selectedFolderID = nil
                store.library.removeFolder(id)
            },
            showProjectInFinder: { store.showSelectedProjectInFinder() },
            runNextStage: { store.performWorkflowAction() },
            runStage: { store.run(stage: $0) },
            stopProject: { store.stopRunningProcess() },
            resetProject: { store.confirmResetSelectedProjectOutputs() },
            refreshArtifacts: { store.refreshArtifacts() },
            openArtifact: { store.viewer.openArtifact($0) },
            placeMicrophone: { store.viewer.beginMicrophonePlacement($0) },
            toggleLog: { withAnimation { logExpanded.toggle() } },
            toggleInspector: { withAnimation { inspectorPresented.toggle() } }
        )
    }
}

private struct ProjectToolbar: ViewModifier {
    @Environment(\.controlActiveState) private var activeState
    let title: String
    let menu: PreviewToolbarMenu

    @ViewBuilder func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content.toolbar(removing: .title).toolbar {
                ToolbarItem(placement: .navigation) {
                    Text(title)
                        .font(.title3.weight(.semibold))
                        .foregroundStyle(activeState == .inactive ? .tertiary : .primary)
                        .lineLimit(1)
                        .frame(maxWidth: 240)
                        .fixedSize()
                        .padding(.horizontal, 6)
                }
                .sharedBackgroundVisibility(.hidden)
                ToolbarItem(placement: .navigation) { menu }
                ToolbarItem(placement: .automatic) { Spacer() }
            }
        } else {
            content.toolbar { ToolbarItem(placement: .navigation) { menu } }
        }
    }
}

private struct PreviewToolbarMenu: View {
    @ObservedObject var viewer: ViewerModel
    let artifacts: [Artifact]
    let canPreview: Bool

    var body: some View {
        let selected = viewer.selectedArtifact(in: artifacts)
        let title = selected?.title ?? viewer.selectedMesh?.lastPathComponent ?? (artifacts.isEmpty ? "No Files" : "Choose File")
        Menu {
            ForEach(Array(artifacts.enumerated()), id: \.element.id) { index, artifact in
                if index > 0 && artifacts[index - 1].group != artifact.group { Divider() }
                Button {
                    viewer.openArtifact(artifact)
                } label: {
                    if artifact.id == selected?.id {
                        Label(artifact.title, systemImage: "checkmark")
                    } else {
                        Text(artifact.title)
                    }
                }
            }
        } label: {
            Text(title)
        }
        .help("Preview")
        .accessibilityLabel("Preview")
        .accessibilityValue(Text(title))
        .disabled(!canPreview || artifacts.isEmpty)
    }
}

private struct RunToolbarButton: View {
    @ObservedObject var store: AppStore
    let canRun: Bool

    private var running: Bool { store.library.selectedProjectID.flatMap { store.runner.runningProcesses[$0] } != nil }

    var body: some View {
        Button {
            store.performWorkflowAction()
        } label: {
            let aligning = store.activeWorkflowAlignment != nil
            Label(running ? "Stop" : (aligning ? "Save Alignment" : store.workflowNextAction.title),
                  systemImage: running ? "stop.fill" : (aligning ? "checkmark" : "play.fill"))
        }
        .help(running ? "Stop" : store.workflowNextAction.title)
        .disabled(!running && !canRun)
        .modifier(ProminentToolbarButtonStyle())
    }
}

private extension CustomizableToolbarContent {
    @ToolbarContentBuilder func withOwnBackground() -> some CustomizableToolbarContent {
        if #available(macOS 26.0, *) {
            sharedBackgroundVisibility(.hidden)
        } else {
            self
        }
    }
}

private struct ProminentToolbarButtonStyle: ViewModifier {
    @ViewBuilder func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            content.buttonStyle(.glassProminent)
        } else {
            content.buttonStyle(.borderedProminent)
        }
    }
}

private struct SolverResultsRefresh: ViewModifier {
    @ObservedObject var store: AppStore

    func body(content: Content) -> some View {
        content
            .onAppear { store.updates.checkIfDue() }
            .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
                store.refreshSolverResultsIfPending()
                store.updates.checkIfDue()
            }
            .onChange(of: store.workflowStep) {
                if store.workflowStep == .calculate { store.refreshSolverResultsIfPending() }
            }
    }
}
