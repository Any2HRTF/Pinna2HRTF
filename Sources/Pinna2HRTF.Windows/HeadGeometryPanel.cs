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
    TextBlock headDiameter = null!, headDepth = null!, headHeight = null!;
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
    int headPreviewGeneration;
    string? requestedHeadPreviewKey;
    string? displayedHeadPreviewKey;
    bool headPreviewPending;
    sealed record CachedHeadPreview(string Key, MeshData Head, MeshGeometry3D[] Ears);
    readonly Dictionary<Guid, CachedHeadPreview> headPreviewCache = [];
    string HeadPreviewPath(ProjectRecord project) => Path.Combine(appData, "Cache", "Head Preview", project.Id.ToString(), "head.stl");

    void AddHeadShapeTextSettings(Dictionary<string, TextSetting> settings)
    {
        settings["torso.width"] = new(torsoWidthBox, p => p.Settings.Preprocessing.TorsoWidthMM, (p, v) => p.Settings.Preprocessing.TorsoWidthMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_width_mm"));
        settings["torso.depth"] = new(torsoDepthBox, p => p.Settings.Preprocessing.TorsoDepthMM, (p, v) => p.Settings.Preprocessing.TorsoDepthMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_depth_mm"));
        settings["torso.height"] = new(torsoHeightBox, p => p.Settings.Preprocessing.TorsoHeightMM, (p, v) => p.Settings.Preprocessing.TorsoHeightMM = v.Trim(), SettingsCatalog.Text("preprocessing.torso_height_mm"));

        settings["head.ear_offset"] = new(earOffsetBox, p => p.Settings.Preprocessing.EarLateralOffsetMM, (p, v) => p.Settings.Preprocessing.EarLateralOffsetMM = v.Trim(), SettingsCatalog.Text("preprocessing.ear_lateral_offset_mm"));
        settings["head.radius_mm"] = new(headRadiusBox, p => p.Settings.Preprocessing.HeadRadiusMM,
            (p, v) => { p.Settings.Preprocessing.HeadRadiusMM = v.Trim(); p.Settings.Preprocessing.HeadRadiusFactor = SettingsCatalog.Text("preprocessing.head_radius_factor"); }, "");
        settings["head.width_factor"] = new(headWidthFactorBox, p => p.Settings.Preprocessing.HeadWidthFactor, (p, v) => p.Settings.Preprocessing.HeadWidthFactor = v.Trim(), SettingsCatalog.Text("preprocessing.head_width_factor"));
        settings["head.height_factor"] = new(headHeightFactorBox, p => p.Settings.Preprocessing.HeadHeightFactor, (p, v) => p.Settings.Preprocessing.HeadHeightFactor = v.Trim(), SettingsCatalog.Text("preprocessing.head_height_factor"));
        settings["head.taper_percent"] = new(headTaperPercentBox, p => p.Settings.Preprocessing.HeadTaperPercent, (p, v) => p.Settings.Preprocessing.HeadTaperPercent = v.Trim(), SettingsCatalog.Text("preprocessing.head_taper_percent"));
    }

    void RequestHeadPreview(bool focus = false)
    {
        if (selectedProject is not { } project || scanAlignmentMode || placementSide != null || shutdownCleanupDone) return;
        var path = HeadPreviewPath(project);
        if (!focus && !SamePath(selectedArtifactPath, path)) return;
        var sources = new[] { "left", "right" }.Select(side => PreprocessingMesh(project, side) ?? (side == "left" ? project.LeftEar : project.RightEar));
        var key = project.Id + "|" + project.Settings.Preprocessing.HeadRadiusFactor + "|" + string.Join("|", sources.Select(source => source + ":" + (File.Exists(source) ? MeshIdentity(source) : "missing"))) + "|" +
            JsonSerializer.Serialize(ProjectDocument.FormValues(project).Where(pair => (pair.Key.StartsWith("head.", StringComparison.Ordinal) || pair.Key.StartsWith("torso.", StringComparison.Ordinal)) || pair.Key == "mesh2hrtf.ear_distance").OrderBy(pair => pair.Key));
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
        if (headPreviewCache.TryGetValue(project.Id, out var cached) && cached.Key == key)
        {
            headPreviewTimer?.Stop();
            headPreviewGeneration++;
            headPreviewPending = false;
            requestedHeadPreviewKey = key;
            if (currentMesh == null || !SamePath(currentMesh.Path, path) || displayedHeadPreviewKey != key) ShowHeadPreview(project, cached);
            ShowPreviewLoading(null);
            return;
        }
        if (headPreviewPending && requestedHeadPreviewKey == key) return;
        if (!focus && requestedHeadPreviewKey == key) return;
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
            var invalid = (await FieldMessagesAsync(ProjectDocument.FormValues(project)))
                .Where(pair => pair.Key.StartsWith("head.", StringComparison.Ordinal) || pair.Key.StartsWith("torso.", StringComparison.Ordinal) || pair.Key == "mesh2hrtf.ear_distance")
                .Select(pair => pair.Value).FirstOrDefault();
            if (invalid != null) { Message(invalid); return; }
            var preprocessing = ProjectDocument.Build(project, currentEnvironment)["preprocessing"];
            var reply = await RequestPythonAsync("project", new { action = "head-preview", left, right, preprocessing, folder });
            if (!Current()) return;
            var head = reply.GetProperty("head").GetString()!;
            var ears = new[] { "left", "right" }.Where(side => reply.TryGetProperty(side, out _)).Select(side => reply.GetProperty(side).GetString()!).ToArray();
            var loaded = await Task.Run(() => {
                var mesh = MeshLoader.Load(head);
                var earMeshes = ears.Select(path => {
                    var geometry = NativeEditor.RawMesh(path);
                    var positions = geometry.Positions ?? throw new InvalidDataException("Ear preview contains no vertices.");
                    for (var i = 0; i < positions.Count; i++) positions[i] = mesh.ToDisplay(positions[i]);
                    MeshLoader.CalculateNormals(geometry);
                    return geometry;
                }).ToArray();
                return (mesh, earMeshes);
            });
            if (!Current()) return;
            var cached = new CachedHeadPreview(key, loaded.mesh, loaded.earMeshes);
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
        RemoveMeshVisuals();
        currentMesh = new MeshData(HeadPreviewPath(project), cached.Head.Geometry, cached.Head.Center, cached.Head.Scale, cached.Head.MaximumDimension);
        RefreshViewerAxes();
        meshVisual = NativeEditor.Model(currentMesh.Geometry);
        meshVisual.Material = new PhongMaterial { DiffuseColor = new Color4(.7f, .7f, .7f, 1), AmbientColor = new Color4(.5f, .5f, .5f, 1) };
        meshViewport.Items.Add(meshVisual); meshVisuals.Add(meshVisual);
        foreach (var geometry in cached.Ears)
        {
            var ear = NativeEditor.Model(geometry);
            ear.Material = new PhongMaterial { DiffuseColor = new Color4(1f, .58f, .12f, 1), AmbientColor = new Color4(.5f, .5f, .5f, 1) };
            meshViewport.Items.Add(ear); meshVisuals.Add(ear);
        }
        ResetMeshCamera();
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
    bool geometryEditing;
    bool registrySavingBlocked;
    static string GeometryDisplay(double value) => value.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    Grid GeometryPanel()
    {
        var panel = new StackPanel();
        panel.Children.Add(AddSettingPanel("Ear distance from head center (mm)", "mesh2hrtf.ear_distance", earDistanceBox));
        panel.Children.Add(AddSettingPanel("Ear offset (mm)", "head.ear_offset", earOffsetBox));
        var footer = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        geometryDescription.VerticalAlignment = VerticalAlignment.Top;
        footer.Children.Add(geometryDescription);
        var reset = new Button { Content = "Reset from meshes", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        reset.Click += async (_, _) => await EditGeometryAsync("reset", "");
        Grid.SetColumn(reset, 1);
        footer.Children.Add(reset);
        panel.Children.Add(footer);
        var shape = new List<FrameworkElement>();
        headDiameter = WorkflowText("");
        headDepth = WorkflowText("");
        headHeight = WorkflowText("");
        shape.Add(AddSettingPanel("Head radius (mm)", "head.radius_mm", headRadiusBox));
        shape.Add(headDiameter);
        var resetRadius = new Button { Content = "Reset from meshes", HorizontalAlignment = HorizontalAlignment.Right };
        resetRadius.Click += async (_, _) =>
        {
            if (selectedProject is not { } project) return;
            if (project.Settings.Preprocessing.HeadRadiusMM == null &&
                HeadGeometry.Parse(project.Settings.Preprocessing.HeadRadiusFactor) == SettingsCatalog.Decimal("preprocessing.head_radius_factor")) return;
            if (await ChangeProjectSettingAsync(project, "head.radius_mm", "", target => {
                target.Settings.Preprocessing.HeadRadiusMM = null;
                target.Settings.Preprocessing.HeadRadiusFactor = SettingsCatalog.Text("preprocessing.head_radius_factor");
            })) RequestHeadPreview(true);
        };
        shape.Add(resetRadius);
        shape.Add(AddSettingPanel("Front-to-back factor", "head.width_factor", headWidthFactorBox));
        shape.Add(headDepth);
        shape.Add(AddSettingPanel("Height scaling factor", "head.height_factor", headHeightFactorBox));
        shape.Add(headHeight);
        shape.Add(AddSettingPanel("Head taper (%)", "head.taper_percent", headTaperPercentBox));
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
            if (project == null) { ShowHeadDimensions(null); return; }
            if (geometryEditing) return;
            var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
            var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
            var settings = HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance);
            var key = toolRevision + "|" + project.Id + "|" + left + "|" + (left == null ? "" : MeshIdentity(left)) + "|" + right + "|" + (right == null ? "" : MeshIdentity(right)) + "|" + string.Join("|", settings);
            RequestHeadPreview();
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
            var currentKey = toolRevision + "|" + project.Id + "|" + nowLeft + "|" + (nowLeft == null ? "" : MeshIdentity(nowLeft)) + "|" + nowRight + "|" + (nowRight == null ? "" : MeshIdentity(nowRight)) + "|" + string.Join("|", nowSettings);
            if (currentKey != key) { RefreshGeometry(); return; }
            displayedGeometry = resolved;
            loading = true;
            SetGeometryInputText(GeometryDisplay(displayedGeometry.Distance));
            ShowHeadDimensions(resolved);
            loading = false;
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
        headDiameter.Text = values == null ? "" : $"Ear-to-ear diameter: {GeometryDisplay(values.HeadDiameter)} mm";
        headDepth.Text = values == null ? "" : $"Front-to-back diameter: {GeometryDisplay(values.HeadDepth)} mm";
        headHeight.Text = values == null ? "" : $"Vertical diameter: {GeometryDisplay(values.HeadHeight)} mm";
        headDiameter.Visibility = headDepth.Visibility = headHeight.Visibility = values == null ? Visibility.Collapsed : Visibility.Visible;
    }

    async Task<GeometryValues> InspectGeometry(string? left, string? right, IEnumerable<string> settings)
    {
        var info = CliProcess("-m", "HRTFCalculation", "geometry");
        if (left != null) { info.ArgumentList.Add("--left"); info.ArgumentList.Add(left); }
        if (right != null) { info.ArgumentList.Add("--right"); info.ArgumentList.Add(right); }
        foreach (var argument in settings) info.ArgumentList.Add(argument);
        var result = await ToolProcess.RunAsync(info, null, TimeSpan.FromSeconds(180), editorLifetime.Token);
        if (result.ExitCode != 0) throw new IOException(CommandError(result.Error.Trim()).Message ?? result.Error.Trim());
        return JsonSerializer.Deserialize<GeometryValues>(result.Output) ?? throw new IOException("No geometry measurements returned.");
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
        try
        {
            geometryEditing = true;
            if (field != "reset")
            {
                if (before == null) throw new InvalidDataException("Wait for geometry measurements before editing.");
                var number = HeadGeometry.Parse(text);
                if (number == before.Distance) return;
                desired = HeadGeometry.Number(number);
                var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
                var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
                await InspectGeometry(left, right, HeadGeometry.Arguments(project.Settings.Preprocessing, desired));
                if (selectedProject != project) return;
            }
            LoadSelectedProject();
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
        var stamp = EarDistanceInputStamp(project);
        var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
        var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
        var values = await InspectGeometry(left, right, HeadGeometry.Arguments(project.Settings.Preprocessing, project.Settings.Preprocessing.EarDistance));
        if (stamp != EarDistanceInputStamp(project))
            throw new InvalidOperationException("Project inputs changed while measuring ear distance. Start preprocessing again.");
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
                throw new InvalidOperationException("Project inputs changed while the warning was open. Start preprocessing again.");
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
