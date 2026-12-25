import Foundation

final class StatusService: @unchecked Sendable {
    static let shared = StatusService()

    private final class Lane {
        let command: String
        let gate = NSLock()
        let worker = LockedValue<CLIWorker?>(nil)
        init(_ command: String) { self.command = command }
    }

    private static let timeout: TimeInterval = 600
    private let quick = Lane("status-worker")
    private let solverResults = Lane("status-worker")
    private let plots = Lane("hrtf-worker")
    @MainActor private var openPlotViewers = 0
    private let stopped = LockedValue(false)

    func status(_ payload: [String: Any], includeSolverResults: Bool) throws -> Data {
        var command = payload
        command["include_solver_results"] = includeSolverResults
        command["action"] = "status"
        if let reply = try workerReply(command, lane: includeSolverResults ? solverResults : quick, operation: "status", wait: 0.3) { return reply }
        guard !stopped.value else { throw CancellationError() }
        return try ProjectConfigDocument.request("status", command, timeout: Self.timeout)
    }

    func project(_ action: String, _ payload: [String: Any], operation: String) throws -> Data {
        let command = payload.merging(["action": action]) { $1 }
        if let reply = try workerReply(command, lane: quick, operation: operation) { return reply }
        return try ProjectConfigDocument.run(["-m", "HRTFCalculation", "project", action], input: JSONSerialization.data(withJSONObject: payload), operation: operation)
    }

    func hrtf(_ command: [String: Any]) throws -> Data {
        let operation = "HRTF plotting"
        let waits: [String: TimeInterval] = ["inspect": 0.3, "plot": 0.3, "directions": 2, "mesh": 2]
        if let wait = (command["action"] as? String).flatMap({ waits[$0] }),
           let reply = try workerReply(command, lane: plots, operation: operation, wait: wait) { return reply }
        return try ProjectConfigDocument.run(["-m", "HRTFCalculation", "hrtf"], input: JSONSerialization.data(withJSONObject: command), timeout: 120, operation: operation)
    }

    private func workerReply(_ command: [String: Any], lane: Lane, operation: String, wait: TimeInterval = 0) throws -> Data? {
        guard lane.gate.lock(before: Date().addingTimeInterval(wait)) else { return nil }
        defer { lane.gate.unlock() }
        guard !stopped.value else { throw CancellationError() }
        guard let pythonURL = ProjectConfigDocument.pythonURL else { return nil }
        let input = try JSONSerialization.data(withJSONObject: command)
        let deadline = Date().addingTimeInterval(Self.timeout)
        let reply: Data
        do {
            let worker: CLIWorker
            if let current = lane.worker.value, current.isRunning {
                worker = current
            } else {
                worker = try CLIWorker(pythonURL: pythonURL, workingDirectory: Defaults.pipelineRoot, command: lane.command, timeout: Self.timeout)
                lane.worker.value = worker
            }
            reply = try worker.execute(input)
        } catch {
            lane.worker.value?.cancel()
            lane.worker.value = nil
            if Date() >= deadline { throw error }
            NSLog("Pinna2HRTF: %@ failed, repeating the request in a separate process: %@", lane.command, error.localizedDescription)
            return nil
        }
        if let object = try JSONSerialization.jsonObject(with: reply) as? [String: Any], let message = object["error"] as? String {
            throw ProjectConfigDocument.CommandFailure(operation: operation, detail: message, reason: message)
        }
        return reply
    }

    @MainActor func plotViewerOpened() { openPlotViewers += 1 }

    @MainActor func plotViewerClosed() {
        openPlotViewers -= 1
        Task { @MainActor in
            try? await Task.sleep(for: .seconds(30))
            guard openPlotViewers == 0 else { return }
            plots.worker.value?.cancel()
        }
    }

    func stop() {
        stopped.value = true
        for lane in [quick, solverResults, plots] { lane.worker.value?.cancel() }
    }
}
