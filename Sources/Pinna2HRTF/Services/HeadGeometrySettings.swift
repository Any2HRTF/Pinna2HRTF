import Foundation

struct GeometryValues: Codable, Equatable {
    var left: Double?
    var right: Double?
    var distance: Double
    enum CodingKeys: String, CodingKey { case left = "ear_distance_left", right = "ear_distance_right", distance = "ear_distance" }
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
    static func arguments(_ settings: PreprocessingSettings, earDistance: String?) throws -> [String] {
        var arguments: [String] = []
        if let earDistance { arguments.append("--ear-distance=" + String(try number(earDistance))) }
        if let offset = settings.earLateralOffsetMM { arguments.append("--ear-lateral-offset=" + String(try number(offset))) }
        return arguments
    }
}
