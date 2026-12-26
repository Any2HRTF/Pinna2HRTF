import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct HRTFSelection: Equatable {
    let source: URL
}

struct HRTFCatalog: Decodable {
    struct Upsampled: Decodable { let directions: Int }
    let colormap: String
    let directions: Int
    let ears: Int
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

struct HRTFDirections: Decodable {
    let azimuth: [Double]
    let elevation: [Double]
    let x: [Double]
    let xLabel: String
    let values: [[Double]]
    let plane: [Int]
    let unit: String
    let minimum: Double
    let maximum: Double

    let vectors: [SIMD3<Double>]
    let broadband: [Double]
    let broadbandRange: ClosedRange<Double>?

    private enum CodingKeys: String, CodingKey { case azimuth, elevation, x, values, plane, unit, minimum, maximum, xLabel = "x_label" }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        azimuth = try container.decode([Double].self, forKey: .azimuth)
        elevation = try container.decode([Double].self, forKey: .elevation)
        x = try container.decode([Double].self, forKey: .x)
        xLabel = try container.decode(String.self, forKey: .xLabel)
        values = try container.decode([[Double]].self, forKey: .values)
        plane = try container.decode([Int].self, forKey: .plane)
        unit = try container.decode(String.self, forKey: .unit)
        minimum = try container.decode(Double.self, forKey: .minimum)
        maximum = try container.decode(Double.self, forKey: .maximum)
        vectors = zip(azimuth, elevation).map { azimuth, elevation in
            let azimuth = azimuth * .pi / 180, elevation = elevation * .pi / 180
            return SIMD3(cos(elevation) * cos(azimuth), cos(elevation) * sin(azimuth), sin(elevation))
        }
        broadband = values.map { row in
            let power = row.reduce(0) { $0 + pow(10, $1 / 10) } / Double(max(row.count, 1))
            return 10 * log10(max(power, 1e-30))
        }
        if let low = broadband.min(), let high = broadband.max(), high > low { broadbandRange = low...high } else { broadbandRange = nil }
    }

    func column(nearest value: Double) -> Int? {
        x.indices.min { abs(x[$0] - value) < abs(x[$1] - value) }
    }

    func title(_ index: Int) -> String {
        "\(Int(azimuth[index].rounded()))° az, \(Int(elevation[index].rounded()))° el"
    }
}

struct HRTFMesh: Decodable {
    let vertices: [SIMD3<Double>]
    let faces: [SIMD3<Int>]
    let normals: [SIMD3<Double>]
    let extent: Double
    let side: String?

    private enum CodingKeys: String, CodingKey { case vertices, faces, side }

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        let vertices = try values.decode([[Double]].self, forKey: .vertices).filter { $0.count == 3 }.map { SIMD3($0[0], $0[1], $0[2]) }
        var faces = try values.decode([[Int]].self, forKey: .faces)
            .filter { $0.count == 3 && $0.allSatisfy { vertices.indices.contains($0) } }.map { SIMD3($0[0], $0[1], $0[2]) }
        func normal(_ face: SIMD3<Int>) -> SIMD3<Double> {
            let a = vertices[face.x], b = vertices[face.y], c = vertices[face.z]
            let u = b - a, v = c - a
            return SIMD3(u.y * v.z - u.z * v.y, u.z * v.x - u.x * v.z, u.x * v.y - u.y * v.x)
        }
        let outward = faces.reduce(0.0) { total, face in
            total + (normal(face) * (vertices[face.x] + vertices[face.y] + vertices[face.z])).sum()
        }
        if outward < 0 { faces = faces.map { SIMD3($0.x, $0.z, $0.y) } }
        self.vertices = vertices
        self.faces = faces
        normals = faces.map { face in
            let value = normal(face), length = (value * value).sum().squareRoot()
            return length > 0 ? value / length : .zero
        }
        extent = vertices.map { ($0 * $0).sum().squareRoot() }.max() ?? 0
        side = try values.decodeIfPresent(String.self, forKey: .side)
    }
}

enum HRTFPlane: String, CaseIterable, Identifiable, Codable {
    case median, horizontal
    var id: String { rawValue }
    var title: String { rawValue.capitalized }
    init(from decoder: Decoder) throws {
        self = Self(rawValue: try decoder.singleValueContainer().decode(String.self)) ?? .median
    }
}

enum HRTFDisplay: String, CaseIterable, Identifiable, Codable {
    case magnitude, etc
    var id: String { rawValue }
    var title: String {
        switch self {
        case .magnitude: "Magnitude Spectrum"
        case .etc: "Energy–Time Curve"
        }
    }
    init(from decoder: Decoder) throws {
        self = Self(rawValue: try decoder.singleValueContainer().decode(String.self)) ?? .magnitude
    }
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
    var ear = "left"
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
    var showsDirections = false

    init() {}

