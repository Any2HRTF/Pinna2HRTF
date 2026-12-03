import SwiftUI

struct EditorWindowLayout<Viewport: View, Inspector: View, Status: View>: View {
    let saveTitle: String
    let canSave: Bool
    let saveBlockedReason: String?
    let isSaving: Bool
    let actions: EditorWindowActions
    let viewport: Viewport
    let inspector: Inspector
    let status: Status

    init(saveTitle: String, canSave: Bool, saveBlockedReason: String? = nil, isSaving: Bool, actions: EditorWindowActions,
         @ViewBuilder viewport: () -> Viewport, @ViewBuilder inspector: () -> Inspector,
         @ViewBuilder status: () -> Status) {
        self.saveTitle = saveTitle
        self.canSave = canSave
        self.saveBlockedReason = saveBlockedReason
        self.isSaving = isSaving
        self.actions = actions
        self.viewport = viewport()
        self.inspector = inspector()
        self.status = status()
    }

    var body: some View {
        VStack(spacing: 0) {
            EditorPaneSplit(viewport: viewport, inspector: inspector)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            Divider()
            HStack(spacing: 12) {
                status
                Spacer()
                if let saveBlockedReason {
                    Text(saveBlockedReason)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                Button("Cancel", action: actions.close)
                    .keyboardShortcut(.cancelAction)
                    .disabled(isSaving)
                Button(saveTitle, action: actions.save)
                    .buttonStyle(.borderedProminent)
                    .keyboardShortcut("s", modifiers: .command)
                    .disabled(!canSave)
                    .help(saveBlockedReason ?? "")
            }
            .fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, 16)
            .padding(.vertical, 12)
        }
    }
}

private struct EditorPaneSplit<Viewport: View, Inspector: View>: NSViewRepresentable {
    let viewport: Viewport
    let inspector: Inspector

    func makeNSView(context: Context) -> MeshWorkspaceSplitView {
        let split = MeshWorkspaceSplitView(inspectorWidth: 340, minimumViewerWidth: 560,
                                          minimumInspectorWidth: 320, maximumInspectorWidth: 480)
        updateNSView(split, context: context)
        return split
    }

    func updateNSView(_ split: MeshWorkspaceSplitView, context: Context) {
        split.viewerHost.rootView = AnyView(viewport)
        split.inspectorHost.rootView = AnyView(inspector)
    }

    func sizeThatFits(_ proposal: ProposedViewSize, nsView: MeshWorkspaceSplitView, context: Context) -> CGSize? {
        CGSize(width: proposal.width.flatMap { $0.isFinite ? max(0, $0) : nil } ?? 0,
               height: proposal.height.flatMap { $0.isFinite ? max(0, $0) : nil } ?? 0)
    }
}

struct EditorCameraControls: View {
    var showsAxesToggle = true
    let reset: () -> Void
    let direction: (CameraView) -> Void
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    var body: some View {
        if #available(macOS 26.0, *), !reduceTransparency {
            GlassEffectContainer(spacing: 8) {
                buttons.buttonStyle(.glass)
            }
        } else {
            buttons
                .buttonStyle(.bordered)
                .padding(6)
                .modifier(ViewportControlsMaterial())
        }
    }

    private var buttons: some View {
        HStack(spacing: 8) {
            if showsAxesToggle { AxesToggle() }
            Button(action: reset) { Label("Reset View", systemImage: "arrow.counterclockwise") }
                .labelStyle(.iconOnly)
                .keyboardShortcut("0", modifiers: .command)
                .help("Reset View (⌘0)")
            ForEach(Array(CameraView.allCases.enumerated()), id: \.offset) { index, view in
                Button(view.rawValue) { direction(view) }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")), modifiers: .command)
                    .help("\(view.rawValue) View (⌘\(index + 1))")
                    .accessibilityLabel("\(view.rawValue) View")
            }
        }
        .controlSize(.regular)
        .fixedSize()
    }
}

struct AxesToggle: View {
    @AppStorage(AppPreferences.showAxes) private var showAxes = false

    var body: some View {
        Toggle(isOn: $showAxes) { Label("Show Axes", systemImage: "move.3d") }
            .toggleStyle(.button)
            .labelStyle(.iconOnly)
            .help("Show Axes (⌥⌘A). \(CoordinateSystem.headFrameHelp).")
    }
}

struct NavigationHelpButton: View {
    var selection = false
    @State private var showing = false

    var body: some View {
        Button { showing.toggle() } label: {
            Label("Navigation", systemImage: "questionmark.circle")
                .labelStyle(.iconOnly)
        }
        .modifier(ViewerGlassButtonStyle())
        .help("Navigation")
        .popover(isPresented: $showing) {
            Grid(alignment: .leading, horizontalSpacing: 12, verticalSpacing: 8) {
                GridRow {
                    Text("Rotate").foregroundStyle(.secondary)
                    Text("Drag, right-drag, Option-scroll, or arrow keys")
                }
                GridRow {
                    Text("Pan").foregroundStyle(.secondary)
                    Text("Two-finger scroll, middle-drag, Shift-right-drag, or Shift-arrow keys")
                }
                GridRow {
                    Text("Zoom").foregroundStyle(.secondary)
                    Text("Pinch, scroll wheel, Command-scroll, or + and −")
                }
                GridRow {
                    Text("Reset").foregroundStyle(.secondary)
                    Text("Double-tap with two fingers")
                }
                if selection {
                    Divider().gridCellUnsizedAxes(.horizontal)
                    GridRow {
                        Text("Select").foregroundStyle(.secondary)
                        Text("Option-drag, or Option-click a face")
                    }
                    GridRow {
                        Text("Add").foregroundStyle(.secondary)
                        Text("Shift-Option-drag")
                    }
                    GridRow {
                        Text("Remove").foregroundStyle(.secondary)
                        Text("Command-Option-drag")
                    }
                }
            }
            .fixedSize(horizontal: false, vertical: true)
            .frame(width: 340, alignment: .leading)
            .padding(16)
        }
    }
}
