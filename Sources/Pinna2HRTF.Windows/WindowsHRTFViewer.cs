using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;
using Windows.Storage.Pickers;
using Line = Microsoft.UI.Xaml.Shapes.Line;
using Point = Windows.Foundation.Point;
using Polyline = Microsoft.UI.Xaml.Shapes.Polyline;
using Rect = Windows.Foundation.Rect;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly Grid hrtfViewer = new() { Visibility = Visibility.Collapsed };
    readonly TextBlock hrtfStatus = new() { FontSize = 12, Margin = new Thickness(12, 6, 12, 6), TextTrimming = TextTrimming.CharacterEllipsis };
    CancellationTokenSource? hrtfLifetime;
    string? hrtfArtifactKey;

    void InstallHRTFViewer(Grid viewerGrid)
    {
        hrtfViewer.RowDefinitions.Add(new());
        hrtfViewer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        hrtfViewer.Background = viewerBackgroundBrush;
        var status = new Border { Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(0, 1, 0, 0), Child = hrtfStatus };
        Grid.SetRow(status, 1);
        hrtfViewer.Children.Add(status);
        hrtfStatus.Foreground = mutedTextBrush;
        hrtfStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => ToolTipService.SetToolTip(hrtfStatus, hrtfStatus.Text));
        viewerGrid.Children.Add(hrtfViewer);
    }

    bool ShowsHRTF(Artifact artifact) => hrtfLifetime != null && hrtfArtifactKey == (artifact.Key ?? artifact.Path);

    void CloseHRTFViewer()
    {
        if (hrtfLifetime == null) return;
        hrtfLifetime.Cancel();
        hrtfLifetime = null;
        hrtfArtifactKey = null;
        foreach (var child in hrtfViewer.Children.Where(x => Grid.GetRow((FrameworkElement)x) == 0).ToList()) hrtfViewer.Children.Remove(child);
        hrtfStatus.Text = "";
        hrtfViewer.Visibility = Visibility.Collapsed;
        pressureToolbar.Child = null;
        pressureToolbar.Visibility = Visibility.Collapsed;
    }

    void OpenHRTFArtifact(Artifact artifact)
    {
        if (ShowsHRTF(artifact)) return;
        if (currentMesh != null && selectedArtifactPath != null && SamePath(currentMesh.Path, selectedArtifactPath)) SaveMeshCamera();
        ResetViewer();
        selectedArtifactPath = artifact.Path;
        selectedArtifactSide = artifact.Side;
        RememberSelectedArtifact(artifact.Path);
        selectedArtifactText.Text = artifact.Title;
        hrtfLifetime = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        hrtfArtifactKey = artifact.Key ?? artifact.Path;
        hrtfViewer.Visibility = Visibility.Visible;
        viewerPlaceholder.Visibility = Visibility.Collapsed;
        _ = ObserveUiTaskAsync(ShowHRTFAsync(artifact, hrtfLifetime.Token), "HRTF viewer", selectedProject);
    }

    sealed record HRTFPlot(double[] X, double[] Y, double[][] Values, string XLabel, string YLabel, string Unit, double Minimum, double Maximum)
    {
        public static HRTFPlot Read(JsonElement json)
        {
            double[] Numbers(JsonElement array) => array.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            var plot = new HRTFPlot(Numbers(json.GetProperty("x")), Numbers(json.GetProperty("y")), json.GetProperty("values").EnumerateArray().Select(Numbers).ToArray(),
                json.GetProperty("x_label").GetString() ?? "", json.GetProperty("y_label").GetString() ?? "", json.GetProperty("unit").GetString() ?? "",
                json.GetProperty("minimum").GetDouble(), json.GetProperty("maximum").GetDouble());
            if (plot.Values.Length != plot.Y.Length || plot.Values.Any(row => row.Length != plot.X.Length) || plot.X.Length == 0)
                throw new InvalidDataException("Invalid HRTF plot data.");
            return plot;
        }
        public bool Frequency => XLabel.StartsWith("Frequency", StringComparison.Ordinal);
    }

    static double[] CellEdges(IReadOnlyList<double> values)
    {
        if (values.Count < 2) return [(values.Count == 0 ? 0 : values[0]) - 1, (values.Count == 0 ? 0 : values[0]) + 1];
        var edges = new double[values.Count + 1];
        for (var i = 1; i < values.Count; i++) edges[i] = (values[i - 1] + values[i]) / 2;
        edges[0] = values[0] - (edges[1] - values[0]);
        edges[^1] = values[^1] + (values[^1] - edges[^2]);
        return edges;
    }

    static IEnumerable<double> AxisTicks(double low, double high, int count)
    {
        var raw = (high - low) / Math.Max(count, 1);
        if (!(raw > 0)) yield break;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1.0, 2, 5, 10 }.Select(x => x * magnitude).First(x => x >= raw);
        for (var tick = Math.Ceiling(low / step) * step; tick <= high + step * 1e-9; tick += step) yield return tick;
    }

    async Task ShowHRTFAsync(Artifact artifact, CancellationToken lifetime)
    {
        var tools = EffectiveTools();
        var ear = artifact.Side == "right" ? "right" : "left";
        var source = artifact.Path;
        var planes = new[] { "median", "horizontal" };
        var plane = new ComboBox { Header = "Plane", ItemsSource = new[] { "Median", "Horizontal" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var display = new ComboBox { Header = "Display", ItemsSource = new[] { "Magnitude Spectrum", "Energy–Time Curve" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var upsampled = new CheckBox { Content = "Upsampled", Visibility = Visibility.Collapsed, MinWidth = 0 };
        var range = new ComboBox { Header = "Frequency", ItemsSource = new[] { "Full Range", "0–3 kHz", "3–18 kHz", "Custom" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var minimum = new NumberBox { Header = "Minimum frequency (Hz)", Value = 1000, Visibility = Visibility.Collapsed };
        var maximum = new NumberBox { Header = "Maximum frequency (Hz)", Value = 18000, Visibility = Visibility.Collapsed };
        var logarithmic = new ToggleSwitch { Header = "Logarithmic frequency axis" };
        var smoothingValues = new[] { 0, 12, 6, 3 };
        var smoothing = new ComboBox { Header = "Smoothing", ItemsSource = new[] { "Off", "1/12 octave", "1/6 octave", "1/3 octave" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var ranges = new[] { 30.0, 40, 50, 60, 80 };
        var dynamicRange = new ComboBox { Header = "Dynamic range", ItemsSource = ranges.Select(x => $"{x:0} dB").ToArray(), SelectedIndex = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
        var normalize = new ToggleSwitch { Header = "Normalize to maximum", IsOn = true };
        var locked = new ToggleSwitch { Header = "Lock color scale" };
        ToolTipService.SetToolTip(locked, "Keep the color range when changing the plane or display");
        var options = new StackPanel { Spacing = 10, Width = 300, Children = { minimum, maximum, logarithmic, smoothing, dynamicRange, normalize, locked } };
        var optionsButton = new DropDownButton { Content = "Options", Flyout = new Flyout { Content = options, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft } };
        var export = new Button { Content = "Export PNG…", IsEnabled = false };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { upsampled, optionsButton, export } };
        pressureToolbar.Child = PressureControls([plane, display, range, actions]);
        pressureToolbar.Visibility = Visibility.Visible;

        var layout = new Grid { Padding = new Thickness(12, 16, 12, 12), RowSpacing = 10 };
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var canvas = new Canvas { Background = new SolidColorBrush(Colors.Transparent) };
        layout.Children.Add(canvas);
        var readout = new TextBlock { FontSize = 12, Foreground = primaryTextBrush };
        var readoutHost = new Border { Background = surfaceBrush, BorderBrush = borderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 90, 0),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false, Child = readout };
        layout.Children.Add(readoutHost);
        var spectrumTitle = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = primaryTextBrush, VerticalAlignment = VerticalAlignment.Center };
        var closeSpectrum = new Button { Content = new SymbolIcon(Symbol.Cancel), HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(6) };
        ToolTipService.SetToolTip(closeSpectrum, "Close");
        var spectrumCanvas = new Canvas { Height = 160 };
        var spectrumHeader = new Grid();
        spectrumHeader.Children.Add(spectrumTitle); spectrumHeader.Children.Add(closeSpectrum);
        var spectrum = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed, Children = { spectrumHeader, spectrumCanvas } };
        Grid.SetRow(spectrum, 1);
        layout.Children.Add(spectrum);
        hrtfViewer.Children.Add(layout);

        HRTFPlot? plot = null; SolidColorBrush[] palette = []; (double Low, double High) scale = (-50, 0);
        int? selectedRow = null; var revision = 0;
        Rect area = default; double[] columns = [], rows = [];

        bool Logarithmic() => logarithmic.IsOn && plot is { Frequency: true } current && current.X[0] > 0;
        double PX(double value) => area.X + (value - columns[0]) / (columns[^1] - columns[0]) * area.Width;
        double PY(double value) => area.Bottom - (value - rows[0]) / (rows[^1] - rows[0]) * area.Height;
        SolidColorBrush CellBrush(double value)
        {
            if (palette.Length == 0) return mutedTextBrush;
            var fraction = (value - scale.Low) / Math.Max(scale.High - scale.Low, 1e-9);
            return palette[Math.Clamp((int)Math.Round(fraction * (palette.Length - 1)), 0, palette.Length - 1)];
        }
        string FrequencyText(double hz) => hz >= 1000 ? $"{hz / 1000:0.#}k" : $"{hz:0}";
        void Label(Canvas target, string text, double left, double top, double width, TextAlignment alignment, double angle = 0, bool muted = true)
        {
            var block = new TextBlock { Text = text, Width = width, TextAlignment = alignment, FontSize = 12, Foreground = muted ? mutedTextBrush : primaryTextBrush };
            if (angle != 0) block.RenderTransform = new RotateTransform { Angle = angle };
            Canvas.SetLeft(block, left); Canvas.SetTop(block, top); target.Children.Add(block);
        }
        void Stroke(Canvas target, double x1, double y1, double x2, double y2) =>
            target.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = mutedTextBrush, StrokeThickness = 1 });
        IEnumerable<double> XTicks(double low, double high, double width) => Logarithmic()
            ? Enumerable.Range((int)Math.Floor(low), (int)Math.Ceiling(high) - (int)Math.Floor(low) + 1).SelectMany(decade => new[] { 1.0, 2, 5 }.Select(m => Math.Log10(m) + decade)).Where(t => t >= low && t <= high)
            : AxisTicks(low, high, Math.Max((int)(width / 90), 2));

        void Draw()
        {
            canvas.Children.Clear();
            if (plot == null || canvas.ActualWidth < 50 || canvas.ActualHeight < 50) return;
            area = new Rect(62, 4, Math.Max(canvas.ActualWidth - 62 - 84, 10), Math.Max(canvas.ActualHeight - 4 - 46, 10));
            columns = CellEdges(Logarithmic() ? plot.X.Select(Math.Log10).ToArray() : plot.X);
            rows = CellEdges(plot.Y);
            for (var row = 0; row < plot.Y.Length; row++)
            {
                double top = PY(rows[row + 1]), bottom = PY(rows[row]);
                for (var column = 0; column < plot.X.Length; column++)
                {
                    double left = PX(columns[column]), right = PX(columns[column + 1]);
                    var cell = new Rectangle { Width = Math.Max(right - left + 0.5, 0), Height = Math.Max(bottom - top + 0.5, 0), Fill = CellBrush(plot.Values[row][column]) };
                    Canvas.SetLeft(cell, left); Canvas.SetTop(cell, top); canvas.Children.Add(cell);
                }
            }
            if (selectedRow is int selected && selected < plot.Y.Length)
            {
                var outline = new Rectangle { Width = area.Width, Height = PY(rows[selected]) - PY(rows[selected + 1]), Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 1.5 };
                Canvas.SetLeft(outline, area.X); Canvas.SetTop(outline, PY(rows[selected + 1])); canvas.Children.Add(outline);
            }
            Stroke(canvas, area.Left, area.Top, area.Left, area.Bottom);
            Stroke(canvas, area.Left, area.Bottom, area.Right, area.Bottom);
            foreach (var tick in XTicks(columns[0], columns[^1], area.Width))
            {
                var x = PX(tick); var value = Logarithmic() ? Math.Pow(10, tick) : tick;
                Stroke(canvas, x, area.Bottom, x, area.Bottom + 4);
                Label(canvas, plot.Frequency ? FrequencyText(value) : $"{value:0.##}", x - 30, area.Bottom + 6, 60, TextAlignment.Center);
            }
            foreach (var tick in AxisTicks(rows[0], rows[^1], Math.Max((int)(area.Height / 45), 2)))
            {
                var y = PY(tick);
                Stroke(canvas, area.Left - 4, y, area.Left, y);
                Label(canvas, $"{tick:0}", area.Left - 56, y - 8, 50, TextAlignment.Right);
            }
            Label(canvas, plot.Frequency ? (Logarithmic() ? "Frequency (Hz, log)" : "Frequency (Hz)") : plot.XLabel, area.Left, area.Bottom + 24, area.Width, TextAlignment.Center, muted: false);
            Label(canvas, plot.YLabel, 2, area.Bottom, area.Height, TextAlignment.Center, -90, muted: false);
            var bar = new Rect(area.Right + 18, area.Top, 14, area.Height);
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(0, 0) };
            for (var i = 0; i < palette.Length; i += 16) gradient.GradientStops.Add(new GradientStop { Color = palette[i].Color, Offset = i / (double)(palette.Length - 1) });
            if (palette.Length > 0) gradient.GradientStops.Add(new GradientStop { Color = palette[^1].Color, Offset = 1 });
            var barShape = new Rectangle { Width = bar.Width, Height = bar.Height, Fill = gradient, Stroke = mutedTextBrush, StrokeThickness = 0.5 };
            Canvas.SetLeft(barShape, bar.X); Canvas.SetTop(barShape, bar.Y); canvas.Children.Add(barShape);
            foreach (var tick in AxisTicks(scale.Low, scale.High, Math.Max((int)(area.Height / 45), 2)))
                Label(canvas, $"{tick:0}", bar.Right + 5, bar.Bottom - (tick - scale.Low) / Math.Max(scale.High - scale.Low, 1e-9) * bar.Height - 8, 30, TextAlignment.Left);
            Label(canvas, plot.Unit, bar.Right + 34, area.Bottom, area.Height, TextAlignment.Center, -90);
        }

        void DrawSpectrum()
        {
            spectrumCanvas.Children.Clear();
            if (plot == null || selectedRow is not int row || row >= plot.Y.Length) { spectrum.Visibility = Visibility.Collapsed; return; }
            spectrum.Visibility = Visibility.Visible;
            var angle = plot.YLabel.Split(" (")[0].ToLowerInvariant();
            spectrumTitle.Text = $"{(ear == "right" ? "Right" : "Left")} ear, {plot.Y[row]:0}° {angle}";
            if (spectrumCanvas.ActualWidth < 50) return;
            var values = plot.Values[row];
            var bounds = new Rect(62, 4, Math.Max(spectrumCanvas.ActualWidth - 62 - 84, 10), spectrumCanvas.Height - 26);
            var xs = Logarithmic() ? plot.X.Select(Math.Log10).ToArray() : plot.X;
            double low = values.Min(), high = Math.Max(values.Max(), low + 1);
            double SX(double v) => bounds.X + (v - xs[0]) / Math.Max(xs[^1] - xs[0], 1e-9) * bounds.Width;
            double SY(double v) => bounds.Bottom - (v - low) / (high - low) * bounds.Height;
            var line = new Polyline { Stroke = primaryTextBrush, StrokeThickness = 1.5 };
            for (var i = 0; i < values.Length; i++) line.Points.Add(new Point(SX(xs[i]), SY(values[i])));
            spectrumCanvas.Children.Add(line);
            Stroke(spectrumCanvas, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom);
            Stroke(spectrumCanvas, bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom);
            foreach (var tick in XTicks(xs[0], xs[^1], bounds.Width))
            {
                var value = Logarithmic() ? Math.Pow(10, tick) : tick;
                Label(spectrumCanvas, plot.Frequency ? FrequencyText(value) : $"{value:0.##}", SX(tick) - 30, bounds.Bottom + 4, 60, TextAlignment.Center);
            }
            foreach (var tick in AxisTicks(low, high, 3))
                Label(spectrumCanvas, $"{tick:0}", bounds.Left - 56, SY(tick) - 8, 50, TextAlignment.Right);
        }

        (int Column, int Row)? CellAt(Point point)
        {
            if (plot == null || columns.Length < 2) return null;
            var column = Enumerable.Range(0, plot.X.Length).Cast<int?>().FirstOrDefault(i => point.X >= PX(columns[i!.Value]) && point.X <= PX(columns[i.Value + 1]));
            var row = Enumerable.Range(0, plot.Y.Length).Cast<int?>().FirstOrDefault(i => point.Y <= PY(rows[i!.Value]) && point.Y >= PY(rows[i.Value + 1]));
            return column is int c && row is int r ? (c, r) : null;
        }

        Dictionary<string, object?> Request(string action)
        {
            var request = new Dictionary<string, object?>
            {
                ["action"] = action, ["source"] = source, ["ear"] = ear, ["plane"] = planes[Math.Max(plane.SelectedIndex, 0)],
                ["display"] = display.SelectedIndex == 1 ? "etc" : "magnitude", ["log_frequency"] = logarithmic.IsOn,
                ["smoothing"] = smoothingValues[Math.Max(smoothing.SelectedIndex, 0)], ["range"] = ranges[Math.Max(dynamicRange.SelectedIndex, 0)], ["normalize"] = normalize.IsOn
            };
            (double Low, double High)? bounds = range.SelectedIndex switch { 1 => (0, 3000), 2 => (3000, 18000), 3 => (minimum.Value, maximum.Value), _ => null };
            if (bounds is { } b && double.IsFinite(b.Low) && double.IsFinite(b.High)) { request["min_frequency"] = b.Low; request["max_frequency"] = b.High; }
            if (upsampled.Visibility == Visibility.Visible && upsampled.IsChecked == true) request["upsampled"] = true;
            return request;
        }

        async Task Load()
        {
            using var snapshot = CaptureTools(tools);
            var requested = ++revision;
            hrtfStatus.Text = "Loading HRTF…";
            try
            {
                var result = HRTFPlot.Read(await RequestPythonAsync("hrtf", Request("plot"), lifetime));
                if (lifetime.IsCancellationRequested || requested != revision) return;
                plot = result;
                if (!locked.IsOn) scale = (result.Minimum, Math.Max(result.Maximum, result.Minimum + 0.001));
                if (selectedRow >= result.Y.Length) selectedRow = null;
                export.IsEnabled = true;
                hrtfStatus.Text = $"{result.Y.Length} directions";
                Draw(); DrawSpectrum();
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (lifetime.IsCancellationRequested || requested != revision) return;
                plot = null; export.IsEnabled = false; canvas.Children.Clear(); spectrum.Visibility = Visibility.Collapsed;
                hrtfStatus.Text = error.Message;
            }
        }

        var remembered = appPreferences.HRTFViewer;
        plane.SelectedIndex = Math.Max(0, Array.IndexOf(planes, remembered.Plane));
        display.SelectedIndex = remembered.Display == "etc" ? 1 : 0;
        range.SelectedIndex = Math.Clamp(remembered.FrequencyRange, 0, 3);
        minimum.Value = remembered.MinimumFrequency;
        maximum.Value = remembered.MaximumFrequency;
        logarithmic.IsOn = remembered.LogFrequency;
        smoothing.SelectedIndex = Math.Max(0, Array.IndexOf(smoothingValues, remembered.Smoothing));
        dynamicRange.SelectedIndex = Array.IndexOf(ranges, remembered.DynamicRange) is var rangeIndex and >= 0 ? rangeIndex : 2;
        normalize.IsOn = remembered.Normalize;
        locked.IsOn = remembered.LockScale;
        upsampled.IsChecked = remembered.ShowUpsampled;
        if (remembered.LockScale && remembered.LockedScale is [var lockedLow, var lockedHigh] && lockedLow < lockedHigh) scale = (lockedLow, lockedHigh);
        void Remember()
        {
            remembered.Plane = planes[Math.Max(plane.SelectedIndex, 0)];
            remembered.Display = display.SelectedIndex == 1 ? "etc" : "magnitude";
            remembered.FrequencyRange = Math.Max(range.SelectedIndex, 0);
            if (double.IsFinite(minimum.Value)) remembered.MinimumFrequency = minimum.Value;
            if (double.IsFinite(maximum.Value)) remembered.MaximumFrequency = maximum.Value;
            remembered.LogFrequency = logarithmic.IsOn;
            remembered.Smoothing = smoothingValues[Math.Max(smoothing.SelectedIndex, 0)];
            remembered.DynamicRange = ranges[Math.Max(dynamicRange.SelectedIndex, 0)];
            remembered.Normalize = normalize.IsOn;
            remembered.LockScale = locked.IsOn;
            remembered.LockedScale = locked.IsOn ? [scale.Low, scale.High] : null;
            remembered.ShowUpsampled = upsampled.IsChecked == true;
            SaveAppPreferences();
        }

        void UpdateVisibility()
        {
            range.IsEnabled = display.SelectedIndex == 0;
            minimum.Visibility = maximum.Visibility = display.SelectedIndex == 0 && range.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            logarithmic.IsEnabled = smoothing.IsEnabled = display.SelectedIndex == 0;
        }
        async void Changed() { if (lifetime.IsCancellationRequested) return; Remember(); UpdateVisibility(); await Load(); }
        foreach (var box in new[] { plane, display, range, smoothing, dynamicRange }) box.SelectionChanged += (_, _) => Changed();
        foreach (var number in new[] { minimum, maximum }) number.ValueChanged += (_, _) => Changed();
        foreach (var toggle in new[] { logarithmic, normalize }) toggle.Toggled += (_, _) => Changed();
        upsampled.Click += (_, _) => Changed();
        locked.Toggled += (_, _) => { if (locked.IsOn) Remember(); else Changed(); };
        canvas.SizeChanged += (_, _) => Draw();
        spectrumCanvas.SizeChanged += (_, _) => DrawSpectrum();
        canvas.PointerMoved += (_, e) =>
        {
            if (plot == null || CellAt(e.GetCurrentPoint(canvas).Position) is not { } cell) { readoutHost.Visibility = Visibility.Collapsed; return; }
            var x = plot.X[cell.Column];
            readout.Text = $"{(plot.Frequency ? (x >= 1000 ? $"{x / 1000:0.##} kHz" : $"{x:0} Hz") : $"{x:0.##} ms")} · {plot.Y[cell.Row]:0}° · {plot.Values[cell.Row][cell.Column]:0.0} dB";
            readoutHost.Visibility = Visibility.Visible;
        };
        canvas.PointerExited += (_, _) => readoutHost.Visibility = Visibility.Collapsed;
        canvas.PointerPressed += (_, e) => { selectedRow = CellAt(e.GetCurrentPoint(canvas).Position)?.Row; Draw(); DrawSpectrum(); };
        closeSpectrum.Click += (_, _) => { selectedRow = null; Draw(); DrawSpectrum(); };
        export.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = $"{System.IO.Path.GetFileNameWithoutExtension(source)}_{ear}_{planes[Math.Max(plane.SelectedIndex, 0)]}{(Request("export").ContainsKey("upsampled") ? "_upsampled" : "")}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeChoices.Add("PNG image", new List<string> { ".png" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                var file = await picker.PickSaveFileAsync();
                if (file == null || lifetime.IsCancellationRequested) return;
                using var snapshot = CaptureTools(tools);
                var request = Request("export"); request["output"] = file.Path;
                await RequestPythonAsync("hrtf", request, lifetime);
                hrtfStatus.Text = "Saved " + file.Name;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested) hrtfStatus.Text = error.Message; }
        };

        using (CaptureTools(tools))
        {
            try
            {
                var catalog = await RequestPythonAsync("hrtf", new { action = "inspect", source }, lifetime);
                if (lifetime.IsCancellationRequested) return;
                var hex = catalog.GetProperty("colormap").GetString() ?? "";
                if (catalog.TryGetProperty("upsampled", out var dense) && dense.ValueKind == JsonValueKind.Object)
                {
                    upsampled.Visibility = Visibility.Visible;
                    ToolTipService.SetToolTip(upsampled, $"Show the spatially upsampled HRTFs ({dense.GetProperty("directions").GetInt32()} instead of {catalog.GetProperty("directions").GetInt32()} directions)");
                }
                palette = Enumerable.Range(0, hex.Length / 6).Select(i => new SolidColorBrush(ColorHelper.FromArgb(255,
                    Convert.ToByte(hex.Substring(i * 6, 2), 16), Convert.ToByte(hex.Substring(i * 6 + 2, 2), 16), Convert.ToByte(hex.Substring(i * 6 + 4, 2), 16)))).ToArray();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { if (!lifetime.IsCancellationRequested) hrtfStatus.Text = error.Message; return; }
        }
        UpdateVisibility();
        await Load();
    }
}
