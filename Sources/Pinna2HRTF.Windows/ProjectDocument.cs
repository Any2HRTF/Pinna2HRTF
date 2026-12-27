using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pinna2HRTF.Windows;

internal static class ProjectDocument
{
    internal static AcousticTorsoSettings Acoustic(ProjectRecord project)
    {
        if (project.Settings.AcousticTorso != null) return project.Settings.AcousticTorso;
        var settings = new AcousticTorsoSettings();
        var root = string.IsNullOrWhiteSpace(project.PreservedConfigJSON) ? null : JsonNode.Parse(project.PreservedConfigJSON);
        foreach (var key in AcousticTorsoSettings.Keys)
            if (root?["acoustic_torso"]?[key] is JsonNode value) settings.Set(key, value.ToString());
        project.Settings.AcousticTorso = settings;
        return settings;
    }
    internal static string? CreatedWithVersion(ProjectRecord project) =>
        string.IsNullOrWhiteSpace(project.PreservedConfigJSON) ? null : JsonNode.Parse(project.PreservedConfigJSON)?["project"]?["created_with_version"]?.ToString();
    internal static string DefaultEvaluationGrid => SettingsCatalog.Text("paths.evaluation_grid");
    internal static double Number(string value) => HeadGeometry.Parse(value);
    internal static bool SameJson(JsonNode? left,JsonNode? right)
    {
        using var a=JsonDocument.Parse(left?.ToJsonString()??"null");using var b=JsonDocument.Parse(right?.ToJsonString()??"null");
        static bool Same(JsonElement x,JsonElement y)
        {
            if(x.ValueKind==JsonValueKind.Number&&y.ValueKind==JsonValueKind.Number)return x.GetDouble()==y.GetDouble();
            if(x.ValueKind!=y.ValueKind)return false;
            return x.ValueKind switch
            {
                JsonValueKind.Object=>x.EnumerateObject().Count()==y.EnumerateObject().Count()&&x.EnumerateObject().All(p=>y.TryGetProperty(p.Name,out var value)&&Same(p.Value,value)),
                JsonValueKind.Array=>x.GetArrayLength()==y.GetArrayLength()&&x.EnumerateArray().Zip(y.EnumerateArray()).All(pair=>Same(pair.First,pair.Second)),
                JsonValueKind.String=>x.GetString()==y.GetString(),_=>x.ValueKind==y.ValueKind
            };
        }
        return Same(a.RootElement,b.RootElement);
    }

    enum Kind { Number, Text, Path, OptionalPath, Flag }

    sealed record Field(string Config, Kind Kind, Func<ProjectRecord, string?> Get, Action<ProjectRecord, string?> Set);

    static PostprocessingSettings Post(ProjectRecord p) => p.Settings.Postprocessing ?? new PostprocessingSettings();
    static PostprocessingSettings EditPost(ProjectRecord p) => p.Settings.Postprocessing ??= new PostprocessingSettings();
    static string Flag(bool value) => value ? "true" : "false";
    static bool IsTrue(string? value) => value == "true";

