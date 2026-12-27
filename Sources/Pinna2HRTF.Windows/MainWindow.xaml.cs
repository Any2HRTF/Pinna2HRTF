using HelixToolkit.Maths;
using HelixToolkit;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Text;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Windows.Foundation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Pinna2HRTF.Windows;

public partial class MainWindow : Window
{
    WindowChrome? windowChrome;
    SharedNavigation? meshNavigation;
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FreeLibrary(IntPtr hModule);
    const uint LoadLibrarySearchDllLoadDir = 0x00000100;
    const uint LoadLibrarySearchDefaultDirs = 0x00001000;
    const double MicrophoneMarkerRadiusMeshUnits = 0.5;
    readonly ObservableCollection<ProjectRecord> projects = [];
    readonly ObservableCollection<Artifact> artifacts = [];
    sealed record PipelineRun(OwnedProcess Owned, Stage Stage, PipelineLogCapture? Capture)
    {
        public GeneratedOutputManifest? Outputs { get; set; }
        public IDisposable? Reservation { get; init; }
        public bool StopRequested { get; set; }
    }
    readonly Dictionary<Guid, PipelineRun> runs = [];
    readonly Dictionary<Guid, Queue<Stage>> queuedStages = [];
    readonly Dictionary<Guid, HashSet<Stage>> failedStages = [];
    readonly Dictionary<string, GeneratedOutputManifest> outputStores = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Guid, HashSet<GeneratedOutputManifest.OutputStage>> knownOutputs = [];
    readonly ActivityCounter outputOperations = new();
    readonly ProjectOperations projectOperations = new();
    bool ProjectBusy(Guid id) => runs.ContainsKey(id) || outputOperations.Contains(id) || projectOperations.Contains(id) || OwnedProcess.HasProjectActivity(id) || scanAlignmentMode && alignmentSessionProject == id;
    readonly ActivityCounter outputScans = new();
    readonly Dictionary<Guid, DateTime> lastOutputScan = [];
    readonly Dictionary<Guid, string> projectLogs = [];
    readonly Dictionary<Guid, string> technicalLogPaths = [];
    readonly Dictionary<Guid, Dictionary<string, int>> projectLogKeyIndices = [];
    readonly HashSet<Guid> projectsBeingRemoved = [];
    readonly HashSet<Guid> resetPromptsPending = [];
    bool savingMicrophonePosition;
    readonly Dictionary<Guid, ProjectRowUi> projectRows = [];
    readonly Dictionary<Guid, ProjectViewerState> viewerStates = [];
    readonly Dictionary<string, SettingHelpEntry> settingHelp = [];
    readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer statusTimer;
    readonly Dictionary<string, Control> settingControls = [];
    readonly Dictionary<string, TextSetting> textSettings = [];
    Dictionary<string, FlagSetting> flagSettings = [];
    bool workspaceReady;
    readonly List<Element3D> sceneLights = [];
    readonly List<MeshGeometryModel3D> meshVisuals = [];
    ProjectRegistry registry = new();
    EnvironmentConfig currentEnvironment = new();
    EnvironmentConfig environment => operationTools.Value?.Environment ?? currentEnvironment;
    ProjectRecord? selectedProject;
    MeshGeometryModel3D? meshVisual;
    MeshGeometryModel3D? microphoneVisual;
    MeshData? currentMesh;
    string? selectedArtifactPath;
    string? selectedArtifactSide;
    string packageRoot = "";
    string appData = "";
    string registryPath = "";
    string viewerStatePath = "";
    string uiStatePath = "";
    double projectsExpandedWidth = 280;
    double liveLogExpandedHeight = 170;
    double settingsExpandedWidth = 390;
    readonly SolidColorBrush appBackgroundBrush = new();
    readonly SolidColorBrush surfaceBrush = new();
    readonly SolidColorBrush secondarySurfaceBrush = new();
    readonly SolidColorBrush inputBackgroundBrush = new();
    readonly SolidColorBrush borderBrush = new();
    readonly SolidColorBrush primaryTextBrush = new();
    readonly SolidColorBrush mutedTextBrush = new();
    readonly SolidColorBrush viewerBackgroundBrush = new();
    readonly SolidColorBrush viewerHintBackgroundBrush = new();
    readonly SolidColorBrush viewerHintTextBrush = new();
    bool loading;
    bool registryNeedsPersist;
    bool refreshingArtifacts;
    bool rotatingMesh;
    bool pointerMoved;
    Point lastPointer;
    uint activeMeshPointerId = uint.MaxValue;
    string? placementSide;
    Guid? placementProjectId;
    string? placementMeshPath;
    string? placementMeshIdentity;
    CancellationTokenSource? placementCancellation;
    bool calculatingAutomaticPosition;
    ManualMicrophonePosition? pendingMicrophonePosition;
    bool closingConfirmed;
    bool shutdownCleanupDone;
    bool scanAlignmentMode;
    readonly List<System.Numerics.Vector3> scanAlignmentLandmarks = [];
    readonly List<MeshGeometryModel3D> scanAlignmentMarkerVisuals = [];
    Grid? contentGrid;
    ColumnDefinition? projectsColumn;
    ColumnDefinition? settingsColumn;
    ListView projectList = new();
    ComboBox artifactPicker = new();
    TextBlock selectedArtifactText = new();
    Image imagePreview = new();
    TextBlock viewerPlaceholder = new();
    Border previewLoading = new();
    readonly ProgressRing previewLoadingRing = new() { Width = 20, Height = 20 };
    readonly TextBlock previewLoadingText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    Border viewerInteractionHint = new();
    Border resetViewButtonHost = new();
    Viewport3DX meshViewport = new();
    Border meshViewerBackground = new();
    CursorGrid? meshViewportHost;
    Border? projectsPaneBorder;
    Border? previewPanelBorder;
    Border? logPanelBorder;
    Button? technicalLogButton;
    Border? settingsPaneBorder;
    TextBlock? projectsHeaderText;
    FrameworkElement? projectsBody;
    StackPanel? projectsActions;
    Grid? projectsHeader;
    Button? projectsToggle;
    ColumnDefinition? projectsSplitterColumn;
    FrameworkElement? projectsSplitter;
    Button? logToggle;
    StackPanel? logHeaderActions;
    Border? logContentHost;
    RowDefinition? centerLogRow;
    RowDefinition? logSplitterRow;
    FrameworkElement? logSplitter;
    bool projectsCollapsed;
    bool logCollapsed;

    ScrollViewer? logScrollViewer;
    bool logFollowTail = true;
    bool logProgrammaticScroll;
    bool logTailScrollPending;
    bool logTailUserInteraction;
    const double LogHeaderHeight = 48;
    const double CollapsedLogHeaderHeight = LogHeaderHeight + 2 + 2 + 3;
    bool viewportReady;
    CancellationTokenSource? meshLoadCancellation;
    int meshLoadGeneration;
    enum MeshPointerMode { None, Rotate, Pan }
    MeshPointerMode meshPointerMode;
    TextBox logText = new();
    TextBlock numCalcStatusText = new();
    TextBlock pipelineHintText = new();
    TextBlock placementCoordinates = new();
    StackPanel placementPanel = new();
    Border placementBorder = new();
    Border scanAlignmentBorder = new();
    TextBlock scanAlignmentStatus = new();
    Button placeLeftButton = new();
    Button placeRightButton = new();
    Border placeLeftButtonHost = new();
    Border placeRightButtonHost = new();
    Button automaticPositionButton = new();
    Button donePositionButton = new();
    Button cancelPositionButton = new();
    Button runAllButton = new();
    readonly TextBox projectNameBox = new();
    readonly TextBlock createdWithText = new() { IsTextSelectionEnabled = true };
    readonly TextBox leftEarBox = new();
    readonly TextBox rightEarBox = new();
    readonly TextBox scanPathBox = new();
    readonly TextBox saveLocationBox = new();
    readonly TextBox evaluationGridBox = new();
    readonly TextBox maxFrequencyBox = new();
    readonly TextBox frequencyStepsBox = new();
    readonly TextBox samplingRateBox = new();
    readonly TextBox microphoneFacesBox = new();
    readonly TextBox meshMinEdgeBox = new();
    readonly TextBox meshMaxEdgeBox = new();
    readonly TextBox meshMaxErrorBox = new();
    readonly TextBox meshGammaBox = new();
    readonly TextBox meshGammaOppositeBox = new();
    readonly TextBox maxInstancesBox = new();
    readonly TextBox maxCpuLoadBox = new();
    readonly TextBox levelOffsetBox = new();
    readonly CheckBox usePredictionsBox = new();
    readonly CheckBox scanPreparationEnabledBox = new();
    readonly CheckBox prepareLeftEarBox = new() { IsChecked = true };
    readonly CheckBox prepareRightEarBox = new() { IsChecked = true };
    readonly ToggleSwitch wholeHeadBox = new();
    readonly ToggleSwitch closeHolesBox = new() { IsOn = true };
    readonly Button alignScanButton = new() { Content = "Align head scan…" };
    readonly Button applyScanAlignmentButton = new() { Content = "Save alignment", IsEnabled = false };
    readonly ToggleSwitch automaticInstancesBox = new();
    readonly ToggleSwitch keepComputerAwakeBox = new();
    readonly ToggleSwitch adaptiveFmmLengthBox = new();
    readonly ToggleSwitch normalizeHrtfsBox = new();
    readonly ToggleSwitch resampleHrirsBox = new();
    readonly ComboBox modelPicker = new();
    readonly TextBlock[] stageStatus = [new(), new(), new(), new(), new()];

