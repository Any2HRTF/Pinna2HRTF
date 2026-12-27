import SwiftUI
import SceneKit
import AppKit

struct MeshEditorView: View {
    @ObservedObject var model: MeshEditorModel
    let actions: EditorWindowActions

    static func present(_ request: MeshEditorRequest, store: AppStore) {
        EditorWindowController.present(
            requestID: request.id,
            title: request.title,
            subtitle: request.source.lastPathComponent,
            autosaveName: "MeshEditorWindow",
            document: MeshEditorModel(request: request, saved: store.finishMeshEditing, confirmSave: store.confirmEarInputChange),
            content: { model, actions in
                MeshEditorView(model: model, actions: actions)
                    .onReceive(model.objectWillChange.receive(on: DispatchQueue.main)) { _ in
                        if request.isAlignment, store.meshEditorRequest?.id == request.id, store.alignmentCanSave != model.canSaveDocument {
                            store.alignmentCanSave = model.canSaveDocument
                        }
                    }
            },
            closed: { [weak store] in
                if store?.meshEditorRequest?.id == request.id {
                    store?.meshEditorRequest = nil
                    if request.isAlignment { store?.alignmentCanSave = false }
                }
            })
    }

    var body: some View {
        EditorWindowLayout(saveTitle: model.request.isAlignment ? "Save Alignment" : "Save Ear",
                           canSave: model.canSaveDocument, saveBlockedReason: model.saveBlockedReason,
                           isSaving: model.isSaving, actions: actions) {
            EditorSceneView(model: model)
                .overlay(alignment: .bottomTrailing) {
                    NavigationHelpButton(selection: !model.request.isAlignment).padding(12)
                }
                .overlay(alignment: .topTrailing) {
                    EditorCameraControls(showsAxesToggle: !model.request.isAlignment,
                                         reset: model.resetCamera, direction: model.setCameraView)
                        .padding(12)
                }
        } inspector: {
            Form {
                if model.request.isAlignment {
                    alignmentSection
                } else {
                    Section {
                        Picker("Tool", selection: $model.tool) {
                            ForEach(model.tools) { tool in Text(tool.rawValue).tag(tool) }
                        }
                        .pickerStyle(.segmented)
                        .labelsHidden()
                        .onChange(of: model.tool) { model.refreshOverlays() }
                    }
                    if model.tool == .selection { selectionSection }
                    if model.tool == .plane { planeSection }
                    Section("Cleanup") {
                        Button("Keep Largest Component") {
                            Task { await model.edit("largest", actionName: "Keep Largest Component") }
                        }
                        .help("Remove loose fragments. Applies to the whole mesh.")
                    }
                    gestureSection
                }
                if let error = model.error {
                    Section {
                        Label(error, systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.red)
                            .textSelection(.enabled)
                    }
                }
            }
            .formStyle(.grouped)
            .disabled(model.busy)
        } status: {
            if model.busy { ProgressView().controlSize(.small) }
            if model.faceCount > 0 {
                Text("\(model.faceCount.formatted()) faces")
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
            }
        }
        .task { await model.open() }
    }

