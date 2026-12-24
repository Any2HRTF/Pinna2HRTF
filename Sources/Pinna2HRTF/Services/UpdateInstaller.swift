import AppKit
import CryptoKit
import Foundation
import Security

struct UpdatePackage: Decodable, Sendable {
    let url: URL
    let size: Int64
    let sha256: String
}

struct StagedUpdate: Sendable {
    let folder: URL
    let app: URL
}

enum UpdateError: LocalizedError {
    case damagedDownload, unexpectedContents, invalidSignature, newerSystemRequired, commandFailed(String)

    var errorDescription: String? {
        switch self {
        case .damagedDownload: "The downloaded file is damaged."
        case .unexpectedContents: "The installer doesn’t contain Pinna2HRTF."
        case .invalidSignature: "The new version couldn’t be verified."
        case .newerSystemRequired: "The new version needs a newer version of macOS."
        case .commandFailed(let detail): detail
        }
    }
}

final class UpdateDownload: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    private static let attemptsWithoutProgress = 4
    private static let retryDelay: Duration = .seconds(3)

    let folder: URL
    private let package: UpdatePackage
    private let progress: @Sendable (Int64) -> Void
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Void, Error>?
    private var resumeData: Data?
    private var receivedBytes: Int64 = 0
    private var fileError: Error?

    private var file: URL { folder.appendingPathComponent("Pinna2HRTF.dmg") }

    init(package: UpdatePackage, progress: @escaping @Sendable (Int64) -> Void) throws {
        self.package = package
        self.progress = progress
        folder = FileManager.default.temporaryDirectory.appendingPathComponent("Pinna2HRTF-update-" + UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    }

    func removeFiles() { try? FileManager.default.removeItem(at: folder) }

    func run() async throws -> URL {
        var failures = 0
        while true {
            let before = lock.withLock { receivedBytes }
            do {
                try await attempt()
                try await verify()
                return file
            } catch {
                try Task.checkCancellation()
                if error is UpdateError { throw error }
                failures = lock.withLock { receivedBytes } > before ? 1 : failures + 1
                guard failures < Self.attemptsWithoutProgress else { throw error }
                try await Task.sleep(for: Self.retryDelay)
            }
        }
    }

    private func attempt() async throws {
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 30
        let session = URLSession(configuration: configuration, delegate: self, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        let task = lock.withLock {
            fileError = nil
            return resumeData.map(session.downloadTask(withResumeData:)) ?? session.downloadTask(with: package.url)
        }
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                lock.withLock { self.continuation = continuation }
                task.resume()
            }
        } onCancel: { task.cancel() }
    }

    private func verify() async throws {
        let file = file, package = package
        let isIntact = try await Task.detached {
            let handle = try FileHandle(forReadingFrom: file)
            defer { try? handle.close() }
            var hash = SHA256(), count: Int64 = 0
            while let block = try autoreleasepool(invoking: { try handle.read(upToCount: 4 << 20) }), !block.isEmpty {
                hash.update(data: block)
                count += Int64(block.count)
            }
            return count == package.size && hash.finalize().map { String(format: "%02x", $0) }.joined() == package.sha256
        }.value
        guard isIntact else { throw UpdateError.damagedDownload }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didWriteData written: Int64, totalBytesWritten total: Int64, totalBytesExpectedToWrite expected: Int64) {
        lock.withLock { receivedBytes = total }
        progress(total)
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask, didFinishDownloadingTo location: URL) {
        do {
            guard let status = (downloadTask.response as? HTTPURLResponse)?.statusCode, [200, 206].contains(status) else { throw URLError(.badServerResponse) }
            try? FileManager.default.removeItem(at: file)
            try FileManager.default.moveItem(at: location, to: file)
        } catch { lock.withLock { fileError = error } }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        let (waiting, failure) = lock.withLock {
            defer { continuation = nil }
            resumeData = (error as? URLError)?.downloadTaskResumeData
            return (continuation, error ?? fileError)
        }
        if let failure { waiting?.resume(throwing: failure) } else { waiting?.resume() }
    }
}

enum UpdateInstaller {
    private static let volumeFolder = "Volume"

    static var canReplaceApp: Bool {
        let app = Bundle.main.bundleURL
        return app.pathExtension == "app" && !app.path.contains("/AppTranslocation/")
            && FileManager.default.isWritableFile(atPath: app.path)
            && FileManager.default.isWritableFile(atPath: app.deletingLastPathComponent().path)
    }