    public MainWindow()
    {
        FileFingerprints.UiThread = Environment.CurrentManagedThreadId;
        FileFingerprints.Ready = () => DispatcherQueue.TryEnqueue(() => { if (!shutdownCleanupDone) RefreshPipelineStatus(); });
        InitializeComponent();
        Root.KeyDown += (_, args) =>
        {
            if (appSettingsPage != null || args.Key != VirtualKey.Escape) return;
            if (placementSide != null) EndPlacement();
            else if (scanAlignmentMode) _ = ConfirmCancelAlignmentAsync();
            else if (workflowStopItem?.IsEnabled == true) StopClicked(this, new RoutedEventArgs());
            else return;
            args.Handled = true;
        };
        AddEditorSaveShortcut(Root, () => pendingAlignment != null && applyScanAlignmentButton.IsEnabled
            ? ApplyScanAlignmentAsync() : Task.CompletedTask, () => appSettingsPage == null && scanAlignmentMode);
        foreach (var (shortcut, action) in new (string, RoutedEventHandler)[]
        {
            ("Ctrl+,", (_, _) => ShowAppSettings()),
            ("F1", OpenDocumentationClicked),
            ("Ctrl+R", RunNextClicked),
            ("Ctrl+Shift+R", RunAllClicked)
        })
        {
            var accelerator = TryCreateKeyboardAccelerator(shortcut)!;
            accelerator.Invoked += (_, args) =>
            {
                if (workspaceReady && (appSettingsPage == null || shortcut == "F1")) action(this, new RoutedEventArgs());
                args.Handled = true;
            };
            Root.KeyboardAccelerators.Add(accelerator);
        }
        Root.Loaded += WindowLoaded;
        Root.ActualThemeChanged += (_, _) => UpdateViewerAppearance();
        statusTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        statusTimer.Interval = TimeSpan.FromSeconds(2);
        statusTimer.Tick += (_, _) => RefreshLocalProgress();
        Activated += (_, args) =>
        {
            if (!workspaceReady || args.WindowActivationState == WindowActivationState.Deactivated) return;
            RefreshSelectedResults();
            CheckForUpdatesIfDue();
        };
        ExtendsContentIntoTitleBar = true;
        Activated += (_, _) => { UpdateViewerAppearance(); refreshAppSettingsStatus?.Invoke(); };
        var hwnd = WindowNative.GetWindowHandle(this);
        var id = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(id);
        appWindow.Title = "Pinna2HRTF 2.1.0";
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "app_icon.ico");
            if (!File.Exists(icon)) icon = Path.Combine(AppContext.BaseDirectory, "Resources", "app_icon.ico");
            if (File.Exists(icon)) appWindow.SetIcon(icon);
        }
        catch { }
        appWindow.Closing += AppWindowClosing;

    }

    async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        projectsExpandedWidth = 240; settingsExpandedWidth = 360;
        var loading = new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Root.Children.Add(loading);
        packageRoot = FindPackageRoot();
        appData = Environment.GetEnvironmentVariable("PINNA2HRTF_APP_DATA") is string overrideData && Path.IsPathFullyQualified(overrideData) ? overrideData : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), App.AppDataFolder);
        registryPath = Path.Combine(appData, "projects.json");
        viewerStatePath = Path.Combine(appData, "viewer-state.json");
        uiStatePath = Path.Combine(appData, "ui-state.json");
        EnsureStateDirectory(appData);
        WriteRuntimeInfo();
        EnsureStateDirectory(Path.Combine(appData, "Cache", "matplotlib"));
        EnsureStateDirectory(Path.Combine(appData, "Cache", "python"));
        EnsureStateDirectory(Path.Combine(appData, "Blender", "config"));
        EnsureStateDirectory(Path.Combine(appData, "Blender", "scripts"));
        EnsureStateDirectory(Path.Combine(appData, "Blender", "datafiles"));
        try
        {
            await SettingsCatalog.InitializeAsync(action => RequestPythonAsync("project", new { action }));
        }
        catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
        {
            if (shutdownCleanupDone) return;
            loading.IsActive = false;
            await ShowDialogAsync(new ContentDialog {
                Title = "Unable to load CLI settings", Content = error.Message,
                CloseButtonText = "Close", XamlRoot = Root.XamlRoot
            });
            Close();
            return;
        }
        if (shutdownCleanupDone) return;
        appPreferences = new AppPreferences();
        foreach (var pair in CreateTextSettings()) textSettings.Add(pair.Key, pair.Value);
        flagSettings = CreateFlagSettings();
        AddScanAndExportTextSettings(textSettings);
        AddHeadShapeTextSettings(textSettings);
        AddAttachmentTextSettings(textSettings);
        AddAcousticTextSettings(textSettings);
        BuildInterface();
        loading.IsHitTestVisible = false;
        Grid.SetRow(loading, 1);
        Root.Children.Add(loading);
        LoadSettingHelp();
        await LoadAppPreferencesAsync();
        AxesPreferenceChanged?.Invoke();
        LoadRegistry();
        registryNeedsPersist = await UseBundledModelsAsync();
        if (shutdownCleanupDone) return;
        loading.IsActive = false;
        Root.Children.Remove(loading);
        LoadProjectLogs();
        if (preferencesLoadError != null) AppendLog(preferencesLoadError);
        InitializeNotifications();
        LoadViewerStates();
        LoadUiState();
        SetProjectsCollapsed(projectsCollapsed, false);
        SetLogCollapsed(logCollapsed, false);
        if (settingsColumn != null) settingsColumn.Width = new GridLength(Math.Clamp(settingsExpandedWidth, 320, 560));
        ApplyAppEnvironment();
        foreach (var project in projects)
        {
            if (int.TryParse(project.Settings.Preprocessing.FrequencyStepCount, out var steps))
                project.Settings.Preprocessing.FrequencyStepCount = Math.Max(steps, 2).ToString(CultureInfo.InvariantCulture);
            InvalidateManualPositions(project);
        }
        if (registryNeedsPersist)
        {
            Persist();
            registryNeedsPersist = false;
        }
        RefreshModelOptions();
        RefreshProjectList();
        if (selectedProject != null && projectRows.TryGetValue(selectedProject.Id, out var selectedRow))
            projectList.SelectedItem = selectedRow.Root;
        LoadSelectedProject();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => RefreshArtifacts());
        UpdateViewerAppearance();
        RefreshPipelineStatus();
        if (initialProject != null) _ = ObserveUiTaskAsync(InitializeInitialProjectAsync(initialProject), "New project defaults", initialProject);
        workspaceReady = true;
        CheckForUpdatesIfDue();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            if (appSettingsPage == null) projectList.Focus(FocusState.Programmatic);
        });
    }

    void BuildInterface()
    {
        Root.Children.Clear();
        Root.RowDefinitions.Clear();
        Root.ColumnDefinitions.Clear();
        Root.UseLayoutRounding = true;
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        Root.Children.Add(titleBar);

        contentGrid = new Grid { Background = appBackgroundBrush };
        projectsColumn = new ColumnDefinition
        {
            Width = new GridLength(projectsExpandedWidth), MinWidth = 200, MaxWidth = 550
        };
        contentGrid.ColumnDefinitions.Add(projectsColumn);
        projectsSplitterColumn = new ColumnDefinition { Width = new GridLength(12) };
        contentGrid.ColumnDefinitions.Add(projectsSplitterColumn);
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 420 });
        contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12), MinWidth = 12, MaxWidth = 12 });
        settingsColumn = new ColumnDefinition { Width = new GridLength(settingsExpandedWidth), MinWidth = 300, MaxWidth = 600 };
        contentGrid.ColumnDefinitions.Add(settingsColumn);
        contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(contentGrid, 1);
        Root.Children.Add(contentGrid);
        var projectsPane = BuildProjectsPane();
        Grid.SetColumn(projectsPane, 0);
        contentGrid.Children.Add(projectsPane);
        projectsSplitter = BuildSplitter(true, ProjectSplitterDragged);
        Grid.SetColumn(projectsSplitter, 1);
        contentGrid.Children.Add(projectsSplitter);
        var center = BuildCenterPane();
        Grid.SetColumn(center, 2);
        contentGrid.Children.Add(center);
        var settingsSplitter = BuildSplitter(true, SettingsSplitterDragged);
        workflowPaneSplitter = settingsSplitter;
        Grid.SetColumn(settingsSplitter, 3);
        contentGrid.Children.Add(settingsSplitter);
        var settings = BuildSettingsPane();
        Grid.SetColumn(settings, 4);
        contentGrid.Children.Add(settings);
        SetProjectsCollapsed(projectsCollapsed, false);
        BuildWorkspaceChrome();
    }

    Grid BuildSplitter(bool vertical, DragDeltaEventHandler handler)
    {
        var host = new CursorGrid(vertical ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth)
        {
            Background = new SolidColorBrush(Colors.Transparent),
            IsHitTestVisible = true
        };

        if (vertical)
        {
            host.VerticalAlignment = VerticalAlignment.Stretch;
        }
        else
        {
            host.HorizontalAlignment = HorizontalAlignment.Stretch;
        }

        var line = new Border
        {
            Width = vertical ? 1 : double.NaN,
            Height = vertical ? double.NaN : 1,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = borderBrush,
            IsHitTestVisible = false
        };

        var thumb = new Thumb
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = new SolidColorBrush(Colors.Transparent),
            IsHitTestVisible = true
        };

        thumb.DragDelta += handler;
        thumb.DragCompleted += (_, _) => SaveUiState();
        host.Children.Add(line);
        host.Children.Add(thumb);

        return host;
    }

    Grid BuildTitleBar()
    {
        var titleBar = new Grid { Height = 54, Background = new SolidColorBrush(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var logo = new Image { Width = 20, Height = 20, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var titleIcon = Path.Combine(AppContext.BaseDirectory, "app_icon.png");
        if (File.Exists(titleIcon)) logo.Source = new BitmapImage(new Uri(titleIcon));
        titleBar.Children.Add(logo);
        var menu = BuildMenu();
        menu.Height = 36;
        menu.VerticalAlignment = VerticalAlignment.Stretch;
        menu.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(menu, 1);
        titleBar.Children.Add(menu);
        windowChrome?.Dispose(); windowChrome = new WindowChrome(this, Root, titleBar, titleBar);
        return titleBar;
    }

    void ProjectSplitterDragged(object sender, DragDeltaEventArgs e)
    {
        if (projectsCollapsed || projectsColumn == null) return;
        projectsExpandedWidth = Math.Clamp(projectsExpandedWidth + e.HorizontalChange, 180, 320);
        projectsColumn.Width = new GridLength(projectsExpandedWidth);
    }

    void SettingsSplitterDragged(object sender, DragDeltaEventArgs e)
    {
        if (settingsColumn == null) return;
        settingsExpandedWidth = Math.Clamp(settingsExpandedWidth - e.HorizontalChange, 320, 560);
        settingsColumn.Width = new GridLength(settingsExpandedWidth);
    }

    void SetProjectsCollapsed(bool collapsed, bool persist)
    {
        if (projectSidebarReady) { SetProjectSidebar(collapsed); if (persist) SaveUiState(); return; }
        projectsCollapsed = collapsed;
        SyncPaneMenu();
        if (projectsHeader != null) projectsHeader.ColumnSpacing = collapsed ? 0 : 8;
        if (projectsToggle != null)
        {
            projectsToggle.Content = new FontIcon { Glyph = collapsed ? "\uE76C" : "\uE76B", FontSize = 12 };
            var label = collapsed ? "Expand Projects" : "Collapse Projects";
            ToolTipService.SetToolTip(projectsToggle, label);
            AutomationProperties.SetName(projectsToggle, label);
        }
        if (projectsHeaderText != null) projectsHeaderText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (projectsActions != null)
        {
            projectsActions.Orientation = collapsed ? Orientation.Vertical : Orientation.Horizontal;
            projectsActions.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            projectsActions.Margin = collapsed ? new Thickness(0, 0, 0, 10) : new Thickness(0);
            Grid.SetRow(projectsActions, collapsed ? 1 : 0);
            Grid.SetColumn(projectsActions, collapsed ? 0 : 1);
            Grid.SetColumnSpan(projectsActions, collapsed ? 3 : 1);
        }
        if (projectsBody != null) projectsBody.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (projectsColumn != null)
        {
            projectsColumn.MinWidth = collapsed ? 0 : 280;
            projectsColumn.Width = new GridLength(collapsed ? 49 : Math.Clamp(projectsExpandedWidth, 280, 520));
        }
        if (projectsSplitterColumn != null) projectsSplitterColumn.Width = new GridLength(collapsed ? 0 : 12);
        if (projectsSplitter != null) projectsSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (persist) SaveUiState();
    }

    MenuBar BuildMenu()
    {
        var bar = new MenuBar { Background = new SolidColorBrush(Colors.Transparent) };
        var project = new MenuBarItem { Title = "Project", VerticalAlignment = VerticalAlignment.Center };
        project.Items.Add(MenuItem("New Project", CreateProjectClicked, "Ctrl+N"));
        project.Items.Add(MenuItem("Import Project", ImportProjectClicked, "Ctrl+O"));
        project.Items.Add(MenuItem("Duplicate Project", DuplicateProjectClicked, "Ctrl+D"));
        project.Items.Add(new MenuFlyoutSeparator());
        project.Items.Add(MenuItem("Delete Project", RemoveProjectClicked, "Delete"));
        var workflow = new MenuBarItem { Title = "Workflow", VerticalAlignment = VerticalAlignment.Center };
        var runAll = MenuItem("Run All", RunAllClicked);
        runAll.KeyboardAcceleratorTextOverride = "Ctrl+Shift+R";
        workflowRunAllItems.Add(runAll);
        workflow.Items.Add(runAll);
        var runNext = MenuItem("Run Next", RunNextClicked);
        runNext.KeyboardAcceleratorTextOverride = "Ctrl+R";
        workflow.Items.Add(runNext);
        var run = new MenuFlyoutSubItem { Text = "Run", VerticalAlignment = VerticalAlignment.Center };
        for (var step = 1; step < WorkflowTitles.Length; step++)
        {
            if (step == HeadPage || step == TorsoPage) continue;
            var target = step;
            var item = MenuItem(WorkflowTitles[step], (_, _) => RunWorkflowStep(target));
            workflowRunItems[step] = item;
            run.Items.Add(item);
        }
        workflow.Items.Add(run);
        workflow.Items.Add(new MenuFlyoutSeparator());
        workflowStopItem = MenuItem("Stop", StopClicked);
        workflowStopItem.KeyboardAcceleratorTextOverride = "Esc";
        workflow.Items.Add(workflowStopItem);
        var reset = MenuItem("Reset Outputs…", ResetOutputsClicked);
        workflowResetItems.Add(reset);
        workflow.Items.Add(reset);
        var help = new MenuBarItem { Title = "Help", VerticalAlignment = VerticalAlignment.Center };
        help.Items.Add(MenuItem("Online Documentation", OpenDocumentationClicked, "F1"));
        help.Items.Add(new MenuFlyoutSeparator());
        help.Items.Add(MenuItem("App settings…", (_, _) => ShowAppSettings(), "Ctrl+,"));
        help.Items.Add(new MenuFlyoutSeparator());
        help.Items.Add(MenuItem("Check for updates…", async (_, _) => await ObserveUiTaskAsync(CheckForUpdatesAsync(true), "Update check")));
        help.Items.Add(MenuItem("About Pinna2HRTF", ShowAboutClicked));
        bar.Items.Add(project);
        bar.Items.Add(workflow);
        var view = new MenuBarItem { Title = "View" };
        projectsViewItem = new ToggleMenuFlyoutItem { Text = "Show Projects pane" };
        projectsViewItem.Click += (_, _) => SetProjectsCollapsed(!projectsViewItem.IsChecked, true);
        workflowViewItem = new ToggleMenuFlyoutItem { Text = "Show Workflow pane" };
        workflowViewItem.Click += (_, _) => { if (workflowViewItem.IsChecked != workflowPaneVisible) ToggleWorkflowPane(); };
        logViewItem = new ToggleMenuFlyoutItem { Text = "Show Live Log pane" };
        logViewItem.Click += (_, _) => SetLogCollapsed(!logViewItem.IsChecked, true);
        view.Items.Add(projectsViewItem);
        view.Items.Add(workflowViewItem);
        view.Items.Add(logViewItem);
        SyncPaneMenu();
        bar.Items.Add(view);
        bar.Items.Add(help);
        return bar;
    }

    MenuFlyoutItem MenuItem(string text, RoutedEventHandler handler, string? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = shortcut ?? "" };
        item.Click += handler;
        if (shortcut is not null && TryCreateKeyboardAccelerator(shortcut) is { } accelerator)
            item.KeyboardAccelerators.Add(accelerator);
        return item;
    }

    static KeyboardAccelerator? TryCreateKeyboardAccelerator(string shortcut)
    {
        var parts = shortcut.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var key = parts[^1].ToUpperInvariant() switch
        {
            "N" => VirtualKey.N,
            "O" => VirtualKey.O,
            "D" => VirtualKey.D,
            "R" => VirtualKey.R,
            "," => (VirtualKey)188,
            "DELETE" => VirtualKey.Delete,
            "F1" => VirtualKey.F1,
            "ESC" or "ESCAPE" => VirtualKey.Escape,
            _ => VirtualKey.None
        };
        if (key == VirtualKey.None) return null;
        var modifiers = VirtualKeyModifiers.None;
        foreach (var modifier in parts.Take(parts.Length - 1))
        {
            if (modifier.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || modifier.Equals("Control", StringComparison.OrdinalIgnoreCase)) modifiers |= VirtualKeyModifiers.Control;
            else if (modifier.Equals("Shift", StringComparison.OrdinalIgnoreCase)) modifiers |= VirtualKeyModifiers.Shift;
            else if (modifier.Equals("Alt", StringComparison.OrdinalIgnoreCase)) modifiers |= VirtualKeyModifiers.Menu;
        }
        return new KeyboardAccelerator { Key = key, Modifiers = modifiers };
    }

    Border BuildProjectsPane()
    {
        projectsPaneBorder = new Border { CornerRadius = new CornerRadius(8), Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(0, 0, 1, 0) };
        var pane = projectsPaneBorder;
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { Margin = new Thickness(10, 0, 10, 0), ColumnSpacing = 8 };
        header.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        projectsHeader = header;
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        projectsHeaderText = new TextBlock { Text = "Projects", FontSize = 18, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Foreground = primaryTextBrush };
        header.Children.Add(projectsHeaderText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        projectsActions = buttons;
        buttons.Children.Add(ProjectButton("\uE710", "New project", CreateProjectClicked));
        buttons.Children.Add(ProjectButton("\uE8B7", "New project folder", CreateProjectFolderClicked));
        buttons.Children.Add(ProjectButton("\uE896", "Import project", ImportProjectClicked));
        buttons.Children.Add(ProjectButton("\uE8C8", "Duplicate selected project", DuplicateProjectClicked));
        buttons.Children.Add(ProjectButton("\uE74D", "Delete selected project", RemoveProjectClicked));
        Grid.SetColumn(buttons, 1);
        header.Children.Add(buttons);
        projectsToggle = new Button { Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        projectsToggle.Click += (_, _) => SetProjectsCollapsed(!projectsCollapsed, true);
        Grid.SetColumn(projectsToggle, 2);
        header.Children.Add(projectsToggle);
        grid.Children.Add(header);
        projectList.SelectionChanged += ProjectSelectionChanged;
        projectList.KeyDown += RenameFocusedFolder;
        projectList.Background = new SolidColorBrush(Colors.Transparent);
        projectList.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        projectList.BorderThickness = new Thickness(0);
        projectList.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        projectList.VerticalContentAlignment = VerticalAlignment.Stretch;
        projectList.Margin = new Thickness(10, 0, 10, 10);
        Grid.SetRow(projectList, 1);
        grid.Children.Add(projectList);
        projectsBody = projectList;
        pane.Child = grid;
        return pane;
    }

    Button ProjectButton(string glyph, string tip, RoutedEventHandler handler)
    {
        var fontIcon = new FontIcon { FontFamily = new FontFamily("Segoe MDL2 Assets"), Glyph = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button { Content = fontIcon, Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0) };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += handler;
        return button;
    }

    Grid BuildCenterPane()
    {
        var grid = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        logSplitterRow = new RowDefinition { Height = new GridLength(12) };
        grid.RowDefinitions.Add(logSplitterRow);
        centerLogRow = new RowDefinition { Height = new GridLength(Math.Clamp(liveLogExpandedHeight, 100, 600)) };
        grid.RowDefinitions.Add(centerLogRow);
        previewPanelBorder = new Border { CornerRadius = new CornerRadius(8), BorderBrush = borderBrush, BorderThickness = new Thickness(1, 0, 1, 1), Background = surfaceBrush };
        var preview = previewPanelBorder;
        var previewGrid = new Grid();
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(57) });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new Grid { Margin = new Thickness(12, 7, 12, 7) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titlePanel = new StackPanel();
        titlePanel.Children.Add(new TextBlock { Text = "Viewing", FontSize = 18, FontWeight = FontWeights.SemiBold });
        selectedArtifactText = new TextBlock { Text = "Select a file to preview", FontSize = 12, Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 105, 113, 125)), TextTrimming = TextTrimming.CharacterEllipsis };
        titlePanel.Children.Add(selectedArtifactText);
        header.Children.Add(titlePanel);
        var pickerPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        placeLeftButton = new Button { Content = "Place Left Mic", MinWidth = 108, MinHeight = 30 };
        placeRightButton = new Button { Content = "Place Right Mic", MinWidth = 112, MinHeight = 30 };
        placeLeftButtonHost = MicButtonHost(placeLeftButton);
        placeRightButtonHost = MicButtonHost(placeRightButton);
        placeLeftButton.Click += (_, _) => BeginPlacement("left");
        placeRightButton.Click += (_, _) => BeginPlacement("right");



        AutomationProperties.SetName(artifactPicker, "Viewing");
        artifactPicker.Width = 230;
        artifactPicker.MinHeight = 30;
        artifactPicker.ItemsSource = artifacts;
        artifactPicker.DisplayMemberPath = "Title";
        artifactPicker.SelectionChanged += ArtifactSelectionChanged;
        pickerPanel.Children.Add(artifactPicker);
        Grid.SetColumn(pickerPanel, 1);
        header.Children.Add(pickerPanel);
        previewGrid.Children.Add(header);
        pressureToolbar = new Border { Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 6, 12, 8), Visibility = Visibility.Collapsed };
        Grid.SetRow(pressureToolbar, 1);
        previewGrid.Children.Add(pressureToolbar);
        meshViewerBackground = new Border { Background = viewerBackgroundBrush };
        Grid.SetRow(meshViewerBackground, 2);
        var viewerGrid = new Grid();
        meshViewport = new Viewport3DX
        {
            IsRotationEnabled = true,
            IsPanEnabled = true,
            IsMoveEnabled = false,
            IsZoomEnabled = true,
            UseDefaultGestures = true,
            InputController = new MeshInputController(),
            EnableMouseButtonHitTest = true,
            ShowCoordinateSystem = false,
            ShowViewCube = false,
            ModelUpDirection = new System.Numerics.Vector3(0, 0, 1),
            BackgroundColor = ColorHelper.FromArgb(255, 237, 243, 242),
            EffectsManager = new DefaultEffectsManager()
        };
        meshViewport.Loaded += (_, _) =>
        {
            viewportReady = true;
            EnsureSceneLighting();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RefreshArtifacts);
        };
        meshNavigation?.Dispose(); meshNavigation = new SharedNavigation(meshViewport, ResetMeshPointerState, SaveMeshCamera);
        meshViewport.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(MeshViewportPointerPressed), true);
        meshViewport.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(MeshViewportPointerMoved), true);
        meshViewport.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(MeshViewportPointerReleased), true);
        meshViewport.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(MeshViewportPointerCanceled), true);
        meshViewport.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(MeshViewportPointerCaptureLost), true);
        meshViewport.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(MeshViewportPointerWheelChanged), true);
        meshViewportHost = new CursorGrid(InputSystemCursorShape.Arrow);
        meshViewportHost.Children.Add(meshViewport);
        viewerGrid.Children.Add(meshViewportHost);
        pressureInfo = new Border { Background = viewerHintBackgroundBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, MaxWidth = 340,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        viewerGrid.Children.Add(pressureInfo);
        imagePreview = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(18), Visibility = Visibility.Collapsed };
        viewerGrid.Children.Add(imagePreview);
        viewerPlaceholder = new TextBlock { Text = "No preview selected", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 18, Foreground = mutedTextBrush };
        viewerGrid.Children.Add(viewerPlaceholder);
        var loadingContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        previewLoadingText.Foreground = primaryTextBrush;
        loadingContent.Children.Add(previewLoadingRing); loadingContent.Children.Add(previewLoadingText);
        previewLoading = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(16), Visibility = Visibility.Collapsed, IsHitTestVisible = false, Child = loadingContent };
        viewerGrid.Children.Add(previewLoading);
        viewerInteractionHint = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Colors.Transparent),
            Visibility = Visibility.Collapsed,
            Child = NavigationHelp.Create()
        };
        var resetViewButton = NavigationHelp.Command("Reset view");
        resetViewButton.Click += ResetViewClicked;
        resetViewButtonHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Colors.Transparent),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { AxesToggle(meshViewport, () => scanAlignmentMode && coordinateToggle.IsChecked == true, MainAxesFrame), resetViewButton } }
        };
        ToolTipService.SetToolTip(resetViewButton, "Reset this mesh view");
        var viewportCommands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
        viewportCommands.Children.Add(viewerInteractionHint);
        viewportCommands.Children.Add(resetViewButtonHost);
        viewerGrid.Children.Add(viewportCommands);
        placementBorder = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 12, 10, 0), Visibility = Visibility.Collapsed, Background = viewerHintBackgroundBrush, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 7, 10, 7) };
        placementPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        placementCoordinates = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = "Click the mesh to place the microphone" };
        automaticPositionButton = new Button { Content = "Use Automatic Position" };
        cancelPositionButton = new Button { Content = "Cancel" };
        donePositionButton = new Button { Content = "Done", IsEnabled = false };
        automaticPositionButton.Click += AutomaticPositionClicked;
        cancelPositionButton.Click += CancelPositionClicked;
        donePositionButton.Click += DonePositionClicked;
        donePositionButton.IsEnabledChanged += (_, _) => { if (placementSide != null) RefreshWorkflow(); };
        placementPanel.Children.Add(placementCoordinates);
        placementPanel.Children.Add(automaticPositionButton);
        placementPanel.Children.Add(cancelPositionButton);
        placementPanel.Children.Add(donePositionButton);
        placementBorder.Child = placementPanel;
        viewerGrid.Children.Add(placementBorder);
        scanAlignmentBorder = new Border { HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 800, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 12, 10, 0), Visibility = Visibility.Collapsed, Background = viewerHintBackgroundBrush, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 7, 10, 7) };
        var alignmentPanel = new StackPanel { Spacing = 6 };
        scanAlignmentStatus = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap
        };
        applyScanAlignmentButton.Click += async (_, _) => await ApplyScanAlignmentAsync();
        var cancelAlignment = new Button { Content = "Cancel" };
        cancelAlignment.Click += async (_, _) => await ConfirmCancelAlignmentAsync();
        var restartAlignment = new Button { Content = "Restart picks" };
        restartAlignment.Click += (_, _) => RestartAlignmentPicks();
        var alignmentMessage = new Grid { ColumnSpacing = 8 };
        alignmentMessage.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        alignmentMessage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        alignmentMessage.Children.Add(alignmentLoadingRing);
        Grid.SetColumn(scanAlignmentStatus, 1);
        alignmentMessage.Children.Add(scanAlignmentStatus);
        alignmentPanel.Children.Add(alignmentMessage);
        var alignmentBody = new Grid { RowSpacing = 8, ColumnSpacing = 16 };
        alignmentBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        alignmentBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        alignmentBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        alignmentBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        alignmentBody.Children.Add(alignmentGuide);
        Grid.SetColumnSpan(alignmentGuide, 2);

        var alignmentControls = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var alignmentActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        alignmentActions.Children.Add(restartAlignment);
        alignmentActions.Children.Add(cancelAlignment);
        alignmentActions.Children.Add(applyScanAlignmentButton);
        if (Application.Current.Resources.TryGetValue("AccentButtonStyle", out var alignmentSaveStyle))
            applyScanAlignmentButton.Style = (Style)alignmentSaveStyle;
        coordinateToggle.HorizontalAlignment = HorizontalAlignment.Right;
        coordinateToggle.Click += (_, _) => UpdateAlignmentAxes();
        alignmentControls.Children.Add(coordinateToggle);
        alignmentControls.Children.Add(alignmentActions);
        Grid.SetRow(alignmentControls, 1);
        Grid.SetColumnSpan(alignmentControls, 2);
        alignmentBody.Children.Add(alignmentControls);
        alignmentBody.SizeChanged += (_, e) =>
        {
            var sideBySide = e.NewSize.Width >= 680;
            alignmentBody.RowSpacing = sideBySide ? 0 : 8;
            alignmentBody.ColumnSpacing = sideBySide ? 16 : 0;
            Grid.SetColumnSpan(alignmentGuide, sideBySide ? 1 : 2);
            Grid.SetRow(alignmentControls, sideBySide ? 0 : 1);
            Grid.SetColumn(alignmentControls, sideBySide ? 1 : 0);
            Grid.SetColumnSpan(alignmentControls, sideBySide ? 1 : 2);
            alignmentActions.Orientation = e.NewSize.Width >= 340 ? Orientation.Horizontal : Orientation.Vertical;
        };
        alignmentPanel.Children.Add(alignmentBody);
        scanAlignmentBorder.Child = alignmentPanel;
        viewerGrid.Children.Add(scanAlignmentBorder);
        InstallHRTFViewer(viewerGrid);
        previewGrid.Children.Add(meshViewerBackground);
        Grid.SetRow(viewerGrid, 2);
        previewGrid.Children.Add(viewerGrid);
        preview.Child = previewGrid;
        grid.Children.Add(preview);
        logSplitter = BuildSplitter(false, LogSplitterDragged);
        logSplitter.Margin = new Thickness(0);
        Grid.SetRow(logSplitter, 1);
        grid.Children.Add(logSplitter);
        var log = BuildLogPane();
        Grid.SetRow(log, 2);
        grid.Children.Add(log);
        SetLogCollapsed(logCollapsed, false);
        return grid;
    }

    void EnsureSceneLighting()
    {
        if (!viewportReady || meshViewport.Items == null || sceneLights.Count > 0)
            return;
        sceneLights.AddRange(EvenMeshLighting.Install(meshViewport));
    }

    void LogSplitterDragged(object sender, DragDeltaEventArgs e)
    {
        if (logCollapsed || centerLogRow == null) return;
        liveLogExpandedHeight = Math.Clamp(liveLogExpandedHeight - e.VerticalChange, 100, 600);
        centerLogRow.Height = new GridLength(liveLogExpandedHeight);
    }

    Border BuildLogPane()
    {
        logPanelBorder = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 3, 0, 0), Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(1) };
        var panel = new Grid(); panel.RowDefinitions.Add(new() { Height = GridLength.Auto }); panel.RowDefinitions.Add(new());
        var header = new Grid { Height = LogHeaderHeight, Padding = new Thickness(8, 0, 12, 0), ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = "\uE76C", FontSize = 12 });
        title.Children.Add(new TextBlock { Text = "Live Log", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        logToggle = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(6), MinHeight = 32 };
        logToggle.Click += (_, _) => SetLogCollapsed(!logCollapsed, true); header.Children.Add(logToggle);
        logHeaderActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        technicalLogButton = new Button { Content = "Open Log", Padding = new Thickness(10, 4, 10, 4), MinHeight = 30, IsEnabled = false };
        technicalLogButton.Click += OpenTechnicalLogClicked; logHeaderActions.Children.Add(technicalLogButton);
        var clear = new Button { Content = "Clear", Padding = new Thickness(10, 4, 10, 4), MinHeight = 30, IsEnabled = false };
        ToolTipService.SetToolTip(clear, "Clear the activity shown here. Logs remain available."); clear.Click += ClearLogClicked; logHeaderActions.Children.Add(clear);
        Grid.SetColumn(logHeaderActions, 1); header.Children.Add(logHeaderActions); panel.Children.Add(header);
        logText = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), FontSize = 12, BorderThickness = new Thickness(0), Margin = new Thickness(10) };
        logText.TextChanged += (_, _) => clear.IsEnabled = !string.IsNullOrEmpty(logText.Text);
        ScrollViewer.SetVerticalScrollBarVisibility(logText, ScrollBarVisibility.Auto); logText.Loaded += (_, _) => AttachLogScrollViewer();
        logContentHost = new Border { Child = logText, BorderBrush = borderBrush, BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(logContentHost, 1); panel.Children.Add(logContentHost); logPanelBorder.Child = panel;
        panel.Loaded += (_, _) => SetLogCollapsed(logCollapsed, false);
        return logPanelBorder;
    }

    void SetLogCollapsed(bool collapsed, bool persist)
    {
        logCollapsed = collapsed;
        SyncPaneMenu();
        if (logSplitterRow != null) logSplitterRow.Height = new GridLength(collapsed ? 0 : 12);
        if (logSplitter != null) logSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (centerLogRow != null) centerLogRow.Height = new GridLength(collapsed
            ? LogHeaderHeight + (logPanelBorder?.BorderThickness.Top ?? 0) + (logPanelBorder?.BorderThickness.Bottom ?? 0) + (logPanelBorder?.Margin.Top ?? 0)
            : Math.Clamp(liveLogExpandedHeight, 100, 600));
        if (logPanelBorder != null) logPanelBorder.Visibility = Visibility.Visible;
        if (logContentHost != null) logContentHost.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (logHeaderActions != null) logHeaderActions.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        if (logToggle != null)
        {
            ((FontIcon)((StackPanel)logToggle.Content).Children[0]).Glyph = collapsed ? "\uE76C" : "\uE70D";
            AutomationProperties.SetName(logToggle, collapsed ? "Expand Live Log" : "Collapse Live Log");
        }
        RefreshWorkspaceChrome();
        if (!collapsed) RestoreLogScroll(0, true);
        if (persist) SaveUiState();
    }

    Border BuildSettingsPane() => BuildWorkflowPane();

    void AddSetting(StackPanel parent, string label, string id, Control control, string? checkBoxText = null)
    {
        parent.Children.Add(AddSettingPanel(label, id, control, checkBoxText));
    }

    Grid AddSettingPanel(string label, string id, Control control, string? checkBoxText = null)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (control is ToggleSwitch toggle)
        {
            row.ColumnSpacing = 6;
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var info = InfoButton(id);
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
            Grid.SetColumn(toggle, 2);
            row.Children.Add(toggle);
            AutomationProperties.SetName(toggle, label);
            toggle.MinWidth = 0;
            toggle.OnContent = "";
            toggle.OffContent = "";
            toggle.Toggled += SettingChanged;
        }
        else if (control is CheckBox checkBox)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            checkBox.Content = checkBoxText ?? label;
            checkBox.HorizontalAlignment = HorizontalAlignment.Left;
            row.Children.Add(checkBox);
            var info = InfoButton(id);
            Grid.SetColumn(info, 1);
            row.Children.Add(info);
        }
        else
        {
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var labelPanel = new StackPanel { Orientation = Orientation.Horizontal };
            labelPanel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var info = InfoButton(id);
            labelPanel.Children.Add(info);
            row.Children.Add(labelPanel);
            Grid.SetRow(control, 1);
            row.Children.Add(control);
        }
        control.Tag = id;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        control.MinHeight = 28;
        settingControls[id] = control;
        if (control is TextBox textBox)
        {
            AttachSettingInput(textBox);
        }
        if (control is CheckBox box)
        {
            if (ReferenceEquals(box, usePredictionsBox))
            {
                box.Checked += BezierPPMSettingChanged;
                box.Unchecked += BezierPPMSettingChanged;
            }
            else if (SettingResetStage(id) != null)
            {
                box.Checked += SettingChanged;
                box.Unchecked += SettingChanged;
            }
            else
            {
                box.Checked += ProjectEdited;
                box.Unchecked += ProjectEdited;
            }
        }
        if (ReferenceEquals(control, modelPicker))
            modelPicker.SelectionChanged += ModelSelectionChanged;
        return row;
    }

    void AddPathSetting(StackPanel parent, string label, string id, TextBox box, RoutedEventHandler handler, bool directory = false) => parent.Children.Add(PathSettingPanel(label, id, box, handler, directory));

    Grid PathSettingPanel(string label, string id, TextBox box, RoutedEventHandler handler, bool directory = false)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var isSofa = id == "postprocessing.output_folder";
        var labelPanel = new StackPanel { Orientation = Orientation.Horizontal };
        labelPanel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var info = InfoButton(id);
        if (isSofa)
        {
            info.Click -= SettingInfoClicked;
            info.Flyout = new Flyout { Content = new TextBlock {
                Text = "SOFA files are saved in the HRTF folder inside your save location by default. Choose another folder to save them elsewhere.",
                MaxWidth = 300, TextWrapping = TextWrapping.Wrap
            }};
        }
        labelPanel.Children.Add(info);
        row.Children.Add(labelPanel);
        var browse = new Button { Content = "Choose…", HorizontalAlignment = HorizontalAlignment.Right, MinHeight = 28, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += handler;
        Grid.SetColumn(browse, 1);
        Grid.SetRow(browse, 1);
        row.Children.Add(browse);
        var name = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
        string DisplayPath() => isSofa ? EffectiveSofaPath() ?? "" : box.Text.Trim();
        void UpdateName()
        {
            var path = DisplayPath();
            var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (path.Length == 0)
            {
                name.Text = id == "mesh2hrtf.evaluation_grid" ? "Default (ARI grid)" :
                    !isSofa ? "No path selected" :
                    string.IsNullOrWhiteSpace(selectedProject?.SaveLocation) ? "Choose a save location first" : "Invalid output path";
            }
            else
            {
                var compact = string.IsNullOrEmpty(leaf) ? path : directory ? @"\" + leaf : leaf;
                var usesDefault = isSofa && string.IsNullOrWhiteSpace(selectedProject?.Settings.Postprocessing?.OutputFolder);
                name.Text = usesDefault ? $"Default · {compact}" : compact;
            }
            ToolTipService.SetToolTip(name, path);
        }
        box.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) => UpdateName()); UpdateName();
        var menu = new MenuFlyout(); var copy = new MenuFlyoutItem { Text = "Copy path" };
        copy.Click += (_, _) => { var data = new global::Windows.ApplicationModel.DataTransfer.DataPackage(); var path = DisplayPath(); if (path.Length == 0) return; data.SetText(path); global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data); };
        menu.Items.Add(copy); name.ContextFlyout = menu;
        Grid.SetRow(name, 1); row.Children.Add(name);
        box.HorizontalAlignment = HorizontalAlignment.Stretch;
        box.MinHeight = 28;
        box.Visibility = Visibility.Collapsed;
        var disclosure = new HyperlinkButton { Content = "Show path", FontSize = 12, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        FrameworkElement pathContent = box;
        TextBox focusBox = box;
        if (isSofa)
        {
            var effective = new TextBox { IsReadOnly = true, Header = "Export path" };
            box.Header = "Custom folder";
            box.PlaceholderText = "Use the default folder";
            box.Visibility = Visibility.Visible;
            var panel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
            panel.Children.Add(effective);
            panel.Children.Add(box);
            pathContent = panel;
            focusBox = effective;
            var reset = new HyperlinkButton { Content = "Use default", FontSize = 12, Padding = new Thickness(0) };
            reset.Click += async (_, _) => {
                box.Text = "";
                await CommitSettingInputAsync(box);
            };
            Grid.SetColumn(reset, 1);
            Grid.SetRow(reset, 2);
            row.Children.Add(reset);
            refreshSofaPath = () => {
                UpdateName();
                var path = DisplayPath();
                if (effective.Text != path) effective.Text = path;
                var hasSaveLocation = !string.IsNullOrWhiteSpace(selectedProject?.SaveLocation);
                browse.IsEnabled = disclosure.IsEnabled = hasSaveLocation;
                reset.Visibility = string.IsNullOrWhiteSpace(selectedProject?.Settings.Postprocessing?.OutputFolder)
                    ? Visibility.Collapsed : Visibility.Visible;
            };
        }
        disclosure.Click += (_, _) => {
            var show = pathContent.Visibility != Visibility.Visible;
            pathContent.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            disclosure.Content = show ? "Hide path" : "Show path";
            if (show) { focusBox.Focus(FocusState.Programmatic); focusBox.SelectAll(); }
        };
        Grid.SetRow(disclosure, 2);
        Grid.SetColumnSpan(disclosure, isSofa ? 1 : 2);
        row.Children.Add(disclosure);
        Grid.SetRow(pathContent, 3); Grid.SetColumnSpan(pathContent, 2); row.Children.Add(pathContent);
        if (id == "project.save_location" || isSofa)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Remove(browse); actions.Children.Add(browse);
            var open = new Button { Content = "Open", MinHeight = 28, Padding = new Thickness(8, 2, 8, 2) };
            string? OpenTarget()
            {
                var path = isSofa ? EffectiveSofaPath() : box.Text;
                if (string.IsNullOrWhiteSpace(path)) return null;
                try { return isSofa ? ExistingPickerFolder(path) : Directory.Exists(path) ? path : null; } catch { return null; }
            }
            void UpdateOpen()
            {
                var target = OpenTarget();
                open.IsEnabled = target != null;
                ToolTipService.SetToolTip(open, target == null ? "Choose a save location first" :
                    isSofa && !Directory.Exists(EffectiveSofaPath()) ? "Output folder not created yet; open its nearest existing parent" : "Open folder");
            }
            open.Click += (_, _) => { if (OpenTarget() is string path) OpenExternal(path); };
            box.RegisterPropertyChangedCallback(TextBox.TextProperty, (_, _) => UpdateOpen());
            UpdateOpen(); actions.Children.Add(open);
            Grid.SetRow(actions, 1); Grid.SetColumn(actions, 1); row.Children.Add(actions);
            if (isSofa)
            {
                var previousRefresh = refreshSofaPath;
                refreshSofaPath = () => { previousRefresh?.Invoke(); UpdateOpen(); };
            }
        }
        box.Tag = id;
        settingControls[id] = box;
        AttachSettingInput(box);
        return row;
    }

    Button InfoButton(string id)
    {
        var info = new Button
        {
            Content = new FontIcon
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"), Glyph = "\uE946",
                FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            Width = 20, Height = 20,
            Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
            Tag = id, Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0), Foreground = mutedTextBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(info, "Show information");
        AutomationProperties.SetName(info, "Show information");
        info.Click += SettingInfoClicked;
        return info;
    }

    void AddExpander(StackPanel parent, string title, IEnumerable<FrameworkElement> children, double spacing = 3)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children)
            panel.Children.Add(child);
        panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        var expander = new Expander { Header = title, Content = panel, IsExpanded = false, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        parent.Children.Add(expander);
    }

    void RegisterSettingControls()
    {
        settingControls["project.name"] = projectNameBox;
        settingControls["project.left_ear"] = leftEarBox;
        settingControls["project.right_ear"] = rightEarBox;
        settingControls["project.save_location"] = saveLocationBox;
        settingControls["mesh2hrtf.evaluation_grid"] = evaluationGridBox;
    }

    async void ProjectSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (reconcilingProjectRows) return;
        if (projectList.SelectedItem is Grid { Tag: ProjectRecord project } && !ReferenceEquals(selectedProject, project))
        {
            if (scanAlignmentMode)
            {
                reconcilingProjectRows = true;
                try { if (selectedProject is { } current && projectRows.TryGetValue(current.Id, out var row)) projectList.SelectedItem = row.Root; }
                finally { reconcilingProjectRows = false; }
                if (await ConfirmCancelAlignmentAsync()) SelectProjectFromContext(project);
                return;
            }
            SaveMeshCamera();
            ResetViewer();
            selectedProject = project;
            LoadSelectedProject();
            RefreshSelectedResults();
            RefreshArtifacts();
            RefreshPipelineStatus();
        }
    }

    void RenameProjectFromContext(ProjectRecord project)
    {
        if (!workflowPaneVisible) ToggleWorkflowPane();
        SelectWorkflowStep(0);
        DispatcherQueue.TryEnqueue(() => { projectNameBox.StartBringIntoView(); projectNameBox.Focus(FocusState.Keyboard); projectNameBox.SelectAll(); });
    }

    void SelectProjectFromContext(ProjectRecord project)
    {
        if (scanAlignmentMode) return;
        if (!projects.Contains(project)) return;
        if (!ReferenceEquals(selectedProject, project)) { SaveMeshCamera(); ResetViewer(); selectedProject = project; RefreshSelectedResults(); }
        if (projectRows.TryGetValue(project.Id, out var row) && !ReferenceEquals(projectList.SelectedItem, row.Root)) projectList.SelectedItem = row.Root;
        LoadSelectedProject(); RefreshArtifacts(); RefreshPipelineStatus(); Persist();
    }

    void LoadSelectedProject()
    {
        if (scanAlignmentMode && alignmentSessionProject != selectedProject?.Id) EndScanAlignment();
        if (placementSide != null) EndPlacement();
        loading = true;
        var project = selectedProject;
        projectNameBox.Text = project?.Name ?? "";
        leftEarBox.Text = project?.LeftEar ?? "";
        rightEarBox.Text = project?.RightEar ?? "";
        saveLocationBox.Text = project?.SaveLocation ?? "";
        createdWithText.Text = project == null ? "" : ProjectDocument.CreatedWithVersion(project) is string createdVersion ? "Pinna2HRTF " + createdVersion : "Unknown";
        scanPathBox.Text = project?.Settings.ScanPreparation.ScanPath ?? "";
        earDistanceBox.Text = project?.Settings.Preprocessing.EarDistance ?? (displayedGeometryProject == project?.Id && displayedGeometry != null ? GeometryDisplay(displayedGeometry.Distance) : "");
        var flagSource = project ?? new ProjectRecord();
        foreach (var binding in flagSettings.Values) binding.IsOn = binding.Read(flagSource);
        torsoModePicker.SelectedIndex = project?.Settings.Preprocessing.TorsoMode switch { "geometric" => 1, "acoustic" => 2, _ => 0 };
        LoadAcousticControls(project);
        UpdateTorsoControls();
        LoadEarSettings(project);
        foreach (var binding in textSettings.Values)
            binding.Control.Text = project == null ? binding.DefaultValue : binding.Read(project) ?? binding.DefaultValue;
        if (project != null && project.Id == displayedGeometryProject && displayedGeometry != null)
        {
            if (string.IsNullOrWhiteSpace(project.Settings.Preprocessing.HeadRadiusMM)) headRadiusBox.Text = GeometryDisplay(displayedGeometry.HeadRadius);
            if (string.IsNullOrWhiteSpace(project.Settings.Preprocessing.EarLateralOffsetMM)) earOffsetBox.Text = GeometryDisplay(displayedGeometry.Offset);
        }
        SelectModel(project);
        LoadSelectedProjectLog();
        loading = false;
        UpdatePostprocessingControls();
        UpdatePlacementButtons();
        RebaseSettingInputs();
        RestoreSettingDrafts(project);
        RefreshGeometry();
        RefreshWorkflow();
    }

    Stage? SettingResetStage(string id)
    {
        if (id.StartsWith("acoustic_torso.", StringComparison.Ordinal))
            return SettingsCatalog.AffectsStage(id, "preprocessing") ? Stage.Preprocessing : Stage.Postprocessing;
        if (id.StartsWith("scan.", StringComparison.Ordinal)) return Stage.ScanPreparation;
        if (id == "project.use_bezierppm" || id.StartsWith("inference.", StringComparison.OrdinalIgnoreCase)) return Stage.Inference;
        if (id.StartsWith("mesh2hrtf.", StringComparison.OrdinalIgnoreCase) || id.StartsWith("mesh_grading.", StringComparison.OrdinalIgnoreCase) ||
            (id.StartsWith("head.", StringComparison.OrdinalIgnoreCase) || id.StartsWith("torso.", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("attachment.", StringComparison.OrdinalIgnoreCase) || id.StartsWith("ear.", StringComparison.OrdinalIgnoreCase))) return Stage.Preprocessing;
        if (id.StartsWith("postprocessing.", StringComparison.OrdinalIgnoreCase)) return Stage.Postprocessing;
        return null;
    }

    sealed record TextSetting(TextBox Control, Func<ProjectRecord, string?> Read,
        Action<ProjectRecord, string> Write, string DefaultValue);

    sealed record FlagSetting(Control Control, Func<ProjectRecord, bool> Read, Action<ProjectRecord, bool> Write)
    {
        public bool IsOn
        {
            get => Control is ToggleSwitch toggle ? toggle.IsOn : ((CheckBox)Control).IsChecked == true;
            set
            {
                if (Control is ToggleSwitch toggle) toggle.IsOn = value;
                else ((CheckBox)Control).IsChecked = value;
            }
        }
    }

    Dictionary<string, FlagSetting> CreateFlagSettings() => new()
    {
        ["project.use_bezierppm"] = new(usePredictionsBox, p => p.Settings.Inference.UsePredictionsForPreprocessing,
            (p, value) => p.Settings.Inference.UsePredictionsForPreprocessing = value),
        ["scan.enabled"] = new(scanPreparationEnabledBox, p => p.Settings.ScanPreparation.Enabled,
            (p, value) => p.Settings.ScanPreparation.Enabled = value),
        ["scan.prepare_left"] = new(prepareLeftEarBox, p => p.Settings.ScanPreparation.PrepareLeft,
            (p, value) => p.Settings.ScanPreparation.PrepareLeft = value),
        ["scan.prepare_right"] = new(prepareRightEarBox, p => p.Settings.ScanPreparation.PrepareRight,
            (p, value) => p.Settings.ScanPreparation.PrepareRight = value),
        ["scan.whole_head"] = new(wholeHeadBox, p => p.Settings.ScanPreparation.WholeHead,
            (p, value) => { p.Settings.ScanPreparation.WholeHead = value; if (value) p.Settings.SelectEarModel("none"); }),
        ["scan.close_holes"] = new(closeHolesBox, p => p.Settings.ScanPreparation.CloseHoles,
            (p, value) => p.Settings.ScanPreparation.CloseHoles = value),
        ["mesh_grading.skip"] = new(meshGradingBox, p => !p.Settings.Preprocessing.SkipMeshGrading,
            (p, value) => p.Settings.Preprocessing.SkipMeshGrading = !value),
        ["numcalc.automatic_instances"] = new(automaticInstancesBox, p => p.Settings.NumCalc.AutomaticInstances,
            (p, value) => p.Settings.NumCalc.AutomaticInstances = value),
        ["numcalc.keep_computer_awake"] = new(keepComputerAwakeBox, p => p.Settings.NumCalc.KeepComputerAwake,
            (p, value) => p.Settings.NumCalc.KeepComputerAwake = value),
        ["numcalc.adaptive_fmm"] = new(adaptiveFmmLengthBox, p => p.Settings.NumCalc.AdaptiveFmmLength,
            (p, value) => p.Settings.NumCalc.AdaptiveFmmLength = value),
        ["postprocessing.normalize"] = new(normalizeHrtfsBox, p => p.Settings.Postprocessing?.Normalize ?? true,
            (p, value) => (p.Settings.Postprocessing ??= new PostprocessingSettings()).Normalize = value),
        ["postprocessing.spatial_upsampling"] = new(spatialUpsamplingBox, p => p.Settings.Postprocessing?.SpatialUpsampling ?? false,
            (p, value) => (p.Settings.Postprocessing ??= new PostprocessingSettings()).SpatialUpsampling = value),
        ["postprocessing.spatial_normalize"] = new(spatialNormalizeBox, p => p.Settings.Postprocessing?.SpatialNormalize ?? false,
            (p, value) => (p.Settings.Postprocessing ??= new PostprocessingSettings()).SpatialNormalize = value),
        ["postprocessing.resample_hrirs"] = new(resampleHrirsBox, p => p.Settings.Postprocessing?.ResampleHrirs ?? SettingsCatalog.Flag("postprocessing.resample_hrirs"),
            (p, value) => (p.Settings.Postprocessing ??= new PostprocessingSettings()).ResampleHrirs = value),
    };

    Dictionary<string, TextSetting> CreateTextSettings() => new()
    {
        ["mesh2hrtf.evaluation_grid"] = new(evaluationGridBox, p => p.Settings.Preprocessing.EvaluationGrid,
            (p, value) => p.Settings.Preprocessing.EvaluationGrid = value.Trim(), ""),

        ["mesh2hrtf.max_frequency"] = new(maxFrequencyBox, p => p.Settings.Preprocessing.MaxFrequency,
            (p, value) => p.Settings.Preprocessing.MaxFrequency = value.Trim(), SettingsCatalog.Text("preprocessing.max_frequency")),
        ["mesh2hrtf.frequency_steps"] = new(frequencyStepsBox, p => p.Settings.Preprocessing.FrequencyStepCount,
            (p, value) => p.Settings.Preprocessing.FrequencyStepCount = value.Trim(), SettingsCatalog.Text("preprocessing.frequency_step_count")),
        ["mesh2hrtf.microphone_faces"] = new(microphoneFacesBox, p => p.Settings.Preprocessing.SourceAssignmentFaceCount,
            (p, value) => p.Settings.Preprocessing.SourceAssignmentFaceCount = value.Trim(), SettingsCatalog.Text("preprocessing.source_assignment_face_count")),
        ["mesh_grading.min_edge_length"] = new(meshMinEdgeBox, p => p.Settings.Preprocessing.MeshMinEdgeLength,
            (p, value) => p.Settings.Preprocessing.MeshMinEdgeLength = value.Trim(), SettingsCatalog.Text("preprocessing.mesh_min_edge_length")),
        ["mesh_grading.max_edge_length"] = new(meshMaxEdgeBox, p => p.Settings.Preprocessing.MeshMaxEdgeLength,
            (p, value) => p.Settings.Preprocessing.MeshMaxEdgeLength = value.Trim(), SettingsCatalog.Text("preprocessing.mesh_max_edge_length")),
        ["mesh_grading.max_error"] = new(meshMaxErrorBox, p => p.Settings.Preprocessing.MeshMaxError,
            (p, value) => p.Settings.Preprocessing.MeshMaxError = value.Trim(), SettingsCatalog.Text("preprocessing.mesh_max_error")),
        ["mesh_grading.gamma"] = new(meshGammaBox, p => p.Settings.Preprocessing.MeshGamma,
            (p, value) => p.Settings.Preprocessing.MeshGamma = value.Trim(), SettingsCatalog.Text("preprocessing.mesh_gamma")),
        ["mesh_grading.gamma_opposite"] = new(meshGammaOppositeBox, p => p.Settings.Preprocessing.MeshGammaOpposite,
            (p, value) => p.Settings.Preprocessing.MeshGammaOpposite = value.Trim(), SettingsCatalog.Text("preprocessing.mesh_gamma_opposite")),
        ["numcalc.parallel_instances"] = new(maxInstancesBox, p => p.Settings.NumCalc.MaxInstances,
            (p, value) => p.Settings.NumCalc.MaxInstances = value.Trim(), SettingsCatalog.Text("numcalc.max_instances")),
        ["numcalc.cpu_limit"] = new(maxCpuLoadBox, p => p.Settings.NumCalc.MaxCpuLoad,
            (p, value) => p.Settings.NumCalc.MaxCpuLoad = value.Trim(), SettingsCatalog.Text("numcalc.max_cpu_load")),
        ["postprocessing.level_offset"] = new(levelOffsetBox, p => p.Settings.Postprocessing?.LevelOffsetDB,
            (p, value) => p.Settings.Postprocessing!.LevelOffsetDB = value.Trim(), SettingsCatalog.Text("postprocessing.level_offset_db")),
        ["postprocessing.sampling_rate"] = new(samplingRateBox, p => p.Settings.Postprocessing?.SamplingRate ?? SettingsCatalog.Text("postprocessing.sampling_rate"),
            (p, value) => p.Settings.Postprocessing!.SamplingRate = value.Trim(), SettingsCatalog.Text("postprocessing.sampling_rate")),
    };

    string CurrentSettingValue(string id) => textSettings.TryGetValue(id, out var binding) ? binding.Control.Text
        : flagSettings.TryGetValue(id, out var flag) ? flag.IsOn.ToString() : id switch
    {
        "project.left_ear" => leftEarBox.Text,
        "project.right_ear" => rightEarBox.Text,
        "scan.path" => scanPathBox.Text,
        "torso.mode" => SelectedTorsoMode,
        "ear.canal_closure" => SelectedCanalClosure,
        "attachment.cut_mode" => SelectedEarCut,
        "inference.model" => modelPicker.SelectedItem?.ToString() ?? "",
        var acousticId when acousticId.StartsWith("acoustic_torso.", StringComparison.Ordinal) => AcousticControlValue(acousticId["acoustic_torso.".Length..]),
        _ => ""
    };

    string StoredSettingValue(ProjectRecord project, string id) => textSettings.TryGetValue(id, out var binding) ? binding.Read(project) ?? ""
        : flagSettings.TryGetValue(id, out var flag) ? flag.Read(project).ToString() : id switch
    {
        "mesh2hrtf.ear_distance" => project.Settings.Preprocessing.EarDistance ?? "",
        "project.left_ear" => project.LeftEar,
        "project.right_ear" => project.RightEar,
        "scan.path" => project.Settings.ScanPreparation.ScanPath,
        "torso.mode" => project.Settings.Preprocessing.TorsoMode,
        "ear.canal_closure" => project.Settings.Preprocessing.EarCanalCloserMode,
        "attachment.cut_mode" => project.Settings.Preprocessing.EarCutMode,
        "inference.model" => ModelName(project.Settings.Inference.ModelConfig),
        var acousticId when acousticId.StartsWith("acoustic_torso.", StringComparison.Ordinal) => ProjectDocument.Acoustic(project).Get(acousticId["acoustic_torso.".Length..]),
        _ => ""
    };

    static GeneratedOutputManifest.OutputStage OutputStageFor(Stage stage) => stage == Stage.ScanPreparation
        ? GeneratedOutputManifest.OutputStage.ScanPreparation : stage == Stage.Inference
        ? GeneratedOutputManifest.OutputStage.Inference : stage == Stage.Preprocessing
        ? GeneratedOutputManifest.OutputStage.Preprocessing : stage == Stage.Numcalc
        ? GeneratedOutputManifest.OutputStage.Numcalc : GeneratedOutputManifest.OutputStage.Postprocessing;

    async Task<GeneratedOutputManifest> OutputsForAsync(ProjectRecord project)
    {
        var root = Path.GetFullPath(project.SaveLocation);
        if (projects.Any(other => other.Id != project.Id && !string.IsNullOrWhiteSpace(other.SaveLocation) &&
            (ContainsPath(root, other.SaveLocation) || ContainsPath(other.SaveLocation, root))))
            throw new IOException("Choose a separate output folder for this project before resetting or running it.");
        var outputFolder = (CurrentStatus(project) ?? await RefreshStatusSnapshotAsync(project, true))?.OutputFolder;
        var context = JsonSerializer.SerializeToElement(new { output_folder = outputFolder, config = ProjectDocument.Build(project, environment), resetting = true, other_projects = OtherProjects(project, projects) });
        var tools = EffectiveTools();
        var key = root + "\n" + context.GetRawText() + "\n" + JsonSerializer.Serialize(tools);
        if (!outputStores.TryGetValue(key, out var store)) outputStores[key] = store = new GeneratedOutputManifest(root, context,
            request => { using var snapshot = CaptureTools(tools); return RequestPythonAsync("outputs", request); },
            () => { using var snapshot = CaptureTools(tools); return new CLIWorker(CliProcess("-B", "-u", "-m", "HRTFCalculation", "output-worker"), project.Id, TimeSpan.FromHours(1)); });
        return store;
    }

    async Task ReconcileOutputsAsync(ProjectRecord project, bool required = false)
    {
        if (shutdownCleanupDone || string.IsNullOrWhiteSpace(project.SaveLocation) || !Directory.Exists(project.SaveLocation) ||
            ProjectBusy(project.Id)) return;
        if (!required && (outputScans.Contains(project.Id) || lastOutputScan.TryGetValue(project.Id, out var previous) && DateTime.UtcNow - previous < TimeSpan.FromSeconds(10))) return;
        var root = project.SaveLocation;
        outputScans.Add(project.Id);
        try
        {
            var store = await OutputsForAsync(project);
            var stages = await Task.Run(store.Reconcile);
            if (project.SaveLocation == root) knownOutputs[project.Id] = stages;
        }
        catch when (!required) { }
        finally { outputScans.Remove(project.Id); lastOutputScan[project.Id] = DateTime.UtcNow; }
    }

    bool HasOutputsFrom(Stage stage, ProjectRecord project) => knownOutputs.TryGetValue(project.Id, out var entries) &&
        entries.Any(s => s >= OutputStageFor(stage));

    void SettingChanged(object sender, RoutedEventArgs e)
    {
        if (loading || sender is not Control control || control.Tag is not string id) return;
        _ = ObserveUiTaskAsync(HandleSettingChangeAsync(id), "Change setting", selectedProject);
    }

    static bool SameSettingValue(string id, string first, string second) =>
        SettingsCatalog.IsNumeric(id) && double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
        double.TryParse(second, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && double.IsFinite(a) && a == b ||
        string.Equals(first, second, id == "inference.model" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    async Task HandleSettingChangeAsync(string id)
    {
        if (loading || selectedProject is not { } project) return;
        if (id == "mesh2hrtf.ear_distance") { await EditGeometryAsync(string.IsNullOrWhiteSpace(earDistanceBox.Text) ? "reset" : "ear", earDistanceBox.Text); return; }
        var desired = CurrentSettingValue(id);
        if (id == "head.ear_offset" && displayedGeometry is { } measured && !string.IsNullOrWhiteSpace(desired) && desired == GeometryDisplay(measured.Offset)) return;
        if (id == "head.radius_mm" && !string.IsNullOrWhiteSpace(desired) && project.Settings.Preprocessing.HeadRadiusMM == null &&
            displayedGeometry is { } geometry && HeadGeometry.Parse(desired) == HeadGeometry.Parse(GeometryDisplay(geometry.HeadRadius))) return;
        if (SameSettingValue(id, desired, StoredSettingValue(project, id)))
        {
            if (id is "head.radius_mm" or "head.ear_offset") RefreshGeometry();
            return;
        }
        if (!project.Settings.ScanPreparation.UsesWholeHead &&
            (id.StartsWith("head.", StringComparison.Ordinal) || id.StartsWith("torso.", StringComparison.Ordinal)))
        {
            var candidate = Clone(project);
            ApplySettingToProject(candidate, id, desired);
            var left = PreprocessingMesh(project, "left") ?? (File.Exists(project.LeftEar) ? project.LeftEar : null);
            var right = PreprocessingMesh(project, "right") ?? (File.Exists(project.RightEar) ? project.RightEar : null);
            if (left != null || right != null)
            {
                var arguments = HeadGeometry.Arguments(candidate.Settings.Preprocessing, candidate.Settings.Preprocessing.EarDistance);
                var key = GeometryRequestKey(candidate, left, right, arguments);
                if (!geometryCache.ContainsKey(key)) geometryCache[key] = await InspectGeometry(left, right, arguments);
                if (selectedProject != project) return;
            }
            else if ((await FieldMessagesAsync(ProjectDocument.FormValues(candidate))).TryGetValue(id, out var error))
                throw new InvalidDataException(error);
        }
        if (await ChangeProjectSettingAsync(project, id, desired, target => ApplySettingToProject(target, id, desired)) &&
            (id.StartsWith("head.", StringComparison.Ordinal) || id.StartsWith("torso.", StringComparison.Ordinal))) RequestHeadPreview(true);
    }

    async Task<bool> ChangeProjectSettingAsync(ProjectRecord project, string id, string desired, Action<ProjectRecord> apply)
    {
        if (ProjectBusy(project.Id) || !resetPromptsPending.Add(project.Id))
        {
            if (selectedProject == project) LoadSelectedProject();
            return false;
        }
        try
        {
            ProjectRecord? target = project;
            if (Directory.Exists(project.SaveLocation) && !id.StartsWith("numcalc.", StringComparison.Ordinal))
            {
                var oldMode = project.Settings.Preprocessing.TorsoMode;
                var impact = await RequestPythonAsync("project", new {
                    action = "setting-reset", setting = id, old_mode = oldMode,
                    new_mode = id == "torso.mode" ? desired : oldMode
                });
                var stage = Stage.GetValues().FirstOrDefault(candidate => candidate.Value == impact.GetProperty("stage").GetString());
                if (selectedProject != project || shutdownCleanupDone) return false;
                if (stage != null)
                {
                    await ReconcileOutputsAsync(project, true);
                    if (selectedProject != project || shutdownCleanupDone) return false;
                    if (HasOutputsFrom(stage, project))
                    {
                        LoadSelectedProject();
                        var step = WorkflowTitles[StagePage(stage)];
                        var dialog = new ContentDialog
                        {
                            Title = "Reset workflow outputs?",
                            Content = stage == Stage.Postprocessing ? $"Changing this setting resets outputs from {step}."
                                : $"Changing this setting resets outputs from {step} and all following steps.",
                            PrimaryButtonText = "Reset outputs",
                            SecondaryButtonText = "Duplicate project…",
                            CloseButtonText = "Cancel",
                            DefaultButton = ContentDialogButton.Close,
                            XamlRoot = Root.XamlRoot
                        };
                        var choice = await ShowDialogAsync(dialog);
                        if (selectedProject != project || shutdownCleanupDone) return false;
                        if (choice == ContentDialogResult.Primary)
                        {
                            if (!await ResetProjectOutputsAsync(project, stage)) return false;
                        }
                        else if (choice == ContentDialogResult.Secondary)
                            target = await DuplicateProjectWithSettingsAsync(project, stage);
                        else return false;
                    }
                }
            }
            if (target == null || !projects.Contains(target) || ProjectBusy(target.Id)) return false;
            apply(target);
            InvalidateManualPositions(target);
            Persist();
            if (selectedProject == target) { LoadSelectedProject(); RefreshArtifacts(); }
            RefreshProjectList();
            RefreshPipelineStatus();
            return true;
        }
        catch (Exception error)
        {
            if (selectedProject == project) LoadSelectedProject();
            AppendLog("Could not change the setting: " + error.Message, project.Id);
            await ShowDialogAsync(new ContentDialog { Title = "Could not change the setting", Content = error.Message, CloseButtonText = "OK" });
            return false;
        }
        finally { resetPromptsPending.Remove(project.Id); }
    }

    void ApplySettingToProject(ProjectRecord project, string id, string value)
    {
        if (id.StartsWith("postprocessing.", StringComparison.Ordinal)) project.Settings.Postprocessing ??= new();
        if (textSettings.TryGetValue(id, out var text)) { text.Write(project, value); return; }
        if (flagSettings.TryGetValue(id, out var flag)) { flag.Write(project, bool.TryParse(value, out var on) && on); return; }
        if (id.StartsWith("acoustic_torso.", StringComparison.Ordinal))
        { ProjectDocument.Acoustic(project).Set(id["acoustic_torso.".Length..], value); return; }
        switch (id)
        {
            case "project.left_ear": project.LeftEar = value.Trim(); return;
            case "project.right_ear": project.RightEar = value.Trim(); return;
            case "scan.path":
                project.Settings.ScanPreparation.ScanPath = value.Trim();
                project.Settings.ScanPreparation.OriginalScanPath = value.Trim();
                project.Settings.ScanPreparation.ReviewedLeft = null;
                project.Settings.ScanPreparation.ReviewedRight = null;
                return;
            case "torso.mode": project.Settings.Preprocessing.TorsoMode = value; return;
            case "ear.canal_closure": project.Settings.Preprocessing.EarCanalCloserMode = value; return;
            case "attachment.cut_mode": project.Settings.Preprocessing.EarCutMode = value; return;
            case "inference.model" when !string.IsNullOrWhiteSpace(value):
                var resources = Path.Combine(packageRoot, "HRTFCalculation", "Inference", "resources");
                var config = Path.Combine(resources, value + ".yaml");
                var checkpoint = Path.Combine(resources, value + ".pth");
                if (File.Exists(config)) project.Settings.Inference.ModelConfig = config;
                if (File.Exists(checkpoint)) project.Settings.Inference.ModelCheckpoint = checkpoint;
                return;
        }
    }

    void ProjectEdited(object sender, RoutedEventArgs e)
    {
        if (loading || selectedProject == null)
            return;
        var project = selectedProject;
        if (ProjectBusy(project.Id)) { LoadSelectedProject(); return; }
        var location = saveLocationBox.Text.Trim();
        if (location != project.SaveLocation && !SamePath(project.SaveLocation, location))
        {
            if (projectsBeingRemoved.Count != 0 || location.Length > 0 && File.Exists(Path.Combine(location, "Project Settings.yaml")))
            {
                var message = projectsBeingRemoved.Count != 0 ? "Wait for project removal before changing a save location."
                    : "This folder already contains a project. Import it or choose another folder.";
                LoadSelectedProject();
                _ = ShowDialogAsync(new ContentDialog { Title = "Could not change save location", Content = message, CloseButtonText = "OK" });
                return;
            }
            project.SettingsRevision = null;
            project.FolderProvenance = "Unknown";
            project.OwnedFolderIdentity = null;
            knownOutputs.Remove(project.Id);
            lastOutputScan.Remove(project.Id);
        }
        var previousLeftEar = project.LeftEar;
        var previousRightEar = project.RightEar;
        var previousScanPath = project.Settings.ScanPreparation.ScanPath;
        project.Name = projectNameBox.Text.Trim();
        project.LeftEar = leftEarBox.Text.Trim();
        project.RightEar = rightEarBox.Text.Trim();
        project.SaveLocation = location;
        foreach (var binding in flagSettings.Values) binding.Write(project, binding.IsOn);
        UpdatePlacementButtons();
        if (placementSide != null && !PlacementIsCurrent()) EndPlacement();
        project.Settings.ScanPreparation.ScanPath = scanPathBox.Text.Trim();
        if (!SamePath(previousScanPath, project.Settings.ScanPreparation.ScanPath) && !string.IsNullOrWhiteSpace(project.Settings.ScanPreparation.ScanPath))
        {
            project.Settings.ScanPreparation.OriginalScanPath = project.Settings.ScanPreparation.ScanPath;
            project.Settings.ScanPreparation.ReviewedLeft = null;
            project.Settings.ScanPreparation.ReviewedRight = null;
        }
        project.Settings.Preprocessing.EvaluationGrid = evaluationGridBox.Text.Trim();
        project.Settings.Preprocessing.TorsoMode = SelectedTorsoMode;
        project.Settings.Preprocessing.EarCanalCloserMode = SelectedCanalClosure;
        project.Settings.Preprocessing.EarCutMode = SelectedEarCut;
        foreach (var key in acousticChoices.Keys.Concat(acousticFlags.Keys)) ProjectDocument.Acoustic(project).Set(key, AcousticControlValue(key));
        UpdateAcousticControls();
        project.Settings.Postprocessing ??= new PostprocessingSettings();
        foreach (var binding in textSettings.Values)
            if (!HasInvalidSettingDraft(binding.Control) && (!HasSettingDraft(binding.Control) || committingSettingInputs.Contains(binding.Control))) binding.Write(project, binding.Control.Text);
        samplingRateBox.Text = project.Settings.Postprocessing.SamplingRate;
        UpdatePostprocessingControls();
        InvalidateManualPositions(project);
        Persist();
        var inputMeshesChanged = !string.Equals(previousLeftEar, project.LeftEar, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previousRightEar, project.RightEar, StringComparison.OrdinalIgnoreCase);
        if (inputMeshesChanged && placementSide == null &&
            (string.IsNullOrWhiteSpace(project.LeftEar) || string.IsNullOrWhiteSpace(project.RightEar) ||
             File.Exists(project.LeftEar) || File.Exists(project.RightEar)))
            RefreshArtifacts();
        else
            RefreshGeometry();
        RefreshProjectList();
        RefreshPipelineStatus();
    }

    void UpdatePostprocessingControls() => samplingRateBox.IsEnabled = resampleHrirsBox.IsOn;

    void BezierPPMSettingChanged(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(HandleSettingChangeAsync("project.use_bezierppm"), "Change Mesh2PPM", selectedProject);

    readonly Dictionary<Guid, Grid> folderRows = [];
    bool reconcilingProjectRows;

    void RefreshProjectList()
    {
        var projectScroll = FindDescendant<ScrollViewer>(projectList);
        var projectScrollOffset = projectScroll?.VerticalOffset ?? 0;
        var desired = new List<object>();
        void AddProject(ProjectRecord project)
        {
            if (!projectRows.TryGetValue(project.Id, out var ui)) ui = AddProjectListRow(project);
            ui.Root.Margin = new Thickness(project.FolderId != null ? 25 : 8, 7, 8, 7);
            desired.Add(ui.Root);
        }
        foreach (var project in projects.Where(p => p.FolderId == null)) AddProject(project);
        foreach (var folder in registry.Folders)
        {
            if (!folderRows.TryGetValue(folder.Id, out var row)) folderRows[folder.Id] = row = BuildProjectFolderRow(folder);
            var toggle = (Button)row.Children[0];
            ((FontIcon)toggle.Content).Glyph = folder.IsExpanded ? "\uE70D" : "\uE76C";
            AutomationProperties.SetName(toggle, (folder.IsExpanded ? "Collapse " : "Expand ") + folder.Name);
            ToolTipService.SetToolTip(toggle, folder.IsExpanded ? "Collapse folder" : "Expand folder");
            ((TextBlock)row.Children[1]).Text = folder.Name;
            desired.Add(row);
            if (folder.IsExpanded)
                foreach (var project in projects.Where(p => p.FolderId == folder.Id)) AddProject(project);
        }
        reconcilingProjectRows = true;
        try
        {
            StableRows.Reconcile(projectList.Items, desired, item => item is FrameworkElement { Tag: ProjectFolder });
            if (selectedProject != null && projectRows.TryGetValue(selectedProject.Id, out var selectedRow) && projectList.Items.Contains(selectedRow.Root))
                projectList.SelectedItem = selectedRow.Root;
        }
        finally { reconcilingProjectRows = false; }
        if (projectScroll != null)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                projectScroll.ChangeView(null, Math.Min(projectScrollOffset, projectScroll.ScrollableHeight), null, true));
        foreach (var id in projectRows.Keys.Where(id => projects.All(p => p.Id != id)).ToArray()) projectRows.Remove(id);
        foreach (var id in folderRows.Keys.Where(id => registry.Folders.All(f => f.Id != id)).ToArray()) folderRows.Remove(id);
        RefreshProjectRows();
    }

    void RefreshProjectRows()
    {
        foreach (var project in projects.OrderByDescending(project => project == selectedProject))
        {
            project.IsRunning = runs.ContainsKey(project.Id);
            project.StatusText = runs.TryGetValue(project.Id, out var active) ? active.Stage.Title + ": Running" : CurrentStatus(project)?.Summary ?? "";
            if (!projectRows.TryGetValue(project.Id, out var ui)) continue;
            ui.Name.Text = project.Name; ui.Status.Text = project.StatusText;
            ui.Name.Foreground = primaryTextBrush; ui.Status.Foreground = mutedTextBrush;
            ui.Spinner.IsActive = project.IsRunning;
            ui.Spinner.Visibility = project.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    ProjectRowUi AddProjectListRow(ProjectRecord project)
    {
        async Task<bool> SelectForActionAsync()
        {
            if (!await ConfirmCancelAlignmentAsync() || !projects.Contains(project) || shutdownCleanupDone) return false;
            SelectProjectFromContext(project);
            return selectedProject == project;
        }
        var ui = new ProjectRowUi(project, SelectForActionAsync, RenameProjectFromContext, DuplicateProject, RemoveProject, MoveProjectToFolder, registry.Folders, project.FolderId != null);
        ui.Root.Tapped += (_, _) => SelectProjectFromContext(project);
        ui.Root.CanDrag = true;
        ui.Root.AllowDrop = true;
        ui.Root.DragStarting += ProjectDragStarting;
        ui.Root.DragOver += ProjectFolderDragOver;
        ui.Root.Drop += async (_, args) =>
        {
            if (!args.DataView.Contains(StandardDataFormats.Text)) return;
            var text = await args.DataView.GetTextAsync();
            if (Guid.TryParse(text, out var id) && id != project.Id && projects.FirstOrDefault(item => item.Id == id) is ProjectRecord moving)
                MoveProjectToFolder(moving, project.FolderId);
        };
        projectRows[project.Id] = ui;
        return ui;
    }

    void ToggleProjectFolder(ProjectFolder folder) { folderNameClickTimer?.Stop(); folderNameClickTimer = null; folder.IsExpanded = !folder.IsExpanded; Persist(); RefreshProjectList(); }

    Grid BuildProjectFolderRow(ProjectFolder folder)
    {
        var row = new Grid { Height = 34, Margin = new Thickness(2, 4, 2, 4), Tag = folder, Background = new SolidColorBrush(Colors.Transparent), AllowDrop = true };
        row.DragOver += ProjectFolderDragOver;
        row.Drop += ProjectFolderDrop;
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var toggle = new Button { Content = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), Glyph = folder.IsExpanded ? "\uE70D" : "\uE76C", FontSize = 12 },
            Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Tag = folder };
        AutomationProperties.SetName(toggle, (folder.IsExpanded ? "Collapse " : "Expand ") + folder.Name);
        ToolTipService.SetToolTip(toggle, folder.IsExpanded ? "Collapse folder" : "Expand folder");
        toggle.Click += (_, _) => ToggleProjectFolder(folder);
        row.Tapped += (_, args) =>
        {
            for (DependencyObject? item = args.OriginalSource as DependencyObject; item != null && !ReferenceEquals(item, row); item = VisualTreeHelper.GetParent(item))
                if (item is Button or TextBox) return;
            ToggleProjectFolder(folder); args.Handled = true;
        };
        row.Children.Add(toggle);
        var title = new TextBlock { Text = folder.Name, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(title, 1);
        row.Children.Add(title);
        title.Tapped += (_, args) => { DeferFolderNameClick(folder); args.Handled = true; };
        title.DoubleTapped += (_, args) => { BeginFolderNameEdit(folder); args.Handled = true; };
        row.KeyDown += (_, args) => { if (args.Key == VirtualKey.F2 && editingProjectFolder == null) { BeginFolderNameEdit(folder); args.Handled = true; } };
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "Rename Folder" };
        rename.Click += (_, _) => BeginFolderNameEdit(folder);
        var remove = new MenuFlyoutItem { Text = "Remove Folder" };
        remove.Click += (_, _) => RemoveProjectFolder(folder);
        menu.Items.Add(rename);
        menu.Items.Add(remove);
        row.ContextFlyout = menu;
        return row;
    }

    void LoadSelectedProjectLog()
    {
        logText.Text = selectedProject != null && projectLogs.TryGetValue(selectedProject.Id, out var value) ? value : "";
        if (selectedProject is { } project && (!technicalLogPaths.TryGetValue(project.Id, out var path) || !File.Exists(path)) && LatestTechnicalLogPath(project) is string latest)
            technicalLogPaths[project.Id] = latest;
        RefreshTechnicalLogButton();
        RestoreLogScroll(0, true);
    }

    void RefreshTechnicalLogButton()
    {
        if (technicalLogButton == null) return;
        technicalLogButton.IsEnabled = selectedProject != null
            && technicalLogPaths.TryGetValue(selectedProject.Id, out var path)
            && File.Exists(path);
    }

    void OpenTechnicalLogClicked(object sender, RoutedEventArgs e)
    {
        if (selectedProject == null || !technicalLogPaths.TryGetValue(selectedProject.Id, out var path) || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception error) { AppendLog("Could not open the log: " + error.Message, selectedProject.Id); }
    }

    void RefreshModelOptions()
    {
        modelPicker.Items.Clear();
        var resources = Path.Combine(packageRoot, "HRTFCalculation", "Inference", "resources");
        foreach (var path in Directory.Exists(resources) ? Directory.GetFiles(resources, "*.yaml").OrderBy(NaturalModelSortKey, StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>())
            modelPicker.Items.Add(Path.GetFileNameWithoutExtension(path));
    }

    static string NaturalModelSortKey(string path) => Regex.Replace(Path.GetFileNameWithoutExtension(path), "\\d+", match => match.Value.PadLeft(12, '0'), RegexOptions.CultureInvariant);

    void SelectModel(ProjectRecord? project)
    {
        if (project == null || modelPicker.Items.Count == 0)
            return;
        var name = ModelName(project.Settings.Inference.ModelConfig);
        modelPicker.SelectedItem = modelPicker.Items.Cast<object>().FirstOrDefault(x => string.Equals(x.ToString(), name, StringComparison.OrdinalIgnoreCase)) ?? modelPicker.Items[0];
    }

    string ModelName(string path) => Path.GetFileNameWithoutExtension(path);

    void ModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loading || selectedProject == null || modelPicker.SelectedItem is not string name)
            return;
        _ = ObserveUiTaskAsync(HandleSettingChangeAsync("inference.model"), "Change model", selectedProject);
    }

    void CreateProjectClicked(object sender, RoutedEventArgs e) => CreateProject();
    void CreateProjectFolderClicked(object sender, RoutedEventArgs e) => BeginFolderNameEdit();
    void ImportProjectClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ImportProjectAsync(), "Import project", selectedProject);
    void DuplicateProjectClicked(object sender, RoutedEventArgs e) => DuplicateProject();
    void RemoveProjectClicked(object sender, RoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox { IsReadOnly: false }) return;
        RemoveProject();
    }

    void RemoveProjectFolder(ProjectFolder folder)
    {
        foreach (var project in projects.Where(p => p.FolderId == folder.Id)) project.FolderId = null;
        registry.Folders.RemoveAll(f => f.Id == folder.Id);
        Persist();
        RefreshProjectList();
    }

    void MoveProjectToFolder(ProjectRecord project, Guid? folderId)
    {
        if (folderId != null && registry.Folders.All(folder => folder.Id != folderId)) return;
        project.FolderId = folderId;
        if (folderId is Guid id)
        {
            var folder = registry.Folders.FirstOrDefault(item => item.Id == id);
            if (folder != null) folder.IsExpanded = true;
        }
        Persist();
        RefreshProjectList();
    }

    void ProjectDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is FrameworkElement { Tag: ProjectRecord project })
        {
            args.Data.SetText(project.Id.ToString());
            args.AllowedOperations = DataPackageOperation.Move;
        }
    }

    void ProjectFolderDragOver(object sender, DragEventArgs args) => args.AcceptedOperation = DataPackageOperation.Move;

    async void ProjectFolderDrop(object sender, DragEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: ProjectFolder folder } || !args.DataView.Contains(StandardDataFormats.Text)) return;
        var text = await args.DataView.GetTextAsync();
        if (Guid.TryParse(text, out var id) && projects.FirstOrDefault(project => project.Id == id) is ProjectRecord project)
            MoveProjectToFolder(project, folder.Id);
    }

    void BeginScanAlignmentClicked(object sender, RoutedEventArgs e) =>
        _ = ObserveUiTaskAsync(BeginScanAlignmentAsync(), "Open scan alignment", selectedProject);

    async Task BeginScanAlignmentAsync()
    {
        var project = selectedProject;
        if (project == null) return;
        if (ProjectBusy(project.Id))
        {
            AppendLog("Wait for the running project stage to finish before aligning its scan.", project.Id);
            return;
        }
        var source = ResolveAlignmentSource(project);
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            var dialog = new ContentDialog
            {
                Title = "Original head scan needed",
                Content = string.IsNullOrWhiteSpace(source) ? "Choose the original full-head scan to start alignment."
                    : $"Could not find the original scan: {source}",
                PrimaryButtonText = "Choose scan…", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || selectedProject != project) return;
            if (!await ChoosePathAsync(scanPathBox, false, source, path => !IsGeneratedAlignment(project, path))) return;
            if (selectedProject != project || ProjectBusy(project.Id)) return;
            var replacement = ResolveAlignmentSource(project);
            if (!File.Exists(replacement)) return;
            source = replacement;
        }
        if (string.IsNullOrWhiteSpace(project.SaveLocation))
        {
            AppendLog("Choose a save location before saving the aligned scan.", project.Id);
            return;
        }
        ResetScanAlignmentPicks();
        alignmentSessionSource = source;
        alignmentSessionProject = project.Id;
        alignmentTools = EffectiveTools();
        if (placementSide != null) EndPlacement();
        scanAlignmentMode = true;
        RefreshViewerAxes();
        artifactPicker.IsEnabled = false;
        alignScanButton.IsEnabled = false;
        UpdateAlignmentInstruction();
        UpdateAlignmentGuide();
        scanAlignmentBorder.Visibility = Visibility.Visible;
        SelectAlignmentArtifact(new Artifact("Full-head scan alignment", source));
        if (currentMesh != null && SamePath(currentMesh.Path, source)) UpdateAlignmentAxes();
        RefreshWorkflow();
    }

    void EndScanAlignment()
    {
        if (alignmentSaving) return;
        alignmentSessionProject = null;
        alignmentSessionSource = null;
        alignmentTools = null;
        scanAlignmentMode = false;
        RefreshViewerAxes();
        artifactPicker.IsEnabled = true;
        scanAlignmentBorder.Visibility = Visibility.Collapsed;
        meshViewport.ShowCoordinateSystem = appPreferences.ShowAxes;
        ResetScanAlignmentPicks();
        alignmentLoadingRing.IsActive = false;
        alignmentLoadingRing.Visibility = Visibility.Collapsed;
        alignScanButton.IsEnabled = true;
    }

    void ResetScanAlignmentPicks()
    {
        if (alignmentSaving) return;
        ClearAlignmentPreview();
        scanAlignmentLandmarks.Clear();
        alignmentLandmarkSlot = 0;
        RefreshAlignmentMarkers();
        UpdateAlignmentInstruction();
        UpdateAlignmentGuide();
    }

    static readonly (string Id, string Title, string Instruction, Color4 Color)[] AlignmentLandmarks =
    [
        ("left_orbitale", "Left orbital rim", "Click the lowest point on the lower orbital rim (the bone just below the left eye).", new(1f, 0.2f, 0.2f, 1f)),
        ("right_orbitale", "Right orbital rim", "Click the lowest point on the lower orbital rim (the bone just below the right eye).", new(1f, 0.6f, 0.1f, 1f)),
        ("left_ear_canal_entrance", "Left ear canal", "Click the entrance to the left ear canal.", new(0.2f, 0.45f, 1f, 1f)),
        ("right_ear_canal_entrance", "Right ear canal", "Click the entrance to the right ear canal.", new(0.2f, 0.9f, 0.35f, 1f)),
        ("nose_tip", "Nose tip", "Click the tip of the nose (its most forward point).", new(0.7f, 0.35f, 0.95f, 1f))
    ];
    readonly Grid alignmentGuide = new() { ColumnSpacing = 6, MaxWidth = 390, HorizontalAlignment = HorizontalAlignment.Left };
    int alignmentLandmarkSlot;

    void UpdateAlignmentInstruction()
    {
        scanAlignmentStatus.Text = pendingAlignment != null
            ? "Inspect the alignment. Select a landmark picture to adjust its pick."
            : AlignmentLandmarks[alignmentLandmarkSlot].Instruction;
    }

    void UpdateAlignmentGuide()
    {
        if (alignmentGuide.Children.Count == 0)
            for (var index = 0; index < AlignmentLandmarks.Length; index++)
            {
                var (id, title, instruction, _) = AlignmentLandmarks[index];
                var slot = index;
                var item = new Grid { RowSpacing = 3 };
                item.RowDefinitions.Add(new RowDefinition { Height = new GridLength(70) });
                item.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var path = Path.Combine(packageRoot, "AlignmentLandmarks", id + ".png");
                if (File.Exists(path))
                    item.Children.Add(new Image { Source = new BitmapImage(new Uri(path)), MaxWidth = 70, MaxHeight = 70, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top });
                var caption = new TextBlock { Text = title, FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
                Grid.SetRow(caption, 1);
                item.Children.Add(caption);
                var button = new Button
                {
                    Content = item, Padding = new Thickness(3), BorderThickness = new Thickness(2),
                    HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
                };
                AutomationProperties.SetHelpText(button, instruction);
                ToolTipService.SetToolTip(button, instruction);
                AutomationProperties.SetName(button, title);
                button.Click += (_, _) => SelectAlignmentLandmark(slot);
                alignmentGuide.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(button, index);
                alignmentGuide.Children.Add(button);
            }
        for (var index = 0; index < alignmentGuide.Children.Count; index++)
        {
            var button = (Button)alignmentGuide.Children[index];
            var current = pendingAlignment == null && index == alignmentLandmarkSlot;
            button.IsEnabled = index <= scanAlignmentLandmarks.Count && !alignmentSaving && !alignmentPreviewing && !alignmentLoadingRing.IsActive;
            button.Opacity = current || index < scanAlignmentLandmarks.Count ? 1 : 0.5;
            button.ClearValue(Control.BorderBrushProperty);
            if (current)
            {
                var color = AlignmentLandmarks[index].Color;
                button.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, (byte)(color.Red * 255), (byte)(color.Green * 255), (byte)(color.Blue * 255)));
            }
        }
    }

    void SelectAlignmentLandmark(int slot)
    {
        if (!scanAlignmentMode || alignmentSaving || alignmentPreviewing || alignmentLoadingRing.IsActive
            || alignmentDiscardPromptOpen || slot > scanAlignmentLandmarks.Count || alignmentSessionSource is not string source) return;
        alignmentLandmarkSlot = slot;
        if (pendingAlignment != null)
        {
            var preview = Path.Combine(alignmentWorkspace!, "aligned.ply");
            ClearAlignmentPreview();
            SelectAlignmentArtifact(new Artifact("Full-head scan alignment", source));
            if (artifacts.FirstOrDefault(item => SamePath(item.Path, preview)) is { } discarded) artifacts.Remove(discarded);
        }
        if (!alignmentLoadingRing.IsActive)
        {
            RefreshAlignmentMarkers();
            UpdateAlignmentInstruction();
        }
        UpdateAlignmentGuide();
        UpdateAlignmentSaveEnabled();
    }

    Task ApplyScanAlignmentAsync() => PreviewOrSaveAlignmentAsync();

    async Task ImportProjectAsync()
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder != null && !shutdownCleanupDone) await ImportProjectFolderAsync(folder.Path);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            await ShowDialogAsync(new ContentDialog { Title = "Could not import project", Content = error.Message, CloseButtonText = "OK" });
        }
    }

    async Task ImportProjectFolderAsync(string folder)
    {
        if (projectsBeingRemoved.Count != 0) throw new IOException("Wait for project removal before importing another folder.");
        if (!await ConfirmCancelAlignmentAsync()) return;
        if (ExistingProjectRoot(folder) is { } existing) { SelectProjectFromContext(existing); return; }
        var project = NewProject(projects.Count + 1);
        project.Name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        project.SaveLocation = folder;
        project.InputHandling = InputHandling.Reference; project.FolderProvenance = "Imported";
        project.LeftEar = ImportedMesh(folder, "Left");
        project.RightEar = ImportedMesh(folder, "Right");
        project.Settings.Inference.UsePredictionsForPreprocessing = false;
        await TryReadProjectSettingsAsync(project);
        if (ExistingProjectRoot(folder) is { } duplicate) { SelectProjectFromContext(duplicate); return; }
        if (shutdownCleanupDone || projectsBeingRemoved.Count != 0) return;
        projects.Add(project);
        failedStages[project.Id] = [];
        selectedProject = project;
        Persist();
        RefreshProjectList();
        LoadSelectedProject();
        RefreshArtifacts();
        AppendLog("Imported project.", project.Id);
    }

    async Task TryReadProjectSettingsAsync(ProjectRecord project)
    {
        var path = Path.Combine(project.SaveLocation, "Project Settings.yaml");
        if (!File.Exists(path)) { project.SettingsRevision = null; return; }
        var result = await RequestPythonAsync("project", new { action = "load", path, folder = project.SaveLocation, as_saved = true });
        if (result.TryGetProperty("warnings", out var notices))
            foreach (var notice in notices.EnumerateArray()) AppendLog(notice.GetString(), project.Id);
        var root = System.Text.Json.Nodes.JsonNode.Parse(result.GetProperty("config").GetRawText())!.AsObject();
        ProjectDocument.Restore(project, root);
        project.SettingsRevision = result.TryGetProperty("revision", out var revision) ? revision.GetString() : null;
        project.Settings.Preprocessing.SourcePositionInputLeft = null;
        project.Settings.Preprocessing.SourcePositionInputRight = null;
        if (root["preprocessing"]?["source_position_input_left"] is null && root["preprocessing"]?["source_position_input_right"] is null) return;
        var status = new ProjectStatus(await RequestPythonAsync("project", StatusRequest(project)));
        foreach (var side in new[] { "left", "right" })
        {
            if (root["preprocessing"]?["source_position_input_" + side] is not System.Text.Json.Nodes.JsonArray a || a.Count != 3) continue;
            var mesh = status.PreprocessingMesh(side);
            if (mesh == null) continue;
            var pos = new ManualMicrophonePosition { X = a[0]!.GetValue<double>(), Y = a[1]!.GetValue<double>(), Z = a[2]!.GetValue<double>(), MeshPath = mesh, MeshIdentity = MeshIdentity(mesh) };
            if (side == "left") project.Settings.Preprocessing.SourcePositionInputLeft = pos; else project.Settings.Preprocessing.SourcePositionInputRight = pos;
        }
    }

    string ImportedMesh(string folder, string side)
    {
        var candidates = new[] { Path.Combine(folder, "Input", side), Path.Combine(folder, "Intermediates", side), Path.Combine(folder, $"Target STL {side}"), Path.Combine(folder, $"Prediction STL {side}"), folder };
        foreach (var candidate in candidates)
        {
            if (Directory.Exists(candidate))
            {
                var file = Directory.EnumerateFiles(candidate).Where(IsMesh).OrderBy(x => x).FirstOrDefault();
                if (file != null)
                    return file;
            }
        }
        return "";
    }

    async void CreateProject()
    {
        if (!await ConfirmCancelAlignmentAsync()) return;
        var project = NewProject(projects.Count + 1);
        try { await ApplyNewProjectDefaultsAsync(project); }
        catch (Exception error)
        {
            await ShowDialogAsync(new ContentDialog { Title = "Could not create project", Content = error.Message, CloseButtonText = "OK" });
            return;
        }
        if (shutdownCleanupDone) return;
        projects.Add(project);
        failedStages[project.Id] = [];
        selectedProject = project;
        Persist();
        RefreshProjectList();
        LoadSelectedProject();
        RefreshArtifacts();
    }

    void DuplicateProject() => _ = ObserveUiTaskAsync(DuplicateSelectedProjectAsync(), "Duplicate project", selectedProject);

    ProjectRecord NewProject(int index)
    {
        var resources = Path.Combine(packageRoot, "HRTFCalculation", "Inference", "resources");
        return new ProjectRecord { Name = "Project " + index, Settings = new ProjectSettings { Inference = new InferenceSettings { ModelConfig = Path.Combine(resources, "Local 3 Views.yaml"), ModelCheckpoint = Path.Combine(resources, "Local 3 Views.pth") } } };
    }

    async void RemoveProject()
    {
        if (selectedProject is not { } project || !projectsBeingRemoved.Add(project.Id)) return;
        try
        {
            if (ProjectBusy(project.Id))
            {
                await ShowProjectRemovalErrorAsync("Wait for the project task to finish before removing this project.");
                return;
            }

            using var reservation = projectOperations.TryReserve(project.Id);
            if (reservation == null) return;
            var snapshot = projects.Select(Clone).ToArray();
            var initial = Clone(project);
            var plan = await SharedFolderPlanAsync(await Task.Run(() => PlanRemoval(initial)), initial, snapshot);
            var confirmation = new ContentDialog
            {
                Title = $"Remove {project.Name}?",
                Content = $"Save location: {project.SaveLocation}\n\n{plan.Reason}",
                PrimaryButtonText = "Remove from list",
                SecondaryButtonText = plan.CanRecycle ? "Recycle folder" : "",
                CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            var choice = await ShowDialogAsync(confirmation);
            if (choice == ContentDialogResult.None || !projects.Contains(project) || shutdownCleanupDone) return;
            if (choice == ContentDialogResult.Secondary)
            {
                while (outputScans.Contains(project.Id)) await Task.Delay(100);
                var roots = projects.Select(Clone).ToArray(); var frozen = Clone(project);
                var rechecked = await SharedFolderPlanAsync(await Task.Run(() => PlanRemoval(frozen)), frozen, roots);
                if (!rechecked.CanRecycle || rechecked.Root != plan.Root || rechecked.Identity != plan.Identity ||
                    rechecked.SettingsRevision != plan.SettingsRevision)
                    throw new IOException("The folder changed after confirmation. Remove it from the list instead.");
                await RequestPythonAsync("project", new {
                    action = "recycle", path = plan.Root, identity = plan.Identity, owned = plan.SettingsRevision == null,
                    settings_revision = plan.SettingsRevision, other_projects = OtherProjects(frozen, roots)
                });
            }

            projectLogs.Remove(project.Id);
            technicalLogPaths.Remove(project.Id);
            projectLogKeyIndices.Remove(project.Id);
            viewerStates.Remove(project.Id);
            failedStages.Remove(project.Id);
            queuedStages.Remove(project.Id);
            knownOutputs.Remove(project.Id);
            lastOutputScan.Remove(project.Id);
            projects.Remove(project);
            SaveProjectLogs();
            selectedProject = projects.FirstOrDefault();
            Persist();
            RefreshProjectList();
            LoadSelectedProject();
            RefreshArtifacts();
            if (selectedProject == null) CreateProject();
        }
        catch (Exception error) { AppendLog("Project removal failed: " + error, project.Id); await ShowProjectRemovalErrorAsync(error.Message); }
        finally { projectsBeingRemoved.Remove(project.Id); }
    }

    async Task ShowProjectRemovalErrorAsync(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "Could not remove project",
            Content = message,
            CloseButtonText = "OK",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot
        };
        await ShowDialogAsync(dialog);
    }

    void BrowseLeftEarClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ChoosePathAsync(leftEarBox, false), "Choose location", selectedProject);
    void BrowseRightEarClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ChoosePathAsync(rightEarBox, false), "Choose location", selectedProject);
    void BrowseScanClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ChoosePathAsync(scanPathBox, false), "Choose location", selectedProject);
    void BrowseSaveLocationClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ChoosePathAsync(saveLocationBox, true), "Choose location", selectedProject);
    void BrowseEvaluationGridClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ChoosePathAsync(evaluationGridBox, true), "Choose location", selectedProject);

    static string? ExistingPickerFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var full = Path.GetFullPath(path.Trim());
            var candidate = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            while (!string.IsNullOrWhiteSpace(candidate) && !Directory.Exists(candidate))
                candidate = Path.GetDirectoryName(candidate);
            return candidate;
        }
        catch { return null; }
    }

    static void ConfigurePickerStart(object picker, string? currentPath)
    {
        var folder = ExistingPickerFolder(currentPath);
        if (picker is FileOpenPicker filePicker)
        {
            filePicker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            if (folder != null) filePicker.SettingsIdentifier = "Pinna2HRTF:" + folder;
        }
        else if (picker is FolderPicker folderPicker)
        {
            folderPicker.SuggestedStartLocation = PickerLocationId.ComputerFolder;
            if (folder != null) folderPicker.SettingsIdentifier = "Pinna2HRTF:" + folder;
        }
    }

    async Task<bool> ChoosePathAsync(TextBox box, bool folder, string? startAt = null, Func<string, bool>? accept = null)
    {
        var project = selectedProject; var previous = box.Text;
        var path = folder ? await PickFolderAsync(startAt ?? previous) : await PickFileAsync(startAt ?? previous);
        if (path != null && selectedProject == project && box.Text == previous && !shutdownCleanupDone && (project == null || !ProjectBusy(project.Id))
            && (accept == null || accept(path)))
        {
            box.Text = path;
            await CommitSettingInputAsync(box);
            return true;
        }
        return false;
    }

    async Task<string?> PickFileAsync(string? currentPath = null)
    {
        var native = NativeFileDialog.Pick(WindowNative.GetWindowHandle(this), ExistingPickerFolder(currentPath), false);
        if (native != null) return native.Length == 0 ? null : native;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        ConfigurePickerStart(picker, currentPath);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    async Task<string?> PickFolderAsync(string? currentPath = null)
    {
        var native = NativeFileDialog.Pick(WindowNative.GetWindowHandle(this), ExistingPickerFolder(currentPath), true);
        if (native != null) return native.Length == 0 ? null : native;
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        ConfigurePickerStart(picker, currentPath);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    void RefreshArtifacts()
    {
        RefreshGeometry();
        if (placementSide != null || scanAlignmentMode) return;
        if (selectedProject == null)
        {
            artifacts.Clear();
            ResetViewer();
            return;
        }
        var selectedPath = viewerStates.TryGetValue(selectedProject.Id, out var state) ? state.SelectedArtifactPath : null;
        var selectedKey = state?.SelectedArtifactKey;
        refreshingArtifacts = true;
        artifacts.Clear();
        foreach (var artifact in ArtifactsFor(selectedProject).Where(x => x.Exists))
            artifacts.Add(artifact);
        artifactPicker.SelectedItem = artifacts.FirstOrDefault(x => x.Key == selectedKey && SamePath(x.Path, selectedPath))
            ?? artifacts.FirstOrDefault(x => SamePath(x.Path, selectedPath)) ?? artifacts.FirstOrDefault(x => !x.IsHeadPreview);
        refreshingArtifacts = false;
        if (artifactPicker.SelectedItem is Artifact selected)
            OpenArtifact(selected);
        else
            ResetViewer();
        RefreshProjectList();
    }

    List<Artifact> ArtifactsFor(ProjectRecord project)
    {
        var list = CurrentStatus(project)?.Artifacts.Select(x => x.IsHeadPreview ? x with { Path = HeadPreviewPath(project) } : x).ToList() ?? new List<Artifact>();
        if (list.Count == 0)
        {
            var scan = project.Settings.ScanPreparation;
            if (scan.Enabled && !string.IsNullOrWhiteSpace(scan.ScanPath)) list.Add(new Artifact("Head scan", scan.ScanPath, Key: "scan", Group: "scan"));
            if (!scan.Enabled && !string.IsNullOrWhiteSpace(project.LeftEar)) list.Add(new Artifact("Left input ear", project.LeftEar, "left", Key: "input-left", Group: "input"));
            if (!scan.Enabled && !string.IsNullOrWhiteSpace(project.RightEar)) list.Add(new Artifact("Right input ear", project.RightEar, "right", Key: "input-right", Group: "input"));
        }
        return list;
    }

    void SelectAlignmentArtifact(Artifact artifact)
    {
        var listed = artifacts.FirstOrDefault(item => SamePath(item.Path, artifact.Path));
        if (listed == null) { artifacts.Add(artifact); listed = artifact; }
        refreshingArtifacts = true;
        try { artifactPicker.SelectedItem = listed; }
        finally { refreshingArtifacts = false; }
        if (currentMesh != null && SamePath(currentMesh.Path, listed.Path) && SamePath(selectedArtifactPath, listed.Path)) return;
        OpenArtifact(listed);
    }

    void ArtifactSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!refreshingArtifacts && placementSide == null && artifactPicker.SelectedItem is Artifact artifact)
            OpenArtifact(artifact);
    }

    void OpenArtifact(Artifact artifact)
    {
        if (IsRetainedAlignmentMesh(artifact)) return;
        if (artifact.IsHeadPreview) { RequestHeadPreview(true); return; }
        if (artifact.IsHRTF) { OpenHRTFArtifact(artifact); return; }
        if (artifact.IsPressure && pressureLifetime != null && SamePath(selectedArtifactPath, artifact.Path)) return;
        ShowPreviewLoading(null);
        if (currentMesh != null && selectedArtifactPath != null &&
            SamePath(currentMesh.Path, selectedArtifactPath))
            SaveMeshCamera();
        if (!(scanAlignmentMode && currentMesh != null && artifact.IsMesh)) ResetViewer();
        if (scanAlignmentMode && artifact.IsMesh && currentMesh == null) viewerPlaceholder.Text = "Loading head scan…";
        selectedArtifactPath = artifact.Path;
        selectedArtifactSide = ArtifactSide(artifact);
        RememberSelectedArtifact(artifact.Path);
        selectedArtifactText.Text = Path.GetFileName(artifact.Path);
        UpdatePlacementButtons();
        if (artifact.IsPressure)
        {
            _ = ObserveUiTaskAsync(OpenPressureViewerAsync(artifact), "Pressure viewer", selectedProject);
            return;
        }
        if (artifact.IsImage)
        {
            try { imagePreview.Source = new BitmapImage(new Uri(artifact.Path)); imagePreview.Visibility = Visibility.Visible; viewerPlaceholder.Visibility = Visibility.Collapsed; }
            catch (Exception error) { AppendLog("Cannot open image: " + error.Message); }
            return;
        }
        if (artifact.IsMesh)
        {
            _ = ObserveUiTaskAsync(OpenMeshAsync(artifact), "Mesh viewer", selectedProject);
            return;
        }
        viewerPlaceholder.Text = artifact.IsText ? SafeReadText(artifact.Path) : "Preview unavailable for " + Path.GetFileName(artifact.Path);
        viewerPlaceholder.Visibility = Visibility.Visible;
    }

    async Task OpenMeshAsync(Artifact artifact)
    {
        meshLoadCancellation?.Cancel();
        meshLoadCancellation?.Dispose();
        meshLoadCancellation = new CancellationTokenSource();
        var cancellation = meshLoadCancellation.Token;
        var generation = ++meshLoadGeneration;
        if (scanAlignmentMode)
        {
            alignmentLoadingRing.IsActive = true;
            alignmentLoadingRing.Visibility = Visibility.Visible;
            scanAlignmentStatus.Text = pendingAlignment == null ? "Loading head scan…" : "Loading alignment preview…";
            UpdateAlignmentGuide();
        }
        else { RemoveMeshVisuals(); ShowPreviewLoading("Loading mesh…"); }
        try
        {
            var loaded = await Task.Run(() => MeshLoader.Load(artifact.Path), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (generation != meshLoadGeneration || !string.Equals(selectedArtifactPath, artifact.Path, StringComparison.OrdinalIgnoreCase)) return;
            for (var attempt = 0; attempt < 40 && (!viewportReady || meshViewport.RenderHost == null); attempt++)
                await Task.Delay(25);
            cancellation.ThrowIfCancellationRequested();
            if (generation != meshLoadGeneration || !SamePath(selectedArtifactPath, artifact.Path)) return;
            if (!viewportReady || meshViewport.RenderHost == null || meshViewport.Items == null)
                throw new InvalidOperationException("The 3D viewport render host is not ready yet.");
            RemoveMeshVisuals();
            currentMesh = loaded;
            UpdateAlignmentAxes();
            var isEarSurface = placementSide != null || artifact.IsEarSurface;
            meshVisual = new MeshGeometryModel3D
            {
                Geometry = currentMesh.Geometry, CullMode = SharpDX.Direct3D11.CullMode.None,
                Material = new PhongMaterial
                {
                    EnableFlatShading = isEarSurface,
                    AmbientColor = new Color4(0.18f, 0.22f, 0.22f, 1),
                    DiffuseColor = new Color4(0.48f, 0.68f, 0.66f, 1),
                    EmissiveColor = new Color4(0.035f, 0.045f, 0.045f, 1),
                    SpecularColor = new Color4(0.12f, 0.14f, 0.14f, 1), SpecularShininess = 12
                }
            };
            meshVisual.RenderWireframe = false;
            meshVisual.WireframeColor = ColorHelper.FromArgb(65, 31, 56, 56);
            meshViewport.Items.Add(meshVisual);
            meshVisuals.Add(meshVisual);
            RefreshViewerAxes();
            AddMicrophoneMarker(artifact.Path);
            RefreshAlignmentMarkers();
            var hasSavedCamera = HasSavedMeshCamera();
            ResetMeshCamera();
            if (!hasSavedCamera)
            {
                var isStl = string.Equals(Path.GetExtension(artifact.Path), ".stl", StringComparison.OrdinalIgnoreCase);
                ZoomExtentsWithoutAlignmentAxes(isStl);
                if (isStl) ZoomOutMeshCamera(2.8);
            }
            viewerPlaceholder.Visibility = Visibility.Collapsed;
            viewerInteractionHint.Visibility = Visibility.Visible;
            resetViewButtonHost.Visibility = Visibility.Visible;
            meshViewport.Visibility = Visibility.Visible;
            UpdatePlacementButtons();
            if (scanAlignmentMode) UpdateAlignmentInstruction();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            currentMesh = null;
            RefreshViewerAxes();
            viewerInteractionHint.Visibility = Visibility.Collapsed;
            resetViewButtonHost.Visibility = Visibility.Collapsed;
            viewerPlaceholder.Text = "Could not open mesh";
            viewerPlaceholder.Visibility = Visibility.Visible;
            AppendLog("Cannot open mesh: " + error, selectedProject?.Id);
        }
        finally
        {
            if (generation == meshLoadGeneration)
            {
                ShowPreviewLoading(null);
                alignmentLoadingRing.IsActive = false;
                alignmentLoadingRing.Visibility = Visibility.Collapsed;
                if (scanAlignmentMode) UpdateAlignmentSaveEnabled();
            }
        }
    }

    string SafeReadText(string path)
    {
        try { return File.ReadAllText(path); } catch (Exception error) { return "Could not preview file: " + error.Message; }
    }

    void AddMicrophoneMarker(string meshPath)
    {
        var position = MicrophonePosition(meshPath);
        if (position == null || currentMesh == null)
            return;
        var p = currentMesh.ToDisplay(position.Value);
        microphoneVisual = new MeshGeometryModel3D { Geometry = MeshLoader.CreateSphere(p, MicrophoneMarkerDisplayRadius()), Material = new PhongMaterial { DiffuseColor = new Color4(1f, 0.58f, 0f, 1), EmissiveColor = new Color4(0.35f, 0.12f, 0f, 1) }, IsHitTestVisible = false };
        meshViewport.Items.Add(microphoneVisual);
    }

    double MicrophoneMarkerDisplayRadius()
    {
        return MicrophoneMarkerRadiusMeshUnits * (currentMesh?.Scale ?? 1.0);
    }

    void ShowPreviewLoading(string? message)
    {
        previewLoadingRing.IsActive = message != null;
        previewLoading.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        if (message != null) { previewLoadingText.Text = message; viewerPlaceholder.Visibility = Visibility.Collapsed; }
    }

    void ResetViewer()
    {
        retainedAlignmentMesh = null;
        ClosePressurePreview();
        CloseHRTFViewer();
        ShowPreviewLoading(null);
        meshLoadCancellation?.Cancel();
        meshLoadGeneration++;
        headPreviewGeneration++;
        headPreviewCancellation?.Cancel();
        headPreviewPending = false;
        headPreviewTimer?.Stop();
        alignmentLoadingRing.IsActive = false;
        alignmentLoadingRing.Visibility = Visibility.Collapsed;
        RemoveMeshVisuals();
        meshVisual = null;
        microphoneVisual = null;
        currentMesh = null;
        RefreshViewerAxes();
        imagePreview.Source = null;
        imagePreview.Visibility = Visibility.Collapsed;
        viewerInteractionHint.Visibility = Visibility.Collapsed;
        resetViewButtonHost.Visibility = Visibility.Collapsed;
        meshViewport.Visibility = Visibility.Visible;
        viewerPlaceholder.Text = "No preview selected";
        viewerPlaceholder.Visibility = Visibility.Visible;
        selectedArtifactText.Text = "Select a file to preview";
        selectedArtifactPath = null;
        selectedArtifactSide = null;
        placeLeftButton.IsEnabled = false;
        placeRightButton.IsEnabled = false;
    }

    void RemoveMeshVisuals()
    {
        if (meshViewport.Items != null)
        {
            foreach (var visual in meshVisuals.ToList()) meshViewport.Items.Remove(visual);
            if (meshVisual != null) meshViewport.Items.Remove(meshVisual);
            if (microphoneVisual != null) meshViewport.Items.Remove(microphoneVisual);
        }
        meshVisuals.Clear();
        scanAlignmentMarkerVisuals.Clear();
        meshVisual = null;
        microphoneVisual = null;
    }

    void MeshViewportPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (meshVisual == null || currentMesh == null || activeMeshPointerId != uint.MaxValue)
            return;
        var point = e.GetCurrentPoint(meshViewport);
        var properties = point.Properties;
        meshPointerIsPrimary = properties.IsLeftButtonPressed;
        var action = NavigationBindings.Mouse(properties.IsMiddleButtonPressed, properties.IsRightButtonPressed,
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift) & CoreVirtualKeyStates.Down) != 0,
            (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control) & CoreVirtualKeyStates.Down) != 0);
        meshPointerMode = properties.IsLeftButtonPressed || action is NavigationAction.Orbit or NavigationAction.Zoom ? MeshPointerMode.Rotate : action == NavigationAction.Pan ? MeshPointerMode.Pan : MeshPointerMode.None;
        if (meshPointerMode == MeshPointerMode.None)
            return;
        activeMeshPointerId = point.PointerId;
        lastPointer = point.Position;
        pointerMoved = false;
        rotatingMesh = meshPointerMode == MeshPointerMode.Rotate;
        meshViewportHost?.SetCursor(meshPointerMode == MeshPointerMode.Rotate ? InputSystemCursorShape.Hand : InputSystemCursorShape.SizeAll);
    }

    void MeshViewportPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (meshPointerMode == MeshPointerMode.None || e.GetCurrentPoint(meshViewport).PointerId != activeMeshPointerId)
            return;
        var point = e.GetCurrentPoint(meshViewport).Position;
        if (Math.Abs(point.X - lastPointer.X) + Math.Abs(point.Y - lastPointer.Y) > 2)
            pointerMoved = true;
        lastPointer = point;
    }

    void MeshViewportPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(meshViewport);
        if (point.PointerId != activeMeshPointerId)
            return;
        var mode = meshPointerMode;
        var primaryClick = meshPointerIsPrimary;
        var wasClick = !pointerMoved;
        ResetMeshPointerState();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SaveMeshCamera);
        if (primaryClick && PlacementIsCurrent() && !calculatingAutomaticPosition && mode == MeshPointerMode.Rotate && wasClick && currentMesh != null && meshVisual != null)
        {
            var hit = meshViewport.FindHits(point.Position).FirstOrDefault(x => ReferenceEquals(x.ModelHit, meshVisual));
            if (hit != null)
            {
                var raw = currentMesh.ToRaw(hit.PointHit);
                pendingMicrophonePosition = new ManualMicrophonePosition { X = raw.X, Y = raw.Y, Z = raw.Z, MeshPath = currentMesh.Path, MeshIdentity = MeshIdentity(currentMesh.Path) };
                UpdateMicrophoneMarker(raw);
                placementCoordinates.Text = $"{placementSide} mic: {raw.X:0.##}, {raw.Y:0.##}, {raw.Z:0.##} mm";
                donePositionButton.IsEnabled = true;
            }
            else
                AppendLog("The click missed the mesh. Click on its surface.", selectedProject?.Id);
        }
        else if (primaryClick && scanAlignmentMode && !alignmentPreviewing && !alignmentLoadingRing.IsActive
            && !alignmentDiscardPromptOpen && pendingAlignment == null && mode == MeshPointerMode.Rotate && wasClick
            && currentMesh != null && SamePath(currentMesh.Path, alignmentSessionSource) && meshVisual != null)
        {
            var hit = meshViewport.FindHits(point.Position).FirstOrDefault(x => ReferenceEquals(x.ModelHit, meshVisual));
            if (hit != null)
            {
                var landmark = currentMesh.ToRaw(hit.PointHit);
                var slot = alignmentLandmarkSlot;
                if (slot < scanAlignmentLandmarks.Count) scanAlignmentLandmarks[slot] = landmark;
                else scanAlignmentLandmarks.Add(landmark);
                if (scanAlignmentLandmarks.Count < AlignmentLandmarks.Length)
                    alignmentLandmarkSlot = scanAlignmentLandmarks.Count;
                RefreshAlignmentMarkers();
                UpdateAlignmentInstruction();
                UpdateAlignmentGuide();
                if (scanAlignmentLandmarks.Count == AlignmentLandmarks.Length) _ = PreviewOrSaveAlignmentAsync(previewOnly: true);
            }
            else
                AppendLog("Click the scan surface to place each landmark.", selectedProject?.Id);
        }
    }

    void MeshViewportPointerCanceled(object sender, PointerRoutedEventArgs e) => ResetMeshPointerState();

    void MeshViewportPointerCaptureLost(object sender, PointerRoutedEventArgs e) => ResetMeshPointerState();

    void MeshViewportPointerWheelChanged(object sender, PointerRoutedEventArgs e) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, SaveMeshCamera);

    void ResetMeshPointerState()
    {
        meshPointerMode = MeshPointerMode.None;
        activeMeshPointerId = uint.MaxValue;
        rotatingMesh = false;
        pointerMoved = false;
        meshViewportHost?.SetCursor(InputSystemCursorShape.Arrow);
    }

    void UpdateMicrophoneMarker(System.Numerics.Vector3 raw)
    {
        if (currentMesh == null)
            return;
        if (microphoneVisual != null) meshViewport.Items.Remove(microphoneVisual);
        microphoneVisual = new MeshGeometryModel3D { Geometry = MeshLoader.CreateSphere(currentMesh.ToDisplay(raw), MicrophoneMarkerDisplayRadius()), Material = new PhongMaterial { DiffuseColor = new Color4(1f, 0.58f, 0f, 1), EmissiveColor = new Color4(0.35f, 0.12f, 0f, 1) }, IsHitTestVisible = false };
        meshViewport.Items.Add(microphoneVisual);
    }

    static Border MicButtonHost(Button button)
    {
        var host = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            Child = button,
            IsHitTestVisible = true
        };
        ToolTipService.SetToolTip(host, new ToolTip { Content = string.Empty });
        return host;
    }

    void UpdatePlacementButtons()
    {
        foreach (var (side, button, host) in new[] { ("left", placeLeftButton, placeLeftButtonHost), ("right", placeRightButton, placeRightButtonHost) })
        {
            var available = selectedProject != null && File.Exists(PreprocessingMesh(selectedProject, side));
            button.IsEnabled = placementSide == null && available && selectedProject != null && !runs.ContainsKey(selectedProject.Id);
            var tooltipText = available ? $"Place the {side} microphone on the mesh used for Simulation setup." :
                selectedProject != null && InferenceIsAutomatic(selectedProject) ? $"Run Mesh2PPM to create the predicted {side} ear first." : $"Select an input {side} ear first.";
            if (ToolTipService.GetToolTip(host) is ToolTip tooltip && !string.Equals(tooltip.Content as string, tooltipText, StringComparison.Ordinal))
                tooltip.Content = tooltipText;
        }
    }

    bool PlacementIsCurrent() => selectedProject != null && placementProjectId == selectedProject.Id &&
        placementSide != null && SamePath(placementMeshPath, currentMesh?.Path) &&
        SamePath(placementMeshPath, PreprocessingMesh(selectedProject, placementSide)) &&
        placementMeshIdentity == MeshIdentity(placementMeshPath!);

    void BeginPlacement(string side) => _ = ObserveUiTaskAsync(BeginPlacementAsync(side), "Place microphone", selectedProject);

    async Task BeginPlacementAsync(string side)
    {
        var project = selectedProject;
        if (project == null || placementSide != null || runs.ContainsKey(project.Id)) return;
        var mesh = PreprocessingMesh(project, side);
        if (!File.Exists(mesh))
        {
            AppendLog(InferenceIsAutomatic(project) ? $"Run Mesh2PPM before placing the {side} microphone." : $"The input {side} ear is not available.", project.Id);
            return;
        }
        placementSide = side;
        placementProjectId = project.Id;
        placementMeshPath = mesh;
        placementMeshIdentity = MeshIdentity(mesh);
        var session = placementCancellation = new CancellationTokenSource();
        pendingMicrophonePosition = ValidManualPosition(project, side) ? ManualPosition(project, side) : null;
        donePositionButton.IsEnabled = false;
        automaticPositionButton.IsEnabled = false;
        automaticPositionButton.Visibility = project.Settings.ScanPreparation.UsesWholeHead ? Visibility.Collapsed : Visibility.Visible;
        placementCoordinates.Text = "Opening microphone placement mesh…";
        placementBorder.Visibility = Visibility.Visible;
        artifactPicker.IsEnabled = false;
        RefreshPipelineStatus();
        var artifact = artifacts.FirstOrDefault(x => SamePath(x.Path, mesh)) ??
            new Artifact(project.Settings.ManualPPM.Enabled ? $"{(side == "left" ? "Left" : "Right")} parametric ear model" : $"{(side == "left" ? "Left" : "Right")} prepared {(project.Settings.ScanPreparation.UsesWholeHead ? "head" : "ear")}", mesh, side,
                Key: (project.Settings.ManualPPM.Enabled ? "parametric-" : "prepared-") + side, Group: project.Settings.ManualPPM.Enabled ? "parametric" : "prepared");
        artifactPicker.SelectedItem = artifact;
        RememberSelectedArtifact(mesh);
        if (!SamePath(currentMesh?.Path, mesh))
        {
            ResetViewer();
            selectedArtifactPath = artifact.Path;
            selectedArtifactSide = side;
            selectedArtifactText.Text = Path.GetFileName(artifact.Path);
            await OpenMeshAsync(artifact);
        }
        if (!ReferenceEquals(session, placementCancellation)) return;
        if (!PlacementIsCurrent()) { EndPlacement(); return; }
        automaticPositionButton.IsEnabled = true;
        donePositionButton.IsEnabled = pendingMicrophonePosition != null;
        placementCoordinates.Text = pendingMicrophonePosition == null ? project.Settings.ScanPreparation.UsesWholeHead ? "Click the mesh to place the microphone." : "Click the mesh or calculate the automatic microphone position." : "Saved microphone position loaded. Click Done to keep it.";
        AppendLog($"{side} microphone placement uses {artifact.Title}. Click the mesh{(project.Settings.ScanPreparation.UsesWholeHead ? "" : " or calculate automatically")}, then press Done.", project.Id);
    }

    void AutomaticPositionClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(UseAutomaticPositionAsync(), "Automatic microphone", selectedProject);

    async Task UseAutomaticPositionAsync()
    {
        if (!PlacementIsCurrent() || calculatingAutomaticPosition || placementCancellation == null) return;
        var project = selectedProject!;
        var side = placementSide!;
        var mesh = placementMeshPath!;
        var session = placementCancellation;
        calculatingAutomaticPosition = true;
        automaticPositionButton.IsEnabled = false;
        donePositionButton.IsEnabled = false;
        placementCoordinates.Text = "Calculating automatic microphone position…";
        try
        {
            var position = await CalculateAutomaticPosition(mesh, side, session.Token);
            if (!ReferenceEquals(session, placementCancellation) || !PlacementIsCurrent()) return;
            pendingMicrophonePosition = new ManualMicrophonePosition { X = position.X, Y = position.Y, Z = position.Z, MeshPath = mesh, MeshIdentity = MeshIdentity(mesh) };
            UpdateMicrophoneMarker(position);
            placementCoordinates.Text = $"{side} mic: {position.X:0.##}, {position.Y:0.##}, {position.Z:0.##} mm. Press Done to save.";
            donePositionButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            AppendLog("Automatic microphone position failed: " + error.Message, project.Id);
            if (ReferenceEquals(session, placementCancellation)) placementCoordinates.Text = "Calculation failed. Retry or click the mesh to choose a position.";
        }
        finally
        {
            if (ReferenceEquals(session, placementCancellation))
            {
                calculatingAutomaticPosition = false;
                automaticPositionButton.IsEnabled = PlacementIsCurrent();
                donePositionButton.IsEnabled = PlacementIsCurrent() && pendingMicrophonePosition != null;
            }
        }
    }

    async Task<System.Numerics.Vector3> CalculateAutomaticPosition(string mesh, string side, CancellationToken cancellation = default)
    {
        var landmark = Path.Combine(appData, "Cache", "automatic-landmark-" + Guid.NewGuid().ToString("N") + ".json");
        var info = CliProcess("-m", "HRTFCalculation", "ear-canal", "--ear_path", mesh,
            "--landmark_path", landmark, "--side", side, "--estimate-only");
        Directory.CreateDirectory(Path.GetDirectoryName(landmark)!);
        try
        {
            var result = await ToolProcess.RunAsync(info, null, TimeSpan.FromSeconds(LongRequestTimeoutSeconds), cancellation, placementProjectId);
            var output = result.Output; var error = result.Error;
            if (result.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "Microphone estimation failed: " + output : CommandError(error.Trim()).Message ?? error.Trim());
            using var document = JsonDocument.Parse(File.Exists(landmark) ? File.ReadAllText(landmark) : output);
            var values = document.RootElement.GetProperty("position").EnumerateArray().Select(x => (float)x.GetDouble()).ToArray();
            if (values.Length != 3 || values.Any(x => !float.IsFinite(x))) throw new InvalidDataException("The estimator returned an invalid position.");
            return new System.Numerics.Vector3(values[0], values[1], values[2]);
        }
        finally
        {
            if (File.Exists(landmark)) File.Delete(landmark);
        }
    }

    void DonePositionClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(DonePositionAsync(), "DonePosition", selectedProject);
    async Task DonePositionAsync()
    {
        if (savingMicrophonePosition || !PlacementIsCurrent() || calculatingAutomaticPosition || pendingMicrophonePosition == null ||
            !PositionMatchesMesh(pendingMicrophonePosition, placementMeshPath))
            return;
        var project = selectedProject!;
        if (!resetPromptsPending.Add(project.Id)) return;
        savingMicrophonePosition = true;
        try { await SaveMicrophonePositionAsync(project, placementSide!, pendingMicrophonePosition); }
        finally { savingMicrophonePosition = false; resetPromptsPending.Remove(project.Id); }
    }

    async Task SaveMicrophonePositionAsync(ProjectRecord project, string side, ManualMicrophonePosition position)
    {
        try { await ReconcileOutputsAsync(project, true); }
        catch { AppendLog("Could not inspect output ownership; microphone position was not changed.", project.Id); return; }
        if (!PlacementIsCurrent() || selectedProject != project) return;
        if (HasOutputsFrom(Stage.Preprocessing, project))
        {
            var dialog = new ContentDialog
            {
                Title = "Reset workflow outputs?",
                Content = "Changing the microphone position resets Simulation setup and later outputs. Input meshes and Mesh2PPM predictions are kept.",
                PrimaryButtonText = "Reset and save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = Root.XamlRoot
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
            if (!await ResetProjectOutputsAsync(project, Stage.Preprocessing)) return;
        }
        if (side == "left") project.Settings.Preprocessing.SourcePositionInputLeft = position; else project.Settings.Preprocessing.SourcePositionInputRight = position;
        Persist();
        AppendLog($"Saved {side} microphone position.", project.Id);
        if (placementProjectId == project.Id) EndPlacement();
        RefreshArtifacts();
    }

    void CancelPositionClicked(object sender, RoutedEventArgs e) => EndPlacement();

    void EndPlacement()
    {
        placementCancellation?.Cancel();
        placementCancellation?.Dispose();
        placementCancellation = null;
        placementProjectId = null;
        placementMeshPath = null;
        placementMeshIdentity = null;
        calculatingAutomaticPosition = false;
        placementSide = null;
        pendingMicrophonePosition = null;
        donePositionButton.IsEnabled = false;
        placementBorder.Visibility = Visibility.Collapsed;
        artifactPicker.IsEnabled = true;
        if (microphoneVisual != null) meshViewport.Items.Remove(microphoneVisual);
        microphoneVisual = null;
        if (currentMesh != null) AddMicrophoneMarker(currentMesh.Path);
        UpdatePlacementButtons();
        RefreshPipelineStatus();
    }

    void ResetMeshCamera()
    {
        var state = selectedProject != null && selectedArtifactPath != null && viewerStates.TryGetValue(selectedProject.Id, out var projectState) && projectState.CameraByArtifact.TryGetValue(selectedArtifactPath, out var saved) ? saved : new MeshCameraState { Yaw = selectedProject != null && SamePath(selectedArtifactPath, HeadPreviewPath(selectedProject)) ? 90 : string.Equals(selectedArtifactSide ?? SideForPath(selectedArtifactPath ?? ""), "left", StringComparison.OrdinalIgnoreCase) ? 180 : 0, Pitch = 8, Distance = Math.Max(currentMesh?.MaximumDimension * 1.7 ?? 300, 120) };
        var camera = new PerspectiveCamera { FieldOfView = 38 };
        var yaw = state.Yaw * Math.PI / 180;
        var pitch = state.Pitch * Math.PI / 180;
        var horizontal = state.Distance * Math.Cos(pitch);
        var center = new System.Numerics.Vector3((float)state.TargetX,(float)state.TargetY,(float)state.TargetZ);
        var position = new System.Numerics.Vector3(center.X + (float)(horizontal * Math.Sin(yaw)), center.Y - (float)(horizontal * Math.Cos(yaw)), center.Z + (float)(state.Distance * Math.Sin(pitch)));
        camera.Position = position;
        camera.LookDirection = center - position;
        camera.UpDirection = new System.Numerics.Vector3(0, 0, 1);
        meshViewport.Camera = camera;
    }

    void ZoomOutMeshCamera(double factor)
    {
        if (meshViewport.Camera is not PerspectiveCamera camera || factor <= 1)
            return;
        var target = camera.Position + camera.LookDirection;
        var direction = camera.Position - target;
        if (direction.LengthSquared() < 1e-6f)
            return;
        camera.Position = target + direction * (float)factor;
        camera.LookDirection = target - camera.Position;
    }

    void ZoomExtentsWithoutAlignmentAxes(bool isStl)
    {
        if (meshViewport.Items == null) return;
        foreach (var axis in alignmentAxes) meshViewport.Items.Remove(axis);
        if (alignmentPlane != null) meshViewport.Items.Remove(alignmentPlane);
        var worldAxes = meshViewport.Items.OfType<GroupModel3D>().FirstOrDefault(group => ReferenceEquals(group.Tag, WorldAxesTag));
        if (worldAxes != null) meshViewport.Items.Remove(worldAxes);
        try { meshViewport.Camera?.ZoomExtents(meshViewport, isStl ? 0 : 80); }
        finally
        {
            foreach (var axis in alignmentAxes) meshViewport.Items.Add(axis);
            if (alignmentPlane != null) meshViewport.Items.Add(alignmentPlane);
            if (worldAxes != null) meshViewport.Items.Add(worldAxes);
        }
    }

    void ResetViewClicked(object sender, RoutedEventArgs e)
    {
        if (pressureVisual != null) { ResetPressureCamera(); return; }
        if (selectedProject == null || selectedArtifactPath == null || currentMesh == null || meshViewport.Items == null)
            return;
        if (viewerStates.TryGetValue(selectedProject.Id, out var state))
            state.CameraByArtifact.Remove(selectedArtifactPath);
        SaveViewerStates();
        ResetMeshCamera();
        var isStl = string.Equals(Path.GetExtension(selectedArtifactPath), ".stl", StringComparison.OrdinalIgnoreCase);
        ZoomExtentsWithoutAlignmentAxes(isStl);
        if (isStl && !SamePath(selectedArtifactPath, HeadPreviewPath(selectedProject))) ZoomOutMeshCamera(2.8);
        SaveMeshCamera();
    }

    bool HasSavedMeshCamera() => selectedProject != null && selectedArtifactPath != null &&
        viewerStates.TryGetValue(selectedProject.Id, out var state) &&
        state.CameraByArtifact.ContainsKey(selectedArtifactPath);

    void SaveMeshCamera()
    {
        if (selectedProject == null || selectedArtifactPath == null || currentMesh == null || meshViewport.Camera is not PerspectiveCamera camera)
            return;
        var target = camera.Position + camera.LookDirection;
        var direction = camera.Position - target;
        if (!viewerStates.TryGetValue(selectedProject.Id, out var state)) viewerStates[selectedProject.Id] = state = new ProjectViewerState();
        state.CameraByArtifact[selectedArtifactPath] = new MeshCameraState { TargetX = target.X, TargetY = target.Y, TargetZ = target.Z, Distance = direction.Length(), Pitch = Math.Asin(direction.Z / Math.Max(direction.Length(), 1e-6f)) * 180 / Math.PI, Yaw = Math.Atan2(direction.X, -direction.Y) * 180 / Math.PI };
        SaveViewerStates();
    }

    void RememberSelectedArtifact(string path)
    {
        if (selectedProject == null)
            return;
        if (!viewerStates.TryGetValue(selectedProject.Id, out var state)) viewerStates[selectedProject.Id] = state = new ProjectViewerState();
        state.SelectedArtifactPath = path;
        state.SelectedArtifactKey = artifactPicker.SelectedItem is Artifact { Key: not null } selected && SamePath(selected.Path, path) ? selected.Key : null;
        SaveViewerStates();
    }

    void RunNextClicked(object sender, RoutedEventArgs e) => PerformWorkflowAction();

    void RunAllClicked(object sender, RoutedEventArgs e) =>
        _ = ObserveUiTaskAsync(RunAllAsync(), "Run all", selectedProject);

    async Task RunAllAsync()
    {
        if (selectedProject is not { } project || ProjectBusy(project.Id) || queuedStages.ContainsKey(project.Id)) return;
        var revision = StatusRevision(project);
        var status = await RefreshStatusSnapshotAsync(project, true);
        if (status == null || shutdownCleanupDone || selectedProject != project || StatusRevision(project) != revision) return;
        var stages = AutomaticStages(project).SkipWhile(status.Done).ToArray();
        if (stages.Length == 0) { AppendLog("All stages complete.", project.Id); return; }
        StartWorkflowSequence(project, stages);
    }

    void StartWorkflowSequence(ProjectRecord project, Stage[] stages)
    {
        if (stages.Length == 0 || queuedStages.ContainsKey(project.Id) || !StageCanRun(stages[0], project)) return;
        var queue = new Queue<Stage>(stages.Skip(1));
        queuedStages.Add(project.Id, queue);
        RunStage(stages[0], project, queue);
        RefreshWorkflow();
    }

    void RunStage(Stage stage, ProjectRecord project, Queue<Stage> sequence) =>
        _ = ObserveUiTaskAsync(RunStageAsync(stage, project, sequence), stage.Title, project);

    async Task RunStageAsync(Stage stage, ProjectRecord project, Queue<Stage> sequence)
    {
        using var tools = CaptureTools();
        bool SequenceIsCurrent() => queuedStages.TryGetValue(project.Id, out var pending) && ReferenceEquals(pending, sequence);
        void ClearSequence()
        {
            if (SequenceIsCurrent()) queuedStages.Remove(project.Id);
        }
        if (ReferenceEquals(project, selectedProject))
            foreach (var box in settingControls.Values.OfType<TextBox>().ToArray())
                if (HasSettingDraft(box)) await CommitSettingInputAsync(box);
        var preflightRevision = StatusRevision(project);
        await RefreshStatusSnapshotAsync(project, true);
        if (shutdownCleanupDone || !projects.Contains(project) || resetPromptsPending.Contains(project.Id) || StatusRevision(project) != preflightRevision || !SequenceIsCurrent())
        {
            ClearSequence();
            return;
        }
        if (stage != Stage.ScanPreparation && !await RecoverStaleReviewAsync(project))
        {
            ClearSequence();
            return;
        }
        if (!SequenceIsCurrent()) return;
        if (StageUnavailableReason(stage, project) is string reason)
        {
            ClearSequence();
            AppendLog($"{stage.Title} cannot start: {reason}", project.Id);
            return;
        }
        if (stage == Stage.ScanPreparation && CurrentStatus(project) is { } edits && (edits.EarEditCurrent("left") || edits.EarEditCurrent("right")))
        {
            var question = new ContentDialog { Title = $"Run Preparation again for {project.Name}?",
                Content = "Running Preparation again may make saved ear edits out of date. You may need to edit the ears again.",
                PrimaryButtonText = "Run Preparation", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await ShowDialogAsync(question) != ContentDialogResult.Primary || !SequenceIsCurrent() || !projects.Contains(project) || shutdownCleanupDone)
            {
                ClearSequence();
                return;
            }
        }
        var reservation = projectOperations.TryReserve(project.Id);
        if (reservation == null)
        {
            ClearSequence();
            AppendLog("Wait for the project operation to finish.", project.Id);
            return;
        }
        GeneratedOutputManifest? outputStore = null;
        outputOperations.Add(project.Id);
        try
        {
            if (stage == Stage.Preprocessing)
            {
                if (!await ConfirmEarDistanceAsync(project) || !SequenceIsCurrent()) return;
                if (!ValidateExternalRuntime(project)) return;
            }
            var folder = await RequestPythonAsync("project", new { action = "prepare-folder", path = project.SaveLocation });
            var createdRoot = folder.GetProperty("created").GetBoolean();
            if (createdRoot) { RecordCreatedFolder(project); Persist(); }
            if (!SequenceIsCurrent()) return;
            outputStore = await OutputsForAsync(project);
            if (!SequenceIsCurrent()) return;
            string? config = null;
            if (stage == Stage.Preprocessing && new[] { "Left", "Right" }.Any(side =>
                Directory.Exists(Path.Combine(project.SaveLocation, "Projects", side))))
            {
                var existing = await Task.Run(outputStore.Reconcile);
                if (!SequenceIsCurrent()) return;
                if (existing.Any(entry => entry >= OutputStageFor(Stage.Numcalc)))
                {
                    var question = new ContentDialog { Title = $"Reset workflow outputs for {project.Name}?",
                        Content = "Running Simulation setup again resets outputs from Simulation setup and all following steps.",
                        PrimaryButtonText = "Reset outputs", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                    if (await ShowDialogAsync(question) != ContentDialogResult.Primary) { ClearSequence(); return; }
                }
                if (!SequenceIsCurrent()) return;
                var plan = await Task.Run(() => outputStore.Reset(OutputStageFor(stage), preview: true));
                if (!SequenceIsCurrent()) return;
                if (plan.Conflicts.Length > 0)
                {
                    if (plan.Recovery == null) throw new IOException(plan.Summary(OutputStageFor(stage)));
                    if (!await ConfirmRecoveryAsync(project, plan.Conflicts) || !SequenceIsCurrent()) return;
                }
                else if (!plan.Success) throw new IOException(plan.Summary(OutputStageFor(stage)));
                config = await PrepareConfigAsync(project);
                if (!SequenceIsCurrent()) return;
                var reset = await Task.Run(() => outputStore.Reset(OutputStageFor(stage), plan.Recovery));
                if (!reset.Success) throw new IOException(reset.Summary(OutputStageFor(stage)));
                AppendLog(reset.Summary(OutputStageFor(stage)), project.Id);
            }
            if (!SequenceIsCurrent()) return;
            await Task.Run(() => outputStore.Begin(OutputStageFor(stage)));
            if (!SequenceIsCurrent()) return;
            if (stage == Stage.Inference)
            {
                project.Settings.Preprocessing.SourcePositionInputLeft = null;
                project.Settings.Preprocessing.SourcePositionInputRight = null;
                Persist();
            }
            config ??= await PrepareConfigAsync(project);
            if (shutdownCleanupDone) { outputStore.ReleaseForRecovery(); return; }
            if (!SequenceIsCurrent()) return;
            var executable = BundledPythonExecutable() ?? Path.Combine(packageRoot, ".venv", "Scripts", "python.exe");
            var info = stage == Stage.Numcalc
                ? CliProcess("-m", "HRTFCalculation", stage.Command, "--config", config, "--numcalc-mode", "local")
                : CliProcess("-m", "HRTFCalculation", stage.Command, "--config", config);
            info.Environment["PINNA2HRTF_OUTPUT_TOKEN"] = outputStore.Token;
            info.Environment["PINNA2HRTF_PROTECTED_INPUTS"] = JsonSerializer.Serialize(outputStore.Inputs);
            var runId = Guid.NewGuid();
            var startedAt = DateTime.Now;
            var logPath = TechnicalLogPath(project, stage, runId, startedAt);
            PipelineLogCapture? capture = null;
            try
            {
                capture = new PipelineLogCapture(logPath,
                    $"Pinna2HRTF technical output\nProject: {project.Name}\nStep: {stage.Title}\nStarted: {startedAt.ToString("F", CultureInfo.CurrentCulture)}\nCommand: {executable} {string.Join(" ", info.ArgumentList.Select(OwnedProcess.Quote))}\n\n--- stdout and stderr ---",
                    progress => DispatcherQueue.TryEnqueue(() => RecordPipelineEvent(progress, stage, project.Id, runId)),
                    message => DispatcherQueue.TryEnqueue(() => AppendLog("Could not save complete technical output: " + message, project.Id)));
                technicalLogPaths[project.Id] = logPath;
                RefreshTechnicalLogButton();
            }
            catch (Exception error) { AppendLog("Could not create a log: " + error.Message, project.Id); }
            var owned = OwnedProcess.Start(info, project.Id);
            if (stage == Stage.Numcalc) statusTimer.Start();
            runs[project.Id] = new PipelineRun(owned, stage, capture) { Outputs = outputStore, Reservation = reservation };
            FailedStages(project.Id).Remove(stage);
            _ = ObservePipelineAsync(owned, capture, project, stage);
            var details = StageStartDetails(stage, project);
            AppendLog($"{stage.Title} started{(details.Length == 0 ? "" : " · " + details)}.", project.Id);
            RefreshPipelineStatus();
        }
        catch (Exception error)
        {
            if (runs.Remove(project.Id, out var failedRun))
            {
                failedRun.Owned.Dispose();
                failedRun.Capture?.Dispose();
            }
            FailedStages(project.Id).Add(stage);
            AppendLog("Could not start " + stage.Title + ": " + error, project.Id);
            if (error is not OperationCanceledException) SendStageNotification(project, stage, false);
            RefreshPipelineStatus();
            if (error is SettingsRevisionConflictException) _ = OfferSettingsReloadAsync(project);
            else if (error is not OperationCanceledException)
                await ShowDialogAsync(new ContentDialog { Title = $"Could not start {stage.Title} for {project.Name}", Content = error.Message, CloseButtonText = "OK" });
        }
        finally
        {
            outputOperations.Remove(project.Id);
            if (!runs.ContainsKey(project.Id)) { reservation.Dispose(); ClearSequence(); }
            if (!runs.ContainsKey(project.Id) && outputStore != null)
            {
                try { await Task.Run(outputStore.Complete); }
                catch { AppendLog("Output tracking is pending; it will be retried before reset.", project.Id); }
            }
            if (!shutdownCleanupDone) RefreshPipelineStatus();
        }
    }

    async Task ProcessFinishedAsync(Process process, ProjectRecord project, Stage stage, int code)
    {
        if (shutdownCleanupDone)
        {
            try { process.Dispose(); } catch { }
            return;
        }
        if (!runs.TryGetValue(project.Id, out var run) || !ReferenceEquals(run.Owned.Process, process)) return;
        if (code == 0)
        {
            try
            {
                await VerifyStageOutputsAsync(project, stage);
            }
            catch (Exception error) { code = -1; AppendLog("Output validation failed: " + error.Message, project.Id); }
        }
        if (code != 0 && !run.StopRequested) FailedStages(project.Id).Add(stage);
        outputOperations.Add(project.Id);
        var captured = true;
        var store = run.Outputs;
        run.Outputs = null;
        if (store != null)
        {
            try { await Task.Run(store.Complete); }
            catch { captured = false; AppendLog("Output tracking is pending; it will be retried before reset.", project.Id); }
        }
        runs.Remove(project.Id);
        if (progressProject == project.Id) { progressProject = null; liveProgress = null; }
        if (!runs.Values.Any(active => active.Stage == Stage.Numcalc)) statusTimer.Stop();
        InvalidateStatus(project.Id);
        lastOutputScan.Remove(project.Id);
        run.Reservation?.Dispose();
        outputOperations.Remove(project.Id);
        var technicalOutput = technicalLogPaths.TryGetValue(project.Id, out var logPath) ? $" Technical output: {Path.GetFileName(logPath)}." : "";
        AppendLog(run.StopRequested ? stage.Title + " stopped. Completed work is kept for resuming." : code == 0 ? stage.Title + " finished." : stage.Title + " failed (status " + code + ")." + technicalOutput, project.Id);
        if (!run.StopRequested) SendStageNotification(project, stage, code == 0);
        process.Dispose();
        RefreshTechnicalLogButton();
        RefreshArtifacts();
        RefreshGeometry();
        if (!shutdownCleanupDone && captured && code == 0 && !run.StopRequested &&
            queuedStages.TryGetValue(project.Id, out var queue) && queue.Count > 0)
            RunStage(queue.Dequeue(), project, queue);
        else queuedStages.Remove(project.Id);
        RefreshPipelineStatus();
    }

    void ApplyProcessEnvironment(ProcessStartInfo info)
    {
        info.Environment["PINNA2HRTF_ROOT"] = Directory.GetParent(packageRoot)?.FullName ?? packageRoot;
        info.Environment["MPLBACKEND"] = "Agg";
        info.Environment["MPLCONFIGDIR"] = Path.Combine(appData, "Cache", "matplotlib");
        info.Environment["PYTHONPYCACHEPREFIX"] = Path.Combine(appData, "Cache", "python");
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["BLENDER_USER_CONFIG"] = Path.Combine(appData, "Blender", "config");
        info.Environment["BLENDER_USER_SCRIPTS"] = Path.Combine(appData, "Blender", "scripts");
        info.Environment["BLENDER_USER_DATAFILES"] = Path.Combine(appData, "Blender", "datafiles");
        info.Environment["PINNA2HRTF_LIVE_EVENTS"] = "1";
        var sitePackages = PythonSitePackagesPath();
        info.Environment["PYTHONPATH"] = packageRoot + (sitePackages == null ? "" : Path.PathSeparator + sitePackages);
        info.Environment["PATH"] = Path.Combine(environment.ExternalDir, "bin") + Path.PathSeparator + (info.Environment.TryGetValue("PATH", out var path) ? path : "");
    }

    static readonly string[] MeshGradingLibraries = ["libpmp.dll", "libpmp_vis.dll", "libgcc_s_seh-1.dll", "libstdc++-6.dll", "libwinpthread-1.dll"];

    static bool HasMesh2Input(string mesh2hrtf) => File.Exists(Path.Combine(mesh2hrtf, "Mesh2Input", "mesh2input.py"));

    bool ValidateExternalRuntime(ProjectRecord project)
    {
        if (!SamePath(environment.MeshGradingExecutable, DefaultEnvironment().MeshGradingExecutable))
            return File.Exists(environment.MeshGradingExecutable);
        var bin = Path.GetDirectoryName(environment.MeshGradingExecutable)!;
        string[] required = ["hrtf_mesh_grading.exe", .. MeshGradingLibraries];
        var missing = required.Where(name => !File.Exists(Path.Combine(bin, name))).ToList();
        if (missing.Count > 0)
        {
            AppendLog($"Simulation setup cannot start: missing native runtime file(s) in {bin}: {string.Join(", ", missing)}", project.Id);
            return false;
        }
        var wrongArchitecture = required.Where(name => !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? false : !IsWindowsPe64(Path.Combine(bin, name))).ToList();
        if (wrongArchitecture.Count > 0)
        {
            AppendLog($"Simulation setup cannot start: runtime file(s) are not 64-bit Windows binaries: {string.Join(", ", wrongArchitecture)}", project.Id);
            return false;
        }
        var coreLibraries = new[] { "libgcc_s_seh-1.dll", "libstdc++-6.dll", "libwinpthread-1.dll", "libpmp.dll" };
        var loaded = new List<IntPtr>();
        try
        {
            foreach (var name in coreLibraries)
            {
                var fullPath = Path.Combine(bin, name);
                var handle = LoadLibraryEx(fullPath, IntPtr.Zero, LoadLibrarySearchDllLoadDir | LoadLibrarySearchDefaultDirs);
                if (handle == IntPtr.Zero)
                {
                    var error = Marshal.GetLastWin32Error();
                    AppendLog($"Simulation setup cannot start: Windows could not load {fullPath} (Win32 error {error}). Check dependent DLLs or Windows Security quarantine.", project.Id);
                    return false;
                }
                loaded.Add(handle);
            }
            var visualPath = Path.Combine(bin, "libpmp_vis.dll");
            var visualHandle = LoadLibraryEx(visualPath, IntPtr.Zero, LoadLibrarySearchDllLoadDir | LoadLibrarySearchDefaultDirs);
            if (visualHandle == IntPtr.Zero)
                AppendLog($"Native runtime warning: optional visualization library could not be loaded: {visualPath} (Win32 error {Marshal.GetLastWin32Error()}). Mesh grading can continue.", project.Id);
            else loaded.Add(visualHandle);
            AppendLog($"Native preprocessing runtime verified in {bin}.", project.Id);
            return true;
        }
        finally
        {
            foreach (var handle in loaded) FreeLibrary(handle);
        }
    }

    static bool IsWindowsPe64(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) return false;
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset + 6 > stream.Length) return false;
            stream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550) return false;
            return reader.ReadUInt16() == 0x8664;
        }
        catch { return false; }
    }

    string? BundledPythonExecutable()
    {
        if (PythonOverride != null) return PythonOverride;
        return DefaultPythonExecutable();
    }

    string? DefaultPythonExecutable()
    {
        var pythonRoot = Path.Combine(packageRoot, "Python");
        if (Directory.Exists(pythonRoot))
        {
            var versioned = Directory.EnumerateDirectories(pythonRoot, "cpython-*")
                .Where(path => Regex.IsMatch(Path.GetFileName(path), @"^cpython-\d+\.\d+\.\d+-"))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .Select(path => Path.Combine(path, "python.exe"))
                .FirstOrDefault(File.Exists);
            if (versioned != null) return versioned;
        }
        var venvPath = Path.Combine(packageRoot, ".venv", "Scripts", "python.exe");
        return File.Exists(venvPath) ? venvPath : null;
    }

    string? PythonSitePackagesPath()
    {
        if (PythonOverride != null) return null;
        var candidate = Path.Combine(packageRoot, ".venv", "Lib", "site-packages");
        return Directory.Exists(candidate) ? candidate : null;
    }

    async Task<string> PrepareConfigAsync(ProjectRecord project)
    {
        var prepared = Clone(project);
        if (prepared.InputHandling == InputHandling.Copy)
        {
            if (!prepared.Settings.ScanPreparation.Enabled && !string.IsNullOrWhiteSpace(project.LeftEar)) prepared.LeftEar = await CopyInputAsync(project.LeftEar, Path.Combine(project.SaveLocation, "Input", "Left"));
            if (!prepared.Settings.ScanPreparation.Enabled && !string.IsNullOrWhiteSpace(project.RightEar)) prepared.RightEar = await CopyInputAsync(project.RightEar, Path.Combine(project.SaveLocation, "Input", "Right"));
            if (prepared.Settings.ScanPreparation.Enabled && !string.IsNullOrWhiteSpace(project.Settings.ScanPreparation.ScanPath))
                prepared.Settings.ScanPreparation.ScanPath = await CopyInputAsync(project.Settings.ScanPreparation.ScanPath, Path.Combine(project.SaveLocation, "Input", "Scan"));
            RebaseManualPosition(prepared.Settings.Preprocessing.SourcePositionInputLeft, project.LeftEar, prepared.LeftEar);
            RebaseManualPosition(prepared.Settings.Preprocessing.SourcePositionInputRight, project.RightEar, prepared.RightEar);
        }
        var config = Path.Combine(project.SaveLocation, "Project Settings.yaml");
        var preserved = project.PreservedConfigJSON == null ? null : System.Text.Json.Nodes.JsonNode.Parse(project.PreservedConfigJSON);
        var document = ProjectDocument.Build(prepared, environment);
        var preprocessing = document["preprocessing"]!.AsObject();
        var status = CurrentStatus(project) ?? await RefreshStatusSnapshotAsync(project, true);
        foreach (var side in new[] { "left", "right" })
            if (preprocessing["source_position_input_" + side] is null || !PositionMatchesMesh(ManualPosition(project, side), status?.PreprocessingMesh(side))) preprocessing.Remove("source_position_input_" + side);
        var request = new System.Text.Json.Nodes.JsonObject { ["action"] = "save", ["path"] = config, ["config"] = document, ["preserved"] = preserved, ["merge"] = true };
        request["revision"] = project.SettingsRevision;
        var saved = await RequestPythonAsync("project", request);
        project.SettingsRevision = saved.GetProperty("revision").GetString();
        Persist();
        return config;
    }

    async Task OfferSettingsReloadAsync(ProjectRecord project)
    {
        var dialog = new ContentDialog
        {
            Title = "Project settings changed",
            Content = $"Project Settings.yaml was added, changed or removed in {project.SaveLocation}. Reloading replaces the settings in the app if the file exists.",
            PrimaryButtonText = "Reload",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (!projects.Contains(project) || ProjectBusy(project.Id))
        {
            AppendLog("Wait for the project operation to finish, then reload the project settings.", project.Id);
            return;
        }
        try
        {
            await TryReadProjectSettingsAsync(project);
            Persist();
            if (selectedProject == project) LoadSelectedProject();
            RefreshArtifacts();
            AppendLog("Reloaded project settings.", project.Id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            await ShowDialogAsync(new ContentDialog { Title = "Could not reload project settings", Content = error.Message, CloseButtonText = "OK" });
        }
    }

    void RebaseManualPosition(ManualMicrophonePosition? position, string source, string path)
    {
        if (PositionMatchesMesh(position, source) && !string.IsNullOrWhiteSpace(path)) { position!.MeshPath = path; position.MeshIdentity = MeshIdentity(path); }
    }

    async Task<string> CopyInputAsync(string source, string folder)
    {
        var reply = await RequestPythonAsync("project", new { action = "copy-input", source, folder });
        return reply.GetProperty("path").GetString()!;
    }



    void StopClicked(object sender, RoutedEventArgs e) { if (selectedProject != null) StopProject(selectedProject); }
    void StopProject(ProjectRecord project)
    {
        queuedStages.Remove(project.Id);
        if (runs.TryGetValue(project.Id, out var run))
        {
            run.StopRequested = true;
            try { run.Owned.Terminate(); AppendLog("Stopping task and its child processes.", project.Id); }
            catch (Exception error) { AppendLog("Could not stop the task: " + error.Message, project.Id); }
        }
        RefreshPipelineStatus();
    }
    void ResetOutputsClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ResetOutputsAsync(), "ResetOutputs", selectedProject);
    async Task ResetOutputsAsync()
    {
        if (selectedProject is not { } project || ProjectBusy(project.Id) || queuedStages.ContainsKey(project.Id)
            || !resetPromptsPending.Add(project.Id)) return;
        try
        {
            var dialog = new ContentDialog
            {
                Title = "Reset workflow outputs?",
                Content = "Remove generated outputs from all stages? Input meshes, microphone positions, settings and project logs will be kept.",
                PrimaryButtonText = "Reset Outputs", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot
            };
            if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary && selectedProject == project && !queuedStages.ContainsKey(project.Id))
                await ResetProjectOutputsAsync(project);
        }
        finally { resetPromptsPending.Remove(project.Id); }
    }

    async Task<bool> ConfirmRecoveryAsync(ProjectRecord project, string[] paths, XamlRoot? owner = null)
    {
        var details = new TextBox { IsReadOnly = true, AcceptsReturn = true, MaxHeight = 160,
            Text = string.Join(Environment.NewLine, paths), TextWrapping = TextWrapping.NoWrap };
        ScrollViewer.SetVerticalScrollBarVisibility(details, ScrollBarVisibility.Auto);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = paths.Length == 1 ? "This file was added or changed outside Pinna2HRTF. It moves to Recovered files. A simulation folder that contains it moves as a whole."
                : $"These {paths.Length} files were added or changed outside Pinna2HRTF. They move to Recovered files. A simulation folder that contains one of them moves as a whole." });
        panel.Children.Add(details);
        var open = new HyperlinkButton { Content = "Show in File Explorer", Padding = new Thickness(0) };
        open.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(project.SaveLocation) { UseShellExecute = true }); }
            catch (Exception error) { AppendLog(error.Message, project.Id); }
        };
        panel.Children.Add(open);
        var dialog = new ContentDialog { Title = $"Move files before resetting {project.Name}?", Content = panel,
            PrimaryButtonText = "Move and reset", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, XamlRoot = owner ?? Root.XamlRoot };
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    async Task<bool> ResetProjectOutputsAsync(ProjectRecord project, Stage? fromStage = null, IDisposable? parent = null, XamlRoot? dialogRoot = null)
    {
        if (shutdownCleanupDone || runs.ContainsKey(project.Id) || parent == null && ProjectBusy(project.Id)) return false;
        var boundary = fromStage == null ? (GeneratedOutputManifest.OutputStage?)null : OutputStageFor(fromStage);
        GeneratedOutputManifest.ResetResult result;
        var cancelled = false;
        using (var reservation = projectOperations.TryReserve(project.Id, parent))
        {
            if (reservation == null || !outputOperations.TryAdd(project.Id)) return false;
            try
            {
                queuedStages.Remove(project.Id);
                RefreshPipelineStatus();
                var store = await OutputsForAsync(project);
                result = await Task.Run(() => store.Reset(boundary));
                if (result.Conflicts.Length > 0)
                {
                    if (await ConfirmRecoveryAsync(project, result.Conflicts, dialogRoot))
                        result = await Task.Run(() => store.Reset(boundary, result.Recovery));
                    else cancelled = true;
                }
            }
            catch (Exception error) { result = new GeneratedOutputManifest.ResetResult { Failure = error.Message }; }
            finally { outputOperations.Remove(project.Id); }
        }
        if (cancelled) { RefreshPipelineStatus(); return false; }
        InvalidateStatus(project.Id);
        AppendLog(result.Summary(boundary), project.Id);
        if (!result.Success || result.Modified > 0)
            await ShowDialogAsync(new ContentDialog { Title = result.Success || result.Deleted > 0 ? "Some outputs were kept" : "Outputs weren't reset",
                Content = result.Summary(boundary), CloseButtonText = "OK", XamlRoot = dialogRoot ?? Root.XamlRoot });
        if (result.Success)
            FailedStages(project.Id).RemoveWhere(s => fromStage == null || OutputStageFor(s) >= boundary);
        knownOutputs.Remove(project.Id);
        lastOutputScan.Remove(project.Id);
        ReconcileEditorReferences(project);
        Persist();
        if (selectedProject == project) { LoadSelectedProject(); RefreshArtifacts(); }
        RefreshPipelineStatus();
        return result.Success;
    }

    bool ContainsPath(string parent, string child)
    {
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(child)) return false;
        var p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var c = Path.GetFullPath(child);
        return c.Equals(p, StringComparison.OrdinalIgnoreCase) || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    void ClearLogClicked(object sender, RoutedEventArgs e)
    {
        if (selectedProject == null) return;
        projectLogs[selectedProject.Id] = "";
        projectLogKeyIndices.Remove(selectedProject.Id);
        logText.Text = "";
        SaveProjectLog(selectedProject.Id);
    }

    static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    void AttachLogScrollViewer()
    {
        var scroll = FindDescendant<ScrollViewer>(logText);
        if (scroll == null)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AttachLogScrollViewer);
            return;
        }
        if (ReferenceEquals(logScrollViewer, scroll)) return;
        if (logScrollViewer != null) logScrollViewer.ViewChanged -= LogScrollViewerViewChanged;
        logScrollViewer = scroll;
        logScrollViewer.ViewChanged += LogScrollViewerViewChanged;
        logScrollViewer.PointerWheelChanged += (_, _) => MarkLogUserScroll();
        logFollowTail = true;
    }

    void MarkLogUserScroll()
    {
        if (logProgrammaticScroll) return;
        logTailUserInteraction = true;
        logFollowTail = false;
    }

    void LogScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll) return;
        if (logProgrammaticScroll || logTailScrollPending && !logTailUserInteraction) return;
        logFollowTail = scroll.ScrollableHeight - scroll.VerticalOffset <= 4;
    }

    void RequestLogTail()
    {
        logFollowTail = true;
        logTailUserInteraction = false;
        if (logTailScrollPending) return;
        logTailScrollPending = true;
        AttachLogScrollViewer();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                logTailScrollPending = false;
                if (!logFollowTail || logTailUserInteraction) return;
                var scroll = logScrollViewer ?? FindDescendant<ScrollViewer>(logText);
                if (scroll == null) return;
                logProgrammaticScroll = true;
                try { scroll.ChangeView(null, scroll.ScrollableHeight, null); }
                finally { logProgrammaticScroll = false; }
            });
        });
    }

    void RestoreLogScroll(double offset, bool followTail)
    {
        AttachLogScrollViewer();
        if (followTail)
        {
            RequestLogTail();
            return;
        }
        logFollowTail = false;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            var scroll = logScrollViewer ?? FindDescendant<ScrollViewer>(logText);
            if (scroll == null) return;
            logProgrammaticScroll = true;
            try { scroll.ChangeView(null, Math.Clamp(offset, 0, scroll.ScrollableHeight), null); }
            finally { logProgrammaticScroll = false; }
        });
    }

    void AppendLog(string? text, Guid? projectId = null, string? key = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var compactLines = text.Replace("\r\n", "\n").Split('\n').Select(x => x.Trim())
            .Where(x => x.Length > 0 && !Path.IsPathRooted(x) && !x.Contains("Mem:") && !x.StartsWith("Fra:") && !x.StartsWith("Blender", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (compactLines.Length == 0) return;
        var id = projectId ?? selectedProject?.Id;
        if (id == null) return;
        void Append()
        {
            AttachLogScrollViewer();
            var scroll = logScrollViewer ?? FindDescendant<ScrollViewer>(logText);
            var oldOffset = scroll?.VerticalOffset ?? 0;
            var followTail = logFollowTail;
            var current = projectLogs.TryGetValue(id.Value, out var value) && value.Length > 0
                ? value.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).ToList()
                : new List<string>();
            var timestamp = DateTime.Now.ToString("T", CultureInfo.CurrentCulture);
            var formatted = compactLines.Select(line => $"[{timestamp}] {line}").ToArray();
            projectLogKeyIndices.TryGetValue(id.Value, out var keyIndices);
            if (key != null && keyIndices != null && keyIndices.TryGetValue(key, out var existingIndex) && existingIndex < current.Count)
                current[existingIndex] = formatted[0];
            else
            {
                var firstIndex = current.Count;
                current.AddRange(formatted);
                if (key != null)
                {
                    keyIndices ??= [];
                    keyIndices[key] = firstIndex;
                    projectLogKeyIndices[id.Value] = keyIndices;
                }
            }
            if (current.Count > ActivityLogLineLimit)
            {
                current.RemoveRange(0, current.Count - ActivityLogLineLimit);
                projectLogKeyIndices.Remove(id.Value);
            }
            projectLogs[id.Value] = string.Join(Environment.NewLine, current);
            SaveProjectLog(id.Value);
            if (selectedProject?.Id == id)
            {
                logText.Text = projectLogs[id.Value];
                RestoreLogScroll(oldOffset, followTail);
            }
        }
        if (DispatcherQueue.HasThreadAccess) Append(); else DispatcherQueue.TryEnqueue(Append);
    }

    void RecordPipelineEvent(PipelineLogEvent progress, Stage stage, Guid projectId, Guid runId)
    {
        var message = progress.Level?.ToLowerInvariant() switch
        {
            "warning" => $"Warning · {stage.Title} · {progress.Message}",
            "error" => $"Error · {stage.Title} · {progress.Message}",
            _ => $"{stage.Title} · {progress.Message}"
        };
        var key = progress.Key == null ? null : $"{runId:N}:{progress.Key}";
        AppendLog(message, projectId, key);
    }

    string StageStartDetails(Stage stage, ProjectRecord project)
    {
        if (stage == Stage.ScanPreparation)
        {
            var scan = Path.GetFileName(project.Settings.ScanPreparation.ScanPath);
            var sides = new List<string>();
            if (project.Settings.ScanPreparation.PrepareLeft) sides.Add("Left");
            if (project.Settings.ScanPreparation.PrepareRight) sides.Add("Right");
            var whole = project.Settings.ScanPreparation.UsesWholeHead ? "whole head · " : "";
            return $"{scan} · {whole}{string.Join(" + ", sides)} ear{(sides.Count == 1 ? "" : "s")}";
        }
        if (stage == Stage.Numcalc || stage == Stage.Postprocessing)
            return $"Project output: {Path.GetFileName(project.SaveLocation)}";

        var inputs = new[]
        {
            ("Left", project.Settings.ScanPreparation.Enabled && project.Settings.ScanPreparation.PrepareLeft ? Path.Combine(project.SaveLocation, "Prepared", "Left.stl") : project.LeftEar),
            ("Right", project.Settings.ScanPreparation.Enabled && project.Settings.ScanPreparation.PrepareRight ? Path.Combine(project.SaveLocation, "Prepared", "Right.stl") : project.RightEar)
        }.Where(input => !string.IsNullOrWhiteSpace(input.Item2))
            .Select(input => $"{input.Item1} {Path.GetFileName(input.Item2)}");
        var description = string.Join(", ", inputs);
        return description.Length == 0 ? "" : "Inputs: " + description;
    }

    void RefreshNumCalcStatus() =>
        numCalcStatusText.Text = selectedProject == null ? "No project selected" :
            progressProject == selectedProject.Id && liveProgress != null ? liveProgress :
            CurrentStatus(selectedProject)?.NumCalc ?? "NumCalc: Checking results\u2026";
    void RefreshPipelineStatus()
    {
        if (selectedProject != null) _ = ReconcileOutputsAsync(selectedProject);
        if (selectedProject == null) { RefreshNumCalcStatus(); RefreshWorkflow(); return; }
        var status = CurrentStatus(selectedProject);
        var stages = Stage.GetValues();
        for (var i = 0; i < stages.Length; i++)
        {
            var stage = stages[i];
            var skipped = stage == Stage.Inference && !selectedProject.Settings.Inference.UsePredictionsForPreprocessing;
            var running = runs.TryGetValue(selectedProject.Id, out var active) && active.Stage == stage;
            var failed = FailedStages(selectedProject.Id).Contains(stage);
            var reason = StageUnavailableReason(stage, selectedProject);
            var complete = status?.Done(stage) == true;
            stageStatus[i].Text = skipped ? "Skipped" : running ? "Running…" : failed ? "Failed" : complete ? "Done" : reason != null ? "Blocked" : "Ready";
            stageStatus[i].Foreground = new SolidColorBrush(skipped ? ColorHelper.FromArgb(255, 130, 130, 130) : running ? Colors.DarkOrange : failed ? Colors.Firebrick : complete ? Colors.ForestGreen : Colors.Gray);
            ToolTipService.SetToolTip(stageStatus[i], reason ?? $"{stage.Title} is ready.");
        }
        UpdatePlacementButtons();
        RefreshProjectRows();
        RefreshNumCalcStatus();
        RefreshWorkspaceChrome();
        RefreshWorkflow();
        RefreshAcousticGridStatus();
    }

    bool InferenceIsAutomatic(ProjectRecord project) => project.Settings.Inference.UsePredictionsForPreprocessing && !project.Settings.ManualPPM.Enabled;
    bool StageCanRun(Stage stage, ProjectRecord? project) => StageUnavailableReason(stage, project) == null;

    string? StageUnavailableReason(Stage stage, ProjectRecord? project)
    {
        if (project == null) return "Select a project first.";
        if (scanAlignmentMode && alignmentSessionProject == project.Id) return "Save or cancel scan alignment before running a stage.";
        if (SettingDraftError(project) is string draftError) return draftError;
        if (projectOperations.Contains(project.Id) || OwnedProcess.HasProjectActivity(project.Id)) return "Wait for the project operation or editor to finish.";
        if (outputOperations.Contains(project.Id)) return "Wait for project outputs to finish updating.";
        if (runs.ContainsKey(project.Id)) return "Wait for the running stage to finish.";
        if (placementProjectId == project.Id) return "Finish microphone placement with Done or Cancel.";
        var snapshot = CurrentSnapshot(project);
        if (snapshot?.Status is { } status) return status.BlockedReason(stage);
        return snapshot?.Error is string error ? "Could not check inputs: " + error : "Checking project inputs\u2026";
    }

    Stage[] AutomaticStages(ProjectRecord project) => [
        .. (project.Settings.ScanPreparation.Enabled ? new[] { Stage.ScanPreparation } : Array.Empty<Stage>()),
        .. (InferenceIsAutomatic(project) ? new[] { Stage.Inference } : Array.Empty<Stage>()),
        Stage.Preprocessing, Stage.Numcalc, Stage.Postprocessing];
    bool IsMesh(string path) => new[] { ".stl", ".ply" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    HashSet<Stage> FailedStages(Guid id) { if (!failedStages.TryGetValue(id, out var set)) failedStages[id] = set = []; return set; }

    void SettingInfoClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string id || !settingHelp.TryGetValue(id, out var entry)) return;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        var panel = new StackPanel { Width = 360, Spacing = 8, Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = entry.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = entry.Description, TextWrapping = TextWrapping.Wrap });
        foreach (var publication in entry.Publications)
        {
            var link = new Button { Content = publication.Title, Tag = publication.Url, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 23, 105, 170)) };
            link.Click += PublicationClicked;
            panel.Children.Add(link);
        }
        flyout.Content = panel;
        flyout.ShowAt(button);
    }

    void PublicationClicked(object sender, RoutedEventArgs e) { if (sender is Button button && button.Tag is string url) OpenExternal(url); }
    void OpenDocumentationClicked(object sender, RoutedEventArgs e) => OpenExternal("https://any2hrtf.github.io/Pinna2HRTF/docs/");
    void OpenExternal(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

    void ShowAboutClicked(object sender, RoutedEventArgs e) => _ = ObserveUiTaskAsync(ShowAboutAsync(), "ShowAbout", selectedProject);
    async Task ShowAboutAsync()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "Unknown";
        var build = assembly.GetName().Version;
        var revision = ReadBuildDetail(Path.Combine(packageRoot, "build-revision.txt")) ?? "Unknown";
        var meshVersion = ReadBuildDetail(Path.Combine(environment.EffectiveMesh2HrtfPath, "..", "VERSION"));
        var details = new List<string> { $"Version {version} ({build})", $"Revision {revision}" };
        if (meshVersion != null) details.Add($"Mesh2HRTF {meshVersion}");
        var content = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var logoPath = Path.Combine(AppContext.BaseDirectory, "app_icon.png");
        if (File.Exists(logoPath)) content.Children.Add(new Image { Source = new BitmapImage(new Uri(logoPath)), Width = 96, Height = 96, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = "Pinna2HRTF", FontSize = 24, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = string.Join(Environment.NewLine, details), IsTextSelectionEnabled = true,
            FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var copy = new Button { Content = "Copy Version Info", HorizontalAlignment = HorizontalAlignment.Center };
        copy.Click += (_, _) =>
        {
            var data = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText("Pinna2HRTF" + Environment.NewLine + string.Join(Environment.NewLine, details));
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            copy.Content = "Copied";
        };
        content.Children.Add(copy);
        var dialog = new ContentDialog { Title = "About Pinna2HRTF", Content = content, CloseButtonText = "Close", XamlRoot = Root.XamlRoot };
        await ShowDialogAsync(dialog);

        static string? ReadBuildDetail(string path)
        {
            try { var value = File.ReadAllText(path).Trim(); return value.Length > 0 ? value : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    void LoadSettingHelp()
    {
        var path = Path.Combine(packageRoot, "ProjectSettingHelp.json");
        if (!File.Exists(path)) return;
        try { foreach (var entry in JsonSerializer.Deserialize<List<SettingHelpEntry>>(File.ReadAllText(path), jsonOptions) ?? []) settingHelp[entry.Id] = entry; } catch { settingHelp.Clear(); }
    }

    void UpdateViewerAppearance()
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        appBackgroundBrush.Color = dark ? ColorHelper.FromArgb(255, 32, 32, 32) : Colors.White;
        surfaceBrush.Color = dark ? ColorHelper.FromArgb(255, 38, 38, 38) : Colors.White;
        secondarySurfaceBrush.Color = dark ? ColorHelper.FromArgb(255, 45, 45, 45) : ColorHelper.FromArgb(255, 251, 251, 252);
        inputBackgroundBrush.Color = dark ? ColorHelper.FromArgb(255, 45, 45, 45) : Colors.White;
        borderBrush.Color = dark ? ColorHelper.FromArgb(255, 70, 70, 70) : ColorHelper.FromArgb(255, 220, 225, 228);
        primaryTextBrush.Color = dark ? ColorHelper.FromArgb(255, 235, 235, 235) : ColorHelper.FromArgb(255, 32, 32, 32);
        mutedTextBrush.Color = dark ? ColorHelper.FromArgb(255, 160, 160, 160) : ColorHelper.FromArgb(255, 105, 113, 125);
        viewerBackgroundBrush.Color = dark ? ColorHelper.FromArgb(255, 31, 36, 38) : ColorHelper.FromArgb(255, 237, 243, 242);
        viewerHintBackgroundBrush.Color = dark ? ColorHelper.FromArgb(215, 43, 46, 48) : ColorHelper.FromArgb(220, 255, 255, 255);
        viewerHintTextBrush.Color = dark ? Colors.White : ColorHelper.FromArgb(255, 48, 55, 58);
        placementBorder.Background = viewerHintBackgroundBrush;
        placementCoordinates.Foreground = viewerHintTextBrush;
        Root.Background = appBackgroundBrush;
        if (contentGrid != null) contentGrid.Background = appBackgroundBrush;
        if (meshViewerBackground != null) { meshViewerBackground.Background = viewerBackgroundBrush; meshViewport.BackgroundColor = viewerBackgroundBrush.Color; }
        foreach (var box in settingControls.Values.OfType<TextBox>().Append(logText))
        {
            box.Background = inputBackgroundBrush;
            box.Foreground = primaryTextBrush;
            box.BorderBrush = borderBrush;
        }
        foreach (var combo in new[] { modelPicker, artifactPicker })
        {
            combo.Background = inputBackgroundBrush;
            combo.Foreground = primaryTextBrush;
            combo.BorderBrush = borderBrush;
        }
        selectedArtifactText.Foreground = mutedTextBrush;
        viewerPlaceholder.Foreground = mutedTextBrush;
        numCalcStatusText.Foreground = mutedTextBrush;
        pipelineHintText.Foreground = mutedTextBrush;
        foreach (var row in projectRows.Values)
        {
            row.Name.Foreground = primaryTextBrush;
            row.Status.Foreground = mutedTextBrush;
        }
    }

    public void ShutdownForAppClose()
    {
        try { CloseNotifications(); } catch { }
        try { FinishFolderNameForClose(); } catch { }
        windowChrome?.Dispose();
        meshNavigation?.Dispose();
        editorLifetime.Cancel();
        statusWorker.Stop();
        geometryValueWorker.Stop();
        geometryPreviewWorker.Stop();
        hrtfWorker.Stop();
        OwnedProcess.StopAll();
        foreach (var editor in editorWindows.ToArray()) { try { editor.Close(); } catch { } }
        if (shutdownCleanupDone) return;
        shutdownCleanupDone = true;
        headPreviewGeneration++;
        headPreviewCancellation?.Cancel();
        headPreviewPending = false;
        headPreviewTimer?.Stop();
        try { if (placementSide != null) EndPlacement(); } catch { }
        try
        {
            meshLoadCancellation?.Cancel();
            meshLoadCancellation?.Dispose();
            meshLoadCancellation = null;
        }
        catch { }
        try { statusTimer.Stop(); } catch { }

        try
        {
            if (meshViewport.RenderHost != null)
                meshViewport.Detach();
        }
        catch { }
        foreach (var run in runs.Values) { run.Capture?.Dispose(); run.Reservation?.Dispose(); }
        foreach (var store in runs.Values.Select(run => run.Outputs).Distinct()) store?.ReleaseForRecovery();
        runs.Clear();
        queuedStages.Clear();
        if (!workspaceReady) return;
        try { Persist(); } catch { }
        try { SaveUiState(); } catch { }
        try { WriteViewerStates(); } catch { }
        try { SaveProjectLogs(); } catch { }
        try { InstallStagedUpdate(); } catch { }
    }

    bool UpdatingProjectFiles => projectsBeingRemoved.Count != 0 || projects.Any(project => outputOperations.Contains(project.Id));

    bool HasWorkToConfirm => runs.Count != 0 || editorWindows.Count != 0 || scanAlignmentMode || UpdatingProjectFiles;

    void AppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (closingConfirmed || !HasWorkToConfirm) { ShutdownForAppClose(); return; }
        args.Cancel = true;
        if (dialogGate.CurrentCount != 0) _ = ConfirmQuitAsync();
    }

    async Task ConfirmQuitAsync()
    {
        if (UpdatingProjectFiles)
        {
            await ShowDialogAsync(new ContentDialog { Title = "Project files are being updated.", Content = "Quit after the operation finishes.", CloseButtonText = "OK" });
            return;
        }
        var dialog = new ContentDialog { Title = "Quit Pinna2HRTF?", Content = "Quitting stops running tasks and discards unsaved changes in open editors. Save editor work before quitting.", PrimaryButtonText = "Quit", CloseButtonText = "Keep app open", DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary) QuitConfirmed();
    }

    void QuitConfirmed()
    {
        closingConfirmed = true;
        ShutdownForAppClose();
        Close();
    }

    void LoadRegistry()
    {
        if (File.Exists(registryPath))
        {
            try
            {
                registry = JsonSerializer.Deserialize<ProjectRegistry>(File.ReadAllText(registryPath), jsonOptions) ?? throw new InvalidDataException("Invalid registry.");
            }
            catch (Exception error) {
                registrySavingBlocked = true;
                ReportStateError("The project list could not be loaded. The original file is protected. Changes from this session are saved to " + registryPath + ".recovery.json.\n" + error.Message);
            }
        }
        registry.Folders ??= [];
        projects.Clear();
        foreach (var project in registry.Projects) projects.Add(project);
        var folderIds = registry.Folders.Select(folder => folder.Id).ToHashSet();
        foreach (var project in projects)
            if (project.FolderId is Guid id && !folderIds.Contains(id)) project.FolderId = null;
        if (projects.Count == 0) { initialProject = NewProject(1); projects.Add(initialProject); }
        selectedProject = projects.FirstOrDefault(x => x.Id == registry.SelectedProjectID) ?? projects.FirstOrDefault();
    }

    async Task<bool> UseBundledModelsAsync()
    {
        var records = projects.ToArray();
        JsonElement reply;
        try
        {
            reply = await RequestPythonAsync("project", new { action = "models", models = records.Select(project => new {
                model_config_file = project.Settings.Inference.ModelConfig, model_checkpoint = project.Settings.Inference.ModelCheckpoint }).ToArray() });
        }
        catch (Exception error) when (error is IOException or JsonException or OperationCanceledException) { return false; }
        var models = reply.GetProperty("models").EnumerateArray().ToArray();
        if (models.Length != records.Length) return false;
        var changed = false;
        foreach (var (project, model) in records.Zip(models))
        {
            var inference = project.Settings.Inference;
            if (model.TryGetProperty("model_config_file", out var config) && config.GetString() is string configPath && configPath != inference.ModelConfig)
            { inference.ModelConfig = configPath; changed = true; }
            if (model.TryGetProperty("model_checkpoint", out var checkpoint) && checkpoint.GetString() is string checkpointPath && checkpointPath != inference.ModelCheckpoint)
            { inference.ModelCheckpoint = checkpointPath; changed = true; }
        }
        return changed;
    }

    void LoadProjectLogs()
    {
        foreach (var project in projects)
        {
            var activityPath = ProjectActivityLogPath(project);
            if (activityPath != null && File.Exists(activityPath))
            {
                try
                {
                    var savedText = File.ReadAllText(activityPath);
                    var normalizedText = NormalizeActivityLog(savedText);
                    projectLogs[project.Id] = normalizedText;
                    if (!string.Equals(savedText, normalizedText, StringComparison.Ordinal)) SaveProjectLog(project.Id);
                }
                catch { }
            }
            if (LatestTechnicalLogPath(project) is string path) technicalLogPaths[project.Id] = path;
        }
    }

    void SaveProjectLogs()
    {
        foreach (var id in projectLogs.Keys.ToArray()) SaveProjectLog(id);
    }

    bool SaveProjectLog(Guid projectId)
    {
        var project = projects.FirstOrDefault(item => item.Id == projectId);
        var activityPath = project == null ? null : ProjectActivityLogPath(project);
        if (activityPath == null) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(activityPath)!);
            var temporaryPath = activityPath + ".tmp";
            File.WriteAllText(temporaryPath, projectLogs.TryGetValue(projectId, out var value) ? value : "", new UTF8Encoding(false));
            File.Move(temporaryPath, activityPath, true);
            return true;
        }
        catch { return false; }
    }

    const int ActivityLogLineLimit = 400;

    static string NormalizeActivityLog(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(Environment.NewLine, lines.TakeLast(ActivityLogLineLimit));
    }

    static string? ProjectLogDirectory(ProjectRecord project) => string.IsNullOrWhiteSpace(project.SaveLocation)
        ? null
        : ResolveProjectLogDirectory(project.SaveLocation);

    static string? ResolveProjectLogDirectory(string location)
    {
        try { return Path.Combine(Path.GetFullPath(location), "Logs"); }
        catch { return null; }
    }

    static string? ProjectActivityLogPath(ProjectRecord project) => ProjectLogDirectory(project) is string directory
        ? Path.Combine(directory, "Activity.log")
        : null;

    string TechnicalLogPath(ProjectRecord project, Stage stage, Guid runId, DateTime startedAt)
    {
        var directory = ProjectLogDirectory(project)
            ?? Path.Combine(appData, "Logs", project.Id.ToString("D"));
        var filename = $"{startedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{stage.Value}-{runId.ToString("N")[..8]}.log";
        return Path.Combine(directory, filename);
    }

    static string? LatestTechnicalLogPath(ProjectRecord project)
    {
        var directory = ProjectLogDirectory(project);
        if (directory == null || !Directory.Exists(directory)) return null;
        try
        {
            return Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly)
                .Where(path => !string.Equals(Path.GetFileName(path), "Activity.log", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    bool stateWarningVisible;
    void ReportStateError(string message)
    {
        System.Diagnostics.Debug.WriteLine(message);
        if (stateWarningVisible || shutdownCleanupDone) return;
        stateWarningVisible = true;
        DispatcherQueue.TryEnqueue(async () => {
            try { await ShowDialogAsync(new ContentDialog { Title = "Could not save app state", Content = message, CloseButtonText = "OK" }); }
            finally { stateWarningVisible = false; }
        });
    }
    void EnsureStateDirectory(string path)
    {
        try { Directory.CreateDirectory(path); }
        catch (Exception error) { ReportStateError(path + "\n" + error.Message); }
    }
    void SaveStateFile(string path, string text)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { HeadGeometry.AtomicWrite(path, text); }
        catch (Exception error) { ReportStateError(path + "\n" + error.Message); }
    }

    void Persist()
    {
        if (registrySavingBlocked) {
            var recovery = new ProjectRegistry { Projects = projects.ToList(), SelectedProjectID = selectedProject?.Id, Environment = environment, Folders = registry.Folders };
            SaveStateFile(registryPath + ".recovery.json", JsonSerializer.Serialize(recovery, jsonOptions));
            return;
        }
        registry = new ProjectRegistry { Projects = projects.ToList(), SelectedProjectID = selectedProject?.Id, Environment = environment, Folders = registry.Folders };
        SaveStateFile(registryPath, JsonSerializer.Serialize(registry, jsonOptions));
    }

    void LoadViewerStates()
    {
        if (!File.Exists(viewerStatePath)) return;
        try { foreach (var pair in JsonSerializer.Deserialize<Dictionary<Guid, ProjectViewerState>>(File.ReadAllText(viewerStatePath), jsonOptions) ?? []) viewerStates[pair.Key] = pair.Value; } catch { viewerStates.Clear(); }
    }
    DispatcherTimer? viewerStateTimer;
    void SaveViewerStates()
    {
        if (viewerStateTimer == null)
        {
            viewerStateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            viewerStateTimer.Tick += (_, _) => WriteViewerStates();
        }
        viewerStateTimer.Stop();
        viewerStateTimer.Start();
    }
    void WriteViewerStates()
    {
        viewerStateTimer?.Stop();
        SaveStateFile(viewerStatePath, JsonSerializer.Serialize(viewerStates, jsonOptions));
    }
    void LoadUiState() { if (!File.Exists(uiStatePath)) return; try { var state = JsonSerializer.Deserialize<WindowUiState>(File.ReadAllText(uiStatePath), jsonOptions); if (state != null) { projectsExpandedWidth = state.ProjectsWidth; liveLogExpandedHeight = state.LiveLogHeight; settingsExpandedWidth = state.SettingsWidth; } } catch { } }
    void SaveUiState() { SaveStateFile(uiStatePath, JsonSerializer.Serialize(new WindowUiState { ProjectsWidth = projectsExpandedWidth, LiveLogHeight = liveLogExpandedHeight, SettingsWidth = settingsExpandedWidth }, jsonOptions)); }
    string FindPackageRoot() { var current = new DirectoryInfo(AppContext.BaseDirectory); while (current != null) { if (File.Exists(Path.Combine(current.FullName, "pyproject.toml")) && Directory.Exists(Path.Combine(current.FullName, "HRTFCalculation"))) return current.FullName; current = current.Parent; } return AppContext.BaseDirectory; }
    EnvironmentConfig DefaultEnvironment()
    {
        var external = Path.Combine(packageRoot, "External");
        var bin = Path.Combine(external, "bin");
        return new EnvironmentConfig { UvExecutable = Path.Combine(bin, "uv.exe"), NumCalcExecutable = Path.Combine(bin, "NumCalc.exe"), MeshGradingExecutable = Path.Combine(bin, "hrtf_mesh_grading.exe"), ExternalDir = external };
    }
    ProjectRecord Clone(ProjectRecord project) => JsonSerializer.Deserialize<ProjectRecord>(JsonSerializer.Serialize(project, jsonOptions), jsonOptions) ?? project;

    string? PreprocessingMesh(ProjectRecord project, string side) => CurrentStatus(project)?.PreprocessingMesh(side);

    static bool SamePath(string? left, string? right) => !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    bool PositionMatchesMesh(ManualMicrophonePosition? position, string? mesh) => position != null && SamePath(position.MeshPath, mesh) &&
        position.MeshIdentity == MeshIdentity(mesh!) && double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z);

    string SideForPath(string path) => IsLeftMesh(path) ? "left" : IsRightMesh(path) ? "right" : "";
    string ArtifactSide(Artifact artifact) => artifact.Side ?? SideForPath(artifact.Path);
    bool IsLeftMesh(string path) => path.Contains("left", StringComparison.OrdinalIgnoreCase);
    bool IsRightMesh(string path) => path.Contains("right", StringComparison.OrdinalIgnoreCase);
    ManualMicrophonePosition? ManualPosition(ProjectRecord project, string side) => side == "left" ? project.Settings.Preprocessing.SourcePositionInputLeft : project.Settings.Preprocessing.SourcePositionInputRight;
    bool ValidManualPosition(ProjectRecord project, string side) => PositionMatchesMesh(ManualPosition(project, side), PreprocessingMesh(project, side));
    void InvalidateManualPositions(ProjectRecord project)
    {
        foreach (var side in new[] { "left", "right" })
        {
            var position = ManualPosition(project, side);
            if (position == null) continue;
            var mesh = PreprocessingMesh(project, side);
            if (string.IsNullOrWhiteSpace(mesh)) continue;
            var identity = MeshIdentity(mesh);
            if (string.IsNullOrEmpty(identity)) continue;
            if (SamePath(position.MeshPath, mesh) && position.MeshIdentity == identity &&
                double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z)) continue;
            if (side == "left") project.Settings.Preprocessing.SourcePositionInputLeft = null;
            else project.Settings.Preprocessing.SourcePositionInputRight = null;
        }
    }
    string MeshIdentity(string path) { try { var file = new FileInfo(path); return Path.GetFullPath(path).ToLowerInvariant() + ":" + file.Length + ":" + file.LastWriteTimeUtc.Ticks + ":" + FileFingerprints.Hash(path); } catch { return ""; } }

    System.Numerics.Vector3? MicrophonePosition(string meshPath)
    {
        if (selectedProject == null) return null;
        foreach (var side in new[] { "left", "right" })
        {
            var sideTitle = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(side);
            var simulationMesh = Path.Combine(selectedProject.SaveLocation, "Intermediates", sideTitle, "graded_head.ply");
            if (SamePath(meshPath, simulationMesh))
            {
                var parameters = Path.Combine(selectedProject.SaveLocation, "Projects", sideTitle, "parameters.json");
                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(parameters));
                    var values = document.RootElement.GetProperty("sourceCenter").EnumerateArray().Select(x => (float)x.GetDouble() * 1000).ToArray();
                    return values.Length == 3 && values.All(float.IsFinite) ? new System.Numerics.Vector3(values[0], values[1], values[2]) : null;
                }
                catch { return null; }
            }
            if (!SamePath(meshPath, PreprocessingMesh(selectedProject, side))) continue;
            var position = placementProjectId == selectedProject.Id && placementSide == side && PositionMatchesMesh(pendingMicrophonePosition, meshPath)
                ? pendingMicrophonePosition : ValidManualPosition(selectedProject, side) ? ManualPosition(selectedProject, side) : null;
            if (position != null) return new System.Numerics.Vector3((float)position.X, (float)position.Y, (float)position.Z);
        }
        return null;
    }

    sealed class ProjectRowUi
    {
        public Grid Root { get; }
        public TextBlock Name { get; }
        public TextBlock Status { get; }
        public ProgressRing Spinner { get; }

        public ProjectRowUi(ProjectRecord project, Func<Task<bool>> select, Action<ProjectRecord> rename, Action duplicate, Action remove, Action<ProjectRecord, Guid?> move, IReadOnlyList<ProjectFolder> folders, bool nested)
        {
            Root = new Grid { Margin = new Thickness(nested ? 25 : 8, 7, 8, 7), Tag = project, HorizontalAlignment = HorizontalAlignment.Stretch };
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            Name = new TextBlock { Text = project.Name, FontWeight = FontWeights.SemiBold, FontSize = 14 };
            Status = new TextBlock { Text = project.StatusText, FontSize = 11 };
            text.Children.Add(Name);
            text.Children.Add(Status);
            Root.Children.Add(text);
            Spinner = new ProgressRing { Width = 17, Height = 17, IsActive = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            Grid.SetColumn(Spinner, 1);
            Root.Children.Add(Spinner);
            var menu = new MenuFlyout();
            var renameItem = new MenuFlyoutItem { Text = "Rename Project" };
            renameItem.Click += async (_, _) => { if (await select()) rename(project); };
            var duplicateItem = new MenuFlyoutItem { Text = "Duplicate Project" };
            duplicateItem.Click += async (_, _) => { if (await select()) duplicate(); };
            var removeItem = new MenuFlyoutItem { Text = "Remove Project" };
            removeItem.Click += async (_, _) => { if (await select()) remove(); };
            var moveItem = new MenuFlyoutSubItem { Text = "Move to Folder" };
            menu.Opening += (_, _) =>
            {
                moveItem.Items.Clear();
                var unfiled = new MenuFlyoutItem { Text = "No Folder" };
                unfiled.Click += (_, _) => move(project, null);
                moveItem.Items.Add(unfiled);
                foreach (var folder in folders)
                {
                    var folderItem = new MenuFlyoutItem { Text = folder.Name, Tag = folder.Id };
                    folderItem.Click += (_, _) => move(project, folder.Id);
                    moveItem.Items.Add(folderItem);
                }
            };
            menu.Items.Add(renameItem);
            menu.Items.Add(duplicateItem);
            menu.Items.Add(moveItem);
            menu.Items.Add(removeItem);
            Root.ContextFlyout = menu;
        }
    }
}

