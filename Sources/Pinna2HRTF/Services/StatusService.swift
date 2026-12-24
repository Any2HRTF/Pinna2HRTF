import Foundation

final class StatusService: @unchecked Sendable {
    static let shared = StatusService()

    private final class Lane {
        let gate = NSLock()
        let worker = LockedValue<CLIWorker?>(nil)
    }

    private static let timeout: TimeInterval = 600
    private let quick = Lane()
    private let solverResults = Lane()
    private let stopped = LockedValue(false)

    func status(_ payload: [String: Any], includeSolverResults: Bool) throws -> Data {
        var command = payload
        command["include_solver_results"] = includeSolverResults
        if let reply = try workerReply(command, lane: includeSolverResults ? solverResults : quick) { return reply }
        guard !stopped.value else { throw CancellationError() }
        return try ProjectConfigDocument.request("status", command, timeout: Self.timeout)
    }

    private func workerReply(_ command: [String: Any], lane: Lane) throws -> Data? {
        guard lane.gate.try() else { return nil }
        defer { lane.gate.unlock() }
        guard !stopped.value else { throw CancellationError() }
        guard let pythonURL = ProjectConfigDocument.pythonURL else { return nil }
        var request = command
        request["action"] = "status"
        let input = try JSONSerialization.data(withJSONObject: request)
        let deadline = Date().addingTimeInterval(Self.timeout)
        let reply: Data
        do {
            let worker: CLIWorker
            if let current = lane.worker.value, current.isRunning {
                worker = current
            } else {
                worker = try CLIWorker(pythonURL: pythonURL, workingDirectory: Defaults.pipelineRoot, command: "status-worker", timeout: Self.timeout)
                lane.worker.value = worker
            }
            reply = try worker.execute(input)
        } catch {
            lane.worker.value?.cancel()
            lane.worker.value = nil
            if Date() >= deadline { throw error }
            NSLog("Pinna2HRTF: status worker failed, checking in a separate process: %@", error.localizedDescription)
            return nil
        }
        if let object = try JSONSerialization.jsonObject(with: reply) as? [String: Any], let message = object["error"] as? String {
            throw ProjectConfigDocument.CommandFailure(operation: "status", detail: message, reason: message)
        }
        return reply
    }

    func stop() {
        stopped.value = true
        quick.worker.value?.cancel()
        solverResults.worker.value?.cancel()
    }
}
