import SwiftUI
import Foundation
import AppKit

struct SettingHelpPublication: Codable, Identifiable {
    let title: String
    let url: String

    var id: String { url }
}

struct SettingHelpEntry: Codable, Identifiable {
    let id: String
    let title: String
    let description: String
    let publications: [SettingHelpPublication]
}

enum SettingHelpCatalog {
    static let entries: [String: SettingHelpEntry] = {
        let url = Defaults.pipelineRoot.appendingPathComponent("ProjectSettingHelp.json")
        guard let data = try? Data(contentsOf: url), let decoded = try? JSONDecoder().decode([SettingHelpEntry].self, from: data) else {
            return [:]
        }
        return Dictionary(uniqueKeysWithValues: decoded.map { ($0.id, $0) })
    }()

    static func entry(_ id: String) -> SettingHelpEntry? {
        entries[id]
    }
}

struct SettingHelpButton: View {
    let helpID: String
    @State private var isPresented = false

    var body: some View {
        Button {
            isPresented.toggle()
        } label: {
            Image(systemName: "info.circle")
        }
        .buttonStyle(.borderless)
        .foregroundStyle(.secondary)
        .accessibilityLabel("About \(SettingHelpCatalog.entry(helpID)?.title ?? "This Setting")")
        .help("Show Information")
        .popover(isPresented: $isPresented) {
            if let entry = SettingHelpCatalog.entry(helpID) {
                SettingHelpPopover(entry: entry)
            }
        }
    }
}

struct SettingHelpPopover: View {
    let entry: SettingHelpEntry

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(entry.title)
                .font(.headline)
            Text(entry.description)
                .fixedSize(horizontal: false, vertical: true)
            if !entry.publications.isEmpty {
                VStack(alignment: .leading, spacing: 5) {
                    Text("Publications")
                        .font(.subheadline.weight(.semibold))
                        .foregroundStyle(.secondary)
                    ForEach(entry.publications) { publication in
                        Button(publication.title) {
                            if let url = URL(string: publication.url) {
                                NSWorkspace.shared.open(url)
                            }
                        }
                        .buttonStyle(.link)
                        .multilineTextAlignment(.leading)
                    }
                }
            }
        }
        .padding(14)
        .frame(width: 320, alignment: .leading)
    }
}

struct SettingLabel: View {
    let title: String
    let helpID: String
    @Environment(\.settingInputsEnabled) private var inputsEnabled

    var body: some View {
        HStack(spacing: 4) {
            Text(title)
                .foregroundStyle(inputsEnabled ? .primary : .tertiary)
            SettingHelpButton(helpID: helpID)
        }
    }
}

struct SettingToggle: View {
    let title: String
    let helpID: String
    @Binding var isOn: Bool
    @Environment(\.settingInputsEnabled) private var inputsEnabled

    var body: some View {
        LabeledContent {
            Toggle(title, isOn: $isOn)
                .labelsHidden()
                .toggleStyle(.switch)
                .controlSize(.small)
                .disabled(!inputsEnabled)
        } label: {
            SettingLabel(title: title, helpID: helpID)
        }
    }
}

struct FrequencySpacingRow: View {
    let maximumFrequency: Int?
    let steps: Int?

    var body: some View {
        if let maximumFrequency, maximumFrequency > 0, let steps, steps >= 3,
           SettingsCatalog.range("mesh2hrtf.max_frequency").contains(maximumFrequency),
           SettingsCatalog.range("mesh2hrtf.frequency_steps").contains(steps) {
            let spacing = Double(maximumFrequency) / Double(steps - 1)
            SettingMeasurementRow(title: "Frequency spacing", value: spacing, unit: "Hz", precision: 6)
        }
    }
}

private struct SettingMeasurementRow: View {
    let title: String
    let value: Double
    let unit: String
    let precision: Int

    var body: some View {
        LabeledContent(title) {
            Text("\(NumberText.decimal(value, .fractionLength(0...precision))) \(unit)")
                .monospacedDigit()
                .foregroundStyle(.secondary)
        }
    }
}

struct FieldWarning: View {
    let message: String

    init(_ message: String) { self.message = message }

    var body: some View {
        Label(message, systemImage: "exclamationmark.triangle.fill")
            .font(.caption)
            .foregroundStyle(.secondary)
            .symbolRenderingMode(.multicolor)
            .fixedSize(horizontal: false, vertical: true)
    }
}

extension Locale {
    static let posix = Locale(identifier: "en_US_POSIX")
}

enum NumberText {
    private static let shownLength = 7

    static func localized(_ text: String) -> String {
        guard let separator = Locale.current.decimalSeparator, separator != ".", Double(text) != nil else { return text }
        return text.replacingOccurrences(of: ".", with: separator)
    }

