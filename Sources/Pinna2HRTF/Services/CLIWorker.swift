import Foundation
import Darwin

final class CLIWorker: @unchecked Sendable {
    private let process: Process
    private let inputPipe = Pipe()
    private let outputPipe = Pipe()
    private let errorPipe = Pipe()
    private let lock = NSLock()
    private var buffer = Data()
    private let stopped = LockedValue(false)

    private let timeout: TimeInterval

    convenience init(pythonURL: URL, workingDirectory: URL, command: String, timeout: TimeInterval = 120) throws {
        let process = Process()
        process.executableURL = pythonURL
        process.arguments = ["-B", "-u", "-m", "HRTFCalculation", command]
        process.currentDirectoryURL = workingDirectory
        try self.init(process: process, timeout: timeout)
    }

    convenience init(command: String, environment: EnvironmentConfig, timeout: TimeInterval = 120) throws {
        let process = try ProcessLauncher.shared.makeProcess(.python(["-B", "-u", "-m", "HRTFCalculation", command]), environment: environment)
        try self.init(process: process, timeout: timeout)
    }

    private init(process: Process, timeout: TimeInterval) throws {
        self.process = process
        self.timeout = timeout
        process.standardInput = inputPipe
        process.standardOutput = outputPipe
        process.standardError = errorPipe
        errorPipe.fileHandleForReading.readabilityHandler = { handle in
            let data = handle.availableData
            if data.isEmpty { handle.readabilityHandler = nil; return }
            NSLog("Pinna2HRTF CLI worker: %@", String(decoding: data.prefix(8192), as: UTF8.self))
        }
        try ProcessLauncher.shared.launch(process)
    }

    var isRunning: Bool {
        !stopped.value && process.isRunning
    }

    func execute(_ request: Data) throws -> Data {
        try response(to: request).data
    }

    func response(to request: Data) throws -> (data: Data, error: String?) {
        lock.lock()
        defer { lock.unlock() }

        guard !stopped.value, process.isRunning else {
            throw ProjectValidation.Failure(message: "The CLI worker stopped unexpectedly.")
        }

        var line = request
        line.append(0x0A)
        do {
            try inputPipe.fileHandleForWriting.write(contentsOf: line)
        } catch {
            stopLocked()
            throw ProjectValidation.Failure(message: "The CLI worker stopped unexpectedly.")
        }

        let descriptor = outputPipe.fileHandleForReading.fileDescriptor
        let deadline = Date().addingTimeInterval(timeout)
        var chunk = [UInt8](repeating: 0, count: 64 * 1024)
        var searched = 0
        while true {
            while let newline = buffer[(buffer.startIndex + searched)...].firstIndex(of: 0x0A) {
                searched = 0
                let candidate = Data(buffer[buffer.startIndex..<newline])
                buffer.removeSubrange(buffer.startIndex...newline)
                if let object = try? JSONSerialization.jsonObject(with: candidate) as? [String: Any] {
                    return (candidate, object["error"] as? String)
                }
                if !candidate.allSatisfy({ $0 == 0x20 || $0 == 0x09 || $0 == 0x0D }) {
                    NSLog("Pinna2HRTF: ignored non-JSON CLI worker output: %@", String(decoding: candidate.prefix(500), as: UTF8.self))
                }
            }
            searched = buffer.count
            var poller = pollfd(fd: descriptor, events: Int16(POLLIN), revents: 0)
            let ready = poll(&poller, 1, 250)
            if ready < 0 && errno == EINTR { continue }
            if ready < 0 || Date() > deadline || (ready == 0 && !process.isRunning) {
                stopLocked()
                throw ProjectValidation.Failure(message: "The CLI worker stopped or timed out.")
            }
            if ready == 0 { continue }
            let count = chunk.withUnsafeMutableBytes { read(descriptor, $0.baseAddress, $0.count) }
            if count > 0 {
                buffer.append(contentsOf: chunk[0..<count])
            } else if count < 0 && (errno == EINTR || errno == EAGAIN) {
                continue
            } else {
                stopLocked()
                throw ProjectValidation.Failure(message: "The CLI worker closed its output unexpectedly.")
            }
        }
    }

    func cancel() { stop() }

    private func stopLocked() {
        buffer.removeAll()
        stop()
    }

    private func stop() {
        stopped.value = true
        if process.isRunning { Darwin.kill(process.processIdentifier, SIGKILL) }
        ProcessLauncher.shared.unregister(process)
    }

    deinit {
        if process.isRunning { Darwin.kill(process.processIdentifier, SIGKILL) }
        ProcessLauncher.shared.unregister(process)
        try? inputPipe.fileHandleForWriting.close()
    }
}