    init(from decoder: Decoder) throws {
        let values = try decoder.container(keyedBy: CodingKeys.self)
        let defaults = Self()
        plane = try values.decodeIfPresent(HRTFPlane.self, forKey: .plane) ?? defaults.plane
        display = try values.decodeIfPresent(HRTFDisplay.self, forKey: .display) ?? defaults.display
        frequencyRange = try values.decodeIfPresent(HRTFFrequencyRange.self, forKey: .frequencyRange) ?? defaults.frequencyRange
        minimumFrequency = try values.decodeIfPresent(Double.self, forKey: .minimumFrequency) ?? defaults.minimumFrequency
        maximumFrequency = try values.decodeIfPresent(Double.self, forKey: .maximumFrequency) ?? defaults.maximumFrequency
        logFrequency = try values.decodeIfPresent(Bool.self, forKey: .logFrequency) ?? defaults.logFrequency
        smoothing = try values.decodeIfPresent(Int.self, forKey: .smoothing) ?? defaults.smoothing
        dynamicRange = try values.decodeIfPresent(Double.self, forKey: .dynamicRange) ?? defaults.dynamicRange
        normalize = try values.decodeIfPresent(Bool.self, forKey: .normalize) ?? defaults.normalize
        lockScale = try values.decodeIfPresent(Bool.self, forKey: .lockScale) ?? defaults.lockScale
        lockedScale = try values.decodeIfPresent([Double].self, forKey: .lockedScale)
        showsDirections = try values.decodeIfPresent(Bool.self, forKey: .showsDirections) ?? defaults.showsDirections
        ear = try values.decodeIfPresent(String.self, forKey: .ear) == "right" ? "right" : "left"
    }
}

struct HRTFColorScale {
    let colors: [Color]
    let range: ClosedRange<Double>

    func color(_ value: Double) -> Color {
        guard !colors.isEmpty else { return .gray }
        let fraction = (value - range.lowerBound) / (range.upperBound - range.lowerBound)
        return colors[min(max(Int((fraction * Double(colors.count - 1)).rounded()), 0), colors.count - 1)]
    }
}

@MainActor
final class HRTFHover: ObservableObject {
    @Published private(set) var cell: (column: Int, row: Int)?

    func move(to next: (column: Int, row: Int)?) {
        if cell?.column != next?.column || cell?.row != next?.row { cell = next }
    }
}

@MainActor
final class HRTFViewerModel: ObservableObject {
    let source: URL
    var ear: String { catalog?.ears == 1 ? "left" : settings.ear }
    var hasBothEars: Bool { (catalog?.ears ?? 0) > 1 }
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
    @Published private(set) var directions: HRTFDirections?
    @Published var pinned: [Int] = []
    @Published private(set) var mesh: HRTFMesh?
    @Published private(set) var meshEar: String?
    @Published private(set) var showsHeadProgress = false
    @Published private(set) var colors: [Color] = []
    @Published private(set) var scale: ClosedRange<Double> = -50...0
    @Published private(set) var loading = false
    @Published private(set) var error: String?
    @Published private(set) var pendingExports = 0
    @Published var exportError: String?

    init(selection: HRTFSelection) {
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
        try await Task.detached(priority: .userInitiated) {
            try JSONDecoder().decode(type, from: StatusService.shared.hrtf(command))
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

    var directionsRequest: [String: Any] {
        request.merging(["action": "directions"]) { $1 }
    }

    var directionsKey: String {
        guard settings.showsDirections || !pinned.isEmpty else { return "" }
        return (try? JSONSerialization.data(withJSONObject: directionsRequest, options: .sortedKeys)).map { String(decoding: $0, as: UTF8.self) } ?? ""
    }

    func loadDirections() async {
        guard !directionsKey.isEmpty else { return }
        do {
            let result = try await Self.call(directionsRequest, as: HRTFDirections.self)
            guard !Task.isCancelled else { return }
            if directions?.azimuth != result.azimuth || directions?.elevation != result.elevation { pinned = [] }
            directions = result
        } catch {
            guard !Task.isCancelled else { return }
            directions = nil
        }
    }

    var headKey: String { directionsKey.isEmpty || directions == nil ? "" : ear }

    func loadHead() async {
        guard !headKey.isEmpty, meshEar != ear else { return }
        let wanted = ear
        let progress = Task {
            try await Task.sleep(for: .milliseconds(250))
            showsHeadProgress = true
        }
        let loaded = try? await Self.call(["action": "mesh", "source": source.path, "ear": wanted], as: HRTFMesh.self)
        progress.cancel()
        guard !Task.isCancelled, wanted == ear else { return }
        showsHeadProgress = false
        mesh = loaded
        meshEar = wanted
    }

    func togglePin(_ index: Int) {
        if let position = pinned.firstIndex(of: index) { pinned.remove(at: position) } else { pinned = Array((pinned + [index]).suffix(6)) }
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

    var colorScale: HRTFColorScale { HRTFColorScale(colors: colors, range: scale) }

    func export() {
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.directoryURL = source.deletingLastPathComponent()
        panel.nameFieldStringValue = "\(source.deletingPathExtension().lastPathComponent)_\(ear)_\(settings.plane.rawValue)\(request["upsampled"] == nil ? "" : "_upsampled").png"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let command = request.merging(["action": "export", "output": url.path]) { $1 }
        pendingExports += 1
        Task {
            defer { pendingExports -= 1 }
            do {
                _ = try await Self.call(command, as: [String: String].self)
            } catch {
                exportError = error.localizedDescription
            }
        }
    }
}