    static func shortened(_ text: String) -> String {
        guard text.count > shownLength, text.contains("."), let value = Double(text) else { return localized(text) }
        let precision: FloatingPointFormatStyle<Double>.Configuration.Precision = abs(value) < 1 ? .significantDigits(1...5) : .fractionLength(0...3)
        return decimal(value, precision)
    }

    static func decimal(_ value: Double, _ precision: FloatingPointFormatStyle<Double>.Configuration.Precision) -> String {
        localized(value.formatted(.number.precision(precision).grouping(.never).locale(.posix)))
    }

    static func count(_ value: Int) -> String {
        NumberFormatter.localizedString(from: value as NSNumber, number: .decimal)
    }

    static func stored(_ text: String) -> String {
        guard let separator = Locale.current.decimalSeparator, separator != "." else { return text }
        return text.replacingOccurrences(of: separator, with: ".")
    }
}

struct DecimalFieldFormat: ParseableFormatStyle {
    var fractionDigits = 0...6

    var parseStrategy: Strategy { Strategy() }

    func format(_ value: Double) -> String { NumberText.decimal(value, .fractionLength(fractionDigits)) }

    struct Strategy: ParseStrategy {
        func parse(_ text: String) throws -> Double {
            guard let value = Double(NumberText.stored(text.trimmingCharacters(in: .whitespaces))), value.isFinite else {
                throw CocoaError(.formatting)
            }
            return value
        }
    }
}

struct FieldCheck {
    var formValues: () -> [String: String] = { [:] }
    var scope: () -> UUID? = { nil }

    func message(for id: String, draft: String) async -> String? {
        guard SettingsCatalog.rules.fields.contains(where: { $0.id == id }) else { return nil }
        var values = formValues()
        values[id] = draft
        let checked = values
        return await Task.detached { SettingsCatalog.fieldMessages(checked)[id] }.value
    }
}

extension EnvironmentValues {
    @Entry var fieldMessages: [String: String] = [:]
    @Entry var fieldCheck = FieldCheck()
    @Entry var settingInputsEnabled = true
}

extension View {
    func validatingFields(_ values: [String: String]) -> some View { modifier(FieldValidation(values: values)) }
}

private struct FieldValidation: ViewModifier {
    let values: [String: String]
    @State private var messages: [String: String] = [:]

    func body(content: Content) -> some View {
        content
            .environment(\.fieldMessages, messages)
            .environment(\.fieldCheck, FieldCheck(formValues: { values }))
            .task(id: values) {
                guard (try? await Task.sleep(for: .milliseconds(150))) != nil else { return }
                let values = values
                let checked = await Task.detached { SettingsCatalog.fieldMessages(values) }.value
                if !Task.isCancelled { messages = checked }
            }
    }
}

enum FieldWidth {
    static let number: CGFloat = 74
    static let text: CGFloat = 220
}

struct SettingResetButton: View {
    let title: String
    let helpID: String
    let value: String
    let hasError: Bool
    let action: () -> Void
    @Environment(\.fieldCheck) private var fieldCheck

    private static let meshDerivedFields: Set = ["mesh2hrtf.ear_distance", "head.radius_mm", "head.ear_offset"]

    private var isDefault: Bool {
        let resetText = SettingsCatalog.resetText(helpID)
        let current = resetText.isEmpty ? fieldCheck.formValues()[helpID] ?? value : value
        if current == resetText { return true }
        guard let number = Double(current), let defaultNumber = Double(resetText) else { return false }
        return number == defaultNumber
    }

    var body: some View {
        Group {
            if hasError || !isDefault {
                Button(action: action) {
                    Image(systemName: "arrow.counterclockwise").frame(width: 20, height: 20).contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .foregroundStyle(.secondary)
                .help(Self.meshDerivedFields.contains(helpID) ? "Reset from Meshes" : "Reset to Default")
                .accessibilityLabel("Reset \(title)")
            } else {
                Color.clear
            }
        }
        .frame(width: 20, height: 20)
    }
}

struct LabeledTextField: View {
    let title: String
    let helpID: String
    let fieldEnabled: Bool
    @Binding var text: String
    var note: String?
    @Environment(\.fieldMessages) private var fieldMessages
    @Environment(\.fieldCheck) private var fieldCheck
    @Environment(\.settingInputsEnabled) private var inputsEnabled
    @State private var draft: String?
    @State private var draftMessage: String?
    @FocusState private var focused: Bool

    private var editedText: Binding<String> {
        Binding(get: { draft ?? shownText }, set: { draft = $0 })
    }

    private var shownText: String { isNumber ? NumberText.shortened(text) : text }

