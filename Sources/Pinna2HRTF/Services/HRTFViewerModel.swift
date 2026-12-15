import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct HRTFSelection: Equatable {
    let source: URL
    let ear: String
}

struct HRTFSource: Decodable, Hashable {
    let path: String
    let label: String
}

struct HRTFCatalog: Decodable {
    let sources: [HRTFSource]
    let frequencyRange: [Double]
    let colormap: String

    enum CodingKeys: String, CodingKey { case sources, colormap, frequencyRange = "frequency_range" }
}

struct HRTFPlot: Decodable {
    let x: [Double]
    let y: [Double]
    let values: [[Double]]
    let xLabel: String
    let yLabel: String
    let unit: String
    let minimum: Double
    let maximum: Double

    enum CodingKeys: String, CodingKey { case x, y, values, unit, minimum, maximum, xLabel = "x_label", yLabel = "y_label" }
}

enum HRTFPlane: String, CaseIterable, Identifiable {
    case median, horizontal, sagittal
    var id: String { rawValue }
    var title: String { rawValue.capitalized }
    var offsetTitle: String? { self == .horizontal ? "Elevation" : self == .sagittal ? "Lateral angle" : nil }
}

enum HRTFDisplay: String, CaseIterable, Identifiable {
    case magnitude, etc
    var id: String { rawValue }
    var title: String { self == .magnitude ? "Magnitude Spectrum" : "Energy–Time Curve" }
}

enum HRTFFrequencyRange: String, CaseIterable, Identifiable {
    case full, audible, pinna, custom
    var id: String { rawValue }
    var title: String {
        switch self {
        case .full: "Full Range"
        case .audible: "1–18 kHz"
        case .pinna: "4–16 kHz"
        case .custom: "Custom"
        }
    }
    var bounds: (Double, Double)? {
        switch self {
        case .audible: (1000, 18000)
        case .pinna: (4000, 16000)
        default: nil
        }
    }
}

@MainActor
final class HRTFViewerModel: ObservableObject {
    let ear: String
    @Published var source: URL
    @Published var sources: [HRTFSource] = []
    @Published var plane: HRTFPlane = .median
    @Published var offset = 0.0
    @Published var tolerance = 2.0
    @Published var display: HRTFDisplay = .magnitude
    @Published var frequencyRange: HRTFFrequencyRange = .full
    @Published var minimumFrequency = 1000.0
    @Published var maximumFrequency = 18000.0
    @Published var logFrequency = false
    @Published var smoothing = 0
    @Published var dynamicRange = 50.0
    @Published var normalize = true
    @Published var lockScale = false
    @Published var selectedRow: Int?
    @Published private(set) var plot: HRTFPlot?
    @Published private(set) var colors: [Color] = []
    @Published private(set) var scale: ClosedRange<Double> = -50...0
    @Published private(set) var loading = false
    @Published private(set) var error: String?
    @Published var exportMessage: String?

    init(selection: HRTFSelection) {
        ear = selection.ear
        source = selection.source
    }

    var request: [String: Any] {
        var command: [String: Any] = ["source": source.path, "ear": ear, "plane": plane.rawValue, "offset": offset, "tolerance": tolerance,
                                      "display": display.rawValue, "log_frequency": logFrequency, "smoothing": smoothing,
                                      "range": dynamicRange, "normalize": normalize]
        let bounds = frequencyRange == .custom ? (minimumFrequency, maximumFrequency) : frequencyRange.bounds
        if let bounds { command["min_frequency"] = bounds.0; command["max_frequency"] = bounds.1 }
        return command
    }

    var requestKey: String {
        (try? JSONSerialization.data(withJSONObject: request, options: .sortedKeys)).map { String(decoding: $0, as: UTF8.self) } ?? ""
    }

    private static func call<T: Decodable>(_ command: [String: Any], as type: T.Type) async throws -> T {
        let input = try JSONSerialization.data(withJSONObject: command)
        return try await Task.detached(priority: .userInitiated) {
            try JSONDecoder().decode(type, from: try ProjectConfigDocument.run(["-m", "HRTFCalculation", "hrtf"], input: input, timeout: 120, operation: "HRTF plotting"))
        }.value
    }

    func open() async {
        do {
            let catalog = try await Self.call(["action": "inspect", "source": source.path], as: HRTFCatalog.self)
            sources = catalog.sources
            let bytes = stride(from: 0, to: catalog.colormap.count - 5, by: 6).map { offset -> Color in
                let start = catalog.colormap.index(catalog.colormap.startIndex, offsetBy: offset)
                let value = Int(catalog.colormap[start..<catalog.colormap.index(start, offsetBy: 6)], radix: 16) ?? 0
                return Color(red: Double(value >> 16 & 255) / 255, green: Double(value >> 8 & 255) / 255, blue: Double(value & 255) / 255)
            }
            colors = bytes
            if let low = catalog.frequencyRange.first, let high = catalog.frequencyRange.last {
                minimumFrequency = max(minimumFrequency, low)
                maximumFrequency = min(maximumFrequency, high)
            }
        } catch {
            self.error = error.localizedDescription
        }
    }

    func load() async {
        loading = true
        let command = request.merging(["action": "plot"]) { $1 }
        do {
            let result = try await Self.call(command, as: HRTFPlot.self)
            guard !Task.isCancelled else { return }
            guard result.values.count == result.y.count, result.values.allSatisfy({ $0.count == result.x.count }) else {
                throw ProjectValidation.Failure(message: "Invalid HRTF plot data.")
            }
            plot = result
            error = nil
            if !lockScale { scale = result.minimum...max(result.maximum, result.minimum + 0.001) }
            if let row = selectedRow, row >= result.y.count { selectedRow = nil }
        } catch {
            guard !Task.isCancelled else { return }
            plot = nil
            self.error = error.localizedDescription
        }
        loading = false
    }

    func color(_ value: Double) -> Color {
        guard !colors.isEmpty else { return .gray }
        let fraction = (value - scale.lowerBound) / (scale.upperBound - scale.lowerBound)
        return colors[min(max(Int((fraction * Double(colors.count - 1)).rounded()), 0), colors.count - 1)]
    }

    func export() {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.directoryURL = source.deletingLastPathComponent()
        panel.nameFieldStringValue = "\(source.deletingPathExtension().lastPathComponent)_\(ear)_\(plane.rawValue).png"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let command = request.merging(["action": "export", "output": url.path]) { $1 }
        Task {
            do {
                _ = try await Self.call(command, as: [String: String].self)
                exportMessage = "Saved \(url.lastPathComponent)."
            } catch {
                exportMessage = error.localizedDescription
            }
        }
    }
}