    static readonly Field[] Fields =
    [
        new("paths.left_ear", Kind.Path, p => p.LeftEar, (p, v) => p.LeftEar = v!),
        new("paths.right_ear", Kind.Path, p => p.RightEar, (p, v) => p.RightEar = v!),
        new("paths.edited_left_ear", Kind.OptionalPath, p => p.Settings.ScanPreparation.IndividualLeftEdit, (p, v) => p.Settings.ScanPreparation.IndividualLeftEdit = v),
        new("paths.edited_right_ear", Kind.OptionalPath, p => p.Settings.ScanPreparation.IndividualRightEdit, (p, v) => p.Settings.ScanPreparation.IndividualRightEdit = v),
        new("scan_preparation.enabled", Kind.Flag, p => Flag(p.Settings.ScanPreparation.Enabled), (p, v) => p.Settings.ScanPreparation.Enabled = IsTrue(v)),
        new("scan_preparation.scan_path", Kind.Path, p => p.Settings.ScanPreparation.ScanPath, (p, v) => p.Settings.ScanPreparation.ScanPath = v!),
        new("scan_preparation.prepare_left", Kind.Flag, p => Flag(p.Settings.ScanPreparation.PrepareLeft), (p, v) => p.Settings.ScanPreparation.PrepareLeft = IsTrue(v)),
        new("scan_preparation.prepare_right", Kind.Flag, p => Flag(p.Settings.ScanPreparation.PrepareRight), (p, v) => p.Settings.ScanPreparation.PrepareRight = IsTrue(v)),
        new("scan_preparation.whole_head", Kind.Flag, p => Flag(p.Settings.ScanPreparation.WholeHead), (p, v) => p.Settings.ScanPreparation.WholeHead = IsTrue(v)),
        new("scan_preparation.close_holes", Kind.Flag, p => Flag(p.Settings.ScanPreparation.CloseHoles), (p, v) => p.Settings.ScanPreparation.CloseHoles = IsTrue(v)),
        new("scan_preparation.rotation_degrees", Kind.Number, p => p.Settings.ScanPreparation.RotationDegrees, (p, v) => p.Settings.ScanPreparation.RotationDegrees = v!),
        new("scan_preparation.target_edge_mm", Kind.Number, p => p.Settings.ScanPreparation.TargetEdgeMM, (p, v) => p.Settings.ScanPreparation.TargetEdgeMM = v!),
        new("scan_preparation.left_margin_mm", Kind.Number, p => p.Settings.ScanPreparation.LeftMarginMM, (p, v) => p.Settings.ScanPreparation.LeftMarginMM = v!),
        new("scan_preparation.right_margin_mm", Kind.Number, p => p.Settings.ScanPreparation.RightMarginMM, (p, v) => p.Settings.ScanPreparation.RightMarginMM = v!),
        new("scan_preparation.side_min_mm", Kind.Number, p => p.Settings.ScanPreparation.SideMinMM, (p, v) => p.Settings.ScanPreparation.SideMinMM = v!),
        new("scan_preparation.side_max_mm", Kind.Number, p => p.Settings.ScanPreparation.SideMaxMM, (p, v) => p.Settings.ScanPreparation.SideMaxMM = v!),
        new("scan_preparation.reviewed_left", Kind.OptionalPath, p => p.Settings.ScanPreparation.ReviewedLeft, (p, v) => p.Settings.ScanPreparation.ReviewedLeft = v),
        new("scan_preparation.reviewed_right", Kind.OptionalPath, p => p.Settings.ScanPreparation.ReviewedRight, (p, v) => p.Settings.ScanPreparation.ReviewedRight = v),
        new("inference.model_config_file", Kind.Text, p => p.Settings.Inference.ModelConfig, (p, v) => p.Settings.Inference.ModelConfig = v!),
        new("inference.model_checkpoint", Kind.Text, p => p.Settings.Inference.ModelCheckpoint, (p, v) => p.Settings.Inference.ModelCheckpoint = v!),
        new("inference.target_left_folder", Kind.Text, p => p.Settings.Inference.TargetLeftFolder, (p, v) => p.Settings.Inference.TargetLeftFolder = v!),
        new("inference.target_right_folder", Kind.Text, p => p.Settings.Inference.TargetRightFolder, (p, v) => p.Settings.Inference.TargetRightFolder = v!),
        new("inference.prediction_left_folder", Kind.Text, p => p.Settings.Inference.PredictionLeftFolder, (p, v) => p.Settings.Inference.PredictionLeftFolder = v!),
        new("inference.prediction_right_folder", Kind.Text, p => p.Settings.Inference.PredictionRightFolder, (p, v) => p.Settings.Inference.PredictionRightFolder = v!),
        new("inference.use_predictions_for_preprocessing", Kind.Flag, p => Flag(p.Settings.Inference.UsePredictionsForPreprocessing), (p, v) => p.Settings.Inference.UsePredictionsForPreprocessing = IsTrue(v)),
        new("manual_ppm.enabled", Kind.Flag, p => Flag(p.Settings.ManualPPM.Enabled), (p, v) => p.Settings.ManualPPM.Enabled = IsTrue(v)),
        new("manual_ppm.template_blend", Kind.OptionalPath, p => p.Settings.ManualPPM.TemplateBlend, (p, v) => p.Settings.ManualPPM.TemplateBlend = v),
        new("preprocessing.min_frequency", Kind.Number, p => p.Settings.Preprocessing.MinFrequency, (p, v) => p.Settings.Preprocessing.MinFrequency = v!),
        new("preprocessing.max_frequency", Kind.Number, p => p.Settings.Preprocessing.MaxFrequency, (p, v) => p.Settings.Preprocessing.MaxFrequency = v!),
        new("preprocessing.frequency_step_count", Kind.Number, p => p.Settings.Preprocessing.FrequencyStepCount, (p, v) => p.Settings.Preprocessing.FrequencyStepCount = v!),
        new("preprocessing.source_assignment_face_count", Kind.Number, p => p.Settings.Preprocessing.SourceAssignmentFaceCount, (p, v) => p.Settings.Preprocessing.SourceAssignmentFaceCount = v!),
        new("preprocessing.mesh_min_edge_length", Kind.Number, p => p.Settings.Preprocessing.MeshMinEdgeLength, (p, v) => p.Settings.Preprocessing.MeshMinEdgeLength = v!),
        new("preprocessing.mesh_max_edge_length", Kind.Number, p => p.Settings.Preprocessing.MeshMaxEdgeLength, (p, v) => p.Settings.Preprocessing.MeshMaxEdgeLength = v!),
        new("preprocessing.mesh_max_error", Kind.Number, p => p.Settings.Preprocessing.MeshMaxError, (p, v) => p.Settings.Preprocessing.MeshMaxError = v!),
        new("preprocessing.mesh_gamma", Kind.Number, p => p.Settings.Preprocessing.MeshGamma, (p, v) => p.Settings.Preprocessing.MeshGamma = v!),
        new("preprocessing.mesh_gamma_opposite", Kind.Number, p => p.Settings.Preprocessing.MeshGammaOpposite, (p, v) => p.Settings.Preprocessing.MeshGammaOpposite = v!),
        new("preprocessing.skip_mesh_grading", Kind.Flag, p => Flag(p.Settings.Preprocessing.SkipMeshGrading), (p, v) => p.Settings.Preprocessing.SkipMeshGrading = IsTrue(v)),
        new("preprocessing.head_radius_factor", Kind.Number, p => p.Settings.Preprocessing.HeadRadiusFactor, (p, v) => p.Settings.Preprocessing.HeadRadiusFactor = v!),
        new("preprocessing.head_radius_mm", Kind.Number, p => p.Settings.Preprocessing.HeadRadiusMM, (p, v) => p.Settings.Preprocessing.HeadRadiusMM = string.IsNullOrWhiteSpace(v) ? null : v),
        new("preprocessing.head_width_factor", Kind.Number, p => p.Settings.Preprocessing.HeadWidthFactor, (p, v) => p.Settings.Preprocessing.HeadWidthFactor = v!),
        new("preprocessing.head_height_factor", Kind.Number, p => p.Settings.Preprocessing.HeadHeightFactor, (p, v) => p.Settings.Preprocessing.HeadHeightFactor = v!),
        new("preprocessing.head_taper_percent", Kind.Number, p => p.Settings.Preprocessing.HeadTaperPercent, (p, v) => p.Settings.Preprocessing.HeadTaperPercent = v!),
        new("preprocessing.ear_lateral_offset_mm", Kind.Number, p => p.Settings.Preprocessing.EarLateralOffsetMM, (p, v) => p.Settings.Preprocessing.EarLateralOffsetMM = v!),
        new("preprocessing.torso_mode", Kind.Text, p => p.Settings.Preprocessing.TorsoMode, (p, v) => p.Settings.Preprocessing.TorsoMode = v!),
        new("preprocessing.torso_width_mm", Kind.Number, p => p.Settings.Preprocessing.TorsoWidthMM, (p, v) => p.Settings.Preprocessing.TorsoWidthMM = v!),
        new("preprocessing.torso_depth_mm", Kind.Number, p => p.Settings.Preprocessing.TorsoDepthMM, (p, v) => p.Settings.Preprocessing.TorsoDepthMM = v!),
        new("preprocessing.torso_height_mm", Kind.Number, p => p.Settings.Preprocessing.TorsoHeightMM, (p, v) => p.Settings.Preprocessing.TorsoHeightMM = v!),
        new("preprocessing.ear_canal_closer_mode", Kind.Text, p => p.Settings.Preprocessing.EarCanalCloserMode, (p, v) => p.Settings.Preprocessing.EarCanalCloserMode = v!),
        new("preprocessing.ear_cut_mode", Kind.Text, p => p.Settings.Preprocessing.EarCutMode, (p, v) => p.Settings.Preprocessing.EarCutMode = v!),
        new("preprocessing.ear_cut_clearance_scale", Kind.Number, p => p.Settings.Preprocessing.EarCutClearanceScale, (p, v) => p.Settings.Preprocessing.EarCutClearanceScale = v!),
        new("preprocessing.projected_cut_margin", Kind.Number, p => p.Settings.Preprocessing.ProjectedCutMargin, (p, v) => p.Settings.Preprocessing.ProjectedCutMargin = v!),
        new("preprocessing.seam_smoothing_iterations", Kind.Number, p => p.Settings.Preprocessing.SeamSmoothingIterations, (p, v) => p.Settings.Preprocessing.SeamSmoothingIterations = v!),
        new("preprocessing.seam_smoothing_factor", Kind.Number, p => p.Settings.Preprocessing.SeamSmoothingFactor, (p, v) => p.Settings.Preprocessing.SeamSmoothingFactor = v!),
        new("numcalc.max_instances", Kind.Number, p => p.Settings.NumCalc.MaxInstances, (p, v) => p.Settings.NumCalc.MaxInstances = v!),
        new("numcalc.max_cpu_load", Kind.Number, p => p.Settings.NumCalc.MaxCpuLoad, (p, v) => p.Settings.NumCalc.MaxCpuLoad = v!),
        new("numcalc.automatic_instances", Kind.Flag, p => Flag(p.Settings.NumCalc.AutomaticInstances), (p, v) => p.Settings.NumCalc.AutomaticInstances = IsTrue(v)),
        new("numcalc.keep_computer_awake", Kind.Flag, p => Flag(p.Settings.NumCalc.KeepComputerAwake), (p, v) => p.Settings.NumCalc.KeepComputerAwake = IsTrue(v)),
        new("numcalc.adaptive_fmm_length", Kind.Flag, p => Flag(p.Settings.NumCalc.AdaptiveFmmLength), (p, v) => p.Settings.NumCalc.AdaptiveFmmLength = IsTrue(v)),
        new("postprocessing.output_sofa_dir", Kind.OptionalPath, p => Post(p).OutputFolder, (p, v) => EditPost(p).OutputFolder = v),
        new("postprocessing.normalize", Kind.Flag, p => Flag(Post(p).Normalize), (p, v) => EditPost(p).Normalize = IsTrue(v)),
        new("postprocessing.level_offset_db", Kind.Number, p => Post(p).LevelOffsetDB, (p, v) => EditPost(p).LevelOffsetDB = v!),
        new("postprocessing.resample_hrirs", Kind.Flag, p => Flag(Post(p).ResampleHrirs), (p, v) => EditPost(p).ResampleHrirs = IsTrue(v)),
        new("postprocessing.sampling_rate", Kind.Number, p => Post(p).SamplingRate, (p, v) => EditPost(p).SamplingRate = v!),
        new("postprocessing.spatial_upsampling", Kind.Flag, p => Flag(Post(p).SpatialUpsampling), (p, v) => EditPost(p).SpatialUpsampling = IsTrue(v)),
        new("postprocessing.spatial_subdivisions", Kind.Number, p => Post(p).SpatialSubdivisions, (p, v) => EditPost(p).SpatialSubdivisions = v!),
        new("postprocessing.spatial_normalize", Kind.Flag, p => Flag(Post(p).SpatialNormalize), (p, v) => EditPost(p).SpatialNormalize = IsTrue(v)),
    ];

