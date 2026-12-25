using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Windows.System;
using Vector3 = System.Numerics.Vector3;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly Dictionary<(Guid Project, string Side), Window> earEditorWindows = [];

    async Task EditPreparedEarAsync(string side)
    {
        using var tools = CaptureTools();
        var project = selectedProject;
        if (project != null && earEditorWindows.TryGetValue((project.Id, side), out var existing))
        {
            existing.Activate();
            return;
        }
        if (project == null || ProjectBusy(project.Id) || string.IsNullOrWhiteSpace(project.SaveLocation)) return;
        using var reservation = projectOperations.TryReserve(project.Id);
        if (reservation == null) return;
        var status = await RefreshStatusSnapshotAsync(project, true);
        if (status == null || selectedProject != project) return;
        if (project.Settings.ScanPreparation.Enabled && !status.ScanPreparationCurrent)
        {
            AppendLog("Run Preparation before editing a prepared ear.", project.Id);
            return;
        }
        var settings = project.Settings.ScanPreparation;
        var selected = settings.Enabled ? (side == "left" ? settings.PrepareLeft : settings.PrepareRight) : File.Exists(side == "left" ? project.LeftEar : project.RightEar);
        if (!selected) return;
        var output = settings.Enabled ? Path.Combine(project.SaveLocation, "Prepared", side == "left" ? "Left.stl" : "Right.stl") : side == "left" ? project.LeftEar : project.RightEar;
        var report = Path.Combine(project.SaveLocation, "Prepared", "mesh_preparation.json");
        var destination = Path.Combine(project.SaveLocation, "MeshEdits", (settings.Enabled ? "" : "Individual") + (side == "left" ? "Left.stl" : "Right.stl"));
        var reviewed = settings.EarEdit(side);
        var source = status.EarEditCurrent(side) && !string.IsNullOrWhiteSpace(reviewed) ? reviewed : output;
        string generation;
        try
        {
            generation = "";
            if (settings.Enabled) { using var document = JsonDocument.Parse(await File.ReadAllTextAsync(report)); generation = document.RootElement.GetProperty("generation").GetString() ?? throw new InvalidDataException("Preparation generation is missing."); }
            else report = "";
        }
        catch (Exception error)
        {
            AppendLog("Cannot open prepared ear: " + error.Message, project.Id);
            return;
        }

        var resultPath = await ShowWindowsEarEditorAsync(source, output, destination, report, generation, side, project, reservation);
        if (resultPath == null) return;
        settings.SetEarEdit(side, resultPath);
        project.Settings.Preprocessing.SourcePositionInputLeft = null;
        project.Settings.Preprocessing.SourcePositionInputRight = null;
        Persist();
        AppendLog($"Saved reviewed {side} ear: {Path.GetFileName(resultPath)}", project.Id);
        if (selectedProject != project || shutdownCleanupDone) return;
        RememberSelectedArtifact(resultPath);
        RefreshPipelineStatus();
        RefreshArtifacts();
        var reviewedArtifact = artifacts.FirstOrDefault(artifact => SamePath(artifact.Path, resultPath));
        if (reviewedArtifact != null)
        {
            artifactPicker.SelectedItem = reviewedArtifact;
            OpenArtifact(reviewedArtifact);
        }
    }

    async Task<bool> ConfirmEarInputChangeAsync(ProjectRecord project, IDisposable reservation, XamlRoot dialogRoot, CancellationToken token = default)
    {
        var outputs = await OutputsForAsync(project);
        var stages = await Task.Run(outputs.Reconcile, token);
        if (token.IsCancellationRequested || shutdownCleanupDone) return false;
        if (!stages.Any(stage => stage >= OutputStageFor(Stage.Inference))) return true;
        var dialog = new ContentDialog
        {
            Title = "Reset workflow outputs?",
            Content = "Changing the ear mesh resets generated ear models, simulation results, and SOFA exports. Prepared ears and saved editor work are kept.",
            PrimaryButtonText = "Reset and apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = dialogRoot
        };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary && !token.IsCancellationRequested &&
            await ResetProjectOutputsAsync(project, Stage.Inference, reservation, dialogRoot);
    }

    async Task UseOriginalEarAsync(ProjectRecord project, string side)
    {
        if (ProjectBusy(project.Id) || string.IsNullOrEmpty(project.Settings.ScanPreparation.EarEdit(side))) return;
        using var reservation = projectOperations.TryReserve(project.Id);
        if (reservation == null || !await ConfirmEarInputChangeAsync(project, reservation, Root.XamlRoot)) return;
        project.Settings.ScanPreparation.SetEarEdit(side, null);
        if (side == "left") project.Settings.Preprocessing.SourcePositionInputLeft = null;
        else project.Settings.Preprocessing.SourcePositionInputRight = null;
        InvalidateStatus(project.Id);
        Persist();
        if (selectedProject == project) { LoadSelectedProject(); RefreshArtifacts(); }
        RefreshPipelineStatus();
    }

    async Task<string?> ShowWindowsEarEditorAsync(string source, string preparedSource, string destination, string report, string generation, string side, ProjectRecord project, IDisposable reservation)
    {
        var tools = EffectiveTools();
        using var session = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        Task<JsonElement>? pendingBackend = null;
        CLIWorker? meshWorker = null;
        async Task<JsonElement> SessionBackendAsync(Dictionary<string, object> request)
        {
            using var snapshot = CaptureTools(tools);
            if (meshWorker?.IsRunning != true)
            {
                meshWorker?.Dispose();
                meshWorker = new CLIWorker(CliProcess("-B", "-u", "-m", "HRTFCalculation", "mesh-worker"), Guid.Empty,
                    TimeSpan.FromSeconds(LongRequestTimeoutSeconds), keepAliveOnCommandError: true, responseLimit: 32 * 1024 * 1024);
            }
            pendingBackend = meshWorker.RequestAsync(request, session.Token);
            return await pendingBackend;
        }
        var workspace = Path.Combine(Path.GetTempPath(), "pinna-ear-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        var versions = new List<string>();
        var operations = new List<Dictionary<string, object>>();
        var inheritedOperations = Array.Empty<JsonElement>();
        if (!SamePath(source, preparedSource))
        {
            try
            {
                using var receipt = JsonDocument.Parse(File.ReadAllText(Path.ChangeExtension(source,"json")));
                inheritedOperations = receipt.RootElement.GetProperty("operations").EnumerateArray().Select(item=>item.Clone()).ToArray();
            }
            catch(Exception error) when(error is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { }
        }
        var selectedFaces = new HashSet<int>();
        var currentIndex = 0;
        var faceCount = 0;
        var originalSha = "";
        string? savedPath = null;
        var isBusy = true;
        var throughMesh = false;
        var flipPlane = false;
        var fitPlane = true;
        var offset = 0d;
        var normal = Vector3.UnitY;
        var planePreviewMarkers = new List<MeshGeometryModel3D>();
        var manualWidth = 40d;
        var manualHeight = 40d;
        var mesh = (MeshData?)null;
        var activePointer = uint.MaxValue;
        var pointerStart = default(global::Windows.Foundation.Point);
        var lasso = new List<global::Windows.Foundation.Point>();
        var lassoMode = LassoMode.Replace;
        var touchContacts = new Dictionary<uint, global::Windows.Foundation.Point>();
        var touchNavigating = false;
        MeshGeometryModel3D? meshVisualLocal = null;
        MeshGeometryModel3D? selectionVisual = null;
        MeshGeometryModel3D? planeVisual = null;

        var editorWindow = new Window { Title = $"Edit {side} ear" };
        editorWindows.Add(editorWindow);
        earEditorWindows[(project.Id, side)] = editorWindow;
        var closed = new TaskCompletionSource();
        editorWindow.Closed += (_, _) => { earEditorWindows.Remove((project.Id, side)); session.Cancel(); closed.TrySetResult(); };
        var saveButton = new Button { Content = "Save Ear", IsEnabled = false };
        var cancelButton = new Button { Content = "Cancel" };
        cancelButton.Click += (_, _) => editorWindow.Close();
        var root = new Grid { ColumnSpacing = 0 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var viewerGrid = new Grid();
        var viewport = new Viewport3DX
        {
            IsRotationEnabled = true, IsPanEnabled = true, IsMoveEnabled = false, IsZoomEnabled = true, ManipulationMode = ManipulationModes.None,
            UseDefaultGestures = true, EnableMouseButtonHitTest = true,
            ShowCoordinateSystem = false, ShowViewCube = false, ModelUpDirection = Vector3.UnitZ,
            BackgroundColor = ColorHelper.FromArgb(255, 237, 243, 242), EffectsManager = new DefaultEffectsManager()
        };
        EvenMeshLighting.Install(viewport);
        viewerGrid.Children.Add(viewport);
        var lassoCanvas = new Canvas { IsHitTestVisible = false };
        viewerGrid.Children.Add(lassoCanvas);
        var controls = NavigationHelp.Create(selection: true);
        controls.HorizontalAlignment = HorizontalAlignment.Left;
        controls.VerticalAlignment = VerticalAlignment.Bottom;
        controls.Margin = new Thickness(16);
        viewerGrid.Children.Add(controls);
        var resetButton = NavigationHelp.Command("Reset view");
        var resetHost = new Border { CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { AxesToggle(viewport, frame: () => mesh is { } loaded ? MeshAxesFrame(loaded) : null), resetButton } } };
        viewerGrid.Children.Add(resetHost);
        Grid.SetColumn(viewerGrid, 0);
        Grid.SetRow(viewerGrid, 0);
        root.Children.Add(viewerGrid);
        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(16), Width = 300 };
        var toolTabs = new SelectorBar { HorizontalAlignment = HorizontalAlignment.Center };
        var selectTool = new SelectorBarItem { Text = "Select Faces" };
        var planeTool = new SelectorBarItem { Text = "Cutting Plane" };
        toolTabs.Items.Add(selectTool); toolTabs.Items.Add(planeTool);
        toolTabs.SelectedItem = selectTool;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toolTabs, "Mesh editing tool");
        panel.Children.Add(new TextBlock { Text = Path.GetFileName(source), FontSize = 12, Foreground = mutedTextBrush, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(toolTabs);
        var selectionPanel = new StackPanel { Spacing = 10 };
        selectionPanel.Children.Add(WorkflowGroupHeading("Selection"));
        selectionPanel.Children.Add(new TextBlock { Text = "Select faces to remove", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var gestures = new Grid { RowSpacing = 4, ColumnSpacing = 12 };
        gestures.ColumnDefinitions.Add(new()); gestures.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        foreach (var (gestureAction, gestureInput) in new[] { ("Rotate", "Drag"), ("Select", "Alt + drag"), ("Add to selection", "Shift + Alt + drag"),
            ("Remove from selection", "Ctrl + Alt + drag"), ("Select or deselect a face", "Alt + click"), ("Pan", "Two fingers"), ("Zoom", "Pinch or wheel") })
        {
            var gestureRow = gestures.RowDefinitions.Count; gestures.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var gestureLabel = new TextBlock { Text = gestureAction, FontSize = 12 }; var gestureKeys = new TextBlock { Text = gestureInput, FontSize = 12, Foreground = mutedTextBrush };
            Grid.SetRow(gestureLabel, gestureRow); Grid.SetRow(gestureKeys, gestureRow); Grid.SetColumn(gestureKeys, 1); gestures.Children.Add(gestureLabel); gestures.Children.Add(gestureKeys);
        }
        var touchTool = new ComboBox
        {
            ItemsSource = new[] { "Navigate", "Select", "Add", "Remove" },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(touchTool, "Touch");
        ToolTipService.SetToolTip(touchTool, "One finger rotates or selects faces. Two fingers pan or pinch to zoom.");
        var touchControl = new StackPanel
        {
            Spacing = 4,
            Visibility = new global::Windows.Devices.Input.TouchCapabilities().TouchPresent > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        touchControl.Children.Add(new TextBlock { Text = "Touch" });
        touchControl.Children.Add(touchTool);
        selectionPanel.Children.Add(touchControl);
        var throughToggle = new CheckBox { Content = "Select through mesh" };
        selectionPanel.Children.Add(throughToggle);
        var selectionStatus = new TextBlock { Text = "0 faces selected", FontFamily = new FontFamily("Consolas"), FontSize = 12 };
        selectionPanel.Children.Add(selectionStatus);
        const double editActionHeight = 32;
        var deleteContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        deleteContent.Children.Add(new FontIcon { Glyph = "\uE74D", FontSize = 14 });
        deleteContent.Children.Add(new TextBlock { Text = "Delete selected faces" });
        var deleteButton = new Button { Content = deleteContent, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch, Height = editActionHeight,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"] };
        var clearButton = new Button { Content = "Clear", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        var invertButton = new Button { Content = "Invert", HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(clearButton, "Clear selection");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(invertButton, "Invert selection");
        var selectionActions = new Grid { ColumnSpacing = 8 };
        selectionActions.ColumnDefinitions.Add(new()); selectionActions.ColumnDefinitions.Add(new());
        selectionActions.Children.Add(clearButton); Grid.SetColumn(invertButton, 1); selectionActions.Children.Add(invertButton);
        selectionPanel.Children.Add(selectionActions); selectionPanel.Children.Add(deleteButton);
        var planePanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        planePanel.Children.Add(WorkflowGroupHeading("Plane settings"));
        ToolTipService.SetToolTip(planeTool, "The red side is removed.");
        var normalBoxes = new[] { new TextBox { Text = "0", PlaceholderText = "X", Header = "Normal X" }, new TextBox { Text = "1", PlaceholderText = "Y", Header = "Normal Y" }, new TextBox { Text = "0", PlaceholderText = "Z", Header = "Normal Z" } };
        var axisPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var axisButtons = new List<Button>();
        var offsetSlider = new Slider { Minimum = -90, Maximum = 90, Value = 0, StepFrequency = 0.25 };
        var offsetLabel = new TextBlock { Text = "Offset: 0.00 mm" };
        planePanel.Children.Add(offsetLabel); planePanel.Children.Add(offsetSlider);
        foreach (var axis in new[] { "X", "Y", "Z" })
        {
            var button = new Button { Content = axis, MinWidth = 38 };
            button.Click += (_, _) =>
            {
                normalBoxes[0].Text = axis == "X" ? "1" : "0";
                normalBoxes[1].Text = axis == "Y" ? "1" : "0";
                normalBoxes[2].Text = axis == "Z" ? "1" : "0";
                RefreshPlane();
            };
            axisButtons.Add(button); axisPanel.Children.Add(button);
        }
        planePanel.Children.Add(axisPanel);
        var normalPanel = new Grid { ColumnSpacing = 5 };
        for (var i = 0; i < 3; i++) normalPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < normalBoxes.Length; i++) { Grid.SetColumn(normalBoxes[i], i); normalPanel.Children.Add(normalBoxes[i]); normalBoxes[i].TextChanged += (_, _) => { if (TryReadNormal()) RefreshPlane(); }; }
        planePanel.Children.Add(normalPanel);
        var fitToggle = new CheckBox { Content = "Fit plane preview to mesh", IsChecked = true };
        var sizePanel = new Grid { ColumnSpacing = 6, Visibility = Visibility.Collapsed };
        sizePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sizePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var widthBox = new TextBox { Header = "Width (mm)", Text = "40" };
        var heightBox = new TextBox { Header = "Height (mm)", Text = "40" };
        Grid.SetColumn(heightBox, 1); sizePanel.Children.Add(widthBox); sizePanel.Children.Add(heightBox);
        var flipToggle = new CheckBox { Content = "Flip kept side" };
        planePanel.Children.Add(fitToggle); planePanel.Children.Add(sizePanel); planePanel.Children.Add(flipToggle);
        var cutButton = new Button { Content = "Apply Open Cut" };
        planePanel.Children.Add(cutButton);
        panel.Children.Add(selectionPanel); panel.Children.Add(planePanel);
        var historyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var undoButton = NavigationHelp.Command("Undo"); undoButton.IsEnabled = false;
        var redoButton = NavigationHelp.Command("Redo"); redoButton.IsEnabled = false;
        historyRow.Children.Add(undoButton); historyRow.Children.Add(redoButton);
        var largestButton = new Button { Content = "Keep Largest Component", HorizontalAlignment = HorizontalAlignment.Stretch, Height = editActionHeight };
        panel.Children.Add(WorkflowGroupHeading("Cleanup"));
        ToolTipService.SetToolTip(largestButton, "Remove loose fragments. Applies to the whole mesh.");
        panel.Children.Add(largestButton);
        panel.Children.Add(WorkflowGroupHeading("Gestures"));
        panel.Children.Add(gestures);
        var message = new TextBlock { Text = "Loading mesh…", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = mutedTextBrush };
        panel.Children.Add(message);
        var errorText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = new SolidColorBrush(Colors.Firebrick), Visibility = Visibility.Collapsed };
        panel.Children.Add(errorText);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetColumn(scroll, 1); root.Children.Add(scroll);
        var windowRoot = new Grid { RequestedTheme = Root.ActualTheme };
        windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        windowRoot.RowDefinitions.Add(new RowDefinition());
        windowRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new Grid { Padding = new Thickness(12, 4, 0, 4), MinHeight = 54 };
        header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var drag = new Grid();
        drag.Children.Add(new TextBlock { Text = editorWindow.Title, FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(drag); Grid.SetColumn(historyRow, 1); header.Children.Add(historyRow); windowRoot.Children.Add(header);
        Grid.SetRow(root, 1);
        windowRoot.Children.Add(root);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(saveButton); footer.Children.Add(cancelButton);
        Grid.SetRow(footer, 2); windowRoot.Children.Add(footer);
        editorWindow.Content = windowRoot;
        ProtectEditorClose(editorWindow, () => isBusy && !session.IsCancellationRequested, () => savedPath == null && currentIndex > 0);
        var chrome = new WindowChrome(editorWindow, windowRoot, header, drag, minimumWidth: 900, minimumHeight: 640);
        void Appearance()
        {
            var dark = windowRoot.ActualTheme == ElementTheme.Dark;
            windowRoot.Background = new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 32, 32, 32) : Colors.White);
            scroll.Background = new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 45, 45, 45) : ColorHelper.FromArgb(255, 251, 251, 252));
            viewport.BackgroundColor = dark ? ColorHelper.FromArgb(255, 31, 36, 38) : ColorHelper.FromArgb(255, 237, 243, 242);
        }
        void OwnerThemeChanged(FrameworkElement sender, object args) => windowRoot.RequestedTheme = sender.ActualTheme;
        windowRoot.ActualThemeChanged += (_, _) => Appearance();
        windowRoot.Loaded += (_, _) => Appearance();
        Root.ActualThemeChanged += OwnerThemeChanged;
        editorWindow.Closed += (_, _) => { chrome.Dispose(); Root.ActualThemeChanged -= OwnerThemeChanged; };
        Appearance();
        var workArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(editorWindow.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        editorWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(Math.Min(1400,workArea.Width),Math.Min(950,workArea.Height)));

        void UpdateControls()
        {
            var planeMode = planePanel.Visibility == Visibility.Visible;
            toolTabs.IsEnabled = touchTool.IsEnabled = !isBusy;
            selectionPanel.Visibility = planeMode ? Visibility.Collapsed : Visibility.Visible;
            planePanel.Visibility = planeMode ? Visibility.Visible : Visibility.Collapsed;
            sizePanel.Visibility = planeMode && !fitPlane ? Visibility.Visible : Visibility.Collapsed;
            lassoCanvas.IsHitTestVisible = false;
            viewport.IsRotationEnabled = !isBusy;
            viewport.IsPanEnabled = !isBusy;
            viewport.IsZoomEnabled = true;
            selectionStatus.Text = $"{selectedFaces.Count} faces selected";
            deleteButton.IsEnabled = !isBusy && selectedFaces.Count > 0;
            clearButton.IsEnabled = !isBusy && selectedFaces.Count > 0;
            undoButton.IsEnabled = !isBusy && currentIndex > 0;
            redoButton.IsEnabled = !isBusy && currentIndex + 1 < versions.Count;
            largestButton.IsEnabled = !isBusy;
            saveButton.IsEnabled = !isBusy && selectedFaces.Count == 0 && !planeMode;
            ToolTipService.SetToolTip(saveButton, planeMode ? "Apply the cut or switch to Select Faces to save" : selectedFaces.Count > 0 ? "Delete or clear the selection to save" : null);
        }

        void RefreshSelectionOverlay()
        {
            if (selectionVisual != null) viewport.Items.Remove(selectionVisual);
            selectionVisual = null;
            if (mesh == null || selectedFaces.Count == 0) { UpdateControls(); return; }
            var sourceGeometry = mesh.Geometry;
            var positions = new Vector3Collection();
            foreach (var point in sourceGeometry.Positions!) positions.Add(point);
            var indices = new IntCollection();
            foreach (var face in selectedFaces.Order())
            {
                var start = face * 3;
                if (start + 2 >= sourceGeometry.Indices!.Count) continue;
                indices.Add(sourceGeometry.Indices[start]); indices.Add(sourceGeometry.Indices[start + 1]); indices.Add(sourceGeometry.Indices[start + 2]);
            }
            if (indices.Count == 0) return;
            var geometry = new MeshGeometry3D { Positions = positions, Indices = indices };
            MeshLoader.CalculateNormals(geometry);
            selectionVisual = new MeshGeometryModel3D { Geometry = geometry, Material = new PhongMaterial { DiffuseColor = new Color4(1f, 0.12f, 0.1f, 0.8f), EmissiveColor = new Color4(0.3f, 0f, 0f, 1f) }, CullMode = SharpDX.Direct3D11.CullMode.None, IsHitTestVisible = false };
            viewport.Items.Add(selectionVisual);
            UpdateControls();
        }

        bool TryReadNormal()
        {
            if (!float.TryParse(normalBoxes[0].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || !float.TryParse(normalBoxes[1].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !float.TryParse(normalBoxes[2].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) return false;
            var value = new Vector3(x, y, z);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || value.LengthSquared() < 1e-12f) return false;
            normal = Vector3.Normalize(value);
            return true;
        }

        void RefreshPlane()
        {
            if (planeVisual != null) viewport.Items.Remove(planeVisual);
            planeVisual = null;
            ClearPlaneMarkers();
            if (mesh == null || planePanel.Visibility != Visibility.Visible || !TryReadNormal()) return;
            offset = offsetSlider.Value;
            offsetLabel.Text = $"Offset: {offset:0.00} mm";
            var center = MeshCenter(mesh.Geometry);
            var origin = center + normal * (float)(offset * mesh.Scale);
            var (u, v) = PlaneAxes(normal);
            var minU = double.PositiveInfinity; var maxU = double.NegativeInfinity;
            var minV = double.PositiveInfinity; var maxV = double.NegativeInfinity;
            var intersects = false;
            var positions = mesh.Geometry.Positions!; var indices = mesh.Geometry.Indices!;
            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                var a = positions[indices[i]]; var b = positions[indices[i + 1]]; var c = positions[indices[i + 2]];
                var da = Vector3.Dot(a - origin, normal); var db = Vector3.Dot(b - origin, normal); var dc = Vector3.Dot(c - origin, normal);
                AddCrossing(a, da, b, db); AddCrossing(b, db, c, dc); AddCrossing(c, dc, a, da);
            }
            if (!intersects)
            {
                foreach (var p in positions) { var rel = p - origin; var pu = Vector3.Dot(rel, u); var pv = Vector3.Dot(rel, v); minU = Math.Min(minU, pu); maxU = Math.Max(maxU, pu); minV = Math.Min(minV, pv); maxV = Math.Max(maxV, pv); }
            }
            var cx = (minU + maxU) / 2; var cy = (minV + maxV) / 2;
            var halfU = Math.Max((maxU - minU) * 0.54, 0.5); var halfV = Math.Max((maxV - minV) * 0.54, 0.5);
            if (!fitPlane && double.IsFinite(manualWidth) && double.IsFinite(manualHeight) && manualWidth > 0 && manualHeight > 0)
            { halfU = manualWidth * mesh.Scale / 2; halfV = manualHeight * mesh.Scale / 2; }
            var centerPlane = origin + u * (float)cx + v * (float)cy;
            var quad = new Vector3Collection { centerPlane - u * (float)halfU - v * (float)halfV, centerPlane + u * (float)halfU - v * (float)halfV, centerPlane + u * (float)halfU + v * (float)halfV, centerPlane - u * (float)halfU + v * (float)halfV };
            var geometry = new MeshGeometry3D { Positions = quad, Indices = new IntCollection { 0, 1, 2, 0, 2, 3 } };
            MeshLoader.CalculateNormals(geometry);
            planeVisual = new MeshGeometryModel3D { Geometry = geometry, Material = new PhongMaterial { DiffuseColor = new Color4(0.1f, 0.8f, 0.9f, 0.35f), EmissiveColor = new Color4(0.02f, 0.2f, 0.22f, 0.5f) }, CullMode = SharpDX.Direct3D11.CullMode.None, IsHitTestVisible = false, RenderWireframe = true, WireframeColor = ColorHelper.FromArgb(230, 15, 170, 185) };
            viewport.Items.Add(planeVisual);
            AddRemovedHalfspacePreview(origin, flipPlane ? normal : -normal, u, v, halfU, halfV);

            void AddCrossing(Vector3 a, float da, Vector3 b, float db)
            {
                if (Math.Abs(da) < 1e-5f) Include(a);
                if ((da < 0 && db > 0) || (da > 0 && db < 0)) Include(a + (b - a) * (da / (da - db)));
            }
            void Include(Vector3 point)
            {
                var rel = point - origin; var pu = Vector3.Dot(rel, u); var pv = Vector3.Dot(rel, v);
                minU = Math.Min(minU, pu); maxU = Math.Max(maxU, pu); minV = Math.Min(minV, pv); maxV = Math.Max(maxV, pv); intersects = true;
            }
        }

        void AddRemovedHalfspacePreview(Vector3 origin, Vector3 planeNormal, Vector3 u, Vector3 v, double halfU, double halfV)
        {
            var center = origin + planeNormal * (float)Math.Max(mesh!.MaximumDimension * 0.2, 1);
            var half = (float)Math.Max(Math.Min(halfU, halfV) * 0.22, 1);
            var positions = new Vector3Collection { center - u * half - v * half, center + u * half - v * half, center + u * half + v * half, center - u * half + v * half };
            var geometry = new MeshGeometry3D { Positions = positions, Indices = new IntCollection { 0, 1, 2, 0, 2, 3 } };
            MeshLoader.CalculateNormals(geometry);
            var marker = new MeshGeometryModel3D { Geometry = geometry, Material = new PhongMaterial { DiffuseColor = new Color4(1f, 0.1f, 0.1f, 0.45f), EmissiveColor = new Color4(0.25f, 0f, 0f, 0.45f) }, CullMode = SharpDX.Direct3D11.CullMode.None, IsHitTestVisible = false };
            viewport.Items.Add(marker); planePreviewMarkers.Add(marker);
        }

        void ClearPlaneMarkers() { foreach (var marker in planePreviewMarkers) viewport.Items.Remove(marker); planePreviewMarkers.Clear(); }
        void SetTool(bool planeMode)
        {
            planePanel.Visibility = planeMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateControls();
            if (planeMode) RefreshPlane(); else { if (planeVisual != null) viewport.Items.Remove(planeVisual); planeVisual = null; ClearPlaneMarkers(); }
        }

        void UpdateMesh(string path)
        {
            if (meshVisualLocal != null) viewport.Items.Remove(meshVisualLocal);
            if (selectionVisual != null) viewport.Items.Remove(selectionVisual);
            if (planeVisual != null) viewport.Items.Remove(planeVisual);
            ClearPlaneMarkers();
            mesh = MeshLoader.Load(path);
            faceCount = mesh.Geometry.Indices!.Count / 3;
            offsetSlider.Minimum = -mesh.MaximumDimension / mesh.Scale / 2;
            offsetSlider.Maximum = mesh.MaximumDimension / mesh.Scale / 2;
            selectedFaces.Clear();
            meshVisualLocal = new MeshGeometryModel3D { Geometry = mesh.Geometry, Material = new PhongMaterial { AmbientColor = new Color4(0.22f, 0.25f, 0.25f, 1), DiffuseColor = new Color4(0.58f, 0.72f, 0.70f, 1), EmissiveColor = new Color4(0.035f, 0.045f, 0.045f, 1), SpecularColor = new Color4(0.16f, 0.18f, 0.18f, 1), SpecularShininess = 14 }, CullMode = SharpDX.Direct3D11.CullMode.None, RenderWireframe = true, WireframeColor = ColorHelper.FromArgb(240, 15, 30, 36) };
            mesh.Geometry.UpdateOctree();
            viewport.Items.Add(meshVisualLocal);
            RefreshViewerAxes();
            if (versions.Count == 1)
            {
                var max = (float)Math.Max(mesh.MaximumDimension * 1.7, 120);
                var camera = new PerspectiveCamera { FieldOfView = 38, Position = new Vector3(0, (side == "right" ? -1 : 1)*max, max * 0.12f), LookDirection = new Vector3(0, (side == "right" ? 1 : -1)*max, -max * 0.12f), UpDirection = Vector3.UnitZ };
                viewport.Camera = camera;

            }
            RefreshSelectionOverlay();
            RefreshPlane();
        }

        async Task<bool> RunBackendAsync(Dictionary<string, object> request, string? outputPath = null)
        {
            isBusy = true; message.Text = "Applying mesh edit…"; errorText.Visibility = Visibility.Collapsed; UpdateControls();
            try
            {
                var response = await SessionBackendAsync(request);
                if (session.IsCancellationRequested) return false;
                if (response.TryGetProperty("source_sha256", out var hash)) originalSha = hash.GetString() ?? originalSha;
                if (outputPath != null)
                {
                    versions.RemoveRange(currentIndex + 1, versions.Count - currentIndex - 1);
                    versions.Add(outputPath); currentIndex = versions.Count - 1; UpdateMesh(outputPath);
                }
                message.Text = $"{faceCount:N0} faces · Edit applied. Undo is available.";
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error)
            {
                if (!session.IsCancellationRequested) { errorText.Text = error.Message; errorText.Visibility = Visibility.Visible; message.Text = "The mesh was not changed."; } return false;
            }
            finally { isBusy = false; if (!session.IsCancellationRequested) UpdateControls(); }
        }

        async Task<bool> ApplyEditAsync(string action, Dictionary<string, object>? arguments = null)
        {
            var next = Path.Combine(workspace, $"mesh-{Guid.NewGuid():N}.ply");
            var request = arguments == null ? new Dictionary<string, object>() : new Dictionary<string, object>(arguments);
            request["action"] = action; request["source"] = versions[currentIndex]; request["output"] = next; request["frame"] = Path.Combine(workspace, "frame");
            if (!await RunBackendAsync(request, next)) return false;
            var operation = arguments == null ? new Dictionary<string, object>() : new Dictionary<string, object>(arguments);
            operation["action"] = action; operations.RemoveRange(currentIndex - 1, operations.Count - (currentIndex - 1)); operations.Add(operation);
            selectedFaces.Clear(); RefreshSelectionOverlay();
            return true;
        }

        void LoadHistory(int target)
        {
            if (target < 0 || target >= versions.Count || target == currentIndex || isBusy) return;
            try { UpdateMesh(versions[target]); currentIndex = target; message.Text = $"{faceCount:N0} faces · Mesh restored."; }
            catch (Exception error) { errorText.Text = error.Message; errorText.Visibility = Visibility.Visible; }
            finally { UpdateControls(); }
        }

        toolTabs.SelectionChanged += (_, _) => SetTool(ReferenceEquals(toolTabs.SelectedItem, planeTool));
        resetButton.Click += (_, _) => { if (mesh != null) { var max = (float)Math.Max(mesh.MaximumDimension * 1.7, 120); var camera = new PerspectiveCamera { FieldOfView = 38, Position = new Vector3(0, (side == "right" ? -1 : 1)*max, max * 0.12f), LookDirection = new Vector3(0, (side == "right" ? 1 : -1)*max, -max * 0.12f), UpDirection = Vector3.UnitZ }; viewport.Camera = camera;  } };
        throughToggle.Checked += (_, _) => throughMesh = true; throughToggle.Unchecked += (_, _) => throughMesh = false;
        fitToggle.Checked += (_, _) => { fitPlane = true; UpdateControls(); RefreshPlane(); }; fitToggle.Unchecked += (_, _) => { fitPlane = false; UpdateControls(); RefreshPlane(); };
        widthBox.TextChanged += (_, _) => { if (double.TryParse(widthBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) manualWidth = value; RefreshPlane(); };
        heightBox.TextChanged += (_, _) => { if (double.TryParse(heightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) manualHeight = value; RefreshPlane(); };
        flipToggle.Checked += (_, _) => { flipPlane = true; RefreshPlane(); }; flipToggle.Unchecked += (_, _) => { flipPlane = false; RefreshPlane(); };
        offsetSlider.ValueChanged += (_, args) => { offset = args.NewValue; RefreshPlane(); };
        deleteButton.Click += async (_, _) => await ApplyEditAsync("delete", new Dictionary<string, object> { ["faces"] = selectedFaces.Order().ToArray() });
        clearButton.Click += (_, _) => { selectedFaces.Clear(); RefreshSelectionOverlay(); };
        invertButton.Click += (_, _) => { if (mesh?.Geometry.Indices == null || isBusy) return; var inverse = Enumerable.Range(0,mesh.Geometry.Indices.Count/3).Where(i=>!selectedFaces.Contains(i)).ToArray(); selectedFaces.Clear(); foreach(var i in inverse)selectedFaces.Add(i); RefreshSelectionOverlay(); };
        largestButton.Click += async (_, _) => await ApplyEditAsync("largest");
        cutButton.Click += async (_, _) =>
        {
            if (!TryReadNormal() || mesh == null) return;
            var unit = flipPlane ? -normal : normal;
            var originDisplay = MeshCenter(mesh.Geometry) + normal * (float)(offsetSlider.Value * mesh.Scale);
            var origin = mesh.ToRaw(originDisplay);
            if (await ApplyEditAsync("cut", new Dictionary<string, object> { ["normal"] = new[] { (double)unit.X, unit.Y, unit.Z }, ["origin"] = new[] { (double)origin.X, origin.Y, origin.Z } }))
                SetTool(false);
        };
        undoButton.Click += (_, _) => LoadHistory(currentIndex - 1);
        redoButton.Click += (_, _) => LoadHistory(currentIndex + 1);
        foreach (var (key, modifiers, delta) in new[] {
            (VirtualKey.Z, VirtualKeyModifiers.Control, -1),
            (VirtualKey.Y, VirtualKeyModifiers.Control, 1),
            (VirtualKey.Z, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, 1) })
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, args) => { args.Handled = true; LoadHistory(currentIndex + delta); };
            windowRoot.KeyboardAccelerators.Add(accelerator);
        }
        void ClearLasso()
        {
            activePointer = uint.MaxValue;
            lasso.Clear();
            lassoCanvas.Children.Clear();
        }

        void BeginLasso(PointerPoint point, LassoMode mode)
        {
            ClearLasso();
            activePointer = point.PointerId;
            pointerStart = point.Position;
            lassoMode = mode;
            lasso.Add(pointerStart);
        }

        void ExtendLasso(global::Windows.Foundation.Point point)
        {
            if (PointDistance(point, lasso[^1]) < 3) return;
            lasso.Add(point);
            var positions = new PointCollection();
            foreach (var item in lasso) positions.Add(item);
            lassoCanvas.Children.Clear();
            lassoCanvas.Children.Add(new Polyline { Stroke = new SolidColorBrush(ColorHelper.FromArgb(235, 25, 115, 125)), StrokeThickness = 2, Points = positions });
        }

        static double PointDistance(global::Windows.Foundation.Point first, global::Windows.Foundation.Point second) =>
            Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y);

        void EndLasso(PointerPoint point, bool directTouch)
        {
            var wasTap = PointDistance(point.Position, pointerStart) < 7 &&
                (!directTouch || lasso.All(sample => PointDistance(sample, pointerStart) < 7));
            if (!isBusy && planePanel.Visibility != Visibility.Visible)
            {
                if (wasTap) SelectNearestFace(point.Position);
                else SelectLasso(lasso, lassoMode);
            }
            ClearLasso();
        }

        void MoveTouch(PointerPoint point)
        {
            if (!touchContacts.TryGetValue(point.PointerId, out var previous)) return;
            touchContacts[point.PointerId] = point.Position;
            if (isBusy || touchContacts.Count > 2) return;
            if (point.PointerId == activePointer) { ExtendLasso(point.Position); return; }
            if (viewport.Camera is not PerspectiveCamera camera) return;
            var pose = new NavigationPose(camera.Position, camera.LookDirection, camera.UpDirection, (float)camera.FieldOfView);
            var dx = (float)(point.Position.X - previous.X);
            var dy = (float)(point.Position.Y - previous.Y);
            if (touchContacts.Count == 2)
            {
                var other = touchContacts.First(contact => contact.Key != point.PointerId).Value;
                var before = Vector2.Distance(new((float)previous.X, (float)previous.Y), new((float)other.X, (float)other.Y));
                var after = Vector2.Distance(new((float)point.Position.X, (float)point.Position.Y), new((float)other.X, (float)other.Y));
                pose = CameraNavigation.Pan(pose, dx / 2, dy / 2, (float)viewport.ActualHeight);
                if (before >= 4 && after >= 4) pose = CameraNavigation.Zoom(pose, after / before);
            }
            else if (!touchNavigating && (touchTool.SelectedIndex == 0 || planePanel.Visibility == Visibility.Visible))
            {
                pose = CameraNavigation.Orbit(pose, dx, dy);
            }
            camera.Position = pose.Position;
            camera.LookDirection = pose.LookDirection;
            camera.UpDirection = pose.UpDirection;
        }

        touchTool.SelectionChanged += (_, _) =>
        {
            if (touchContacts.Count == 0) return;
            if (touchContacts.ContainsKey(activePointer)) ClearLasso();
            touchNavigating = true;
        };
        viewport.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (isBusy) return;
            var point = e.GetCurrentPoint(viewport);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            {
                touchControl.Visibility = Visibility.Visible;
                if (!point.IsInContact || !viewport.CapturePointer(e.Pointer)) return;
                touchContacts[point.PointerId] = point.Position;
                if (touchContacts.Count > 1)
                {
                    if (touchContacts.ContainsKey(activePointer)) ClearLasso();
                    touchNavigating = true;
                }
                else if (activePointer == uint.MaxValue && planePanel.Visibility != Visibility.Visible && touchTool.SelectedIndex > 0)
                {
                    BeginLasso(point, touchTool.SelectedIndex switch { 2 => LassoMode.Add, 3 => LassoMode.Subtract, _ => LassoMode.Replace });
                }
                return;
            }
            if (planePanel.Visibility == Visibility.Visible || !point.Properties.IsLeftButtonPressed ||
                !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu) || touchContacts.ContainsKey(activePointer)) return;
            BeginLasso(point, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) ? LassoMode.Subtract :
                e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ? LassoMode.Add : LassoMode.Replace);
            viewport.CapturePointer(e.Pointer); viewport.Focus(FocusState.Programmatic); e.Handled = true;
        }), true);
        viewport.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(viewport);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch) { MoveTouch(point); return; }
            if (point.PointerId != activePointer) return;
            ExtendLasso(point.Position);
            e.Handled = true;
        }), true);
        viewport.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) =>
        {
            var point = e.GetCurrentPoint(viewport);
            var directTouch = e.Pointer.PointerDeviceType == PointerDeviceType.Touch;
            if (directTouch && !touchContacts.Remove(point.PointerId)) return;
            if (point.PointerId == activePointer) EndLasso(point, directTouch);
            else if (!directTouch) return;
            if (touchContacts.Count == 0) touchNavigating = false;
            viewport.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }), true);
        void CancelPointer(object sender, PointerRoutedEventArgs e)
        {
            if (e.Pointer.PointerId == activePointer) ClearLasso();
            touchContacts.Remove(e.Pointer.PointerId);
            if (touchContacts.Count == 0) touchNavigating = false;
        }
        viewport.PointerCanceled += CancelPointer;
        viewport.PointerCaptureLost += CancelPointer;
        var navigation = new SharedNavigation(viewport, () =>
        {
            if (activePointer == uint.MaxValue) return;
            ClearLasso();
            if (touchContacts.Count == 0) viewport.ReleasePointerCaptures();
            else touchNavigating = true;
        }, directTouchHandledByEditor: true);
        editorWindow.Closed += (_, _) => navigation.Dispose();
        resetButton.Visibility = Visibility.Visible;
        undoButton.IsEnabled = false; redoButton.IsEnabled = false;
        Task? saveOperation = null;
        async Task SaveOnceAsync()
        {
            if (!saveButton.IsEnabled || saveOperation is { IsCompleted: false }) return;
            saveOperation = SaveEarAsync();
            await saveOperation;
        }
        saveButton.Click += async (_, _) => await SaveOnceAsync();
        AddEditorSaveShortcut(windowRoot, SaveOnceAsync);
        async Task SaveEarAsync()
        {
            using var snapshot = CaptureTools(tools);
            if (isBusy || selectedFaces.Count != 0 || planePanel.Visibility == Visibility.Visible || versions.Count == 0) return;
            var stagedDestination = Path.Combine(workspace, "saved-ear.stl");
            var request = new Dictionary<string, object>
            {
                ["action"] = "save", ["kind"] = "ear", ["source"] = versions[currentIndex],
                ["original_source"] = preparedSource, ["original_sha256"] = originalSha,
                ["destination"] = stagedDestination, ["side"] = side, ["prepared_report"] = report,
                ["prepared_generation"] = generation, ["operations"] = inheritedOperations.Cast<object>().Concat(operations.Take(currentIndex)).ToArray()
            };
            if (await RunBackendAsync(request) && !session.IsCancellationRequested)
            {
                isBusy = true;
                UpdateControls();
                try
                {
                    if (!await ConfirmEarInputChangeAsync(project, reservation, windowRoot.XamlRoot, session.Token)) return;
                    var stagedNote = Path.ChangeExtension(stagedDestination, "json");
                    await PublishEditorFilesAsync(project, new() { [destination] = File.ReadAllBytes(stagedDestination), [Path.ChangeExtension(destination,"json")] = File.ReadAllBytes(stagedNote) }, session.Token,
                        new() { [destination] = File.GetLastWriteTimeUtc(stagedDestination) }, new() { [preparedSource] = originalSha });
                    savedPath = destination;
                }
                catch (Exception error) { if (!session.IsCancellationRequested) { errorText.Text = error.Message; errorText.Visibility = Visibility.Visible; } }
                finally { isBusy = false; if (!session.IsCancellationRequested) UpdateControls(); }
                if (savedPath != null) editorWindow.Close();
            }
        }

        try
        {
            var first = Path.Combine(workspace, "mesh-0.ply");
            var opened = await SessionBackendAsync(new Dictionary<string, object> { ["action"] = "open", ["source"] = source, ["original_source"] = preparedSource, ["output"] = first, ["frame"] = Path.Combine(workspace, "frame") });
            if (session.IsCancellationRequested) return null;
            originalSha = opened.GetProperty("source_sha256").GetString() ?? "";
            versions.Add(first); currentIndex = 0; isBusy = false; UpdateMesh(first); message.Text = $"{faceCount:N0} faces · Original mesh is kept."; UpdateControls();
            Root.IsHitTestVisible = false;
            editorWindow.Activate();
            await closed.Task;
            if (saveOperation != null) await saveOperation;
            return savedPath;
        }
        catch (Exception error)
        {
            AppendLog("Could not open ear editor: " + error.Message, selectedProject?.Id);
            return null;
        }
        finally
        {
            session.Cancel();
            if (saveOperation != null) { try { await saveOperation; } catch { } }
            if (pendingBackend != null) { try { await pendingBackend.WaitAsync(TimeSpan.FromSeconds(6)); } catch { } }
            meshWorker?.Dispose();
            Root.IsHitTestVisible = true;
            editorWindows.Remove(editorWindow);
            viewport.Detach();
            (viewport.EffectsManager as IDisposable)?.Dispose();
            try { editorWindow.Close(); } catch { }
            try { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); } catch { }
        }

        void SelectNearestFace(global::Windows.Foundation.Point screenPoint)
        {
            if (mesh == null || meshVisualLocal == null || !TryUnprojectHit(screenPoint, out var hit)) return;
            var positions = mesh.Geometry.Positions!; var indices = mesh.Geometry.Indices!;
            var nearest = -1; var distance = float.PositiveInfinity;
            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                var a = positions[indices[i]]; var b = positions[indices[i + 1]]; var c = positions[indices[i + 2]];
                var candidate = ClosestPointOnTriangle(hit, a, b, c);
                var d = Vector3.DistanceSquared(candidate, hit);
                if (d < distance) { distance = d; nearest = i / 3; }
            }
            if (nearest < 0) return;
            if (!selectedFaces.Add(nearest)) selectedFaces.Remove(nearest);
            RefreshSelectionOverlay();
        }

        bool TryUnprojectHit(global::Windows.Foundation.Point point, out Vector3 hit)
        {
            var result = viewport.FindHits(point).FirstOrDefault(x => ReferenceEquals(x.ModelHit, meshVisualLocal));
            if (result == null) { hit = default; return false; }
            hit = result.PointHit; return true;
        }

        void SelectLasso(IReadOnlyList<global::Windows.Foundation.Point> polygon, LassoMode mode)
        {
            if (mesh == null || meshVisualLocal == null || polygon.Count < 3 ||
                viewport.Camera is not PerspectiveCamera camera || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;
            if (mode == LassoMode.Replace) selectedFaces.Clear();
            var forward = Vector3.Normalize(camera.LookDirection);
            var positions = mesh.Geometry.Positions!; var indices = mesh.Geometry.Indices!;
            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                var a = positions[indices[i]]; var b = positions[indices[i + 1]]; var c = positions[indices[i + 2]];
                var centroid = (a + b + c) / 3;
                var depth = Vector3.Dot(centroid - camera.Position, forward);
                if (depth < camera.NearPlaneDistance || depth > camera.FarPlaneDistance) continue;
                var projected = viewport.Project(centroid);
                var pixel = new global::Windows.Foundation.Point(projected.X, projected.Y);
                if (!InsidePolygon(pixel, polygon)) continue;
                if (!throughMesh)
                {
                    var hit = viewport.FindHits(pixel).FirstOrDefault(candidate => candidate.IsValid && ReferenceEquals(candidate.ModelHit, meshVisualLocal));
                    if (hit?.TriangleIndices is not { } triangle || triangle.Item1 != indices[i] ||
                        triangle.Item2 != indices[i + 1] || triangle.Item3 != indices[i + 2]) continue;
                }
                if (mode == LassoMode.Subtract) selectedFaces.Remove(i / 3); else selectedFaces.Add(i / 3);
            }
            RefreshSelectionOverlay();
        }
    }

    enum LassoMode { Replace, Add, Subtract }

    Task<JsonElement> RunMeshEditorPythonAsync(Dictionary<string, object> request, CancellationToken cancellation = default) =>
        RequestPythonAsync("mesh", request, cancellation);

    static Vector3 MeshCenter(MeshGeometry3D geometry)
    {
        var positions = geometry.Positions!;
        var min = new Vector3(positions.Min(p => p.X), positions.Min(p => p.Y), positions.Min(p => p.Z));
        var max = new Vector3(positions.Max(p => p.X), positions.Max(p => p.Y), positions.Max(p => p.Z));
        return (min + max) / 2;
    }

    static (Vector3 U, Vector3 V) PlaneAxes(Vector3 normal)
    {
        var seed = Math.Abs(Vector3.Dot(normal, Vector3.UnitZ)) < 0.95f ? Vector3.UnitZ : Vector3.UnitY;
        var u = Vector3.Normalize(Vector3.Cross(seed, normal));
        return (u, Vector3.Normalize(Vector3.Cross(normal, u)));
    }

    static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a; var ac = c - a; var ap = p - a; var d1 = Vector3.Dot(ab, ap); var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = p - b; var d3 = Vector3.Dot(ab, bp); var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        var cp = p - c; var d5 = Vector3.Dot(ab, cp); var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        var denom = 1 / (va + vb + vc); return a + ab * (vb * denom) + ac * (vc * denom);
    }

    static bool InsidePolygon(global::Windows.Foundation.Point point, IReadOnlyList<global::Windows.Foundation.Point> polygon)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i]; var b = polygon[j];
            if ((a.Y > point.Y) != (b.Y > point.Y) && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }
}
