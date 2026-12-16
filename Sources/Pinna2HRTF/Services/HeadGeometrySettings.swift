import Foundation

struct GeometryMeasurement: Codable, Equatable {
    var sources: [String: String]
    var centers: [String: Double]
}

struct GeometryValues: Codable, Equatable {
    var measurement: GeometryMeasurement?
    var shapeKey: String?
    var previewKey: String?
    var earKeys: [String: String]?
    var left: Double?
    var right: Double?
    var offset: Double
    var distance: Double
    var neckDiameter: Double
    var neckHeight: Double
    var headRadius: Double
    var headDiameter: Double
    var headDepth: Double
    var headHeight: Double
    enum CodingKeys: String, CodingKey {
        case measurement
        case shapeKey = "shape_key", previewKey = "preview_key", earKeys = "ear_keys"
        case left = "ear_distance_left", right = "ear_distance_right", distance = "ear_distance"
        case offset = "ear_lateral_offset_mm"
        case neckDiameter = "neck_diameter_mm", neckHeight = "neck_height_above_torso_mm"
        case headRadius = "head_radius_mm", headDiameter = "head_diameter_mm"
        case headDepth = "head_depth_mm", headHeight = "head_height_mm"
    }
}

enum HeadGeometrySettings {
    static func needsWarning(_ distance: Double) -> Bool { distance <= 50 }
    static func error(_ message: String) -> NSError { NSError(domain: "EarDistance", code: 1, userInfo: [NSLocalizedDescriptionKey: message]) }
    static func number(_ text: String) throws -> Double {
        guard let value = Double(text.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: ",", with: ".")), value.isFinite else {
            throw error("Enter a finite number in millimetres.")
        }
        return value
    }
    static func preprocessing(_ settings: PreprocessingSettings, earDistance: String?) throws -> [String: Any] {
        var values: [String: Any] = ["torso_mode": settings.torsoMode ?? SettingsCatalog.text("preprocessing.torso_mode")]
        for field in PreprocessingSettings.geometryFields {
            if let text = settings[keyPath: field.keyPath], !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                values[field.config] = try number(text)
            }
        }
        if let earDistance, !earDistance.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { values["ear_distance"] = try number(earDistance) }
        return values
    }

    static func arguments(_ settings: PreprocessingSettings, earDistance: String?) throws -> [String] {
        var arguments: [String] = []
        if let earDistance, !earDistance.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { arguments.append("--ear-distance=" + String(try number(earDistance))) }
        if let offset = settings.earLateralOffsetMM, !offset.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { arguments.append("--ear-lateral-offset=" + String(try number(offset))) }
        if let radius = settings.headRadiusMM, !radius.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            arguments.append("--head-radius=" + String(try number(radius)))
        } else if let factor = settings.headRadiusFactor {
            arguments.append("--head-radius-factor=" + String(try number(factor)))
        }
        if let factor = settings.headWidthFactor { arguments.append("--head-width-factor=" + String(try number(factor))) }
        if let factor = settings.headHeightFactor { arguments.append("--head-height-factor=" + String(try number(factor))) }
        return arguments
    }
}
