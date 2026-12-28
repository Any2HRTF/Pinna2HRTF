import AppKit
import Foundation
import SwiftUI

enum UpdateChannel: String, CaseIterable, Identifiable {
    case stable, beta

    var id: Self { self }
    var title: String { rawValue.capitalized }

    static var installed: UpdateChannel {
        AboutInfo(externalDirectory: "").version.lowercased().contains(beta.rawValue) ? .beta : .stable
    }
}

@MainActor
final class UpdateChecker: ObservableObject {
    struct Reply: Decodable, Sendable {
        struct Update: Decodable, Sendable { let tag: String; let version: String; let channel: String; let url: URL; let installer: UpdatePackage? }
        let current: String
        let update: Update?
    }

    nonisolated static let feed = URL(string: "https://api.github.com/repos/Any2HRTF/Pinna2HRTF/releases?per_page=100")!
    private static let interval: TimeInterval = 24 * 60 * 60
    private static let retryInterval: TimeInterval = 60 * 60
    nonisolated private static let responseTimeout: TimeInterval = 15
    nonisolated private static let totalTimeout: TimeInterval = 20
    private static let progressDelay: Duration = .milliseconds(500)

    @Published private(set) var available: Reply?
    weak var store: AppStore?
    private let feed: URL
    private var request: Task<Void, Never>?
    private var window: NSWindow?
    private let progress = UpdateProgress()
    private var installation: Task<Void, Never>?
    private var download: UpdateDownload?
    private var staged: StagedUpdate?
    private var installOnQuit = false
    var relaunchesAfterInstall = false
    private var reportsResult = false
    private var lastAttempt = Date.distantPast

    init(feed: URL = UpdateChecker.feed) {
        self.feed = feed
        let defaults = UserDefaults.standard
        let renamed: [String: UpdateChannel] = ["main": .stable, "alpha": .beta]
        if let channel = defaults.string(forKey: AppPreferences.updateChannel).flatMap({ renamed[$0] }) {
            defaults.set(channel.rawValue, forKey: AppPreferences.updateChannel)
        }
    }

    func checkIfDue() {
        guard AppPreferences.enabled(AppPreferences.checkForUpdates), !isWorking,
              Date().timeIntervalSince(lastAttempt) > Self.retryInterval else { return }
        let last = UserDefaults.standard.object(forKey: AppPreferences.lastUpdateCheck) as? Date ?? .distantPast
        guard abs(Date().timeIntervalSince(last)) > Self.interval else { return }
        check(reportingResult: false)
    }

    func check(reportingResult: Bool) {
        guard installation == nil, staged == nil else {
            if reportingResult { showWindow() }
            return
        }
        if reportingResult {
            reportsResult = true
            showProgressAfterDelay()
        }
        guard request == nil else { return }
        lastAttempt = Date()
        let feed = feed
        request = Task {
            let result: Result<Reply, Error>
            do { result = .success(try await Self.fetch(feed)) }
            catch { result = .failure(error) }
            guard !Task.isCancelled else { return }
            finish(result)
        }
    }

    func channelDidChange() {
        available = nil
        request?.cancel()
        request = nil
        guard reportsResult || AppPreferences.enabled(AppPreferences.checkForUpdates) else { return }
        check(reportingResult: false)
    }

    private func cancel() {
        request?.cancel()
        request = nil
        reportsResult = false
        installation?.cancel()
        installOnQuit = false
        installation = nil
        discardDownload()
        if let staged { UpdateInstaller.discard(staged) }
        staged = nil
        closeWindow()
    }

    private func showProgressAfterDelay() {
        guard window == nil else { showWindow(); return }
        Task {
            try? await Task.sleep(for: Self.progressDelay)
            guard request != nil, reportsResult, window == nil else { return }
            progress.show("Checking for updates…")
            showWindow()
        }
    }

    private func showWindow() {
        if window == nil {
            let content = UpdateProgressView(progress: progress, cancel: { [weak self] in self?.cancel() }, install: { [weak self] in self?.install(relaunching: $0) })
            let window = NSWindow(contentViewController: NSHostingController(rootView: content))
            window.title = "Software Update"
            window.styleMask = [.titled, .miniaturizable]
            window.isReleasedWhenClosed = false
            window.isRestorable = false
            window.center()
            self.window = window
        }
        window?.makeKeyAndOrderFront(nil)
    }

    private func closeWindow() {
        window?.close()
        window = nil
    }

    private func discardDownload() {
        download?.removeFiles()
        download = nil
    }

