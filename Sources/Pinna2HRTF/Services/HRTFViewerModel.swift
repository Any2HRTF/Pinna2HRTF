import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct HRTFSelection: Equatable {
    let source: URL
    let ear: String
}

struct HRTFCatalog: Decodable {
    struct Upsampled: Decodable { let directions: Int }
    let colormap: String
    let directions: Int
    let upsampled: Upsampled?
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

enum HRTFPlane: String, CaseIterable, Identifiable, Codable {
    case median, horizontal
    var id: String { rawValue }
    var title: String { rawValue.capitalized }
}

enum HRTFDisplay: String, CaseIterable, Identifiable, Codable {
    case magnitude, etc
    var id: String { rawValue }
    var title: String { self == .magnitude ? "Magnitude Spectrum" : "Energy–Time Curve" }
}

enum HRTFFrequencyRange: String, CaseIterable, Identifiable, Codable {
    case full, low, high, custom
    var id: String { rawValue }
    var title: String {
        switch self {
        case .full: "Full Range"
        case .low: "0–3 kHz"
        case .high: "3–18 kHz"
        case .custom: "Custom"
        }
    }
    init(from decoder: Decoder) throws {
        self = Self(rawValue: try decoder.singleValueContainer().decode(String.self)) ?? .full
    }

    var bounds: (Double, Double)? {
        switch self {
        case .low: (0, 3000)
        case .high: (3000, 18000)
        default: nil
        }
    }
}

struct HRTFViewerSettings: Codable, Equatable {
    var plane = HRTFPlane.median
    var display = HRTFDisplay.magnitude
    var frequencyRange = HRTFFrequencyRange.full
    var minimumFrequency = 1000.0
    var maximumFrequency = 18000.0
    var logFrequency = false
    var smoothing = 0
    var dynamicRange = 50.0
    var normalize = true
    var lockScale = false
    var lockedScale: [Double]?
}

@MainActor
final class HRTFViewerModel: ObservableObject {
    let ear: String
    let source: URL
    @Published var settings = AppPreferences.stored(HRTFViewerSettings.self, forKey: AppPreferences.hrtfViewer) ?? HRTFViewerSettings() {
        didSet {
            let lockedScale = settings.lockScale ? settings.lockedScale ?? [scale.lowerBound, scale.upperBound] : nil
            if settings.lockedScale != lockedScale { settings.lockedScale = lockedScale; return }
            AppPreferences.store(settings, forKey: AppPreferences.hrtfViewer)
        }
    }
    @Published var showsUpsampled = UserDefaults.standard.bool(forKey: AppPreferences.hrtfViewerUpsampled) {
        didSet { UserDefaults.standard.set(showsUpsampled, forKey: AppPreferences.hrtfViewerUpsampled) }
    }
    @Published private(set) var catalog: HRTFCatalog?
    @Published var selectedRow: Int?
    @Published private(set) var plot: HRTFPlot?
    @Published private(set) var colors: [Color] = []
    @Published private(set) var scale: ClosedRange<Double> = -50...0
    @Published private(set) var loading = false
    @Published private(set) var error: String?
    @Published var exportError: String?

    init(selection: HRTFSelection) {
        ear = selection.ear
        source = selection.source
        if let locked = settings.lockedScale, locked.count == 2, locked[0] < locked[1] { scale = locked[0]...locked[1] }
    }

    var request: [String: Any] {
        var command: [String: Any] = ["source": source.path, "ear": ear, "plane": settings.plane.rawValue,
                                      "display": settings.display.rawValue, "log_frequency": settings.logFrequency, "smoothing": settings.smoothing,
                                      "range": settings.dynamicRange, "normalize": settings.normalize]
        let bounds = settings.frequencyRange == .custom ? (settings.minimumFrequency, settings.maximumFrequency) : settings.frequencyRange.bounds
        if let bounds { command["min_frequency"] = bounds.0; command["max_frequency"] = bounds.1 }
        if showsUpsampled, catalog?.upsampled != nil { command["upsampled"] = true }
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
        guard catalog == nil else { return }
        do {
            let catalog = try await Self.call(["action": "inspect", "source": source.path], as: HRTFCatalog.self)
            let bytes = stride(from: 0, to: catalog.colormap.count - 5, by: 6).map { offset -> Color in
                let start = catalog.colormap.index(catalog.colormap.startIndex, offsetBy: offset)
                let value = Int(catalog.colormap[start..<catalog.colormap.index(start, offsetBy: 6)], radix: 16) ?? 0
                return Color(red: Double(value >> 16 & 255) / 255, green: Double(value >> 8 & 255) / 255, blue: Double(value & 255) / 255)
            }
            colors = bytes
            self.catalog = catalog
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
            if !settings.lockScale { scale = result.minimum...max(result.maximum, result.minimum + 0.001) }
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
        panel.nameFieldStringValue = "\(source.deletingPathExtension().lastPathComponent)_\(ear)_\(settings.plane.rawValue)\(request["upsampled"] == nil ? "" : "_upsampled").png"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let command = request.merging(["action": "export", "output": url.path]) { $1 }
        Task {
            do {
                _ = try await Self.call(command, as: [String: String].self)
            } catch {
                exportError = error.localizedDescription
            }
        }
    }
}
