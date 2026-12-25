import Foundation

enum SettingsCatalog {
    struct Rule: Decodable {
        let id: String
        let config: String
        let kind: String?
        let minimum: Double?
        let exclusiveMinimum: Double?
        let maximum: Double?
    }

    struct Rules: Decodable {
        var fields: [Rule] = []
        var switches: [Rule] = []
    }

    static let rules: Rules = {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        guard let data = try? ProjectConfigDocument.request("rules", [:]),
              let rules = try? decoder.decode(Rules.self, from: data) else { return Rules() }
        return rules
    }()

    static let defaults: [String: [String: Any]] = {
        guard let data = try? ProjectConfigDocument.request("defaults", [:]),
              let reply = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let config = reply["config"] as? [String: [String: Any]] else { return [:] }
        return config
    }()

    static func value(_ key: String) -> Any? {
        let parts = key.split(separator: ".", maxSplits: 1).map(String.init)
        guard parts.count == 2 else { return nil }
        return defaults[parts[0]]?[parts[1]]
    }

    static func text(_ key: String) -> String {
        switch value(key) {
        case let string as String: return string
        case let number as NSNumber: return number.stringValue
        default: return ""
        }
    }

    static func resetText(_ id: String) -> String {
        guard let rule = rules.fields.first(where: { $0.id == id }) else { return "" }
        return text(rule.config)
    }

    static func integer(_ key: String) -> Int { Int(text(key)) ?? 0 }

    static func flag(_ key: String) -> Bool { (value(key) as? Bool) ?? false }

    static func range(_ id: String) -> ClosedRange<Int> {
        guard let rule = rules.fields.first(where: { $0.id == id }) else { return 0...Int.max }
        let lower = Int(rule.minimum ?? rule.exclusiveMinimum.map { $0 + 1 } ?? 0)
        let upper = Int(rule.maximum ?? Double(Int.max))
        return lower...max(lower, upper)
    }

    static func fieldMessages(_ values: [String: String]) -> [String: String] {
        struct Reply: Decodable { let fields: [String: String] }
        guard let data = try? StatusService.shared.project("check", ["form_values": values], operation: "check") else { return [:] }
        return (try? JSONDecoder().decode(Reply.self, from: data))?.fields ?? [:]
    }
}