    private func prepare(_ update: Reply.Update, _ package: UpdatePackage) {
        guard installation == nil, staged == nil else { return }
        available = nil
        request?.cancel()
        request = nil
        reportsResult = false
        progress.show("Downloading Pinna2HRTF \(update.version)…", total: package.size)
        showWindow()
        let progress = progress, app = Bundle.main.bundleURL
        installation = Task {
            var active: UpdateDownload?
            do {
                let download = try self.download ?? UpdateDownload(package: package) { bytes in Task { @MainActor in progress.receive(bytes) } }
                self.download = download
                active = download
                let image = try await download.run()
                try Task.checkCancellation()
                progress.show("Preparing the update…")
                let staged = try await Task.detached { try UpdateInstaller.stage(image, replacing: app) }.value
                download.removeFiles()
                guard !Task.isCancelled else { UpdateInstaller.discard(staged); return }
                self.download = nil
                self.staged = staged
                installation = nil
                progress.showReady("Pinna2HRTF \(update.version) is ready to install.")
            } catch {
                guard !Task.isCancelled else { active?.removeFiles(); return }
                NSLog("Pinna2HRTF: update failed: %@", error.localizedDescription)
                installation = nil
                closeWindow()
                offerRetry(update, package, after: error)
            }
        }
    }

    private func offerRetry(_ update: Reply.Update, _ package: UpdatePackage, after error: Error) {
        let alert = NSAlert()
        alert.messageText = error is URLError ? "Couldn’t download the update." : "Couldn’t install the update."
        alert.informativeText = error is URLError ? "Check your internet connection and try again." : error.localizedDescription
        alert.addButton(withTitle: "Try Again")
        alert.addButton(withTitle: "Cancel")
        alert.addButton(withTitle: "Open Download Page")
        store?.presentProjectAlert(alert) { [self] response in
            if response == .alertFirstButtonReturn { prepare(update, package); return }
            discardDownload()
            if response == .alertThirdButtonReturn { NSWorkspace.shared.open(update.url) }
        }
    }

    private func install(relaunching: Bool) {
        closeWindow()
        installOnQuit = !relaunching
        relaunchesAfterInstall = relaunching
        if relaunching { NSApp.terminate(nil) }
    }

    func finishBeforeQuitting() {
        if installation != nil, let download { UpdateInstaller.abandonAfterExit(download.folder) }
        installation?.cancel()
        guard let staged else { return }
        guard installOnQuit || relaunchesAfterInstall else { UpdateInstaller.discard(staged); return }
        let app = Bundle.main.bundleURL
        do { try UpdateInstaller.swap(staged, with: app) }
        catch {
            let alert = NSAlert()
            alert.messageText = "Couldn’t install the update."
            alert.informativeText = error.localizedDescription
            alert.runModal()
        }
        UpdateInstaller.cleanUpAfterExit(staged, app: app, relaunch: relaunchesAfterInstall)
    }

    private var isWorking: Bool {
        guard let store else { return true }
        return !store.runner.runningStages.isEmpty || store.runner.hasOutputOperations
            || store.meshEditorRequest != nil || store.ppmFittingRequest != nil || store.projectDuplicationRequest != nil
    }

    private func finish(_ result: Result<Reply, Error>) {
        request = nil
        closeWindow()
        let reports = reportsResult
        reportsResult = false
        switch result {
        case .failure(let error):
            NSLog("Pinna2HRTF: update check failed: %@", error.localizedDescription)
            if reports { show("Couldn’t check for updates.", "Check your internet connection and try again.") }
        case .success(let reply):
            guard reports || AppPreferences.enabled(AppPreferences.checkForUpdates) else { return }
            UserDefaults.standard.set(Date(), forKey: AppPreferences.lastUpdateCheck)
            let skipped = UserDefaults.standard.string(forKey: AppPreferences.skippedUpdate)
            available = reply.update.flatMap { $0.tag == skipped ? nil : reply }
            guard reports else { return }
            if let update = reply.update { offer(update, current: reply.current) }
            else { show("You’re up to date.", "Pinna2HRTF \(reply.current) is the newest version.") }
        }
    }

    private func show(_ message: String, _ detail: String) {
        let alert = NSAlert()
        alert.messageText = message
        alert.informativeText = detail
        store?.presentProjectAlert(alert) { _ in }
    }

    func offerAvailable() {
        guard let available, let update = available.update else { return }
        offer(update, current: available.current)
    }