    internal static Dictionary<string, string> FormValues(ProjectRecord p)
    {
        var text = Fields.ToDictionary(field => field.Config, field => field.Get(p) ?? "");
        text["preprocessing.ear_distance"] = p.Settings.Preprocessing.EarDistance ?? "";
        foreach (var key in AcousticTorsoSettings.Keys) text["acoustic_torso." + key] = Acoustic(p).Get(key);
        return SettingsCatalog.RuleKeys.Where(rule => text.ContainsKey(rule.Config)).ToDictionary(rule => rule.Id, rule => text[rule.Config]);
    }

    static object? Numeric(string config, string? text)
    {
        var value = SettingsCatalog.ConfigMessage(config, text ?? "") == null ? text : SettingsCatalog.Text(config);
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole)) return whole;
        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
    }

    static object? ConfigValue(Field field, ProjectRecord p)
    {
        var text = field.Get(p);
        return field.Kind switch
        {
            Kind.Number => Numeric(field.Config, text),
            Kind.Flag => IsTrue(text),
            Kind.Text => text,
            _ => string.IsNullOrWhiteSpace(text) ? null : text
        };
    }

    static (string Section, string Key) Split(string config)
    {
        var parts = config.Split('.', 2);
        return (parts[0], parts[1]);
    }

    static JsonNode? Value(object? value) => JsonSerializer.SerializeToNode(value);

    internal static string? ReadAlignmentOriginal(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var note = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, "json")));
            if (note?["kind"]?.GetValue<string>() != "alignment") return null;
            var original = note["source_path"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(original)) return null;
            var fullPath = Path.GetFullPath(path);
            var source = Path.GetFullPath(original, Path.GetDirectoryName(fullPath)!);
            return string.Equals(source, fullPath, StringComparison.OrdinalIgnoreCase) ? null : source;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
    internal static JsonObject Build(ProjectRecord p, EnvironmentConfig environment)
    {
        var root = p.PreservedConfigJSON == null ? new JsonObject() : JsonNode.Parse(p.PreservedConfigJSON)!.AsObject();
        JsonObject Section(string name)
        {
            if (root[name] is not JsonObject) root[name] = new JsonObject();
            return root[name]!.AsObject();
        }
        void Set(string section, string key, object? value) => Section(section)[key] = Value(value);
        object? PathValue(string? path) => string.IsNullOrWhiteSpace(path) ? null : path;
        foreach (var field in Fields)
        {
            var (section, key) = Split(field.Config);
            Set(section, key, ConfigValue(field, p));
        }
        var pre = p.Settings.Preprocessing; var manual = p.Settings.ManualPPM;
        Set("preprocessing", "frequency_vector_type", "Num steps");
        Set("preprocessing", "compute_hrirs", true);
        Set("paths", "output_dir", p.SaveLocation);
        Set("paths", "external_deps_dir", environment.ExternalDir);
        Set("paths", "mesh2hrtf_path", environment.Mesh2HrtfPath);
        Set("paths", "numcalc_executable", environment.NumCalcExecutable);
        Set("paths", "mesh_grading_executable", environment.MeshGradingExecutable);
        Set("paths", "evaluation_grid", string.IsNullOrWhiteSpace(pre.EvaluationGrid) ? DefaultEvaluationGrid : pre.EvaluationGrid);
        Set("scan_preparation", "original_scan_path", PathValue(p.Settings.ScanPreparation.OriginalScanPath));
        Set("inference", "enabled", p.Settings.Inference.UsePredictionsForPreprocessing && !manual.Enabled);
        Set("ui", "ear_model_method", p.Settings.EarModelMethod);
        foreach (var side in new[] { "left", "right" })
        {
            var fit = manual.For(side);
            Set("manual_ppm", side + "_mesh", PathValue(fit?.Mesh)); Set("manual_ppm", side + "_parameters", PathValue(fit?.Parameters));
            Set("manual_ppm", side + "_blend", PathValue(fit?.Blend)); Set("manual_ppm", side + "_source", PathValue(fit?.Source));
            Set("manual_ppm", side + "_source_identity", fit?.SourceIdentity);
            var position = side == "left" ? pre.SourcePositionInputLeft : pre.SourcePositionInputRight;
            Set("preprocessing", "source_position_input_" + side, position == null ? null : new[] { position.X, position.Y, position.Z });
        }
        Set("preprocessing", "title", p.Name); Set("preprocessing", "ear_distance", string.IsNullOrWhiteSpace(pre.EarDistance) ? null : Number(pre.EarDistance));
        var acoustic = Acoustic(p);
        foreach (var key in AcousticTorsoSettings.Keys)
        {
            var value = acoustic.Get(key);
            if (SettingsCatalog.IsNumeric("acoustic_torso." + key)) Set("acoustic_torso", key, Numeric("acoustic_torso." + key, value));
            else if (key is "apply_shadow" or "normalize_reflection_mix") Set("acoustic_torso", key, bool.Parse(value));
            else Set("acoustic_torso", key, value);
        }
        return root;
    }

    internal static void Restore(ProjectRecord p, JsonObject root)
    {
        p.PreservedConfigJSON = root.ToJsonString();
        p.Settings.AcousticTorso = null;
        Acoustic(p);
        p.Settings.Postprocessing = new PostprocessingSettings();
        string? Text(string section, string key) => root[section]?[key]?.ToString();
        foreach (var field in Fields)
        {
            var (section, key) = Split(field.Config);
            var saved = Text(section, key);
            field.Set(p, field.Kind switch
            {
                Kind.OptionalPath => saved,
                Kind.Flag => Flag(bool.TryParse(saved, out var flag) ? flag : SettingsCatalog.Flag(field.Config)),
                _ => saved ?? SettingsCatalog.Text(field.Config)
            });
        }
        var pre = p.Settings.Preprocessing; var scan = p.Settings.ScanPreparation; var manual = p.Settings.ManualPPM;
        pre.EarDistance = Text("preprocessing", "ear_distance"); pre.EvaluationGrid = Text("paths", "evaluation_grid");
        scan.OriginalScanPath = Text("scan_preparation", "original_scan_path") ?? scan.ScanPath;
        if (ReadAlignmentOriginal(scan.ScanPath) is string original && File.Exists(original))
            scan.OriginalScanPath = original;
        if (Text("ui", "ear_model_method") is string method) p.Settings.SelectEarModel(method);
        foreach (var side in new[] { "left", "right" })
        {
            var mesh = Text("manual_ppm", side + "_mesh");
            if (mesh != null)
            {
                var fit = new ManualFit { Mesh = mesh, Parameters = Text("manual_ppm", side + "_parameters") ?? "", Blend = Text("manual_ppm", side + "_blend") ?? "",
                    Source = Text("manual_ppm", side + "_source") ?? "", SourceIdentity = Text("manual_ppm", side + "_source_identity") ?? "" };
                if (side == "left") manual.Left = fit; else manual.Right = fit;
            }
        }
    }
}