    private func commit() {
        guard let submitted = draft else { return }
        if submitted == shownText { revert(); return }
        let value = !isNumber ? submitted
            : submitted.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? SettingsCatalog.resetText(helpID) : NumberText.stored(submitted)
        if isNumber {
            let original = fieldCheck.formValues()[helpID] ?? text
            if value.isEmpty && original.isEmpty { revert(); return }
            if let number = Double(value), let previous = Double(text), number == previous { revert(); return }
        }
        guard value != text else { revert(); return }
        let stored = $text
        let check = fieldCheck
        let scope = check.scope()
        Task {
            let message = await check.message(for: helpID, draft: value)
            guard draft == submitted, check.scope() == scope else { return }
            draftMessage = message
            guard message == nil else { return }
            draft = nil
            if stored.wrappedValue != value { stored.wrappedValue = value }
        }
    }

    private func revert() {
        draft = nil
        draftMessage = nil
    }

    init(_ title: String, helpID: String, text: Binding<String>, fieldEnabled: Bool = true, note: String? = nil) {
        self.title = title
        self.helpID = helpID
        self.fieldEnabled = fieldEnabled
        self._text = text
        self.note = note
    }

    private var isNumber: Bool {
        SettingsCatalog.rules.fields.contains { $0.id == helpID && ($0.kind == "integer" || $0.kind == "decimal") }
    }

    var body: some View {
        LabeledContent {
            VStack(alignment: .trailing, spacing: 4) {
                HStack(spacing: 2) {
                    if let note {
                        Text(note).foregroundStyle(.secondary)
                    }
                    if isNumber {
                        SettingResetButton(title: title, helpID: helpID, value: text, hasError: draftMessage != nil) { draft = ""; commit() }
                            .disabled(!fieldEnabled || !inputsEnabled)
                    }
                    TextField(title, text: editedText)
                        .labelsHidden()
                        .textFieldStyle(.roundedBorder)
                        .multilineTextAlignment(isNumber ? .trailing : .leading)
                        .frame(minWidth: isNumber ? FieldWidth.number : 80, maxWidth: isNumber ? FieldWidth.number : FieldWidth.text)
                        .padding(.vertical, 3)
                        .disabled(!fieldEnabled || !inputsEnabled)
                        .focused($focused)
                        .onSubmit(commit)
                        .onKeyPress(.escape) {
                            guard draft != nil else { return .ignored }
                            revert()
                            return .handled
                        }
                        .onChange(of: focused) { _, isFocused in if !isFocused { commit() } }
                        .onChange(of: text) { _, _ in revert() }
                        .help(isNumber && NumberText.localized(text) != shownText ? NumberText.localized(text) : "")
                }
                if fieldEnabled, let error = draftMessage ?? fieldMessages[helpID] {
                    FieldWarning(error)
                }
            }
        } label: {
            SettingLabel(title: title, helpID: helpID)
                .padding(.vertical, 3)
        }
    }
}

struct NumberStepperField: View {
    let title: String
    var helpID: String?
    @Binding var value: Int
    let range: ClosedRange<Int>
    var step = 1
    @Environment(\.fieldMessages) private var fieldMessages
    @Environment(\.fieldCheck) private var fieldCheck
    @Environment(\.settingInputsEnabled) private var inputsEnabled
    @State private var draft: String?
    @State private var draftMessage: String?
    @State private var pendingStep: Task<Void, Never>?
    @FocusState private var focused: Bool

    private var draftNumber: Int? { draft.flatMap { Int($0.trimmingCharacters(in: .whitespaces)) } }

    private var steppedValue: Binding<Int> {
        Binding(get: { draftNumber ?? value }, set: { newValue in
            draft = String(newValue)
            pendingStep?.cancel()
            let check = fieldCheck
            let scope = check.scope()
            pendingStep = Task {
                guard (try? await Task.sleep(for: .milliseconds(800))) != nil, check.scope() == scope else { return }
                commit()
            }
        })
    }

    private func commit() {
        pendingStep?.cancel()
        guard let submitted = draft else { return }
        let text = submitted.trimmingCharacters(in: .whitespaces).isEmpty ? helpID.map { SettingsCatalog.resetText($0) } ?? String(value) : submitted
        guard Int(text) != value else { revert(); return }
        let stored = $value
        let check = fieldCheck
        let scope = check.scope()
        let bounds = range
        Task {
            var message: String?
            if let helpID { message = await check.message(for: helpID, draft: text.trimmingCharacters(in: .whitespaces)) }
            guard draft == submitted, check.scope() == scope else { return }
            draftMessage = message
            guard message == nil else { return }
            draft = nil
            if let number = Int(text.trimmingCharacters(in: .whitespaces)) {
                stored.wrappedValue = min(max(number, bounds.lowerBound), bounds.upperBound)
            }
        }
    }

    private func revert() {
        pendingStep?.cancel()
        draft = nil
        draftMessage = nil
    }