record Artifact(string Title, string Path, string? Side = null, bool IsHeadPreview = false, string? Key = null, string? Group = null, bool Ready = true)
{
    public bool IsPressure => System.IO.Path.GetFileName(Path).Equals("NC.inp",StringComparison.OrdinalIgnoreCase) && File.Exists(Path) && Directory.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!,"be.out"));
    public bool Exists => IsHeadPreview ? Ready : File.Exists(Path) || IsPressure;
    public bool IsEarSurface => Group is "input" or "prepared" or "parametric";
    public bool IsMesh => new[] { ".stl", ".ply" }.Contains(System.IO.Path.GetExtension(Path), StringComparer.OrdinalIgnoreCase);
    public bool IsHRTF => System.IO.Path.GetExtension(Path).Equals(".sofa", StringComparison.OrdinalIgnoreCase);
    public bool IsImage => new[] { ".jpg", ".jpeg", ".png", ".bmp", ".gif" }.Contains(System.IO.Path.GetExtension(Path), StringComparer.OrdinalIgnoreCase);
    public bool IsText => new[] { ".txt", ".csv", ".json", ".yaml", ".yml", ".log", ".out" }.Contains(System.IO.Path.GetExtension(Path), StringComparer.OrdinalIgnoreCase);
}

// Value is the internal stage id (receipts, logs); Command is the CLI command named after the workflow step.
record Stage(string Value, string Title, string Command)
{
    public static readonly Stage ScanPreparation = new("scan-preparation", "Preparation", "preparation");
    public static readonly Stage Inference = new("inference", "Parametric ear model", "ear-model");
    public static readonly Stage Preprocessing = new("preprocessing", "Simulation setup", "simulation-setup");
    public static readonly Stage Numcalc = new("numcalc", "Calculation", "calculation");
    public static readonly Stage Postprocessing = new("postprocessing", "SOFA export", "sofa-export");
    public static Stage[] GetValues() => [ScanPreparation, Inference, Preprocessing, Numcalc, Postprocessing];
}

