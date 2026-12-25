using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Diagnostics;
using System.Text.Json;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly TextBox earDistanceBox = new();
    readonly TextBox earOffsetBox = new();
    readonly TextBox headRadiusBox = new();
    DimensionIllustration headDimensions = null!, torsoDimensions = null!;
    readonly TextBox headWidthFactorBox = new();
    readonly TextBox headHeightFactorBox = new();
    readonly TextBox headTaperPercentBox = new();
    readonly ComboBox torsoModePicker = new();
    StackPanel? torsoShapeControls;
    readonly TextBox torsoWidthBox = new();
    readonly TextBox torsoDepthBox = new();
    readonly TextBox torsoHeightBox = new();
    string SelectedTorsoMode => (torsoModePicker.SelectedItem as ComboBoxItem)?.Tag as string ?? "off";
    void UpdateTorsoControls() { if (torsoShapeControls != null) torsoShapeControls.Visibility = SelectedTorsoMode == "geometric" ? Visibility.Visible : Visibility.Collapsed; UpdateAcousticControls(); }
    Expander? headShapeExpander;
    DispatcherTimer? headPreviewTimer;
    CancellationTokenSource? headPreviewCancellation;
    int headPreviewGeneration;
    string? requestedHeadPreviewKey;
    string? displayedHeadPreviewKey;
    bool headPreviewPending;
    sealed record CachedHeadPreview(string Key, string ShapeKey, Dictionary<string, string> EarKeys, MeshData Head, Dictionary<string, MeshGeometry3D> Ears);
    readonly Dictionary<Guid, CachedHeadPreview> headPreviewCache = [];
    string HeadPreviewPath(ProjectRecord project) => Path.Combine(appData, "Cache", "Head Preview", project.Id.ToString(), "head.stl");

    void AddHeadShapeTextSettings(Dictionary<string, TextSetting> settings)
    {
        settings["torso.width"] = new(torsoWidthBox, p => p.Settings.Preprocessing.TorsoWidthMM, (p, v) => p.Settings.Preprocessing.TorsoWidthMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_width_mm"));
        settings["torso.depth"] = new(torsoDepthBox, p => p.Settings.Preprocessing.TorsoDepthMM, (p, v) => p.Settings.Preprocessing.TorsoDepthMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_depth_mm"));
        settings["torso.height"] = new(torsoHeightBox, p => p.Settings.Preprocessing.TorsoHeightMM, (p, v) => p.Settings.Preprocessing.TorsoHeightMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_height_mm"));

        settings["head.ear_offset"] = new(earOffsetBox, p => p.Settings.Preprocessing.EarLateralOffsetMM, (p, v) => p.Settings.Preprocessing.EarLateralOffsetMM = v.Trim(), SettingsCatalog.Text("preprocessing.ear_lateral_offset_mm"));
        settings["head.radius_mm"] = new(headRadiusBox, p => p.Settings.Preprocessing.HeadRadiusMM,
            (p, v) => { p.Settings.Preprocessing.HeadRadiusMM = string.IsNullOrWhiteSpace(v) ? null : v.Trim(); p.Settings.Preprocessing.HeadRadiusFactor = SettingsCatalog.Text("preprocessing.head_radius_factor"); }, "");
        settings["head.width_factor"] = new(headWidthFactorBox, p => p.Settings.Preprocessing.HeadWidthFactor, (p, v) => p.Settings.Preprocessing.HeadWidthFactor = v.Trim(), SettingsCatalog.Text("preprocessing.head_width_factor"));
        settings["head.height_factor"] = new(headHeightFactorBox, p => p.Settings.Preprocessing.HeadHeightFactor, (p, v) => p.Settings.Preprocessing.HeadHeightFactor = v.Trim(), SettingsCatalog.Text("preprocessing.head_height_factor"));
        settings["head.taper_percent"] = new(headTaperPercentBox, p => p.Settings.Preprocessing.HeadTaperPercent, (p, v) => p.Settings.Preprocessing.HeadTaperPercent = v.Trim(), SettingsCatalog.Text("preprocessing.head_taper_percent"));
    }

    void RequestHeadPreview(bool focus = false)
    {
        if (selectedProject is not { } project || scanAlignmentMode || placementSide != null || shutdownCleanupDone || project.Settings.ScanPreparation.UsesWholeHead) return;
        var path = HeadPreviewPath(project);
        if (!focus && !SamePath(selectedArtifactPath, path)) return;
        if (focus)
        {
            if (!SamePath(selectedArtifactPath, path)) { SaveMeshCamera(); ResetViewer(); }
            selectedArtifactPath = path;
            selectedArtifactSide = null;
            RememberSelectedArtifact(path);
            selectedArtifactText.Text = "Head model";
            var artifact = artifacts.FirstOrDefault(item => item.IsHeadPreview);
            if (artifact == null) { artifact = new Artifact("Head model", path, IsHeadPreview: true, Key: "head-model", Group: "head"); artifacts.Add(artifact); }
            refreshingArtifacts = true;
            try { artifactPicker.SelectedItem = artifact; }
            finally { refreshingArtifacts = false; }
        }
        var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
        var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
        var stamp = GeometryRequestKey(project, left, right, HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance));
        if (displayedGeometryProject != project.Id || displayedGeometryRequestKey != stamp || displayedGeometry?.PreviewKey is not string key)
        {
            RefreshGeometry();
            return;
        }
        if (headPreviewCache.TryGetValue(project.Id, out var cached) && cached.Key == key)
        {
            headPreviewTimer?.Stop();
            headPreviewCancellation?.Cancel();
            headPreviewGeneration++;
            headPreviewPending = false;
            requestedHeadPreviewKey = key;
            if (currentMesh == null || !SamePath(currentMesh.Path, path) || displayedHeadPreviewKey != key) ShowHeadPreview(project, cached);
            ShowPreviewLoading(null);
            return;
        }
        if (headPreviewPending && requestedHeadPreviewKey == key) return;
        headPreviewCancellation?.Cancel();
        headPreviewCancellation?.Dispose();
        headPreviewCancellation = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        requestedHeadPreviewKey = key;
        headPreviewPending = true;
        headPreviewGeneration++;
        ShowPreviewLoading("Updating head preview…");
        headPreviewTimer ??= CreateHeadPreviewTimer();
        headPreviewTimer.Stop();
        headPreviewTimer.Start();
    }

    DispatcherTimer CreateHeadPreviewTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += async (_, _) => { timer.Stop(); await RefreshHeadPreviewAsync(); };
        return timer;
    }

    async Task RefreshHeadPreviewAsync()
    {
        var generation = headPreviewGeneration;
        var token = headPreviewCancellation?.Token ?? editorLifetime.Token;
        var key = requestedHeadPreviewKey ?? "";
        if (selectedProject is not { } project || !SamePath(selectedArtifactPath, HeadPreviewPath(project))) return;
        bool Current() => !shutdownCleanupDone && generation == headPreviewGeneration && selectedProject?.Id == project.Id && SamePath(selectedArtifactPath, HeadPreviewPath(project));
        var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
        var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
        void Message(string text) { if (!Current()) return; headPreviewPending = false; ShowPreviewLoading(null); viewerPlaceholder.Text = text; viewerPlaceholder.Visibility = Visibility.Visible; }
        if (left == null && right == null) { Message("Choose an ear mesh to preview the head."); return; }
        var folder = Path.Combine(Path.GetDirectoryName(HeadPreviewPath(project))!, Guid.NewGuid().ToString("N"));
        ShowPreviewLoading("Updating head preview…");
        try
        {
            var preprocessing = ProjectDocument.Build(project, currentEnvironment)["preprocessing"];
            headPreviewCache.TryGetValue(project.Id, out var previous);
            var state = displayedGeometry;
            var reply = await RequestPythonAsync("project", new {
                action = "head-preview", left, right, preprocessing, folder,
                measurement = state?.Measurement, expected_preview_key = key,
                previous = previous == null ? null : new { shape_key = previous.ShapeKey, ear_keys = previous.EarKeys }
            }, token);
            if (!Current()) return;
            var loaded = await Task.Run(() => {
                var mesh = reply.TryGetProperty("head", out var head) ? MeshLoader.Load(head.GetString()!)
                    : previous?.Head ?? throw new InvalidDataException("The head preview is unavailable.");
                var ears = new Dictionary<string, MeshGeometry3D>();
                foreach (var side in new[] { "left", "right" }.Where(side => reply.TryGetProperty(side + "_key", out _)))
                {
                    if (!reply.TryGetProperty(side, out var path))
                    {
                        var retained = previous?.Ears.GetValueOrDefault(side) ?? throw new InvalidDataException("The ear preview is unavailable.");
                        ears[side] = ReferenceEquals(mesh, previous!.Head) ? retained : new MeshGeometry3D {
                            Positions = new Vector3Collection((retained.Positions ?? throw new InvalidDataException("The cached ear preview contains no vertices.")).Select(point => mesh.ToDisplay(previous.Head.ToRaw(point)))),
                            Indices = retained.Indices, Normals = retained.Normals
                        };
                        continue;
                    }
                    var geometry = NativeEditor.RawMesh(path.GetString()!);
                    var positions = geometry.Positions ?? throw new InvalidDataException("Ear preview contains no vertices.");
                    for (var i = 0; i < positions.Count; i++) positions[i] = mesh.ToDisplay(positions[i]);
                    MeshLoader.CalculateNormals(geometry);
                    ears[side] = geometry;
                }
                return (mesh, ears);
            });
            if (!Current()) return;
            var earKeys = new[] { "left", "right" }.Where(side => reply.TryGetProperty(side + "_key", out _))
                .ToDictionary(side => side, side => reply.GetProperty(side + "_key").GetString()!);
            var cached = new CachedHeadPreview(key, reply.GetProperty("shape_key").GetString()!, earKeys, loaded.mesh, loaded.ears);
            headPreviewCache[project.Id] = cached;
            ShowHeadPreview(project, cached);
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        { Message(error.Message); }
        finally
        {
            if (Current()) { headPreviewPending = false; ShowPreviewLoading(null); }
            try { if (Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Path.GetDirectoryName(HeadPreviewPath(project))!) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    void ShowHeadPreview(ProjectRecord project, CachedHeadPreview cached)
    {
        displayedHeadPreviewKey = cached.Key;
        SaveMeshCamera();
        var retainCamera = currentMesh != null && SamePath(currentMesh.Path, HeadPreviewPath(project));
        var retainHead = retainCamera && ReferenceEquals(currentMesh!.Geometry, cached.Head.Geometry) && meshVisual != null;
        if (retainHead)
        {
            foreach (var visual in meshVisuals.Where(visual => visual != meshVisual).ToList()) meshViewport.Items.Remove(visual);
            meshVisuals.Clear();
        }
        else RemoveMeshVisuals();
        currentMesh = new MeshData(HeadPreviewPath(project), cached.Head.Geometry, cached.Head.Center, cached.Head.Scale, cached.Head.MaximumDimension);
        RefreshViewerAxes();
        meshVisual = retainHead ? meshVisual! : NativeEditor.Model(currentMesh.Geometry);
        meshVisual.Material = new PhongMaterial { DiffuseColor = new Color4(.7f, .7f, .7f, 1), AmbientColor = new Color4(.5f, .5f, .5f, 1) };
        if (!retainHead) meshViewport.Items.Add(meshVisual);
        meshVisuals.Add(meshVisual);
        foreach (var geometry in cached.Ears.Values)
        {
            var ear = NativeEditor.Model(geometry);
            ear.Material = new PhongMaterial { DiffuseColor = new Color4(1f, .58f, .12f, 1), AmbientColor = new Color4(.5f, .5f, .5f, 1) };
            meshViewport.Items.Add(ear); meshVisuals.Add(ear);
        }
        if (!retainCamera) ResetMeshCamera();
        viewerPlaceholder.Visibility = Visibility.Collapsed;
        viewerInteractionHint.Visibility = Visibility.Visible;
        resetViewButtonHost.Visibility = Visibility.Visible;
        meshViewport.Visibility = Visibility.Visible;
        UpdatePlacementButtons();
    }

    readonly TextBlock geometryDescription = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    readonly Dictionary<string, GeometryValues> geometryCache = [];
    readonly Dictionary<string, Task<GeometryValues>> geometryRequests = [];
    GeometryValues? displayedGeometry;
    Guid? displayedGeometryProject;
    string? displayedGeometryRequestKey;
    readonly Dictionary<string, System.Text.Json.JsonElement> geometryMeasurements = [];

    string GeometryRequestKey(ProjectRecord project, string? left, string? right, IEnumerable<string> arguments) =>
        toolEnvironmentRevision + "|" + project.Id + "|" + left + "|" + (left == null ? "" : MeshIdentity(left)) + "|" +
        right + "|" + (right == null ? "" : MeshIdentity(right)) + "|" + string.Join("|", arguments);

    bool geometryEditing;
    bool registrySavingBlocked;
    static string GeometryDisplay(double value) => value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    Grid GeometryPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(AddSettingPanel("Ear distance from head center (mm)", "mesh2hrtf.ear_distance", earDistanceBox));
        panel.Children.Add(AddSettingPanel("Ear offset (mm)", "head.ear_offset", earOffsetBox));
        geometryDescription.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(geometryDescription);
        var shape = new List<FrameworkElement>();
        shape.Add(AddSettingPanel("Head radius (mm)", "head.radius_mm", headRadiusBox));
        shape.Add(AddSettingPanel("Front-to-back factor", "head.width_factor", headWidthFactorBox));
        shape.Add(AddSettingPanel("Height scaling factor", "head.height_factor", headHeightFactorBox));
        shape.Add(AddSettingPanel("Head taper (%)", "head.taper_percent", headTaperPercentBox));
        headDimensions = new DimensionIllustration(primaryTextBrush, mutedTextBrush);
        shape.Add(headDimensions);
        AddExpander(panel, "Head shape", shape);
        headShapeExpander = (Expander)panel.Children[^1];
        headShapeExpander.Expanding += (_, _) => RequestHeadPreview(true);
        var grid = new Grid();
        grid.Children.Add(panel);
        return grid;
    }

    StackPanel TorsoPanel()
    {
        var panel = new StackPanel();
        torsoModePicker.Items.Add(new ComboBoxItem { Content = "Off", Tag = "off" });
        torsoModePicker.Items.Add(new ComboBoxItem { Content = "Geometric", Tag = "geometric" });
        torsoModePicker.Items.Add(new ComboBoxItem { Content = "Acoustic", Tag = "acoustic" });
        panel.Children.Add(AddSettingPanel("Torso modelling", "torso.mode", torsoModePicker));
        torsoShapeControls = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        AddSetting(torsoShapeControls, "Torso width (mm)", "torso.width", torsoWidthBox);
        AddSetting(torsoShapeControls, "Torso depth (mm)", "torso.depth", torsoDepthBox);
        AddSetting(torsoShapeControls, "Torso height (mm)", "torso.height", torsoHeightBox);
        torsoDimensions = new DimensionIllustration(primaryTextBrush, mutedTextBrush);
        torsoShapeControls.Children.Add(torsoDimensions);
        panel.Children.Add(torsoShapeControls);
        torsoModePicker.SelectionChanged += async (_, _) => {
            UpdateTorsoControls();
            if (loading) return;
            await HandleSettingChangeAsync("torso.mode");
            RequestHeadPreview(true);
        };
        panel.Children.Add(AcousticPanel());
        UpdateTorsoControls();
        return panel;
    }

    async void RefreshGeometry()
    {
        var toolRevision = toolEnvironmentRevision;
        try
        {
            var project = selectedProject;
            if (project == null || project.Settings.ScanPreparation.UsesWholeHead) { displayedGeometry = null; ShowHeadDimensions(null); return; }
            if (geometryEditing) return;
            var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
            var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
            var settings = HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance);
            var key = GeometryRequestKey(project, left, right, settings);
            if (left == null && right == null)
            {
                displayedGeometry = null;
                loading = true;
                SetGeometryInputText("");
                ShowHeadDimensions(null);
                loading = false;
                geometryDescription.Text = "Load an ear mesh to calculate its distance from the head center.";
                return;
            }
            if (!geometryCache.TryGetValue(key, out var resolved))
            {
                displayedGeometry = null;
                ShowHeadDimensions(null);
                geometryDescription.Text = "Calculating geometry…";
                if (!geometryRequests.TryGetValue(key, out var request)) geometryRequests[key] = request = InspectGeometry(left, right, settings);
                try { resolved = await request; geometryCache[key] = resolved; }
                finally { geometryRequests.Remove(key); }
            }
            if (selectedProject != project || geometryEditing || toolEnvironmentRevision != toolRevision) return;
            var nowLeft = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
            var nowRight = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
            var nowSettings = HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance);
            var currentKey = GeometryRequestKey(project, nowLeft, nowRight, nowSettings);
            if (currentKey != key) { RefreshGeometry(); return; }
            displayedGeometry = resolved;
            displayedGeometryProject = project.Id;
            displayedGeometryRequestKey = key;
            loading = true;
            SetGeometryInputText(GeometryDisplay(displayedGeometry.Distance));
            SetGeometryInputText(GeometryDisplay(displayedGeometry.Offset), earOffsetBox);
            ShowHeadDimensions(resolved);
            loading = false;
            RequestHeadPreview();
            geometryDescription.Text = $"Left: {(displayedGeometry.Left is double l ? GeometryDisplay(l) : "—")} mm; Right: {(displayedGeometry.Right is double r ? GeometryDisplay(r) : "—")} mm.";
        }
        catch (Exception error)
        {
            loading = false;
            displayedGeometry = null;
            ShowHeadDimensions(null);
            if (selectedProject?.Settings.Preprocessing.EarDistance is string saved) SetGeometryInputText(saved);
            geometryDescription.Text = error.Message;
        }
    }

    void ShowHeadDimensions(GeometryValues? values)
    {
        SetGeometryInputText(values == null ? selectedProject?.Settings.Preprocessing.HeadRadiusMM ?? "" : GeometryDisplay(values.HeadRadius), headRadiusBox);
        headDimensions.ShowHead(values, double.TryParse(selectedProject?.Settings.Preprocessing.HeadTaperPercent,
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var taper) ? taper : 0);
        var pre = selectedProject?.Settings.Preprocessing;
        torsoDimensions.ShowTorso(pre?.TorsoWidthMM, pre?.TorsoDepthMM, pre?.TorsoHeightMM, values);
    }

    async Task<GeometryValues> InspectGeometry(string? left, string? right, IEnumerable<string> settings)
    {
        var preprocessing = new Dictionary<string, object?>();
        foreach (var argument in settings)
        {
            var parts = argument.Split('=', 2);
            var field = parts[0][2..].Replace('-', '_') switch {
                "ear_lateral_offset" => "ear_lateral_offset_mm", "head_radius" => "head_radius_mm", var name => name
            };
            preprocessing[field] = field == "torso_mode" ? parts[1] : HeadGeometry.Parse(parts[1]);
        }
        var sourceKey = toolEnvironmentRevision + "|" + left + "|" + right;
        geometryMeasurements.TryGetValue(sourceKey, out var measurement);
        var result = await RequestPythonAsync("project", new {
            action = "geometry-state", left, right, preprocessing,
            measurement = measurement.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : measurement
        });
        var values = result.Deserialize<GeometryValues>() ?? throw new IOException("No geometry measurements returned.");
        geometryMeasurements[sourceKey] = values.Measurement;
        return values;
    }

    async Task EditGeometryAsync(string field, string text)
    {
        var project = selectedProject;
        if (loading || geometryEditing || project == null) return;
        if (ProjectBusy(project.Id)) { LoadSelectedProject(); return; }
        var before = displayedGeometry;
        if (field != "reset" && before != null && text == GeometryDisplay(before.Distance)) return;
        if (resetPromptsPending.Contains(project.Id)) { LoadSelectedProject(); return; }
        string? desired = null;
        if (field == "reset" && string.IsNullOrWhiteSpace(project.Settings.Preprocessing.EarDistance)) { RefreshGeometry(); return; }
        try
        {
            geometryEditing = true;
            if (field != "reset")
            {
                var number = HeadGeometry.Parse(text);
                if (number == before?.Distance) return;
                desired = HeadGeometry.Number(number);
                var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
                var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
                var arguments = HeadGeometry.Arguments(project.Settings.Preprocessing, desired);
                var values = await InspectGeometry(left, right, arguments);
                geometryCache[GeometryRequestKey(project, left, right, arguments)] = values;
                if (selectedProject != project) return;
            }
            if (await ChangeProjectSettingAsync(project, "mesh2hrtf.ear_distance", desired ?? "",
                target => target.Settings.Preprocessing.EarDistance = desired))
                RequestHeadPreview(true);
        }
        catch (Exception error) { geometryDescription.Text = error.Message; AppendLog("Geometry: " + error.Message, project.Id); }
        finally { geometryEditing = false; LoadSelectedProject(); }
    }

    ProcessStartInfo CliProcess(params string[] arguments)
    {
        var python = BundledPythonExecutable();
        if (python != null && !File.Exists(python)) throw new IOException("The Python executable is unavailable. Check Tools in App settings.");
        if (python == null && !File.Exists(environment.UvExecutable)) throw new IOException("The Python runtime and uv executable are unavailable. Check Tools in App settings.");
        var info = new ProcessStartInfo(python ?? environment.UvExecutable)
        { WorkingDirectory = packageRoot, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (python == null)
        {
            info.ArgumentList.Add("run"); info.ArgumentList.Add("--offline"); info.ArgumentList.Add("--no-sync"); info.ArgumentList.Add("--project"); info.ArgumentList.Add(packageRoot); info.ArgumentList.Add("python");
        }
        info.ArgumentList.Add("-X"); info.ArgumentList.Add("utf8");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        ApplyProcessEnvironment(info);
        return info;
    }

    string EarDistanceInputStamp(ProjectRecord project)
    {
        var paths = new[] {
            PreprocessingMesh(project, "left") ?? project.LeftEar,
            PreprocessingMesh(project, "right") ?? project.RightEar
        };
        return string.Join("|", paths.Select(path => path + ":" + (File.Exists(path) ? MeshIdentity(path) : ""))) +
            "|" + project.Settings.Preprocessing.EarDistance + "|" + project.Settings.Preprocessing.EarLateralOffsetMM + "|" + project.SaveLocation;
    }

    async Task<bool> ConfirmEarDistanceAsync(ProjectRecord project)
    {
        if (project.Settings.ScanPreparation.UsesWholeHead) return true;
        var stamp = EarDistanceInputStamp(project);
        var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
        var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
        var values = await InspectGeometry(left, right, HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance));
        if (stamp != EarDistanceInputStamp(project))
            throw new InvalidOperationException("Project inputs changed while measuring ear distance. Run Simulation setup again.");
        if (!HeadGeometry.NeedsWarning(values.Distance)) return true;
        var dialog = new ContentDialog {
            Title = "Ear meshes are close to the head center",
            Content = $"The ear distance from the head center is {GeometryDisplay(values.Distance)} mm. Check the ear placement and head size before proceeding.",
            PrimaryButtonText = "Proceed anyway", CloseButtonText = "Cancel and adjust",
            DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot
        };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
        {
            if (stamp != EarDistanceInputStamp(project))
                throw new InvalidOperationException("Project inputs changed while the warning was open. Run Simulation setup again.");
            return true;
        }
        queuedStages.Remove(project.Id);
        _ = FocusEarDistanceAsync(project);
        return false;
    }

    async Task FocusEarDistanceAsync(ProjectRecord project)
    {
        await Task.Delay(120);
        selectedProject = project;
        RefreshProjectList();
        LoadSelectedProject();
        var section = settingSections.FirstOrDefault(x => Equals(x.Header, "Mesh2HRTF"));
        if (section != null) section.IsExpanded = true;
        await Task.Delay(120);
        earDistanceBox.StartBringIntoView();
        earDistanceBox.Focus(FocusState.Programmatic);
        earDistanceBox.SelectAll();
    }
}
