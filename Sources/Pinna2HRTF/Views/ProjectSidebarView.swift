import SwiftUI

struct FolderEditorRequest: Identifiable {
    let id = UUID()
    var folder: ProjectFolder?
    var movingProjectID: UUID?
}

struct ProjectSidebarView: View {
    @ObservedObject var store: AppStore
    @Binding var selectedFolderID: UUID?
    @Binding var folderEditor: FolderEditorRequest?

    var body: some View {
        NativeProjectSidebar(store: store, selectedFolderID: $selectedFolderID) { folder, projectID in
            folderEditor = FolderEditorRequest(folder: folder, movingProjectID: projectID)
        }
        .safeAreaInset(edge: .top, spacing: 0) {
            if let message = store.library.persistenceMessage {
                VStack(alignment: .leading, spacing: 6) {
                    FieldWarning(message)
                    if store.library.registryStore.savingBlocked {
                        Button("Recovery Options…") { store.library.registryRecoveryPresented = true }
                            .controlSize(.small)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(10)
            }
        }
        .safeAreaInset(edge: .bottom, spacing: 0) {
            HStack(spacing: 4) {
                Menu {
                    Button("New Project", action: store.createProject)
                    Button("New Folder…") { folderEditor = FolderEditorRequest() }
                    Divider()
                    Button("Duplicate Project…", action: store.duplicateSelectedProject)
                        .disabled(selectedFolderID != nil || !store.canDuplicateSelectedProject)
                    Button("Import Project…", action: store.importProject)
                } label: {
                    symbol("Add", "plus")
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .tint(.secondary)
                .help("Add")
                Button(action: removeSelection) {
                    symbol(selectedFolderID == nil ? "Remove Project" : "Remove Folder", "minus")
                }
                .help(selectedFolderID == nil ? "Remove Project" : "Remove Folder")
                .disabled(selectedFolderID == nil && !store.canRemoveSelectedProject)
                Spacer(minLength: 0)
            }
            .buttonStyle(.borderless)
            .labelStyle(.iconOnly)
            .padding(.horizontal, 10)
            .padding(.vertical, 6)
        }
        .onChange(of: store.library.selectedProjectID) { selectedFolderID = nil }
        .sheet(item: $folderEditor) { request in
            FolderEditorSheet(request: request) { name in
                if let folder = request.folder {
                    store.library.renameFolder(folder.id, to: name)
                } else {
                    let id = store.library.createFolder(named: name)
                    if let projectID = request.movingProjectID { store.library.moveProject(projectID, toFolder: id) }
                }
            }
        }
    }

    private func symbol(_ title: String, _ name: String) -> some View {
        Label {
            Text(title)
        } icon: {
            Image(systemName: name).frame(width: 24, height: 20).contentShape(Rectangle())
        }
    }

    private func removeSelection() {
        if let id = selectedFolderID {
            selectedFolderID = nil
            store.library.removeFolder(id)
        } else {
            store.removeSelectedProject()
        }
    }
}

private struct FolderEditorSheet: View {
    let request: FolderEditorRequest
    let save: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var name: String

    init(request: FolderEditorRequest, save: @escaping (String) -> Void) {
        self.request = request
        self.save = save
        _name = State(initialValue: request.folder?.name ?? "")
    }

    private var trimmedName: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(request.folder == nil ? "New Folder" : "Rename Folder")
                .font(.headline)
            TextField("Name", text: $name)
                .onSubmit(commit)
            HStack {
                Spacer()
                Button("Cancel") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button(request.folder == nil ? "Create" : "Rename", action: commit)
                    .keyboardShortcut(.defaultAction)
                    .disabled(trimmedName.isEmpty)
            }
        }
        .padding(20)
        .frame(width: 300)
    }

    private func commit() {
        guard !trimmedName.isEmpty else { return }
        save(trimmedName)
        dismiss()
    }
}

struct ProjectRow: View {
    let project: ProjectRecord
    let runningStage: Stage?
    let summary: String

    var body: some View {
        HStack(spacing: 8) {
            Label {
                VStack(alignment: .leading, spacing: 1) {
                    Text(project.name)
                        .lineLimit(1)
                    if !summary.isEmpty {
                        Text(summary)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }
            } icon: {
                Image(systemName: "ear")
            }
            Spacer(minLength: 6)
            if let runningStage {
                ProgressView()
                    .controlSize(.small)
                    .help("\(runningStage.title) running")
            }
        }
        .padding(.vertical, 3)
    }
}
