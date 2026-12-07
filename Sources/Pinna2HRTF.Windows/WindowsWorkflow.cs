using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    static readonly string[] WorkflowTitles = ["Project setup", "Preparation", "Parametric ear model", "Head model", "Torso model", "Simulation setup", "Calculation", "SOFA export"];
    static readonly int[] StagePages = [1, 2, 5, 6, 7];
    const int SetupPage = 0, PreparationPage = 1, EarModelPage = 2, HeadPage = 3, TorsoPage = 4, SimulationPage = 5, CalculationPage = 6, ResultsPage = 7;
    readonly StackPanel[] workflowPages = Enumerable.Range(0, 8).Select(_ => new StackPanel { Spacing = 10 }).ToArray();
    readonly ListBox workflowNavigation = new() { SelectionMode = SelectionMode.Single };
    readonly TextBlock[] workflowStates = Enumerable.Range(0, 8).Select(_ => new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap }).ToArray();
    readonly TextBlock[] workflowReasons = Enumerable.Range(0, 5).Select(_ => new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap }).ToArray();
    readonly RadioButtons workflowSource = new() { Header = "Input source", MaxColumns = 1, ItemsSource = new[] { "Full-head scan", "Individual ear meshes" } };
    static readonly (string Value, string Title)[] EarModelChoices = [("mesh2ppm", "Automatic with Mesh2PPM"), ("manual", "Manual PPM fitting")];
    readonly ToggleSwitch workflowEarModelSwitch = new();
    readonly RadioButtons workflowMethod = new() { Header = "Method", MaxColumns = 1 };
    readonly StackPanel workflowEarInputs = new() { Spacing = 8 }, workflowScanInputs = new() { Spacing = 8 }, workflowPreparation = new() { Spacing = 8 }, workflowManual = new() { Spacing = 8 }, workflowInference = new() { Spacing = 8 };
    FrameworkElement? workflowLevelOffset, workflowSamplingRate;
    readonly StackPanel workflowSpatial = new() { Spacing = 8 };
    readonly StackPanel workflowMeshGrading = new() { Spacing = 3 };
    readonly CheckBox meshGradingBox = new();
    readonly List<(string Side, StackPanel Row, TextBlock Status, Button Inspect, Button Edit, Button Original)> workflowEarRows = [];
    readonly List<(string Side, StackPanel Row, TextBlock Status, Button Fit)> workflowFitRows = [];
    readonly Button workflowCompact = new() { Content = "Show workflow", MaxWidth = 260 };
    readonly ProgressBar workflowProgress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };
    ScrollViewer workflowScroll = new();
    readonly MenuFlyoutItem?[] workflowRunItems = new MenuFlyoutItem?[8];
    readonly List<MenuFlyoutItem> workflowRunAllItems = [], workflowResetItems = [];
    MenuFlyoutItem? workflowRerunItem, workflowStopItem;
    ToggleMenuFlyoutItem? projectsViewItem, workflowViewItem, logViewItem;
    Action? refreshSofaPath;
    bool updatingWorkflow;
    int workflowStep;

    static IEnumerable<string> WorkflowSides(ProjectRecord p) => new[] { "left", "right" }.Where(side => p.Settings.ScanPreparation.Enabled
        ? side == "left" ? p.Settings.ScanPreparation.PrepareLeft : p.Settings.ScanPreparation.PrepareRight
        : !string.IsNullOrWhiteSpace(side == "left" ? p.LeftEar : p.RightEar));

    static string? CurrentEarModel(ProjectRecord project)
    {
        var settings = project.Settings;
        if (settings.EarModelMethod is "mesh2ppm" or "manual" or "none") return settings.EarModelMethod;
        if (!settings.ManualPPM.Enabled) return settings.Inference.UsePredictionsForPreprocessing ? "mesh2ppm" : "none";
        if (settings.Inference.UsePredictionsForPreprocessing || WorkflowSides(project).Any(side => settings.ManualPPM.For(side) == null)) return null;
        return "manual";
    }

    static int StagePage(Stage stage) => StagePages[Array.IndexOf(Stage.GetValues(), stage)];
    static string WorkflowStageTitle(Stage stage) => stage == Stage.Inference ? "Mesh2PPM" : WorkflowTitles[StagePage(stage)];

    TextBlock WorkflowText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = mutedTextBrush, FontSize = 12 };
    Button WorkflowButton(string title, RoutedEventHandler action) { var b = new Button { Content = title }; b.Click += action; return b; }

    Border BuildWorkflowPane()
    {
        settingsPaneBorder = new Border { Background = secondarySurfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(1, 0, 0, 0) };
        var outer = new Grid();
        outer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        outer.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        outer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        outer.Children.Add(new TextBlock { Text = "Workflow", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(14, 10, 14, 6) });
        for (var i = 0; i < WorkflowTitles.Length; i++) {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = $"{i + 1}. {WorkflowTitles[i]}", VerticalAlignment = VerticalAlignment.Center, Foreground = primaryTextBrush, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(workflowStates[i], 1);
            workflowStates[i].VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(workflowStates[i]);
            workflowNavigation.Items.Add(new ListBoxItem { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 3, 8, 3) });
            workflowPages[i].Children.Add(new TextBlock { Text = WorkflowTitles[i], FontSize = 18, FontWeight = FontWeights.SemiBold });
        }
        AutomationProperties.SetName(workflowNavigation, "Workflow stages");
        workflowNavigation.SelectionChanged += (_, _) => { if (workflowNavigation.SelectedIndex >= 0) SelectWorkflowStep(workflowNavigation.SelectedIndex); };
        Grid.SetRow(workflowNavigation, 1); outer.Children.Add(workflowNavigation);
        var host = new Grid { Margin = new Thickness(14, 12, 14, 12) };
        foreach (var page in workflowPages) host.Children.Add(page);
        var scroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        workflowScroll = scroll;
        Grid.SetRow(scroll, 2); outer.Children.Add(scroll);

        var input = workflowPages[0];
        AddSetting(input, "Project name", "project.name", projectNameBox);
        AddPathSetting(input, "Save location", "project.save_location", saveLocationBox, BrowseSaveLocationClicked, directory: true);
        var preparation = workflowPages[PreparationPage];
        preparation.Children.Add(workflowSource);
        preparation.Children.Add(WorkflowDivider());
        AddPathSetting(workflowEarInputs, "Left ear (optional)", "project.left_ear", leftEarBox, BrowseLeftEarClicked);
        AddPathSetting(workflowEarInputs, "Right ear (optional)", "project.right_ear", rightEarBox, BrowseRightEarClicked);
        workflowEarInputs.Children.Add(WorkflowText("Choose at least one ear.")); preparation.Children.Add(workflowEarInputs);
        AddPathSetting(workflowScanInputs, "Full-head scan", "scan.path", scanPathBox, BrowseScanClicked);
        preparation.Children.Add(workflowScanInputs);
        workflowSource.SelectionChanged += async (_, _) => {
            if (updatingWorkflow || loading || selectedProject is not { } p || ProjectBusy(p.Id)) return;
            var enabled = workflowSource.SelectedIndex == 0;
            if (enabled == p.Settings.ScanPreparation.Enabled) return;
            if (!resetPromptsPending.Add(p.Id)) { LoadSelectedProject(); return; }
            try
            {
                try { await ReconcileOutputsAsync(p, true); }
                catch { LoadSelectedProject(); AppendLog("Could not inspect output ownership; input source was not changed.", p.Id); return; }
                if (selectedProject != p || shutdownCleanupDone || (workflowSource.SelectedIndex == 0) != enabled) return;
                if (HasOutputsFrom(Stage.ScanPreparation, p))
                {
                    LoadSelectedProject();
                    var dialog = new ContentDialog { Title = "Reset workflow outputs?", Content = "Changing the input source resets generated outputs. Input meshes and project settings are kept.", PrimaryButtonText = "Reset and switch", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot };
                    if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || selectedProject != p || !await ResetProjectOutputsAsync(p, Stage.ScanPreparation) || selectedProject != p) return;
                }
                p.Settings.ScanPreparation.Enabled = enabled;
                Persist(); LoadSelectedProject(); RefreshArtifacts(); RefreshPipelineStatus();
            }
            finally { resetPromptsPending.Remove(p.Id); }
        };
        var prepare = preparation; prepare.Children.Add(workflowPreparation);
        workflowPreparation.Children.Add(WorkflowGroupHeading("Head scan"));
        var scanActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        scanActions.Children.Add(alignScanButton);
        alignScanButton.Click += BeginScanAlignmentClicked;
        var ears = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        ears.Children.Add(new TextBlock { Text = "Prepare", VerticalAlignment = VerticalAlignment.Center });
        foreach (var (box, side) in new[] { (prepareLeftEarBox, "Left"), (prepareRightEarBox, "Right") })
        {
            box.Content = side;
            box.MinWidth = 0;
            AutomationProperties.SetName(box, $"Prepare {side.ToLowerInvariant()} ear");
            box.Click += (_, _) =>
            {
                if (loading || updatingWorkflow || selectedProject is not { } project || ProjectBusy(project.Id)) return;
                if (side == "Left") project.Settings.ScanPreparation.PrepareLeft = box.IsChecked == true;
                else project.Settings.ScanPreparation.PrepareRight = box.IsChecked == true;
                InvalidateManualPositions(project);
                Persist();
                LoadSelectedProject();
                RefreshArtifacts();
                RefreshPipelineStatus();
            };
            ears.Children.Add(box);
        }
        scanActions.Children.Add(ears);
        workflowPreparation.SizeChanged += (_, e) => scanActions.Orientation = e.NewSize.Width >= 326
            ? Orientation.Horizontal : Orientation.Vertical;
        workflowPreparation.Children.Add(scanActions);
        workflowPreparation.Children.Add(WorkflowText("Use an aligned scan, or align it here before preparing ears."));
        AddExpander(workflowPreparation, "Ear cropping & remeshing", [
            AddSettingPanel("Target edge length (mm)", "scan.target_edge", targetEdgeBox),
            AddSettingPanel("Left crop margin (mm)", "scan.left_margin", leftMarginBox),
            AddSettingPanel("Right crop margin (mm)", "scan.right_margin", rightMarginBox),
            AddSettingPanel("Inner crop limit (mm)", "scan.side_min", sideMinBox),
            AddSettingPanel("Outer crop limit (mm)", "scan.side_max", sideMaxBox), WorkflowText("Use an aligned scan in mm. A saved, current ear edit is used automatically.")]);
        prepare.Children.Add(WorkflowDivider());
        prepare.Children.Add(WorkflowGroupHeading("Ears"));
        foreach (var side in new[] { "left", "right" }) {
            var row = new StackPanel { Spacing = 6 };
            var status = WorkflowText("");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var inspect = WorkflowButton("Inspect", (_, _) => InspectWorkflowEar(side));
            var edit = WorkflowButton("Edit...", async (_, _) => await EditPreparedEarAsync(side));
            actions.Children.Add(inspect); actions.Children.Add(edit); row.Children.Add(WorkflowEarRow(side, status, actions));
            var original = WorkflowButton("Use original ear", (_, _) => { if (selectedProject is { } p && !ProjectBusy(p.Id)) {
                p.Settings.ScanPreparation.SetEarEdit(side, null);
                InvalidateManualPositions(p); Persist(); RefreshArtifacts(); RefreshPipelineStatus();
            }}); row.Children.Add(original); prepare.Children.Add(row);
            workflowEarRows.Add((side, row, status, inspect, edit, original));
        }
        var model = workflowPages[EarModelPage];
        foreach (var (value, title) in EarModelChoices)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            label.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
            label.Children.Add(InfoButton("ear_model." + value));
            workflowMethod.Items.Add(label);
        }
        AutomationProperties.SetName(workflowEarModelSwitch, "Parametric ear model");
        model.Children.Add(AddSettingPanel("Parametric ear model", "ear_model.enabled", workflowEarModelSwitch));
        model.Children.Add(workflowMethod);
        void SelectWorkflowEarModel(string method)
        {
            if (updatingWorkflow || loading || selectedProject is not { } p || ProjectBusy(p.Id)) return;
            p.Settings.SelectEarModel(method);
            InvalidateManualPositions(p); Persist(); LoadSelectedProject(); RefreshArtifacts(); RefreshPipelineStatus();
        }
        workflowEarModelSwitch.Toggled += (_, _) => SelectWorkflowEarModel(workflowEarModelSwitch.IsOn ? EarModelChoices[0].Value : "none");
        workflowMethod.SelectionChanged += (_, _) => { if (workflowMethod.SelectedIndex >= 0) SelectWorkflowEarModel(EarModelChoices[workflowMethod.SelectedIndex].Value); };
        workflowInference.Children.Add(AddSettingPanel("Model", "inference.model", modelPicker));
        model.Children.Add(workflowInference); model.Children.Add(workflowManual);
        foreach (var side in new[] { "left", "right" }) {
            var row = new StackPanel();
            var status = WorkflowText("");
            var fit = WorkflowButton("Fit…", async (_, _) => await TryOpenPPMFittingAsync(side));
            AutomationProperties.SetName(fit, $"Fit {side} ear");
            row.Children.Add(WorkflowEarRow(side, status, fit));
            workflowManual.Children.Add(row); workflowFitRows.Add((side, row, status, fit));
        }
        workflowManual.Children.Add(WorkflowText("Save a current fit for every included ear to continue."));
        model.Children.Add(WorkflowDivider());
        model.Children.Add(WorkflowGroupHeading("Ear canal"));
        model.Children.Add(CanalClosurePanel());
        var head = workflowPages[HeadPage];
        head.Children.Add(WorkflowGroupHeading("Head"));
        head.Children.Add(GeometryPanel());
        head.Children.Add(EarAttachmentPanel());
        var torsoPage = workflowPages[TorsoPage];
        torsoPage.Children.Add(WorkflowGroupHeading("Torso"));
        torsoPage.Children.Add(TorsoPanel());
        var simulation = workflowPages[SimulationPage];
        simulation.Children.Add(WorkflowGroupHeading("Microphones"));
        simulation.Children.Add(WorkflowText("Automatic positioning remains the default; adjust only when needed."));
        var microphoneActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        placeLeftButton.Content = "Adjust left…"; placeRightButton.Content = "Adjust right…";
        AutomationProperties.SetName(placeLeftButton, "Adjust left microphone");
        AutomationProperties.SetName(placeRightButton, "Adjust right microphone");
        microphoneActions.Children.Add(placeLeftButtonHost!); microphoneActions.Children.Add(placeRightButtonHost!);
        simulation.Children.Add(microphoneActions);
        AddSetting(simulation, "Microphone faces", "mesh2hrtf.microphone_faces", microphoneFacesBox);
        simulation.Children.Add(WorkflowGroupHeading("Frequencies"));
        simulation.Children.Add(PathSettingPanel("Evaluation grid", "mesh2hrtf.evaluation_grid", evaluationGridBox, BrowseEvaluationGridClicked, directory: true));
        AddSetting(simulation, "Min frequency", "mesh2hrtf.min_frequency", minFrequencyBox);
        minFrequencyBox.IsEnabled = false;
        minFrequencyBox.Description = "Fixed for HRIR export";
        AddSetting(simulation, "Max frequency", "mesh2hrtf.max_frequency", maxFrequencyBox);
        AddSetting(simulation, "Frequency steps", "mesh2hrtf.frequency_steps", frequencyStepsBox);
        foreach (var row in new[] { AddSettingPanel("Min edge length", "mesh_grading.min_edge_length", meshMinEdgeBox), AddSettingPanel("Max edge length", "mesh_grading.max_edge_length", meshMaxEdgeBox),
            AddSettingPanel("Max error", "mesh_grading.max_error", meshMaxErrorBox), AddSettingPanel("Gamma", "mesh_grading.gamma", meshGammaBox), AddSettingPanel("Gamma opposite", "mesh_grading.gamma_opposite", meshGammaOppositeBox) })
            workflowMeshGrading.Children.Add(row);
        AddExpander(simulation, "Mesh grading", [AddSettingPanel("Mesh grading", "mesh_grading.skip", meshGradingBox, "Grade mesh"), workflowMeshGrading]);
        var numcalc = workflowPages[CalculationPage];
        numCalcStatusText = WorkflowText(""); numcalc.Children.Add(numCalcStatusText);
        AddSetting(numcalc, "Parallel instances", "numcalc.parallel_instances", maxInstancesBox);
        AddSetting(numcalc, "CPU limit (%)", "numcalc.cpu_limit", maxCpuLoadBox);
        AddSetting(numcalc, "Adaptive FMM expansion length", "numcalc.adaptive_fmm", adaptiveFmmLengthBox);
        var results = workflowPages[ResultsPage];
        AddSetting(results, "Apply level offset", "postprocessing.normalize", normalizeHrtfsBox);
        workflowLevelOffset = AddSettingPanel("Level offset (dB)", "postprocessing.level_offset", levelOffsetBox); results.Children.Add(workflowLevelOffset);
        AddSetting(results, "Resample HRIRs", "postprocessing.resample_hrirs", resampleHrirsBox);
        workflowSamplingRate = AddSettingPanel("Sampling rate (Hz)", "postprocessing.sampling_rate", samplingRateBox); results.Children.Add(workflowSamplingRate);
        AddSetting(results, "Spatially upsample HRTFs", "postprocessing.spatial_upsampling", spatialUpsamplingBox);
        AddSetting(workflowSpatial, "Subdivision level (0–5)", "postprocessing.spatial_subdivisions", spatialSubdivisionsBox);
        AddSetting(workflowSpatial, "Normalize to frontal reference", "postprocessing.spatial_normalize", spatialNormalizeBox);
        results.Children.Add(workflowSpatial);
        results.Children.Add(PathSettingPanel("SOFA output folder", "postprocessing.output_folder", sofaFolderBox, async (_, _) => {
            var project = selectedProject;
            var path = await PickFolderAsync(EffectiveSofaPath());
            if (path != null && project == selectedProject && project != null && !ProjectBusy(project.Id))
            {
                sofaFolderBox.Text = path;
                await CommitSettingInputAsync(sofaFolderBox);
            }
        }, directory: true));
        results.Children.Add(WorkflowText("Use Viewing above the viewer to inspect generated meshes, plots and pressure fields."));
        var stages = Stage.GetValues();
        for (var index = 0; index < stages.Length; index++) {
            var stage = stages[index];
            var target = stage == Stage.ScanPreparation ? workflowPreparation
                : stage == Stage.Inference ? workflowInference : workflowPages[StagePages[index]];
            target.Children.Add(workflowReasons[index]);
        }
        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(14, 8, 14, 12) };
        runAllButton = WorkflowButton("Continue", (_, _) => PerformWorkflowAction());
        runAllButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        pipelineHintText = WorkflowText("");
        footer.Children.Add(workflowProgress);
        footer.Children.Add(pipelineHintText);
        var actionsRow = new Grid { ColumnSpacing = 6 };
        actionsRow.ColumnDefinitions.Add(new());
        actionsRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        actionsRow.Children.Add(runAllButton);
        var more = new Button { Content = "…", VerticalAlignment = VerticalAlignment.Stretch };
        AutomationProperties.SetName(more, "More workflow actions");
        ToolTipService.SetToolTip(more, "More workflow actions");
        var flyout = new MenuFlyout();
        var runAll = MenuItem("Run All", RunAllClicked);
        workflowRunAllItems.Add(runAll);
        flyout.Items.Add(runAll);
        workflowRerunItem = MenuItem("Rerun selected step", (_, _) => RunWorkflowStep(workflowStep));
        flyout.Items.Add(workflowRerunItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var reset = MenuItem("Reset Outputs…", ResetOutputsClicked);
        workflowResetItems.Add(reset);
        flyout.Items.Add(reset);
        flyout.Opening += (_, _) => RefreshWorkflowCommands();
        more.Flyout = flyout;
        Grid.SetColumn(more, 1);
        actionsRow.Children.Add(more);
        footer.Children.Add(actionsRow);
        var footerHost = new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = borderBrush, Child = footer };
        Grid.SetRow(footerHost, 3);
        outer.Children.Add(footerHost);
        settingsPaneBorder.Child = outer; RegisterSettingControls();
        SelectWorkflowStep(0); return settingsPaneBorder;
    }

    Border WorkflowDivider() => new() { Height = 1, Background = borderBrush, Margin = new Thickness(0, 4, 0, 4) };
    static TextBlock WorkflowGroupHeading(string text) => new()
    {
        Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 0)
    };

    Grid WorkflowEarRow(string side, TextBlock status, FrameworkElement actions)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new());
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var label = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = side == "left" ? "Left ear" : "Right ear", FontWeight = FontWeights.SemiBold });
        label.Children.Add(status);
        row.Children.Add(label);
        Grid.SetColumn(actions, 1);
        actions.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(actions);
        return row;
    }

    Stage[] WorkflowStepStages(ProjectRecord project, int step) => step switch
    {
        PreparationPage => [.. AutomaticStages(project).Where(stage => stage == Stage.ScanPreparation)],
        EarModelPage => [.. AutomaticStages(project).Where(stage => stage == Stage.Inference)],
        SimulationPage => [Stage.Preprocessing],
        CalculationPage => [Stage.Numcalc],
        ResultsPage => [Stage.Postprocessing],
        _ => []
    };

    void RunWorkflowStep(int step)
    {
        if (selectedProject is not { } project) return;
        var stages = WorkflowStepStages(project, step);
        if (stages.Length == 0 || queuedStages.ContainsKey(project.Id) || !StageCanRun(stages[0], project)) return;
        SelectWorkflowStep(step);
        if (!workflowPaneVisible) ToggleWorkflowPane();
        StartWorkflowSequence(project, stages);
    }

    void RefreshWorkflowCommands()
    {
        var project = selectedProject;
        var status = project == null ? null : CurrentStatus(project);
        var sequencePending = project != null && queuedStages.ContainsKey(project.Id);
        bool CanRunStep(int step) => !sequencePending && project != null && WorkflowStepStages(project, step).FirstOrDefault() is { } stage &&
            StageCanRun(stage, project);
        for (var step = 1; step < workflowRunItems.Length; step++)
            if (workflowRunItems[step] is { } item) item.IsEnabled = CanRunStep(step);
        if (workflowRerunItem != null) workflowRerunItem.IsEnabled = CanRunStep(workflowStep);
        var next = project == null ? null : AutomaticStages(project).FirstOrDefault(stage => status?.Done(stage) != true);
        foreach (var item in workflowRunAllItems) item.IsEnabled = !sequencePending && next != null && StageCanRun(next, project);
        foreach (var item in workflowResetItems) item.IsEnabled = !sequencePending && project != null && !ProjectBusy(project.Id);
        if (workflowStopItem != null) workflowStopItem.IsEnabled = project != null && (runs.ContainsKey(project.Id) || queuedStages.ContainsKey(project.Id));
    }

    void SyncPaneMenu()
    {
        if (projectsViewItem != null) projectsViewItem.IsChecked = !projectsCollapsed;
        if (workflowViewItem != null) workflowViewItem.IsChecked = workflowPaneVisible;
        if (logViewItem != null) logViewItem.IsChecked = !logCollapsed;
    }

    string? EffectiveSofaPath() => selectedProject is { } project ? CurrentStatus(project)?.OutputFolder : null;

    void SelectWorkflowStep(int step)
    {
        workflowStep = Math.Clamp(step, 0, WorkflowTitles.Length - 1);
        foreach (var (page, i) in workflowPages.Select((page, i) => (page, i))) page.Visibility = i == workflowStep ? Visibility.Visible : Visibility.Collapsed;
        if (workflowNavigation.SelectedIndex != workflowStep) workflowNavigation.SelectedIndex = workflowStep;
    }
    sealed record WorkflowAction(string Title, int Step, Stage? Stage = null, string? Fit = null, bool Enabled = true, string? EditEar = null);
    string? WorkflowInputIssue(ProjectRecord p)
    {
        if (string.IsNullOrWhiteSpace(p.SaveLocation)) return "Choose save location";
        if (p.Settings.ScanPreparation.Enabled && !File.Exists(p.Settings.ScanPreparation.ScanPath)) return "Choose full-head scan";
        if (!WorkflowSides(p).Any()) return p.Settings.ScanPreparation.Enabled ? "Select ears to prepare" : "Choose an ear mesh";
        if (!p.Settings.ScanPreparation.Enabled && WorkflowSides(p).Any(side => !File.Exists(side == "left" ? p.LeftEar : p.RightEar))) return "Locate missing ear mesh";
        return null;
    }
    WorkflowAction NextWorkflowAction()
    {
        if (selectedProject is not { } p) return new("Create or select a project", 0, Enabled: false);
        var status = CurrentStatus(p);
        if (runs.ContainsKey(p.Id) || queuedStages.ContainsKey(p.Id)) return new("Stop", workflowStep);
        if (placementSide != null) return new("Finish microphone placement", SimulationPage);
        if (scanAlignmentMode) return new("Save alignment", PreparationPage, Enabled: applyScanAlignmentButton.IsEnabled);
        if (WorkflowInputIssue(p) is string input) return new(input, string.IsNullOrWhiteSpace(p.SaveLocation) ? SetupPage : PreparationPage);
        if (p.Settings.ScanPreparation.Enabled && status?.Done(Stage.ScanPreparation) != true) return new("Run " + WorkflowStageTitle(Stage.ScanPreparation), PreparationPage, Stage.ScanPreparation);
        if (WorkflowSides(p).FirstOrDefault(side => p.Settings.ScanPreparation.EarEdit(side) != null && status?.EarEditCurrent(side) != true) is string outdatedSide)
            return new($"Edit {outdatedSide} ear", PreparationPage, EditEar: outdatedSide);
        if (CurrentEarModel(p) == null) return new("Choose a parametric ear model method", EarModelPage);
        if (p.Settings.ManualPPM.Enabled && WorkflowSides(p).FirstOrDefault(side => status?.FitCurrent(side) != true) is string missing) return new($"Fit {missing} ear", EarModelPage, Fit: missing);
        var next = AutomaticStages(p).FirstOrDefault(stage => status?.Done(stage) != true);
        if (next == null) return new("Open results", ResultsPage);
        return new("Run " + WorkflowStageTitle(next), StagePage(next), next);
    }
    void PerformWorkflowAction()
    {
        if (selectedProject is { } p && (runs.ContainsKey(p.Id) || queuedStages.ContainsKey(p.Id))) { StopProject(p); return; }
        var action = NextWorkflowAction(); SelectWorkflowStep(action.Step);
        if (!workflowPaneVisible) ToggleWorkflowPane();
        if (!action.Enabled) return;
        if (scanAlignmentMode) { _ = ApplyScanAlignmentAsync(); return; }
        if ((action.Step == SetupPage || action.Step == PreparationPage && action.Stage == null && selectedProject is { } pending && WorkflowInputIssue(pending) != null) && selectedProject is { } project) {
            if (string.IsNullOrWhiteSpace(project.SaveLocation)) BrowseSaveLocationClicked(this, new RoutedEventArgs());
            else if (project.Settings.ScanPreparation.Enabled && !File.Exists(project.Settings.ScanPreparation.ScanPath)) BrowseScanClicked(this, new RoutedEventArgs());
            else if (!project.Settings.ScanPreparation.Enabled) {
                if (!string.IsNullOrEmpty(project.RightEar) && !File.Exists(project.RightEar)) BrowseRightEarClicked(this, new RoutedEventArgs());
                else if (!string.IsNullOrEmpty(project.LeftEar) && !File.Exists(project.LeftEar)) BrowseLeftEarClicked(this, new RoutedEventArgs());
                else leftEarBox.Focus(FocusState.Programmatic);
            }
            return;
        }
        if (action.Step == ResultsPage && action.Stage == null && selectedProject is { } resultProject) {
            var folder = CurrentStatus(resultProject)?.OutputFolder;
            if (Directory.Exists(folder)) OpenExternal(folder);
            return;
        }
        if (action.Fit != null) _ = TryOpenPPMFittingAsync(action.Fit);
        else if (action.EditEar != null) _ = ObserveUiTaskAsync(EditPreparedEarAsync(action.EditEar), "Edit ear", selectedProject);
        else if (action.Stage is { } stage && selectedProject is { } target) StartWorkflowSequence(target, [stage]);
    }
    void RefreshWorkflow()
    {
        updatingWorkflow = true;
        try {
            var p = selectedProject; var scan = p?.Settings.ScanPreparation.Enabled == true; var busy = p == null || ProjectBusy(p.Id);
            var status = p == null ? null : CurrentStatus(p);
            var scanPrepared = !scan || status?.Done(Stage.ScanPreparation) == true;
            workflowSource.SelectedIndex = scan ? 0 : 1;
            var earModel = p == null ? null : CurrentEarModel(p);
            workflowEarModelSwitch.IsOn = p != null && earModel != "none";
            workflowMethod.Visibility = workflowEarModelSwitch.IsOn ? Visibility.Visible : Visibility.Collapsed;
            workflowMethod.SelectedIndex = Array.FindIndex(EarModelChoices, choice => choice.Value == earModel);
            workflowEarInputs.Visibility = scan ? Visibility.Collapsed : Visibility.Visible;
            workflowScanInputs.Visibility = workflowPreparation.Visibility = scan ? Visibility.Visible : Visibility.Collapsed;
            workflowInference.Visibility = earModel == "mesh2ppm" ? Visibility.Visible : Visibility.Collapsed;
            workflowManual.Visibility = earModel == "manual" ? Visibility.Visible : Visibility.Collapsed;
            workflowScroll.IsEnabled = !busy;
            workflowSource.IsEnabled = workflowEarModelSwitch.IsEnabled = workflowMethod.IsEnabled = !busy;
            var sides = p == null ? [] : WorkflowSides(p).ToArray();
            foreach (var row in workflowEarRows) {
                row.Row.Visibility = sides.Contains(row.Side) ? Visibility.Visible : Visibility.Collapsed;
                var ready = p != null && scanPrepared && status?.SourceEar(row.Side) != null;
                row.Inspect.IsEnabled = row.Edit.IsEnabled = ready && !busy;
                var saved = p != null && p.Settings.ScanPreparation.EarEdit(row.Side) != null;
                row.Original.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
                row.Status.Text = saved ? status?.EarEditCurrent(row.Side) == true ? "Saved edit in use" : "Saved edit outdated" : ready ? "Ready - editing optional" : "Prepare or choose an ear first";
                row.Edit.IsEnabled = !busy && p != null && scanPrepared;
            }
            foreach (var row in workflowFitRows) {
                row.Row.Visibility = sides.Contains(row.Side) ? Visibility.Visible : Visibility.Collapsed;
                row.Status.Text = status?.FitCurrent(row.Side) == true ? "Current fit saved" : "Current fit required";
                row.Fit.IsEnabled = !busy && status?.Fittable(row.Side) == true;
            }
            workflowStates[SetupPage].Text = p != null && !string.IsNullOrWhiteSpace(p.SaveLocation) ? "Complete" : "Needs input";
            for (var i = 0; i < 5; i++) {
                var stage = Stage.GetValues()[i];
                if (i >= 2) workflowStates[StagePages[i]].Text = p == null ? "Needs input" : stageStatus[i].Text;
                workflowReasons[i].Text = p == null ? "Select a project" : StageUnavailableReason(stage, p) ?? "";
                workflowReasons[i].Visibility = workflowReasons[i].Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            var inputReady = p != null && WorkflowInputIssue(p) == null;
            var prepared = inputReady && scanPrepared;
            workflowStates[PreparationPage].Text = !inputReady ? "Needs input" : scan ? stageStatus[0].Text : "Complete";
            workflowStates[EarModelPage].Text = !prepared ? "Awaiting preparation" : earModel switch {
                null => "Choose method",
                "manual" => sides.Length > 0 && sides.All(side => status?.FitCurrent(side) == true) ? "Complete" : "Needs fit",
                "mesh2ppm" => stageStatus[1].Text,
                _ => "Complete"
            };
            foreach (var (page, prefixes) in new[] { (HeadPage, new[] { "head.", "attachment." }), (TorsoPage, new[] { "torso.", "acoustic_torso." }) }) {
                if (!prepared || sides.Length == 0) { workflowStates[page].Text = "Awaiting preparation"; continue; }
                if (workflowStates[EarModelPage].Text is not ("Complete" or "Done")) { workflowStates[page].Text = "Waiting"; continue; }
                var invalid = status?.IssueIds.Any(id => prefixes.Any(prefix => id.StartsWith(prefix, StringComparison.Ordinal)) ||
                    page == HeadPage && id == "mesh2hrtf.ear_distance") == true;
                workflowStates[page].Text = invalid ? "Needs input" : "Complete";
            }
            for (var index = 0; index < workflowStates.Length; index++) {
                var label = workflowStates[index].Text;
                if (label == "Blocked") label = index == 0 ? "Needs input" : "Waiting";
                if (label == "Done") label = "Complete";
                if (index >= SimulationPage && label is "Waiting" or "Ready" && status?.PreprocessingNeedsRerun == true) label = "Needs rerun";
                var symbol = label switch { "Complete" => "\u2713", "Failed" or "Needs rerun" => "!", "Not needed" or "Optional" => "\u2013",
                    "Ready" => "\u25B7", "Running\u2026" => "\u25B6", _ => "\u25CB" };
                workflowStates[index].Text = $"{symbol}  {label}";
                workflowStates[index].Foreground = WorkflowStatusBrush(label);
                var item = (ListBoxItem)workflowNavigation.Items[index];
                var selected = new SolidColorBrush(Root.ActualTheme == ElementTheme.Dark ? ColorHelper.FromArgb(255, 43, 61, 80) : ColorHelper.FromArgb(255, 224, 238, 251));
                foreach (var key in new[] { "ListBoxItemBackgroundSelected", "ListBoxItemBackgroundSelectedPointerOver", "ListBoxItemBackgroundSelectedPressed" }) item.Resources[key] = selected;
                AutomationProperties.SetName((ListBoxItem)workflowNavigation.Items[index], $"{WorkflowTitles[index]}, {label}");
            }
            var next = NextWorkflowAction();
            var reason = next.Stage != null && p != null ? StageUnavailableReason(next.Stage, p) : null;
            var stoppable = p != null && (runs.ContainsKey(p.Id) || queuedStages.ContainsKey(p.Id));
            runAllButton.Content = reason == null ? next.Title : "Review " + WorkflowTitles[next.Step].ToLowerInvariant(); runAllButton.IsEnabled = next.Enabled && (!busy || stoppable || scanAlignmentMode);
            var retry = p != null && next.Stage != null && FailedStages(p.Id).Contains(next.Stage);
            if (retry && reason == null) runAllButton.Content = "Retry " + WorkflowStageTitle(next.Stage!);
            workflowCompact.Content = runAllButton.Content;
            StyleWorkflowRun(runAllButton, stoppable);
            StyleWorkflowRun(workflowCompact, stoppable);
            if (workflowLevelOffset != null) workflowLevelOffset.Visibility = normalizeHrtfsBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (workflowSamplingRate != null) workflowSamplingRate.Visibility = resampleHrirsBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            workflowSpatial.Visibility = spatialUpsamplingBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            workflowMeshGrading.Visibility = meshGradingBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            workflowCompact.Visibility = workflowPaneVisible ? Visibility.Collapsed : Visibility.Visible;
            workflowProgress.Visibility = p != null && runs.ContainsKey(p.Id) ? Visibility.Visible : Visibility.Collapsed;
            pipelineHintText.Text = reason ?? (p == null ? "Select a project" : next.Fit != null ? "Manual fit required" : next.Stage != null ? "Ready" : stoppable ? "Running" : "Next action");
            if (retry && reason == null) pipelineHintText.Text = next.Stage!.Title + " failed. Review its inputs before retrying.";
            pipelineHintText.Visibility = Visibility.Visible;
            refreshSofaPath?.Invoke();
            RefreshWorkflowCommands();
        } finally { updatingWorkflow = false; }
    }

    Brush WorkflowStatusBrush(string status)
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        if (status == "Complete") return new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 108, 203, 95) : ColorHelper.FromArgb(255, 15, 123, 15));
        if (status == "Failed") return new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 153, 164) : ColorHelper.FromArgb(255, 196, 43, 28));
        if (status is "Needs rerun" or "Stopped" or "Choose method" || status.StartsWith("Needs")) return new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 255, 179, 71) : ColorHelper.FromArgb(255, 157, 83, 0));
        if (status == "Ready" || status.StartsWith("Running")) return new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 96, 175, 255) : ColorHelper.FromArgb(255, 0, 95, 184));
        return mutedTextBrush;
    }

    static void StyleWorkflowRun(Button button, bool stop)
    {
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style)) button.Style = (Style)style;
        var colour = stop ? ColorHelper.FromArgb(255, 196, 43, 28) : ColorHelper.FromArgb(255, 0, 95, 184);
        var brush = new SolidColorBrush(colour);
        button.Background = brush; button.Foreground = new SolidColorBrush(Colors.White);
        foreach (var key in new[] { "AccentButtonBackground", "AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed" }) button.Resources[key] = brush;
        foreach (var key in new[] { "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed" }) button.Resources[key] = new SolidColorBrush(Colors.White);
    }
}
