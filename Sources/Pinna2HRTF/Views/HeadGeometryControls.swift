import SwiftUI

struct HeadGeometryControls: View {
    @ObservedObject var store: AppStore
    @Binding var offset: String
    @State private var distance = ""
    @State private var editStart = ""
    @FocusState private var focused: Bool
    func display(_ value: Double) -> String { String(format: "%.2f", locale: Locale(identifier: "en_US_POSIX"), value) }
    func sync() {
        guard !focused else { return }
        if let saved = store.library.selectedProject?.settings.preprocessing.earDistance {
            distance = (try? HeadGeometrySettings.number(saved)).map { display($0) } ?? saved
        } else {
            distance = store.geometryValues.map { display($0.distance) } ?? ""
        }
        editStart = distance
    }
    func commit(_ text: String) {
        distance = text
        if text != editStart { store.editGeometry(ear: true, text: text) }
        focused = false
        sync()
    }
    func focusRequested() {
        guard store.earDistanceFocusRequest != nil else { return }
        focused = true
        store.earDistanceFocusRequest = nil
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            LabeledTextField("Ear distance from head center (mm)", helpID: "mesh2hrtf.ear_distance", text: Binding(get: { distance }, set: commit))
                .focused($focused)
                .id("ear-distance")
            LabeledTextField("Ear offset (mm)", helpID: "head.ear_offset", text: $offset)
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    if let values = store.geometryValues {
                        Text("Left \(values.left.map { display($0) } ?? "—") mm · Right \(values.right.map { display($0) } ?? "—") mm")
                    }
                    if !store.geometryMessage.isEmpty { Text(store.geometryMessage) }
                }
                .font(.caption).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
                .fixedSize(horizontal: false, vertical: true)
                Button("Reset from Meshes") { store.editGeometry(ear: true, text: "", reset: true); sync() }
                    .fixedSize()
                    .help("Recalculate from the ear meshes")
            }
        }
        .disabled(store.selectedProjectIsRunning || store.geometryEditing)
        .onAppear { store.refreshGeometry(); sync() }
        .task(id: store.earDistanceFocusRequest) { focusRequested() }
        .onChange(of: store.geometryValues) { sync() }
        .onChange(of: store.library.selectedProjectID) { focused = false; sync() }
        .onChange(of: focused) { _, value in if value { editStart = distance } else { sync() } }
    }
}