class ProjectRegistry { public string NumericFormat { get; set; } = "invariant-1"; public List<ProjectRecord> Projects { get; set; } = []; public Guid? SelectedProjectID { get; set; } public EnvironmentConfig Environment { get; set; } = new(); public List<ProjectFolder> Folders { get; set; } = []; }
class ProjectFolder { public Guid Id { get; set; } = Guid.NewGuid(); public string Name { get; set; } = ""; public bool IsExpanded { get; set; } = true; }
class WindowUiState { public double ProjectsWidth { get; set; } = 280; public double LiveLogHeight { get; set; } = 170; public double SettingsWidth { get; set; } = 390; }
class ProjectViewerState { public string? SelectedArtifactPath { get; set; } public string? SelectedArtifactKey { get; set; } public Dictionary<string, MeshCameraState> CameraByArtifact { get; set; } = []; }
class MeshCameraState { public double TargetX { get; set; } public double TargetY { get; set; } public double TargetZ { get; set; } public double Yaw { get; set; } public double Pitch { get; set; } public double Distance { get; set; } }
class SettingHelpEntry { public string Id { get; set; } = ""; public string Title { get; set; } = ""; public string Description { get; set; } = ""; public List<SettingHelpPublication> Publications { get; set; } = []; }
class SettingHelpPublication { public string Title { get; set; } = ""; public string Url { get; set; } = ""; }


[ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileDialogNative
{
    [PreserveSig] int Show(IntPtr owner);
    void SetFileTypes(uint count, IntPtr filters);
    void SetFileTypeIndex(uint index);
    void GetFileTypeIndex(out uint index);
    void Advise(IntPtr events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void SetDefaultFolder(IShellItemNative folder);
    void SetFolder(IShellItemNative folder);
    void GetFolder(out IShellItemNative folder);
    void GetCurrentSelection(out IShellItemNative item);
    void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
    void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
    void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
    void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
    void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
    void GetResult(out IShellItemNative item);
    void AddPlace(IShellItemNative place, uint alignment);
    void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
    void Close(int hr);
    void SetClientGuid(ref Guid guid);
    void ClearClientData();
    void SetFilter(IntPtr filter);
}

[ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IFileOpenDialogNative : IFileDialogNative
{
    void GetResults(out IShellItemArrayNative results);
    void GetSelectedItems(out IShellItemArrayNative results);
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItemNative
{
    void BindToHandler(IntPtr bindContext, ref Guid bhid, ref Guid riid, out IntPtr result);
    void GetParent(out IShellItemNative parent);
    void GetDisplayName(uint sigdnName, out IntPtr name);
    void GetAttributes(uint attributes, out uint result);
    void Compare(IShellItemNative item, uint hint, out int result);
}

[ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItemArrayNative { }

static class NativeFileDialog
{
    const uint FOS_PICKFOLDERS = 0x20;
    const uint FOS_FORCEFILESYSTEM = 0x40;
    const uint FOS_FILEMUSTEXIST = 0x1000;
    const uint FOS_PATHMUSTEXIST = 0x800;
    const uint SIGDN_FILESYSPATH = 0x80058000;
    static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    static readonly Guid IidShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IFileOpenDialogNative dialog);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemNative item);
    [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr memory);

    public static string? Pick(IntPtr owner, string? folder, bool folders)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var clsid = ClsidFileOpenDialog;
        var iid = typeof(IFileOpenDialogNative).GUID;
        if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out var dialog) != 0) return null;
        try
        {
            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST | (folders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST));
            var iidShellItem = IidShellItem;
            if (!string.IsNullOrWhiteSpace(folder) && SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iidShellItem, out var start) == 0)
                dialog.SetFolder(start);
            var result = dialog.Show(owner);
            if (result == unchecked((int)0x800704C7)) return "";
            if (result != 0) return null;
            dialog.GetResult(out var item);
            item.GetDisplayName(SIGDN_FILESYSPATH, out var raw);
            try { return Marshal.PtrToStringUni(raw); } finally { CoTaskMemFree(raw); }
        }
        catch { return null; }
    }
}

