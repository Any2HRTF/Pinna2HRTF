import SwiftUI
import SceneKit
import AppKit

struct MeshViewerView: View {
    @ObservedObject var store: AppStore
    @Binding var logExpanded: Bool
    @Environment(\.colorScheme) var colorScheme

    var body: some View {
        VStack(spacing: 0) {
            if store.library.selectedProject == nil {
                noProject
            } else {
                HStack {
                    let previews = store.artifacts.filter(\.exists)
                    let selected = store.viewer.selectedArtifact(in: previews)
                    let previewTitle = selected?.title
                        ?? store.viewer.selectedMesh?.lastPathComponent
                        ?? (previews.isEmpty ? "No Files" : "Choose File")
                    Menu {
                        ForEach(Array(previews.enumerated()), id: \.element.id) { index, artifact in
                            if index > 0 && previews[index - 1].group != artifact.group { Divider() }
                            Button {
                                store.viewer.openArtifact(artifact)
                            } label: {
                                if artifact.id == selected?.id {
                                    Label(artifact.title, systemImage: "checkmark")
                                } else {
                                    Text(artifact.title)
                                }
                            }
                        }
                    } label: {
                        Text(previewTitle)
                    }
                    .accessibilityLabel("Preview")
                    .accessibilityValue(Text(previewTitle))
                    .disabled(store.viewer.isPlacingMicrophone || previews.isEmpty)
                    Spacer()
                }.padding(10)
                Divider()
                viewer
                Divider()
                logPanel
            }
        }
        .onExitCommand {
            store.viewer.cancelMicrophonePlacement()
        }
        .alert("Cannot Place Microphone", isPresented: Binding(get: { store.viewer.microphonePlacementError != nil }, set: { if !$0 { store.viewer.microphonePlacementError = nil } })) {
            Button("OK") { store.viewer.microphonePlacementError = nil }
        } message: {
            Text(store.viewer.microphonePlacementError ?? "")
        }
    }

    var viewer: some View {
        ZStack {
            Rectangle()
                .fill(Color(nsColor: .viewportBackground(darkMode: colorScheme == .dark)))
            if let selection = store.viewer.selectedHRTF {
                HRTFViewerView(selection: selection).id(selection.source.path)
            } else if let source = store.viewer.selectedPressure {
                PressureFieldView(source: source).id(source)
            } else if let image = store.viewer.selectedImage {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFit()
                    .padding(18)
            } else if store.viewer.selectedMesh == nil {
                ContentUnavailableView("No Preview", systemImage: "cube.transparent")
            } else {
                PersistentSceneView(scene: store.viewer.selectedScene, tintMesh: true, placementMode: store.viewer.isPlacingMicrophone, resetView: store.viewer.resetSelectedMeshView, cameraPositionChanged: { [scene = store.viewer.selectedScene] position, target, orientation in
                    guard store.viewer.selectedScene === scene else { return }
                    store.viewer.updateCameraPosition(position, target: target, orientation: orientation)
                }, surfaceSelected: store.viewer.previewMicrophonePosition)
                    .id(ObjectIdentifier(store.viewer.selectedScene))
                    .opacity(store.viewer.isUpdatingHeadPreview ? 0.3 : 1)
            }
        }
        .overlay {
            if let message = store.viewer.headPreviewMessage {
                Group {
                    if store.viewer.isUpdatingHeadPreview { ProgressView(message).controlSize(.small) }
                    else { Text(message).textSelection(.enabled) }
                }
                .padding().background(.regularMaterial, in: RoundedRectangle(cornerRadius: 8))
            }
        }
        .frame(maxHeight: .infinity)
        .overlay(alignment: .bottom) {
            VStack(alignment: .trailing, spacing: 0) {
                if store.viewer.selectedMesh != nil && store.viewer.selectedImage == nil && store.viewer.selectedPressure == nil && store.viewer.selectedHRTF == nil {
                    ViewerOverlayControls(resetView: store.viewer.resetSelectedMeshView)
                }
                microphonePlacementPanel
            }
            .frame(maxWidth: .infinity, alignment: .trailing)
        }
    }