    private var alignmentSection: some View {
        Section("Landmarks") {
            Text(model.hasAlignment
                ? "Inspect the alignment. Select a landmark picture to adjust its pick."
                : MeshEditorModel.landmarkInstructions[model.landmarkSlot])
                .foregroundStyle(.secondary)
            ForEach(Array(MeshEditorModel.landmarkNames.enumerated()), id: \.offset) { index, name in
                let placed = model.hasAlignment || index < model.landmarks.count
                let current = !model.hasAlignment && model.landmarkSlot == index
                Button {
                    Task { await model.selectLandmark(index) }
                } label: {
                    HStack {
                        Image(systemName: placed ? "checkmark.circle.fill" : (current ? "smallcircle.filled.circle" : "circle"))
                            .foregroundStyle(Color(nsColor: MeshEditorModel.landmarkColors[index]))
                        if let image = MeshEditorModel.landmarkImages[index] {
                            Image(nsImage: image)
                                .resizable()
                                .scaledToFit()
                                .frame(width: 62, height: 62)
                                .clipShape(RoundedRectangle(cornerRadius: 6))
                                .accessibilityHidden(true)
                        }
                        Text(name)
                        Spacer()
                        Text(current ? (placed ? "Adjusting" : "Next") : (placed ? "Placed" : ""))
                            .foregroundStyle(.secondary)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help(MeshEditorModel.landmarkInstructions[index])
                .disabled(index > model.landmarks.count)
            }
            Toggle("Show axes and plane", isOn: $model.showCoordinateSystem)
                .help("Origin between the ear canals, in line with the nose tip; X forward, Y left, Z up")
            Button("Restart Picks") { Task { await model.restartLandmarks() } }
                .disabled(model.landmarks.isEmpty && !model.hasAlignment)
        }
    }

    private var selectionSection: some View {
        Section("Selection") {
            LabeledContent("Selected faces") {
                Text(model.selectedFaces.count.formatted()).monospacedDigit()
            }
            Toggle("Select through mesh", isOn: $model.throughSelection)
            if NavigableSCNView.hasTouchDisplay {
                Picker("Touch", selection: $model.touchSelection) {
                    Text("Navigate").tag(MeshEditorModel.SelectionMode?.none)
                    Text("Select").tag(MeshEditorModel.SelectionMode?.some(.replace))
                    Text("Add").tag(MeshEditorModel.SelectionMode?.some(.add))
                    Text("Remove").tag(MeshEditorModel.SelectionMode?.some(.subtract))
                }
                .pickerStyle(.segmented)
                .help("One finger rotates or selects faces. Two fingers pan or pinch to zoom.")
            }
            HStack {
                Button("Invert Selection") { model.invertSelection() }
                    .disabled(model.faces.isEmpty)
                Button("Clear Selection") { model.selectedFaces.removeAll(); model.refreshOverlays() }
                    .disabled(model.selectedFaces.isEmpty)
            }
            Button(role: .destructive) {
                Task { await model.edit("delete", actionName: "Delete Faces", arguments: ["faces": model.selectedFaces.sorted()]) }
            } label: {
                Label("Delete Selected Faces", systemImage: "trash")
                    .foregroundStyle(model.selectedFaces.isEmpty ? AnyShapeStyle(.tertiary) : AnyShapeStyle(.red))
            }
            .disabled(model.selectedFaces.isEmpty)
        }
    }

    private var gestureSection: some View {
        Section("Gestures") {
            gesture("Rotate", "Drag")
            if model.tool == .selection {
                gesture("Select", "⌥ Drag")
                gesture("Add to selection", "⇧⌥ Drag")
                gesture("Remove from selection", "⌘⌥ Drag")
                gesture("Select or deselect a face", "⌥ Click")
            }
            gesture("Pan", "Scroll")
            gesture("Zoom", "Pinch")
            if NavigableSCNView.hasTouchDisplay {
                gesture("Pan on the display", "Two-finger drag")
                if model.tool == .selection {
                    gesture("Select on the display", "Touch › Select, then drag")
                }
            }
        }
    }

    private func gesture(_ action: String, _ input: String) -> some View {
        LabeledContent(action) { Text(input).foregroundStyle(.secondary) }
    }

    private var planeSection: some View {
        Section("Plane Settings") {
            LabeledContent("Normal") {
                HStack(spacing: 6) {
                    TextField("X", value: $model.planeNormalX, format: .number.grouping(.never).locale(.posix)).accessibilityLabel("Plane normal X")
                    TextField("Y", value: $model.planeNormalY, format: .number.grouping(.never).locale(.posix)).accessibilityLabel("Plane normal Y")
                    TextField("Z", value: $model.planeNormalZ, format: .number.grouping(.never).locale(.posix)).accessibilityLabel("Plane normal Z")
                }
                .labelsHidden()
                .textFieldStyle(.roundedBorder)
                .multilineTextAlignment(.trailing)
                .frame(maxWidth: 180)
            }
            LabeledContent("Align to axis") {
                HStack(spacing: 6) {
                    ForEach(["X", "Y", "Z"], id: \.self) { axis in
                        Button(axis) {
                            model.planeNormalX = axis == "X" ? 1 : 0
                            model.planeNormalY = axis == "Y" ? 1 : 0
                            model.planeNormalZ = axis == "Z" ? 1 : 0
                        }
                        .accessibilityLabel("Align plane normal to \(axis)")
                    }
                }
            }
            LabeledContent("Offset (mm)") {
                TextField("Offset (mm)", value: $model.planeOffset, format: .number.precision(.fractionLength(2)).grouping(.never).locale(.posix))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .multilineTextAlignment(.trailing)
                    .frame(width: 80)
            }
            Slider(value: $model.planeOffset, in: -model.span/2...model.span/2)
                .labelsHidden()
                .accessibilityLabel("Cutting plane offset")
            Toggle("Fit plane preview to mesh", isOn: $model.fitPlanePreview)
            if !model.fitPlanePreview {
                LabeledContent("Width (mm)") {
                    TextField("Width (mm)", value: $model.planePreviewWidth, format: .number.precision(.fractionLength(2)).grouping(.never).locale(.posix))
                        .labelsHidden()
                        .textFieldStyle(.roundedBorder)
                        .multilineTextAlignment(.trailing)
                        .frame(width: 80)
                }
                LabeledContent("Height (mm)") {
                    TextField("Height (mm)", value: $model.planePreviewHeight, format: .number.precision(.fractionLength(2)).grouping(.never).locale(.posix))
                        .labelsHidden()
                        .textFieldStyle(.roundedBorder)
                        .multilineTextAlignment(.trailing)
                        .frame(width: 80)
                }
            }
            Toggle("Flip kept side", isOn: $model.flipPlane)
            Button("Apply Open Cut") {
                guard let normal = model.normal else { return }
                let origin = model.planeOrigin
                Task {
                    await model.edit("cut", actionName: "Cut", arguments: ["normal": [normal.x, normal.y, normal.z],
                                                                         "origin": [origin.x, origin.y, origin.z]])
                }
            }
            .help("The red side is removed.")
            .disabled(model.normal == nil || !model.planeOffset.isFinite)
        }
        .onChange(of: model.planeNormalX) { model.refreshOverlays() }
        .onChange(of: model.planeNormalY) { model.refreshOverlays() }
        .onChange(of: model.planeNormalZ) { model.refreshOverlays() }
        .onChange(of: model.planeOffset) { model.refreshOverlays() }
        .onChange(of: model.flipPlane) { model.refreshOverlays() }
        .onChange(of: model.fitPlanePreview) { model.updatePlanePreviewSizing() }
        .onChange(of: model.planePreviewWidth) { model.refreshOverlays() }
        .onChange(of: model.planePreviewHeight) { model.refreshOverlays() }
    }
}

private struct EditorSceneView: NSViewRepresentable {
    @ObservedObject var model: MeshEditorModel
    @AppStorage(AppPreferences.showAxes) private var showAxes = false

    func makeNSView(context: Context) -> EditorSCNView {
        let view = EditorSCNView()
        view.model = model
        view.scene = model.scene
        view.autoenablesDefaultLighting = false
        view.antialiasingMode = .multisampling4X
        return view
    }

    func updateNSView(_ view: EditorSCNView, context: Context) {
        view.model = model
        view.backgroundColor = .viewportBackground(darkMode: context.environment.colorScheme == .dark)
        view.resetView = model.resetCamera
        view.showsAxes = model.request.isAlignment ? model.showCoordinateSystem : showAxes
        view.axesFrameName = model.request.isAlignment && !model.hasAlignment ? "Scan" : "Head"
        if view.lastCameraRevision != model.cameraRevision || view.pointOfView == nil {
            view.configureNavigation(camera: model.pointOfView, target: SCNVector3(model.center), span: model.span)
            view.lastCameraRevision = model.cameraRevision
        }
        view.updateAxes()
        view.allowsCameraControl = !model.busy
        view.updateTouchSelection()
        view.needsDisplay = true
    }
}