sealed class CursorGrid : Grid
{
    public CursorGrid(InputSystemCursorShape shape)
    {
        Loaded += (_, _) => ProtectedCursor = InputSystemCursor.Create(shape);
    }

    public void SetCursor(InputSystemCursorShape value)
    {
        DispatcherQueue.TryEnqueue(() => ProtectedCursor = InputSystemCursor.Create(value));
    }
}

sealed class MeshInputController(bool directTouchHandledByEditor = false) : InputController
{
    public override void OnPointerPressed(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (directTouchHandledByEditor && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch) return;
        base.OnPointerPressed(e);
    }

    static bool Pressed(global::Windows.System.VirtualKey key) => (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) & global::Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;
    static NavigationAction Action(Microsoft.UI.Input.PointerPointProperties properties) => NavigationBindings.Mouse(properties.IsMiddleButtonPressed, properties.IsRightButtonPressed,
        Pressed(global::Windows.System.VirtualKey.Shift), Pressed(global::Windows.System.VirtualKey.Control),
        properties.IsLeftButtonPressed, Pressed(global::Windows.System.VirtualKey.Menu));
    protected override bool IsStartRotate(Microsoft.UI.Input.PointerPointProperties properties) =>
        Action(properties) == NavigationAction.Orbit;

    protected override bool IsStartPan(Microsoft.UI.Input.PointerPointProperties properties) =>
        Action(properties) == NavigationAction.Pan;
    protected override bool IsStartZoom(Microsoft.UI.Input.PointerPointProperties properties) =>
        Action(properties) == NavigationAction.Zoom;
}