    @ViewBuilder private var microphonePlacementPanel: some View {
        if let side = store.viewer.microphonePlacementSide {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    Label("Place \(side.title) Microphone", systemImage: "scope")
                        .font(.callout.weight(.semibold))
                    Spacer()
                    Text("Click the mesh")
                        .foregroundStyle(.secondary)
                }
                Text(microphoneCoordinates)
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
                HStack(spacing: 10) {
                    if store.library.selectedProject?.usesWholeHead != true {
                        Button("Use Automatic Position") {
                            store.viewer.useAutomaticMicrophonePosition(side)
                        }.disabled(store.viewer.isCalculatingAutomaticMicrophone)
                    }
                    if store.viewer.isCalculatingAutomaticMicrophone {
                        HStack(spacing: 6) {
                            ProgressView()
                                .controlSize(.small)
                            Text("Finding position…")
                                .foregroundStyle(.secondary)
                        }
                        .accessibilityElement(children: .combine)
                    }
                    Spacer()
                    Button("Cancel") {
                        store.viewer.cancelMicrophonePlacement()
                    }
                    .keyboardShortcut(.cancelAction)
                    Button("Done") {
                        store.viewer.completeMicrophonePlacement()
                    }
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut(.defaultAction)
                    .disabled(store.viewer.pendingMicrophonePosition == nil)
                }
                .buttonStyle(.bordered)
                .controlSize(.regular)
            }
            .padding(16)
            .modifier(MicrophonePlacementSurface())
            .padding(16)
        }
    }

    var logPanel: some View {
        DisclosureGroup(isExpanded: $logExpanded.animation(.snappy)) {
            ScrollViewReader { proxy in
                ScrollView {
                    Text(store.activity.text.isEmpty ? "No activity yet" : store.activity.text)
                        .font(.system(.caption, design: .monospaced))
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.vertical, 8)
                        .textSelection(.enabled)
                        .id("log-bottom")
                }
                .onChange(of: store.activity.text) {
                    proxy.scrollTo("log-bottom", anchor: .bottom)
                }
            }
            .frame(height: 170)
        } label: {
            HStack {
                Text("Activity")
                    .font(.headline)
                Spacer()
                Text(logSummary)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                if logExpanded {
                    Button {
                        store.openTechnicalLog()
                    } label: {
                        Label("Open Log", systemImage: "doc.text.magnifyingglass")
                    }
                    .buttonStyle(.borderless)
                    .help("Open Log")
                    .disabled(store.activity.selectedTechnicalLogURL == nil)
                    Button("Clear") { store.activity.clearSelected() }
                        .buttonStyle(.borderless)
                        .disabled(store.activity.text.isEmpty)
                        .help("Clear Activity")
                }
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
    }

    private var noProject: some View {
        ContentUnavailableView {
            Label("No Project Selected", systemImage: "folder")
        } actions: {
            HStack {
                Button("New Project", action: store.createProject)
                Button("Import Project…", action: store.importProject)
            }
        }
    }

    var logSummary: String {
        if let project = store.library.selectedProject, let stage = store.runner.runningStages[project.id] { return "\(stage.title) running" }
        if store.selectedProjectIsRunning { return "Checking outputs" }
        if let project = store.library.selectedProject, let status = store.activity.liveStatusByProject[project.id] { return status }
        if store.activity.text.isEmpty { return store.activity.selectedTechnicalLogURL == nil ? "No activity yet" : "Log available" }
        return "Ready"
    }

    var microphoneCoordinates: String {
        guard let position = store.viewer.pendingMicrophonePosition else { return "No position" }
        return String(format: "X %.2f · Y %.2f · Z %.2f mm", position.x, position.y, position.z)
    }
}

struct ViewerGlassButtonStyle: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    @ViewBuilder func body(content: Content) -> some View {
        if reduceTransparency {
            content.buttonStyle(.bordered)
        } else if #available(macOS 26.0, *) {
            content.buttonStyle(.glass).buttonBorderShape(.capsule)
        } else {
            content.buttonStyle(.bordered)
        }
    }
}

struct ViewerOverlayControls: View {
    let resetView: () -> Void

    var body: some View {
        HStack(spacing: 8) {
            AxesToggle()
            Button(action: resetView) {
                Label("Reset View", systemImage: "arrow.counterclockwise")
            }
            .help("Reset View")
            NavigationHelpButton()
                .help("Navigation")
        }
        .labelStyle(.iconOnly)
        .controlSize(.large)
        .modifier(ViewerGlassButtonStyle())
        .modifier(ViewerGlassContainer())
        .padding(16)
    }
}

private struct ViewerGlassContainer: ViewModifier {
    @ViewBuilder func body(content: Content) -> some View {
        if #available(macOS 26.0, *) {
            GlassEffectContainer { content }
        } else {
            content
        }
    }
}

struct MicrophonePlacementSurface: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    @ViewBuilder func body(content: Content) -> some View {
        if reduceTransparency {
            content.background(Color(nsColor: .windowBackgroundColor), in: RoundedRectangle(cornerRadius: 16))
        } else if #available(macOS 26.0, *) {
            content.glassEffect(.regular, in: RoundedRectangle(cornerRadius: 16))
        } else {
            content.background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
        }
    }
}

struct PersistentSceneView: NSViewRepresentable {
    let scene: SCNScene
    var tintMesh = false
    let placementMode: Bool
    let resetView: () -> Void
    let cameraPositionChanged: (SCNVector3, SCNVector3, SCNQuaternion) -> Void
    let surfaceSelected: (SCNVector3) -> Void
    @AppStorage(AppPreferences.showAxes) private var showAxes = false

