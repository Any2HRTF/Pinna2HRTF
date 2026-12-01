import Foundation

enum ProjectValidation {
    static func formValues(for project: ProjectRecord) -> [String: String] {
        let pre = project.settings.preprocessing
        var text = Dictionary(uniqueKeysWithValues: ProjectSettingField.all.map { ("\($0.section).\($0.key)", $0.text(project)) })
        for field in PreprocessingSettings.settingFields {
            text["preprocessing." + field.config] = pre[keyPath: field.keyPath] ?? SettingsCatalog.text("preprocessing." + field.config)
        }
        text["preprocessing.torso_mode"] = pre.torsoMode ?? SettingsCatalog.text("preprocessing.torso_mode")
        text["ui.ear_model_method"] = project.workflowMethod?.rawValue ?? ""
        for key in AcousticTorsoSettings.keys { text["acoustic_torso." + key] = AcousticTorsoSettings.effective(project).text(key) }
        return Dictionary(uniqueKeysWithValues: (SettingsCatalog.rules.fields + SettingsCatalog.rules.switches).compactMap { rule in text[rule.config].map { (rule.id, $0) } })
    }

    struct Failure: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }
}