class MeshData
{
    public string Path { get; }
    public MeshGeometry3D Geometry { get; }
    public System.Numerics.Vector3 Center { get; }
    public double Scale { get; }
    public double MaximumDimension { get; }
    public MeshData(string path, MeshGeometry3D geometry, System.Numerics.Vector3 center, double scale, double maximumDimension) { Path = path; Geometry = geometry; Center = center; Scale = scale; MaximumDimension = maximumDimension; }
    public System.Numerics.Vector3 ToDisplay(System.Numerics.Vector3 raw) => (raw - Center) * (float)Scale;
    public System.Numerics.Vector3 ToRaw(System.Numerics.Vector3 display) => display / (float)Scale + Center;
}

static class MeshLoader
{
    static MeshGeometry3D NewGeometry() => new()
    {
        Positions = new Vector3Collection(),
        Indices = new IntCollection()
    };

    static (Vector3Collection Positions, IntCollection Indices) GetMeshCollections(MeshGeometry3D mesh)
    {
        if (mesh.Positions is not { } positions || mesh.Indices is not { } indices)
            throw new InvalidOperationException("Mesh geometry collections are not initialized.");
        return (positions, indices);
    }

    public static MeshData Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Mesh file was not found.", path);
        var mesh = NewGeometry();
        if (Path.GetExtension(path).Equals(".ply", StringComparison.OrdinalIgnoreCase)) LoadPly(path, mesh); else LoadStl(path, mesh);
        var (positions, indices) = GetMeshCollections(mesh);
        if (positions.Count == 0 || indices.Count < 3) throw new InvalidDataException($"Mesh contains no usable triangles: {path}");
        var min = new System.Numerics.Vector3(positions.Min(x => x.X), positions.Min(x => x.Y), positions.Min(x => x.Z));
        var max = new System.Numerics.Vector3(positions.Max(x => x.X), positions.Max(x => x.Y), positions.Max(x => x.Z));
        var center = (min + max) / 2;
        var maximum = Math.Max(max.X - min.X, Math.Max(max.Y - min.Y, max.Z - min.Z));
        var scale = 180 / Math.Max(maximum, 1);
        for (var i = 0; i < positions.Count; i++) positions[i] = (positions[i] - center) * (float)scale;
        CalculateNormals(mesh);
        return new MeshData(path, mesh, center, scale, maximum * scale);
    }

    static void LoadStl(string path, MeshGeometry3D mesh)
    {
        var (positions, indices) = GetMeshCollections(mesh);
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 84)
        {
            var offset = 84;
            var count = BitConverter.ToUInt32(bytes, 80);
            var expected = 84L + count * 50L;
            if (expected == bytes.Length)
            {
                for (var i = 0; i < count; i++)
                {
                    if (offset + 50 > bytes.Length) throw new InvalidDataException($"Binary STL triangle {i} is truncated: {path}");
                    offset += 12;
                    var start = positions.Count;
                    for (var v = 0; v < 3; v++)
                    {
                        positions.Add(new System.Numerics.Vector3(BitConverter.ToSingle(bytes, offset), BitConverter.ToSingle(bytes, offset + 4), BitConverter.ToSingle(bytes, offset + 8)));
                        offset += 12;
                    }
                    indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
                    offset += 2;
                }
                return;
            }
        }
        var vertices = new List<System.Numerics.Vector3>(3);
        foreach (var line in File.ReadLines(path))
        {
            var p = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || !p[0].Equals("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            if (p.Length < 4 || !float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || !float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                vertices.Clear();
                continue;
            }
            vertices.Add(new System.Numerics.Vector3(x, y, z));
            if (vertices.Count == 3)
            {
                var start = positions.Count;
                foreach (var vertex in vertices) positions.Add(vertex);
                indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
                vertices.Clear();
            }
        }
        if (indices.Count == 0) throw new InvalidDataException($"STL contains no usable triangles: {path}");
    }

    sealed class PlyElement
    {
        public string Name { get; init; } = "";
        public int Count { get; init; }
        public List<PlyProperty> Properties { get; } = [];
    }

    sealed class PlyProperty
    {
        public string Name { get; init; } = "";
        public bool IsList { get; init; }
        public string Type { get; init; } = "";
        public string? CountType { get; init; }
        public string? ItemType { get; init; }
    }

    static void LoadPly(string path, MeshGeometry3D mesh)
    {
        var (positions, indices) = GetMeshCollections(mesh);
        var bytes = File.ReadAllBytes(path);
        var headerEnd = FindPlyHeaderEnd(bytes);
        if (headerEnd < 0) throw new InvalidDataException($"PLY header is missing end_header: {path}");
        var header = Encoding.ASCII.GetString(bytes, 0, headerEnd);
        var elements = new List<PlyElement>();
        PlyElement? current = null;
        var format = "";
        foreach (var raw in header.Split('\n'))
        {
            var p = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0 || p[0].Equals("comment", StringComparison.OrdinalIgnoreCase) || p[0].Equals("obj_info", StringComparison.OrdinalIgnoreCase)) continue;
            if (p[0].Equals("format", StringComparison.OrdinalIgnoreCase) && p.Length >= 2) format = p[1].ToLowerInvariant();
            else if (p[0].Equals("element", StringComparison.OrdinalIgnoreCase) && p.Length >= 3 && int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
            {
                current = new PlyElement { Name = p[1].ToLowerInvariant(), Count = count }; elements.Add(current);
            }
            else if (p[0].Equals("property", StringComparison.OrdinalIgnoreCase) && current != null)
            {
                if (p.Length >= 5 && p[1].Equals("list", StringComparison.OrdinalIgnoreCase)) current.Properties.Add(new PlyProperty { IsList = true, CountType = p[2].ToLowerInvariant(), ItemType = p[3].ToLowerInvariant(), Name = p[4] });
                else if (p.Length >= 3) current.Properties.Add(new PlyProperty { Type = p[1].ToLowerInvariant(), Name = p[2] });
            }
        }
        var vertexElement = elements.FirstOrDefault(e => e.Name == "vertex");
        var faceElement = elements.FirstOrDefault(e => e.Name == "face");
        if (vertexElement == null || vertexElement.Count <= 0 || faceElement == null || faceElement.Count < 0) throw new InvalidDataException($"PLY does not define usable vertex/face elements: {path}");
        var xProperty = vertexElement.Properties.FindIndex(p => p.Name.Equals("x", StringComparison.OrdinalIgnoreCase));
        var yProperty = vertexElement.Properties.FindIndex(p => p.Name.Equals("y", StringComparison.OrdinalIgnoreCase));
        var zProperty = vertexElement.Properties.FindIndex(p => p.Name.Equals("z", StringComparison.OrdinalIgnoreCase));
        if (xProperty < 0 || yProperty < 0 || zProperty < 0) throw new InvalidDataException($"PLY vertex element has no x/y/z properties: {path}");
        var faceList = faceElement.Properties.FirstOrDefault(p => p.IsList && (p.Name.Equals("vertex_indices", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("vertex_index", StringComparison.OrdinalIgnoreCase))) ?? faceElement.Properties.FirstOrDefault(p => p.IsList);
        if (faceList == null) throw new InvalidDataException($"PLY face element has no vertex index list: {path}");

        if (format == "ascii")
        {
            using var reader = new StreamReader(new MemoryStream(bytes, headerEnd, bytes.Length - headerEnd), Encoding.ASCII, false);
            for (var i = 0; i < vertexElement.Count; i++)
            {
                var tokens = (reader.ReadLine() ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < vertexElement.Properties.Count || !float.TryParse(tokens[xProperty], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) || !float.TryParse(tokens[yProperty], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) || !float.TryParse(tokens[zProperty], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) throw new InvalidDataException($"PLY vertex {i} is invalid: {path}");
                positions.Add(new System.Numerics.Vector3(x, y, z));
            }
            for (var i = 0; i < faceElement.Count; i++)
            {
                var tokens = (reader.ReadLine() ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length == 0 || !int.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) || count < 3 || tokens.Length < count + 1) continue;
                var faceIndices = new int[count]; var valid = true;
                for (var j = 0; j < count; j++) if (!int.TryParse(tokens[j + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out faceIndices[j]) || faceIndices[j] < 0 || faceIndices[j] >= vertexElement.Count) { valid = false; break; }
                if (!valid) continue;
                for (var j = 1; j < count - 1; j++) { indices.Add(faceIndices[0]); indices.Add(faceIndices[j]); indices.Add(faceIndices[j + 1]); }
            }
        }
        else if (format == "binary_little_endian")
        {
            using var reader = new BinaryReader(new MemoryStream(bytes, headerEnd, bytes.Length - headerEnd), Encoding.ASCII, false);
            var faceIndices = new List<int>(3);
            foreach (var element in elements)
            {
                for (var i = 0; i < element.Count; i++)
                {
                    if (element == vertexElement)
                    {
                        var point = System.Numerics.Vector3.Zero;
                        foreach (var property in element.Properties)
                        {
                            if (property.IsList) { var n = checked((int)ReadPlyScalar(reader, property.CountType!)); for (var j = 0; j < n; j++) _ = ReadPlyScalar(reader, property.ItemType!); continue; }
                            var value = ReadPlyScalar(reader, property.Type);
                            if (property.Name.Equals("x", StringComparison.OrdinalIgnoreCase)) point.X = (float)value;
                            else if (property.Name.Equals("y", StringComparison.OrdinalIgnoreCase)) point.Y = (float)value;
                            else if (property.Name.Equals("z", StringComparison.OrdinalIgnoreCase)) point.Z = (float)value;
                        }
                        positions.Add(point);
                    }
                    else if (element == faceElement)
                    {
                        faceIndices.Clear();
                        foreach (var property in element.Properties)
                        {
                            if (!property.IsList) { _ = ReadPlyScalar(reader, property.Type); continue; }
                            var n = checked((int)ReadPlyScalar(reader, property.CountType!));
                            var isFace = ReferenceEquals(property, faceList);
                            for (var j = 0; j < n; j++)
                            {
                                var value = ReadPlyScalar(reader, property.ItemType!);
                                if (isFace) faceIndices.Add(value is < 0 or > int.MaxValue ? -1 : (int)value);
                            }
                        }
                        if (faceIndices.Count < 3 || faceIndices.Any(index => index < 0 || index >= vertexElement.Count)) continue;
                        for (var j = 1; j < faceIndices.Count - 1; j++) { indices.Add(faceIndices[0]); indices.Add(faceIndices[j]); indices.Add(faceIndices[j + 1]); }
                    }
                    else
                    {
                        foreach (var property in element.Properties)
                        {
                            if (property.IsList) { var n = checked((int)ReadPlyScalar(reader, property.CountType!)); for (var j = 0; j < n; j++) _ = ReadPlyScalar(reader, property.ItemType!); }
                            else _ = ReadPlyScalar(reader, property.Type);
                        }
                    }
                }
            }
        }
        else throw new InvalidDataException($"Unsupported PLY format '{format}'. Supported formats are ASCII and binary_little_endian: {path}");
        if (indices.Count == 0) throw new InvalidDataException($"PLY contains no usable faces: {path}");
    }

    static int FindPlyHeaderEnd(byte[] bytes)
    {
        var marker = Encoding.ASCII.GetBytes("end_header");
        for (var i = 0; i <= bytes.Length - marker.Length; i++)
        {
            var match = true; for (var j = 0; j < marker.Length; j++) if (bytes[i + j] != marker[j]) { match = false; break; }
            if (!match) continue;
            var end = i + marker.Length; while (end < bytes.Length && (bytes[end] == 13 || bytes[end] == 10)) { end++; if (bytes[end - 1] == 10) break; }
            return end;
        }
        return -1;
    }

    static double ReadPlyScalar(BinaryReader reader, string type) => type switch
    {
        "char" or "int8" => reader.ReadSByte(), "uchar" or "uint8" => reader.ReadByte(), "short" or "int16" => reader.ReadInt16(), "ushort" or "uint16" => reader.ReadUInt16(), "int" or "int32" => reader.ReadInt32(), "uint" or "uint32" => reader.ReadUInt32(), "float" or "float32" => reader.ReadSingle(), "double" or "float64" => reader.ReadDouble(), _ => throw new InvalidDataException($"Unsupported PLY property type '{type}'.")
    };

    public static MeshGeometry3D CreateSphere(System.Numerics.Vector3 center, double radius)
    {
        var mesh = NewGeometry(); var (positions, indices) = GetMeshCollections(mesh); const int slices = 16; const int stacks = 8;
        for (var stack = 0; stack <= stacks; stack++) { var phi = Math.PI * stack / stacks; for (var slice = 0; slice <= slices; slice++) { var theta = 2 * Math.PI * slice / slices; positions.Add(center + new System.Numerics.Vector3((float)(radius * Math.Sin(phi) * Math.Cos(theta)), (float)(radius * Math.Sin(phi) * Math.Sin(theta)), (float)(radius * Math.Cos(phi)))); } }
        for (var stack = 0; stack < stacks; stack++) for (var slice = 0; slice < slices; slice++) { var first = stack * (slices + 1) + slice; var second = first + slices + 1; indices.Add(first); indices.Add(second); indices.Add(first + 1); indices.Add(first + 1); indices.Add(second); indices.Add(second + 1); }
        CalculateNormals(mesh);
        return mesh;
    }

    internal static void CalculateNormals(MeshGeometry3D mesh)
    {
        var (positions, indices) = GetMeshCollections(mesh);
        var normals = new Vector3Collection();
        for (var i = 0; i < positions.Count; i++)
            normals.Add(System.Numerics.Vector3.Zero);
        for (var i = 0; i + 2 < indices.Count; i += 3)
        {
            var ia = indices[i];
            var ib = indices[i + 1];
            var ic = indices[i + 2];
            if (ia < 0 || ib < 0 || ic < 0 || ia >= positions.Count || ib >= positions.Count || ic >= positions.Count)
                continue;
            var face = System.Numerics.Vector3.Cross(positions[ib] - positions[ia], positions[ic] - positions[ia]);
            if (face.LengthSquared() < 1e-12f)
                continue;
            normals[ia] += face;
            normals[ib] += face;
            normals[ic] += face;
        }
        for (var i = 0; i < normals.Count; i++)
        {
            var normal = normals[i];
            normals[i] = normal.LengthSquared() < 1e-12f ? new System.Numerics.Vector3(0, 0, 1) : System.Numerics.Vector3.Normalize(normal);
        }
        mesh.Normals = normals;
        mesh.UpdateBounds();
    }
}