    var body: some View {
        VStack(alignment: .trailing, spacing: 4) {
            HStack(spacing: 4) {
                if let helpID {
                    SettingResetButton(title: title, helpID: helpID, value: String(value), hasError: draftMessage != nil) { draft = ""; commit() }
                }
                TextField(title, text: Binding(get: { draft ?? String(value) }, set: { draft = $0 }))
                    .labelsHidden()
                    .textFieldStyle(.roundedBorder)
                    .multilineTextAlignment(.trailing)
                    .frame(width: FieldWidth.number)
                    .focused($focused)
                    .onSubmit(commit)
                    .onChange(of: focused) { _, isFocused in if !isFocused { commit() } }
                Stepper(title, value: steppedValue, in: range, step: step)
                    .labelsHidden()
            }
            .disabled(!inputsEnabled)
            .onKeyPress(.escape) {
                guard draft != nil else { return .ignored }
                revert()
                return .handled
            }
            if let helpID, let message = draftMessage ?? fieldMessages[helpID] {
                FieldWarning(message)
            }
        }
        .onChange(of: value) { _, newValue in
            revert()
            let bounded = min(max(newValue, range.lowerBound), range.upperBound)
            if bounded != newValue { value = bounded }
        }
    }
}

struct SettingGroupContent<Content: View>: View {
    @ViewBuilder let content: Content

    var body: some View {
        VStack(alignment: .leading, spacing: 10) { content }
            .padding(EdgeInsets(top: 10, leading: 12, bottom: 0, trailing: 1))
    }
}

enum PathFieldMode {
    case file
    case directory
}

struct PathField: View {
    let title: String
    let helpID: String
    @Binding var text: String
    let mode: PathFieldMode
    let defaultName: String?
    let defaultPath: String?

    init(_ title: String, helpID: String, text: Binding<String>, mode: PathFieldMode, defaultName: String? = nil, defaultPath: String? = nil) {
        self.title = title
        self.helpID = helpID
        self._text = text
        self.mode = mode
        self.defaultName = defaultName
        self.defaultPath = defaultPath
    }

    private var effectivePath: String { text.isEmpty ? defaultPath ?? "" : text }

    private var displayName: String {
        if !text.isEmpty { return URL(fileURLWithPath: text, isDirectory: mode == .directory).lastPathComponent }
        return defaultName.map { "\($0) (Default)" } ?? "None"
    }

    var body: some View {
        LabeledContent {
            HStack(spacing: 6) {
                Text(displayName)
                    .foregroundStyle(text.isEmpty ? .secondary : .primary)
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .help(effectivePath)
                    .contextMenu {
                        Button("Copy Path") {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(effectivePath, forType: .string)
                        }
                        .disabled(effectivePath.isEmpty)
                        Button("Reveal in Finder") {
                            NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: effectivePath)])
                        }
                        .disabled(effectivePath.isEmpty || !FileManager.default.fileExists(atPath: effectivePath))
                    }
                Button("Choose…", action: choose)
                    .fixedSize()
                    .accessibilityLabel("Choose \(title)")
            }
        } label: {
            SettingLabel(title: title, helpID: helpID)
        }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = mode == .file
        panel.canChooseDirectories = mode == .directory
        panel.canCreateDirectories = mode == .directory
        panel.allowsMultipleSelection = false
        if !text.isEmpty {
            let current = URL(fileURLWithPath: text, isDirectory: mode == .directory)
            panel.directoryURL = mode == .directory ? current : current.deletingLastPathComponent()
        }
        if panel.runModal() == .OK, let url = panel.url {
            text = url.path
        }
    }
}

struct ModelPicker: View {
    let title: String
    @Binding var selection: String
    let options: [String]
    let helpID: String

    init(_ title: String = "Model", selection: Binding<String>, options: [String], helpID: String) {
        self.title = title
        self._selection = selection
        self.options = options
        self.helpID = helpID
    }

    var body: some View {
        Picker(selection: $selection) {
            if options.isEmpty {
                Text("No Models").tag(selection)
            } else {
                ForEach(options, id: \.self) { option in
                    Text(option).tag(option)
                }
            }
        } label: {
            SettingLabel(title: title, helpID: helpID)
        }
        .pickerStyle(.menu)
    }
}

struct ViewportControlsMaterial: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var reduceTransparency

    @ViewBuilder func body(content: Content) -> some View {
        if reduceTransparency {
            content.background(Color(nsColor: .windowBackgroundColor), in: RoundedRectangle(cornerRadius: 12))
        } else if #available(macOS 26.0, *) {
            content.glassEffect(.regular, in: RoundedRectangle(cornerRadius: 12))
        } else {
            content.background(.regularMaterial, in: RoundedRectangle(cornerRadius: 12))
        }
    }
}
