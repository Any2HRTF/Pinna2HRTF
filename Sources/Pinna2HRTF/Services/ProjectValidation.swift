import Foundation

enum ProjectValidation {
    static func formValues(for project: ProjectRecord) -> [String: String] {
        let pre = project.settings.preprocessing
        let post = project.settings.postprocessing
        let scan = project.scanPreparation
        var values = [
            "mesh2hrtf.min_frequency": pre.minFrequency, "mesh2hrtf.max_frequency": pre.maxFrequency,
            "mesh2hrtf.frequency_steps": pre.frequencyStepCount, "mesh2hrtf.microphone_faces": pre.sourceAssignmentFaceCount ?? "",
            "mesh2hrtf.ear_distance": pre.earDistance ?? "",
            "mesh_grading.min_edge_length": pre.meshMinEdgeLength, "mesh_grading.max_edge_length": pre.meshMaxEdgeLength,
            "mesh_grading.max_error": pre.meshMaxError, "mesh_grading.gamma": pre.meshGamma, "mesh_grading.gamma_opposite": pre.meshGammaOpposite,
            "numcalc.parallel_instances": project.settings.numcalc.maxInstances, "numcalc.cpu_limit": project.settings.numcalc.maxCPULoad,
            "postprocessing.normalize": String(post.normalize), "postprocessing.level_offset": post.levelOffsetDB,
            "postprocessing.resample_hrirs": String(post.resampleHrirs), "postprocessing.sampling_rate": post.samplingRate,
            "postprocessing.spatial_upsampling": String(post.spatialUpsampling), "postprocessing.spatial_subdivisions": String(post.spatialSubdivisions),
            "scan.enabled": String(scan.enabled), "scan.path": scan.scanPath, "scan.rotation": scan.rotationDegrees,
            "scan.prepare_left": String(scan.prepareLeft), "scan.prepare_right": String(scan.prepareRight),
            "scan.target_edge": scan.targetEdgeMM, "scan.left_margin": scan.leftMarginMM, "scan.right_margin": scan.rightMarginMM,
            "scan.side_min": scan.sideMinMM, "scan.side_max": scan.sideMaxMM,
            "ear_model.method": project.workflowMethod?.rawValue ?? ""
        ]
        values["torso.mode"] = pre.torsoMode ?? SettingsCatalog.text("preprocessing.torso_mode")
        for field in PreprocessingSettings.settingFields {
            values[field.id] = pre[keyPath: field.keyPath] ?? SettingsCatalog.text("preprocessing." + field.config)
        }
        for key in AcousticTorsoSettings.keys { values["acoustic_torso." + key] = AcousticTorsoSettings.effective(project).text(key) }
        return values
    }

    struct Failure: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }
}
