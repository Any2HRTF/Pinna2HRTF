import Foundation

final class GeometryService: @unchecked Sendable {
    static let shared = GeometryService()

    struct CommandFailure: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    private final class Lane {
        let gate = NSLock()
        let worker = LockedValue<CLIWorker?>(nil)
        var environment: EnvironmentConfig?
        var lastUse = Date()
    }

    private let values = Lane()
    private let preview = Lane()
    private let stopped = LockedValue(false)

    func request(_ action: String, payload: [String: Any], environment: EnvironmentConfig, cancelled: LockedValue<Bool>? = nil) throws -> Data {
        let lane = action == "head-preview" ? preview : values
        var command = payload
        command["action"] = action
        let input = try JSONSerialization.data(withJSONObject: command)
        lane.gate.lock()
        defer {
            stopWhenUnused(lane)
            lane.gate.unlock()
        }

        for attempt in 0...1 {
            guard !stopped.value, cancelled?.value != true else { throw CancellationError() }
            if lane.environment != environment || lane.worker.value?.isRunning != true {
                lane.worker.value?.cancel()
                lane.worker.value = try CLIWorker(command: "geometry-worker", environment: environment, timeout: 180)
                lane.environment = environment
            }
            guard let worker = lane.worker.value else { throw CancellationError() }
            do {
                guard cancelled?.value != true else { throw CancellationError() }
                let reply = try worker.execute(input)
                guard cancelled?.value != true else { throw CancellationError() }
                guard let object = try JSONSerialization.jsonObject(with: reply) as? [String: Any] else {
                    throw ProjectValidation.Failure(message: "Invalid geometry worker response.")
                }
                if let error = object["error"] as? String { throw CommandFailure(message: error) }
                return reply
            } catch let error as CancellationError {
                throw error
            } catch let error as CommandFailure {
                throw error
            } catch {
                worker.cancel()
                lane.worker.value = nil
                if attempt == 1 || cancelled?.value == true || stopped.value { throw error }
            }
        }
        throw CancellationError()
    }

    private func stopWhenUnused(_ lane: Lane) {
        let used = Date()
        lane.lastUse = used
        DispatchQueue.global().asyncAfter(deadline: .now() + 120) {
            guard lane.gate.try() else { return }
            defer { lane.gate.unlock() }
            guard lane.lastUse == used else { return }
            lane.worker.value?.cancel()
            lane.worker.value = nil
        }
    }

    func stop() {
        stopped.value = true
        values.worker.value?.cancel()
        preview.worker.value?.cancel()
    }
}