    func makeCoordinator() -> Coordinator {
        Coordinator(placementMode: placementMode, cameraPositionChanged: cameraPositionChanged, surfaceSelected: surfaceSelected)
    }

    func makeNSView(context: Context) -> MeshSceneViewport {
        let viewport = MeshSceneViewport(frame: .zero)
        let view = viewport.sceneView
        view.scene = scene
        view.configureNavigation(camera: scene.rootNode.childNodes.first { $0.camera != nil })
        view.allowsCameraControl = true
        view.resetView = resetView
        view.showsAxes = showAxes
        view.autoenablesDefaultLighting = false
        applyAppearance(to: view, darkMode: context.environment.colorScheme == .dark)
        view.addGestureRecognizer(NSClickGestureRecognizer(target: context.coordinator, action: #selector(Coordinator.selectSurface(_:))))
        context.coordinator.observeCamera(in: viewport)
        return viewport
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: MeshSceneViewport, context: Context) -> CGSize? {
        let width = proposal.width.flatMap { $0.isFinite ? max(0, $0) : nil } ?? 0
        let height = proposal.height.flatMap { $0.isFinite ? max(0, $0) : nil } ?? 0
        return CGSize(width: width, height: height)
    }

    func updateNSView(_ viewport: MeshSceneViewport, context: Context) {
        let view = viewport.sceneView
        context.coordinator.placementMode = placementMode
        context.coordinator.cameraPositionChanged = cameraPositionChanged
        context.coordinator.surfaceSelected = surfaceSelected
        view.resetView = resetView
        view.showsAxes = showAxes
        if view.scene !== scene {
            view.scene = scene
            view.configureNavigation(camera: scene.rootNode.childNodes.first { $0.camera != nil })
            context.coordinator.lastPosition = nil
        }
        applyAppearance(to: view, darkMode: context.environment.colorScheme == .dark)
    }

    private func applyAppearance(to view: SCNView, darkMode: Bool) {
        let background = NSColor.viewportBackground(darkMode: darkMode)
        if view.backgroundColor != background { view.backgroundColor = background }
        if scene.background.contents as? NSColor != background { scene.background.contents = background }
        if tintMesh {
            let color = darkMode
                ? NSColor(calibratedRed: 0.749, green: 0.702, blue: 0.651, alpha: 1)
                : NSColor(calibratedRed: 0.816, green: 0.773, blue: 0.722, alpha: 1)
            scene.rootNode.enumerateChildNodes { node, _ in
                guard node.categoryBitMask == 1 else { return }
                guard let diffuse = node.geometry?.firstMaterial?.diffuse, diffuse.contents as? NSColor != color else { return }
                diffuse.contents = color
            }
        }
    }

    static func dismantleNSView(_ viewport: MeshSceneViewport, coordinator: Coordinator) {
        coordinator.cameraTimer?.invalidate()
        coordinator.cameraTimer = nil
        viewport.finishResizing()
        viewport.sceneView.scene = nil
    }

    final class Coordinator: NSObject {
        var placementMode: Bool
        var cameraPositionChanged: (SCNVector3, SCNVector3, SCNQuaternion) -> Void
        var surfaceSelected: (SCNVector3) -> Void
        var lastPosition: SCNVector3?
        var cameraTimer: Timer?

        init(placementMode: Bool, cameraPositionChanged: @escaping (SCNVector3, SCNVector3, SCNQuaternion) -> Void, surfaceSelected: @escaping (SCNVector3) -> Void) {
            self.placementMode = placementMode
            self.cameraPositionChanged = cameraPositionChanged
            self.surfaceSelected = surfaceSelected
        }

        @objc func selectSurface(_ recognizer: NSClickGestureRecognizer) {
            guard placementMode, let view = recognizer.view as? SCNView else { return }
            let hits = view.hitTest(recognizer.location(in: view), options: [.categoryBitMask: 1, .searchMode: SCNHitTestSearchMode.closest.rawValue, .backFaceCulling: false])
            guard let hit = hits.first else { return }
            surfaceSelected(hit.worldCoordinates)
        }

        func observeCamera(in viewport: MeshSceneViewport) {
            cameraTimer?.invalidate()
            let timer = Timer(timeInterval: 1.0 / 15, repeats: true) { [weak self, weak viewport] _ in
                guard let self, let viewport, viewport.window != nil, !viewport.inLiveResize,
                      let position = viewport.sceneView.pointOfView?.presentation.position,
                      position.x.isFinite, position.y.isFinite, position.z.isFinite else { return }
                if let last = self.lastPosition, abs(last.x - position.x) < 0.001, abs(last.y - position.y) < 0.001, abs(last.z - position.z) < 0.001 { return }
                self.lastPosition = position
                self.cameraPositionChanged(position, viewport.sceneView.defaultCameraController.target, viewport.sceneView.pointOfView?.orientation ?? SCNQuaternion(0,0,0,1))
            }
            cameraTimer = timer
            RunLoop.main.add(timer, forMode: .common)
        }
    }
}
