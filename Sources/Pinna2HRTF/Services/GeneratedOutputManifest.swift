import Foundation

final class GeneratedOutputManifest {
    enum OutputStage: String, Codable, CaseIterable {
        case scanPreparation = "Scan-Preparation"
        case inference = "Inference", preprocessing = "Preprocessing"
        case numcalc = "Numcalc", postprocessing = "Postprocessing"
        var order: Int { Self.allCases.firstIndex(of: self)! }
    }
    struct ResetResult: Decodable {
        var fromStage: OutputStage? = nil
        var deleted = 0, modified = 0, protectedInputs = 0, nonEmpty = 0, errors = 0
        var kept: [String] = [], messages: [String] = []
        var failure: String?

        var success: Bool { errors == 0 && failure == nil }
        var summary: String {
            if let failure { return "Could not reset outputs: \(failure)" }
            let scope = fromStage.map { ($0 == .numcalc ? "NumCalc" : $0 == .scanPreparation ? "ScanPreparation" : $0.rawValue) + " onward" } ?? "all"
            var lines = ["Outputs reset (\(scope)): deleted \(deleted), kept modified \(modified), kept input files \(protectedInputs), kept non-empty folders \(nonEmpty), errors \(errors)."]
            if !kept.isEmpty { lines.append("Kept modified files: " + kept.map { URL(fileURLWithPath: $0).lastPathComponent }.joined(separator: ", ")) }
            return (lines + messages).joined(separator: "\n")
        }
    }
    enum Failure: LocalizedError {
        case invalidRoot, unsafePath, busy, invalidManifest, changingFile
        var errorDescription: String? {
            switch self {
            case .invalidRoot: "Choose a separate project output folder."
            case .unsafePath: "Linked or protected output paths cannot be managed automatically."
            case .busy: "Project outputs are busy."
            case .invalidManifest: "The generated-output manifest is invalid or unsupported."
            case .changingFile: "An output file is still changing."
            }
        }
    }
    private let request: [String: Any]
    private(set) var protectedInputs: [String] = []
    private let root: URL
    private let gate = NSLock()
    private var worker: CLIWorker?
    private(set) var token = ""

    init(request: [String: Any]) throws {
        guard let projectRoot = request["root"] as? String, !projectRoot.isEmpty, projectRoot != "/" else { throw Failure.invalidRoot }
        root = URL(fileURLWithPath: projectRoot)
        self.request = request
    }

    func begin(_ stage: OutputStage) throws {
        gate.lock()
        defer { gate.unlock() }
        guard worker == nil else { throw Failure.busy }
        guard let python = ProjectConfigDocument.pythonURL else { throw Failure.invalidRoot }
        let session = try CLIWorker(pythonURL: python, workingDirectory: Defaults.pipelineRoot,
                                    command: "output-worker", timeout: 3600)
        var payload = request
        payload["stage"] = stage.rawValue
        let data = try session.execute(JSONSerialization.data(withJSONObject: payload))
        struct Ready: Decodable { let ready: Bool; let token: String; let inputs: [String] }
        let ready = try JSONDecoder().decode(Ready.self, from: data)
        guard ready.ready else { throw Failure.invalidManifest }
        token = ready.token
        protectedInputs = ready.inputs
        worker = session
    }

    func complete() throws {
        gate.lock()
        defer { gate.unlock() }
        guard let session = worker else { return }
        defer { worker = nil }
        let data = try session.execute(JSONSerialization.data(withJSONObject: ["action": "complete"]))
        guard (try JSONSerialization.jsonObject(with: data) as? [String: Bool])?["complete"] == true else { throw Failure.invalidManifest }
    }

    private func perform(_ fields: [String: Any]) throws -> Data {
        let payload = request.merging(fields) { _, new in new }
        return try ProjectConfigDocument.run(["-m", "HRTFCalculation", "outputs"],
            input: JSONSerialization.data(withJSONObject: payload), timeout: 3600, operation: "Project outputs")
    }

    func recordGeneratedFiles(_ urls: [URL]) throws {
        _ = try perform(["action": "record", "paths": urls.map(\.path)])
    }

    func hasOutputs(from stage: OutputStage) throws -> Bool {
        guard FileManager.default.fileExists(atPath: root.path) else { return false }
        let data = try perform(["action": "status"])
        struct Status: Decodable { let stages: [OutputStage] }
        return try JSONDecoder().decode(Status.self, from: data).stages.contains { $0.order >= stage.order }
    }

    func reset(from stage: OutputStage? = nil) -> ResetResult {
        guard FileManager.default.fileExists(atPath: root.path) else { return ResetResult(fromStage: stage) }
        do {
            let data = try perform(["action": "reset", "stage": stage?.rawValue ?? ""])
            var result = try JSONDecoder().decode(ResetResult.self, from: data)
            result.fromStage = stage
            return result
        } catch { return ResetResult(fromStage: stage, failure: error.localizedDescription) }
    }
}
