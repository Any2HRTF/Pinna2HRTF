import AppKit
import Foundation
import SwiftUI

enum UpdateChannel: String, CaseIterable, Identifiable {
    case main, beta, alpha

    var id: Self { self }
    var title: String { rawValue.capitalized }

    static var installed: UpdateChannel {
        let version = AboutInfo(externalDirectory: "").version.lowercased()
        return [.alpha, .beta].first { version.contains($0.rawValue) } ?? .main
    }
}

@MainActor
final class UpdateChecker {
    struct Reply: Decodable, Sendable {
        struct Update: Decodable, Sendable { let tag: String; let version: String; let channel: String; let url: URL }
        let current: String
        let update: Update?
    }

    nonisolated static let feed = URL(string: "https://api.github.com/repos/Any2HRTF/Pinna2HRTF/releases?per_page=100")!
    private static let interval: TimeInterval = 24 * 60 * 60
    private static let retryInterval: TimeInterval = 60 * 60
    nonisolated private static let responseTimeout: TimeInterval = 15
    nonisolated private static let totalTimeout: TimeInterval = 20
    private static let progressDelay: Duration = .milliseconds(500)

    weak var store: AppStore?
    private let feed: URL
    private var request: Task<Void, Never>?
    private var progress: NSWindow?
    private var reportsResult = false
    private var lastAttempt = Date.distantPast

    init(feed: URL = UpdateChecker.feed) { self.feed = feed }

    func checkIfDue() {
        guard AppPreferences.enabled(AppPreferences.checkForUpdates), !isWorking,
              Date().timeIntervalSince(lastAttempt) > Self.retryInterval else { return }
        let last = UserDefaults.standard.object(forKey: AppPreferences.lastUpdateCheck) as? Date ?? .distantPast
        guard abs(Date().timeIntervalSince(last)) > Self.interval else { return }
        check(reportingResult: false)
    }

    func check(reportingResult: Bool) {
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

    private func cancel() {
        request?.cancel()
        request = nil
        reportsResult = false
        closeProgress()
    }

    private func showProgressAfterDelay() {
        guard progress == nil else { progress?.makeKeyAndOrderFront(nil); return }
        Task {
            try? await Task.sleep(for: Self.progressDelay)
            guard request != nil, reportsResult, progress == nil else { return }
            let window = NSWindow(contentViewController: NSHostingController(rootView: UpdateProgressView { [weak self] in self?.cancel() }))
            window.title = "Software Update"
            window.styleMask = [.titled]
            window.isReleasedWhenClosed = false
            window.isRestorable = false
            window.center()
            progress = window
            window.makeKeyAndOrderFront(nil)
        }
    }

    private func closeProgress() {
        progress?.close()
        progress = nil
    }

    private var isWorking: Bool {
        guard let store else { return true }
        return !store.runner.runningStages.isEmpty || store.runner.hasOutputOperations
            || store.meshEditorRequest != nil || store.ppmFittingRequest != nil || store.projectDuplicationRequest != nil
    }

    private func finish(_ result: Result<Reply, Error>) {
        request = nil
        closeProgress()
        let reports = reportsResult
        reportsResult = false
        switch result {
        case .failure(let error):
            NSLog("Pinna2HRTF: update check failed: %@", error.localizedDescription)
            if reports { show("Couldn’t check for updates.", "Check your internet connection and try again.") }
        case .success(let reply):
            guard reports || (!isWorking && NSApp.mainWindow.map { $0.attachedSheet == nil } == true) else { lastAttempt = .distantPast; return }
            guard reports || AppPreferences.enabled(AppPreferences.checkForUpdates) else { return }
            UserDefaults.standard.set(Date(), forKey: AppPreferences.lastUpdateCheck)
            let skipped = UserDefaults.standard.string(forKey: AppPreferences.skippedUpdate)
            if let update = reply.update, reports || update.tag != skipped { offer(update, current: reply.current) }
            else if reports { show("You’re up to date.", "Pinna2HRTF \(reply.current) is the newest version.") }
        }
    }

    private func show(_ message: String, _ detail: String) {
        let alert = NSAlert()
        alert.messageText = message
        alert.informativeText = detail
        store?.presentProjectAlert(alert) { _ in }
    }

    private func offer(_ update: Reply.Update, current: String) {
        let alert = NSAlert()
        alert.messageText = "Pinna2HRTF \(update.version) is available."
        alert.informativeText = "You have \(current)." + (update.channel == "main" ? "" : " This is \(update.channel == "alpha" ? "an alpha" : "a beta") version for testing.")
        alert.addButton(withTitle: "Download")
        alert.addButton(withTitle: "Later").keyEquivalent = "\u{1b}"
        alert.addButton(withTitle: "Skip This Version")
        if AppPreferences.enabled(AppPreferences.checkForUpdates) {
            alert.showsSuppressionButton = true
            alert.suppressionButton?.title = "Don’t check for updates automatically"
        }
        store?.presentProjectAlert(alert) { response in
            if alert.suppressionButton?.state == .on { UserDefaults.standard.set(false, forKey: AppPreferences.checkForUpdates) }
            if response == .alertFirstButtonReturn { NSWorkspace.shared.open(update.url) }
            if response == .alertThirdButtonReturn { UserDefaults.standard.set(update.tag, forKey: AppPreferences.skippedUpdate) }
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

private struct UpdateProgressView: View {
    let cancel: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Checking for updates…")
            ProgressView().progressViewStyle(.linear)
            Button("Cancel", action: cancel)
                .keyboardShortcut(.cancelAction)
                .frame(maxWidth: .infinity, alignment: .trailing)
        }
        .padding(20)
        .frame(width: 320)
    }
}
