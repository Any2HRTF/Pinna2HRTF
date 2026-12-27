using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    const int RequestTimeoutSeconds = 60, PressureTimeoutSeconds = 180, LongRequestTimeoutSeconds = 600, OutputsTimeoutSeconds = 3600;
    bool meshPointerIsPrimary;
    readonly TextBox scanRotationBox = new(), targetEdgeBox = new(), leftMarginBox = new(), rightMarginBox = new(), sideMinBox = new(), sideMaxBox = new(), sofaFolderBox = new();
    readonly HashSet<Window> editorWindows = [];
    readonly CancellationTokenSource editorLifetime = new();

    async Task<JsonElement> RequestPythonAsync(string commandName, object request, CancellationToken token = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, editorLifetime.Token);
        var payload = JsonSerializer.Serialize(request);
        using var command = JsonDocument.Parse(payload);
        var action = command.RootElement.GetProperty("action").GetString();
        if (commandName == "project" && action is "status" or "numcalc-progress")
            return await RequestViewerWorkerAsync(statusWorker, request, linked.Token);
        if (commandName == "project" && action is "check" or "setting-reset" && workspaceReady && statusWorker.Gate.CurrentCount > 0)
            return await RequestViewerWorkerAsync(statusWorker, request, linked.Token);
        if (commandName == "project" && action is "geometry-state" or "head-preview")
            return await RequestViewerWorkerAsync(action == "head-preview" ? geometryPreviewWorker : geometryValueWorker, request, linked.Token);
        if (commandName == "hrtf" && action is "inspect" or "plot" or "directions" or "mesh")
            return await RequestViewerWorkerAsync(hrtfWorker, request, linked.Token);
        var arguments = new List<string> { "-B", "-m", "HRTFCalculation", commandName };
        if (commandName == "project") arguments.Add(action!);
        var info = CliProcess(arguments.ToArray());
        info.RedirectStandardInput = true;
        var timeout = TimeSpan.FromSeconds(commandName switch {
            "outputs" => OutputsTimeoutSeconds, "pressure" => PressureTimeoutSeconds, "mesh" => LongRequestTimeoutSeconds,
            _ when action is "duplicate" or "publish-editor" or "copy-input" or "status" or "verify-outputs" => LongRequestTimeoutSeconds,
            _ => RequestTimeoutSeconds
        });
        var result = await ToolProcess.RunAsync(info, payload, timeout, linked.Token).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.Error) ? "The Python operation failed." : result.Error.Trim();
            var (name, message) = CommandError(detail);
            if (name == "SettingsRevisionConflict") throw new SettingsRevisionConflictException(message ?? detail);
            throw new IOException(message ?? detail);
        }
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }


    static (string? Name, string? Message) CommandError(string detail)
    {
        try
        {
            using var reply = JsonDocument.Parse(detail.Split('\n')[^1]);
            var root = reply.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var name) || name.ValueKind != JsonValueKind.String) return (null, null);
            return (name.GetString(), root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null);
        }
        catch (JsonException) { return (null, null); }
    }

    void AddScanAndExportTextSettings(Dictionary<string, TextSetting> settings)
    {
        settings["postprocessing.spatial_subdivisions"] = new(spatialSubdivisionsBox, p => p.Settings.Postprocessing?.SpatialSubdivisions, (p,v) => (p.Settings.Postprocessing ??= new()).SpatialSubdivisions = v, SettingsCatalog.Text("postprocessing.spatial_subdivisions"));
        settings["scan.rotation"] = new(scanRotationBox, p => p.Settings.ScanPreparation.RotationDegrees, (p,v) => p.Settings.ScanPreparation.RotationDegrees = v, SettingsCatalog.Text("scan_preparation.rotation_degrees"));
        settings["scan.target_edge"] = new(targetEdgeBox, p => p.Settings.ScanPreparation.TargetEdgeMM, (p,v) => p.Settings.ScanPreparation.TargetEdgeMM = v, SettingsCatalog.Text("scan_preparation.target_edge_mm"));
        settings["scan.left_margin"] = new(leftMarginBox, p => p.Settings.ScanPreparation.LeftMarginMM, (p,v) => p.Settings.ScanPreparation.LeftMarginMM = v, SettingsCatalog.Text("scan_preparation.left_margin_mm"));
        settings["scan.right_margin"] = new(rightMarginBox, p => p.Settings.ScanPreparation.RightMarginMM, (p,v) => p.Settings.ScanPreparation.RightMarginMM = v, SettingsCatalog.Text("scan_preparation.right_margin_mm"));
        settings["scan.side_min"] = new(sideMinBox, p => p.Settings.ScanPreparation.SideMinMM, (p,v) => p.Settings.ScanPreparation.SideMinMM = v, SettingsCatalog.Text("scan_preparation.side_min_mm"));
        settings["scan.side_max"] = new(sideMaxBox, p => p.Settings.ScanPreparation.SideMaxMM, (p,v) => p.Settings.ScanPreparation.SideMaxMM = v, SettingsCatalog.Text("scan_preparation.side_max_mm"));
        settings["postprocessing.output_folder"] = new(sofaFolderBox, p => p.Settings.Postprocessing?.OutputFolder, (p,v) => (p.Settings.Postprocessing ??= new()).OutputFolder = v.Trim(), "");
    }

    IEnumerable<object> OtherProjects(ProjectRecord project, IEnumerable<ProjectRecord> list) => list.Where(other => other.Id != project.Id)
        .Select(other => (object)new { name = other.Name, save_location = other.SaveLocation, config = ProjectDocument.Build(other, environment) }).ToArray();

    void ReconcileEditorReferences(ProjectRecord p)
    {
        var scan = p.Settings.ScanPreparation;
        if (!File.Exists(scan.IndividualLeftEdit)) scan.IndividualLeftEdit = null;
        if (!File.Exists(scan.IndividualRightEdit)) scan.IndividualRightEdit = null;
        if (!File.Exists(scan.ReviewedLeft)) scan.ReviewedLeft = null;
        if (!File.Exists(scan.ReviewedRight)) scan.ReviewedRight = null;
        if (!File.Exists(scan.ScanPath) && File.Exists(scan.OriginalScanPath)) { scan.ScanPath = scan.OriginalScanPath; scan.OriginalScanPath = ""; }
        var manual = p.Settings.ManualPPM;
        if (manual.Left is { } l && !File.Exists(l.Mesh)) manual.Left = null;
        if (manual.Right is { } r && !File.Exists(r.Mesh)) manual.Right = null;
        if (!File.Exists(manual.TemplateBlend)) manual.TemplateBlend = null;
        InvalidateManualPositions(p);
    }

    async Task<bool> ConfirmOutputChangeAsync(ProjectRecord p, IDisposable parent, XamlRoot owner)
    {
        var dialog = new ContentDialog { Title = "Reset workflow outputs?", Content = "This change resets Simulation setup and later results. Inputs and saved editor work are kept.",
            PrimaryButtonText = "Reset and apply", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, XamlRoot = owner };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary && await ResetProjectOutputsAsync(p, Stage.Preprocessing, parent, owner);
    }

    async Task DuplicateSelectedProjectAsync()
    {
        if (selectedProject is { } original) await DuplicateProjectWithSettingsAsync(original);
    }

    async Task<ProjectRecord?> DuplicateProjectWithSettingsAsync(ProjectRecord original, Stage? resetFrom = null)
    {
        if (runs.ContainsKey(original.Id) || outputOperations.Contains(original.Id)) return null;
        var name = new TextBox { Header = "Project name", Text = original.Name + " Copy" };
        var folder = new TextBox { Header = "Parent folder", Text = Path.GetDirectoryName(original.SaveLocation) ?? original.SaveLocation };
        var browse = new Button { Content = "Choose folder…" }; browse.Click += async (_, _) => { var result = await PickFolderAsync(folder.Text); if (result != null) folder.Text = result; };
        var panel = new StackPanel { Spacing = 10 }; panel.Children.Add(name); panel.Children.Add(folder); panel.Children.Add(browse);
        var dialog = new ContentDialog { Title = "Duplicate project", Content = panel, PrimaryButtonText = "Duplicate", CloseButtonText = "Cancel", XamlRoot = Root.XamlRoot };
        void ValidateDestination() => dialog.IsPrimaryButtonEnabled = Path.IsPathFullyQualified(folder.Text.Trim()) && !string.IsNullOrWhiteSpace(name.Text);
        folder.TextChanged += (_, _) => ValidateDestination();
        name.TextChanged += (_, _) => ValidateDestination();
        ValidateDestination();
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        if (!projects.Contains(original) || ProjectBusy(original.Id)) return null;
        using var reservation = projectOperations.TryReserve(original.Id);
        if (reservation == null) return null;
        outputOperations.Add(original.Id);
        try
        {
            var scan = original.Settings.ScanPreparation;
            var fits = original.Settings.ManualPPM;
            var empty = string.IsNullOrEmpty(original.LeftEar) && string.IsNullOrEmpty(original.RightEar) && string.IsNullOrEmpty(scan.ScanPath)
                && fits.Left == null && fits.Right == null && original.SettingsRevision == null && original.FolderProvenance == "Unknown";
            var result = await RequestPythonAsync("project", new { action = "duplicate", source = original.SaveLocation, parent = folder.Text.Trim(), name = name.Text, project = original, reset_from = resetFrom?.Value, empty_project = empty,
                config = ProjectDocument.Build(original, environment), project_roots = projects.Select(item => item.SaveLocation).ToArray() });
            var duplicate = JsonSerializer.Deserialize<ProjectRecord>(result.GetProperty("project").GetRawText(), jsonOptions) ?? throw new IOException("The project copy returned no data.");
            var currentFits = await RefreshStatusSnapshotAsync(original, true) is { } status ? new[] { "left", "right" }.Where(status.FitCurrent).ToArray() : Array.Empty<string>();
            await Task.Run(() => {
                using var fresh = FileFingerprints.Fresh();
                foreach (var side in currentFits)
                    if (duplicate.Settings.ManualPPM.For(side) is { } fit)
                        fit.SourceIdentity = MeshIdentity(fit.Source);
            });
            var destination = duplicate.Settings.Postprocessing?.OutputFolder;
            if (!string.IsNullOrWhiteSpace(destination) && Path.IsPathRooted(destination) && !ContainsPath(duplicate.SaveLocation, destination))
                duplicate.Settings.Postprocessing!.OutputFolder = "";
            if (resetFrom != null) ReconcileEditorReferences(duplicate);
            RecordCreatedFolder(duplicate); duplicate.InputHandling = original.InputHandling;
            projects.Add(duplicate); selectedProject = duplicate; failedStages[duplicate.Id] = [];
            Persist(); LoadSelectedProject(); RefreshProjectList(); RefreshArtifacts(); RefreshPipelineStatus();
            return duplicate;
        }
        catch (Exception error) { AppendLog("Could not duplicate project: " + error.Message, original.Id); await ShowDialogAsync(new ContentDialog { Title = "Could not duplicate project", Content = error.Message, CloseButtonText = "OK" }); return null; }
        finally { outputOperations.Remove(original.Id); }
    }
}

sealed class SettingsRevisionConflictException(string message) : IOException(message);