    static func stage(_ image: URL, replacing current: URL) throws -> StagedUpdate {
        let mount = image.deletingLastPathComponent().appendingPathComponent(volumeFolder, isDirectory: true)
        try FileManager.default.createDirectory(at: mount, withIntermediateDirectories: true)
        try run("/usr/bin/hdiutil", ["attach", image.path, "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", mount.path])
        defer { try? run("/usr/bin/hdiutil", ["detach", mount.path, "-force"]) }
        guard let source = try FileManager.default.contentsOfDirectory(at: mount, includingPropertiesForKeys: nil).first(where: { $0.pathExtension == "app" }) else {
            throw UpdateError.unexpectedContents
        }
        let folder = try FileManager.default.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: current, create: true)
        let staged = StagedUpdate(folder: folder, app: folder.appendingPathComponent(current.lastPathComponent, isDirectory: true))
        do {
            try run("/usr/bin/ditto", ["--noqtn", source.path, staged.app.path])
            try verify(staged.app, replacing: current)
            return staged
        } catch {
            discard(staged)
            throw error
        }
    }

    static func discard(_ staged: StagedUpdate) { try? FileManager.default.removeItem(at: staged.folder) }

    static func swap(_ staged: StagedUpdate, with current: URL) throws {
        guard renamex_np(staged.app.path, current.path, UInt32(RENAME_SWAP)) == 0 else {
            throw UpdateError.commandFailed(String(cString: strerror(errno)))
        }
        try? FileManager.default.setAttributes([.modificationDate: Date()], ofItemAtPath: current.path)
        LSRegisterURL(current as CFURL, true)
    }

    static func cleanUpAfterExit(_ staged: StagedUpdate, app: URL, relaunch: Bool) {
        runAfterExit("[ \"$4\" = yes ] && open \"$3\"; rm -rf \"$2\"", [staged.folder.path, app.path, relaunch ? "yes" : "no"])
    }

    static func abandonAfterExit(_ folder: URL) {
        runAfterExit("[ -d \"$2/\(volumeFolder)\" ] && hdiutil detach \"$2/\(volumeFolder)\" -force; rm -rf \"$2\"", [folder.path])
    }

    private static func runAfterExit(_ script: String, _ arguments: [String]) {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/bin/sh")
        process.arguments = ["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; " + script, "sh", String(ProcessInfo.processInfo.processIdentifier)] + arguments
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try? process.run()
    }

    private static func verify(_ candidate: URL, replacing current: URL) throws {
        guard let new = NSDictionary(contentsOf: candidate.appendingPathComponent("Contents/Info.plist")),
              let old = NSDictionary(contentsOf: current.appendingPathComponent("Contents/Info.plist")),
              let identifier = new["CFBundleIdentifier"] as? String, identifier == old["CFBundleIdentifier"] as? String else { throw UpdateError.unexpectedContents }
        if let minimum = new["LSMinimumSystemVersion"] as? String {
            let parts = minimum.split(separator: ".").compactMap { Int($0) } + [0, 0, 0]
            guard ProcessInfo.processInfo.isOperatingSystemAtLeast(.init(majorVersion: parts[0], minorVersion: parts[1], patchVersion: parts[2])) else { throw UpdateError.newerSystemRequired }
        }
        var code: SecStaticCode?
        let flags = SecCSFlags(rawValue: kSecCSCheckAllArchitectures | kSecCSCheckNestedCode | kSecCSStrictValidate)
        guard SecStaticCodeCreateWithPath(candidate as CFURL, [], &code) == errSecSuccess, let code,
              SecStaticCodeCheckValidity(code, flags, nil) == errSecSuccess else { throw UpdateError.invalidSignature }
        if let team = teamIdentifier(current) {
            guard teamIdentifier(candidate) == team else { throw UpdateError.invalidSignature }
        }
    }

    private static func teamIdentifier(_ app: URL) -> String? {
        var code: SecStaticCode?, information: CFDictionary?
        guard SecStaticCodeCreateWithPath(app as CFURL, [], &code) == errSecSuccess, let code,
              SecCodeCopySigningInformation(code, SecCSFlags(rawValue: kSecCSSigningInformation), &information) == errSecSuccess else { return nil }
        return (information as? [String: Any])?[kSecCodeInfoTeamIdentifier as String] as? String
    }

    private static func run(_ tool: String, _ arguments: [String]) throws {
        let process = Process(), errors = Pipe()
        process.executableURL = URL(fileURLWithPath: tool)
        process.arguments = arguments
        process.standardInput = FileHandle.nullDevice
        process.standardOutput = FileHandle.nullDevice
        process.standardError = errors
        try process.run()
        let detail = String(decoding: errors.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw UpdateError.commandFailed(detail.trimmingCharacters(in: .whitespacesAndNewlines)) }
    }
}