    private func offer(_ update: Reply.Update, current: String) {
        let alert = NSAlert()
        alert.messageText = "Pinna2HRTF \(update.version) is available."
        alert.informativeText = "You have \(current)." + (update.channel == "stable" ? "" : " This is a beta version for testing.")
        let package = UpdateInstaller.canReplaceApp ? update.installer : nil
        alert.addButton(withTitle: package == nil ? "Open Download Page" : "Install Update")
        alert.addButton(withTitle: "Cancel").keyEquivalent = "\u{1b}"
        alert.addButton(withTitle: "Skip This Version")
        if AppPreferences.enabled(AppPreferences.checkForUpdates) {
            alert.showsSuppressionButton = true
            alert.suppressionButton?.title = "Don’t check for updates automatically"
        }
        store?.presentProjectAlert(alert) { [self] response in
            guard response == .alertFirstButtonReturn || response == .alertThirdButtonReturn else { return }
            if alert.suppressionButton?.state == .on { UserDefaults.standard.set(false, forKey: AppPreferences.checkForUpdates) }
            if response == .alertFirstButtonReturn {
                if let package { prepare(update, package) } else { NSWorkspace.shared.open(update.url) }
            }
            if response == .alertThirdButtonReturn {
                UserDefaults.standard.set(update.tag, forKey: AppPreferences.skippedUpdate)
                available = nil
            }
        }
    }

    nonisolated static func fetch(_ feed: URL) async throws -> Reply {
        var request = URLRequest(url: feed, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: responseTimeout)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("Pinna2HRTF", forHTTPHeaderField: "User-Agent")
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForResource = totalTimeout
        let session = URLSession(configuration: configuration)
        defer { session.finishTasksAndInvalidate() }
        let (data, response) = try await session.data(for: request)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw URLError(.badServerResponse) }
        var command: [String: Any] = ["releases": try JSONSerialization.jsonObject(with: data), "platform": "macos"]
        command["channel"] = UserDefaults.standard.string(forKey: AppPreferences.updateChannel).flatMap(UpdateChannel.init)?.rawValue
        let payload = try JSONSerialization.data(withJSONObject: command)
        return try await Task.detached {
            try JSONDecoder().decode(Reply.self, from: ProjectConfigDocument.run(["-m", "HRTFCalculation", "project", "update-check"], input: payload, operation: "update-check"))
        }.value
    }
}

@MainActor
private final class UpdateProgress: ObservableObject {
    @Published private(set) var message = ""
    @Published private(set) var received: Int64 = 0
    @Published private(set) var total: Int64?
    @Published private(set) var isReady = false

    func show(_ message: String, total: Int64? = nil) {
        self.message = message
        self.total = total
        received = 0
        isReady = false
    }

    func receive(_ bytes: Int64) { if total != nil { received = bytes } }

    func showReady(_ message: String) {
        show(message)
        isReady = true
    }
}

struct UpdateToolbar: ViewModifier {
    @ObservedObject var updates: UpdateChecker

    func body(content: Content) -> some View {
        content.toolbar {
            if let update = updates.available?.update {
                ToolbarItem(placement: .primaryAction) {
                    Button { updates.offerAvailable() } label: { Label("Update Available", systemImage: "arrow.down.circle") }
                        .help("Pinna2HRTF \(update.version) is available")
                }
            }
        }
    }
}

private struct UpdateProgressView: View {
    @ObservedObject var progress: UpdateProgress
    let cancel: () -> Void
    let install: (Bool) -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text(progress.message)
            if progress.isReady {
                HStack {
                    cancelButton
                    Spacer()
                    Button("Install on Quit") { install(false) }
                    Button("Install and Relaunch") { install(true) }.keyboardShortcut(.defaultAction)
                }
            } else {
                HStack(spacing: 12) {
                    progressBar.progressViewStyle(.linear).accessibilityLabel(progress.message)
                    cancelButton
                }
                if let total = progress.total {
                    Text("\(size(progress.received)) of \(size(total))").font(.callout).foregroundStyle(.secondary).monospacedDigit()
                }
            }
        }
        .padding(20)
        .frame(width: 420)
    }

    @ViewBuilder private var progressBar: some View {
        if let total = progress.total {
            ProgressView(value: Double(min(progress.received, total)), total: Double(total))
        } else {
            ProgressView()
        }
    }

    private var cancelButton: some View { Button("Cancel", action: cancel).keyboardShortcut(.cancelAction) }

    private func size(_ bytes: Int64) -> String { ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file) }
}
