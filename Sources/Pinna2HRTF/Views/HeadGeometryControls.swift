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
    @ViewBuilder var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            LabeledTextField("Ear distance from head center (mm)", helpID: "mesh2hrtf.ear_distance", text: Binding(get: { distance }, set: commit))
                .focused($focused)
                .id("ear-distance")
            HStack(alignment: .firstTextBaseline, spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    if let values = store.geometryValues {
                        Text("Left \(values.left.map { NumberText.localized(display($0)) } ?? "—") mm · Right \(values.right.map { NumberText.localized(display($0)) } ?? "—") mm")
                            .textSelection(.enabled)
                    }
                    if !store.geometryMessage.isEmpty { Text(store.geometryMessage) }
                }
                .font(.caption).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading)
                .fixedSize(horizontal: false, vertical: true)
            }
        }
        .disabled(store.selectedProjectIsRunning || store.geometryEditing)
        .onAppear { store.refreshGeometry(); sync() }
        .task(id: store.earDistanceFocusRequest) { focusRequested() }
        .onChange(of: store.geometryValues) { sync() }
        .onChange(of: store.library.selectedProjectID) { focused = false; sync() }
        .onChange(of: focused) { _, value in if value { editStart = distance } else { sync() } }
        LabeledTextField("Ear offset (mm)", helpID: "head.ear_offset", text: Binding(get: { offset.isEmpty ? store.geometryValues.map { display($0.offset) } ?? "" : offset }, set: { value in
            if !value.isEmpty, let current = store.geometryValues, value == display(current.offset) { return }
            offset = value
        }))
        .disabled(store.selectedProjectIsRunning || store.geometryEditing)
    }
}
