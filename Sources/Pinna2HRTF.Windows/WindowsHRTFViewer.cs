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

    sealed record HRTFDirections(double[] Azimuth, double[] Elevation, double[] X, double[][] Values, int[] Plane)
    {
        public static HRTFDirections Read(JsonElement json)
        {
            double[] Numbers(JsonElement array) => array.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            return new HRTFDirections(Numbers(json.GetProperty("azimuth")), Numbers(json.GetProperty("elevation")), Numbers(json.GetProperty("x")),
                json.GetProperty("values").EnumerateArray().Select(Numbers).ToArray(), json.GetProperty("plane").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        }
        public string Title(int index) => $"{Azimuth[index]:0}° az, {Elevation[index]:0}° el";
        public int Nearest(double x) => Enumerable.Range(0, X.Length).MinBy(i => Math.Abs(X[i] - x));
    }

    sealed record HRTFMesh(double[][] Vertices, int[][] Faces, double[][] Normals, double Extent, string? Side)
    {
        public static HRTFMesh? Read(JsonElement json)
        {
            var vertices = json.GetProperty("vertices").EnumerateArray().Select(v => v.EnumerateArray().Select(x => x.GetDouble()).ToArray()).Where(v => v.Length == 3).ToArray();
            var faces = json.GetProperty("faces").EnumerateArray().Select(f => f.EnumerateArray().Select(x => x.GetInt32()).ToArray())
                .Where(f => f.Length == 3 && f.All(i => i >= 0 && i < vertices.Length)).ToArray();
            if (faces.Length == 0) return null;
            double[] Normal(int[] face)
            {
                double[] a = vertices[face[0]], b = vertices[face[1]], c = vertices[face[2]];
                double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                return [uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx];
            }
            var outward = faces.Sum(f => { var n = Normal(f); return Enumerable.Range(0, 3).Sum(k => n[k] * (vertices[f[0]][k] + vertices[f[1]][k] + vertices[f[2]][k])); });
            if (outward < 0) faces = faces.Select(f => new[] { f[0], f[2], f[1] }).ToArray();
            var normals = faces.Select(f => { var n = Normal(f); var length = Math.Sqrt(n.Sum(x => x * x)); return length > 0 ? n.Select(x => x / length).ToArray() : new double[3]; }).ToArray();
            return new HRTFMesh(vertices, faces, normals, vertices.Max(v => Math.Sqrt(v.Sum(x => x * x))), json.TryGetProperty("side", out var side) && side.ValueKind == JsonValueKind.String ? side.GetString() : null);
        }
    }

    static readonly global::Windows.UI.Color[] PinColors = [Colors.Orange, Colors.HotPink, Colors.MediumPurple, Colors.MediumAquamarine, Colors.Peru, Colors.DeepSkyBlue];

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
        var ear = "left";
        var bothEars = false;
        var source = artifact.Path;
        var planes = new[] { "median", "horizontal" };
        var earBox = new ComboBox { Header = "Ear", ItemsSource = new[] { "Left Ear", "Right Ear" }, SelectedIndex = 0, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        var plane = new ComboBox { Header = "Plane", ItemsSource = new[] { "Median", "Horizontal" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var display = new ComboBox { Header = "Display", ItemsSource = new[] { "Magnitude Spectrum", "Energy–Time Curve", "Interaural Time Difference" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var itdMethods = new[] { "threshold", "maxiacce" };
        var itdMethod = new ComboBox { Header = "ITD method", ItemsSource = new[] { "Threshold", "Maximum IACC" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var showsDirections = new ToggleButton { Content = new SymbolIcon(Symbol.World), VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(showsDirections, "Show all directions around the head. Drag, swipe or scroll to rotate the sphere; pinch or Ctrl+scroll to zoom.");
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
        var options = new StackPanel { Spacing = 10, Width = 300, Children = { minimum, maximum, itdMethod, logarithmic, smoothing, dynamicRange, normalize, locked } };
        var optionsButton = new DropDownButton { Content = new SymbolIcon(Symbol.Setting), VerticalAlignment = VerticalAlignment.Bottom, Flyout = new Flyout { Content = options, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft } };
        var export = new Button { Content = new SymbolIcon(Symbol.Save), IsEnabled = false, VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(optionsButton, "Options");
        ToolTipService.SetToolTip(export, "Export PNG…");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { showsDirections, optionsButton, export } };
        var toolbar = new Grid { ColumnSpacing = 8 };
        foreach (var (control, width) in new (FrameworkElement, double)[] { (earBox, 90), (plane, 100), (display, 140), (range, 100), (upsampled, 0), (actions, 0) })
        {
            toolbar.ColumnDefinitions.Add(width > 0 ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = width } : new ColumnDefinition { Width = GridLength.Auto });
            control.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(control, toolbar.ColumnDefinitions.Count - 1);
            toolbar.Children.Add(control);
        }
        plane.MaxWidth = 180; display.MaxWidth = 240; range.MaxWidth = 160;
        plane.HorizontalAlignment = display.HorizontalAlignment = range.HorizontalAlignment = HorizontalAlignment.Left;
        pressureToolbar.Child = toolbar;
        pressureToolbar.Visibility = Visibility.Visible;

        var layout = new Grid { Padding = new Thickness(12, 16, 12, 12), RowSpacing = 10 };
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new());
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var canvas = new Canvas { Background = new SolidColorBrush(Colors.Transparent) };
        layout.Children.Add(canvas);
        var sphereCanvas = new Canvas { Width = 280, Background = new SolidColorBrush(Colors.Transparent), Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0) };
        ToolTipService.SetToolTip(sphereCanvas, "Drag to rotate. Click a direction to compare its spectrum.");
        Grid.SetColumn(sphereCanvas, 1);
        layout.Children.Add(sphereCanvas);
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
        Grid.SetColumnSpan(spectrum, 2);
        layout.Children.Add(spectrum);
        hrtfViewer.Children.Add(layout);

        HRTFPlot? plot = null; SolidColorBrush[] palette = []; (double Low, double High) scale = (-50, 0);
        int? selectedRow = null; var revision = 0;
        (double[] X, double[] Y)? itd = null;
        HRTFDirections? directions = null; var pinned = new List<int>(); int? hoveredColumn = null; var directionsRevision = 0;
        double cameraAzimuth = 35, cameraElevation = 20, zoom = 1; HRTFMesh? mesh = null; string? meshEar = null; string? meshLoading = null; Point? dragOrigin = null; (double Azimuth, double Elevation) dragStart = default; var dragged = false;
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

        var accent = new SolidColorBrush(Application.Current.Resources.TryGetValue("SystemAccentColor", out var accentValue) && accentValue is global::Windows.UI.Color accentColor ? accentColor : Colors.DodgerBlue);
        string DisplayName() => display.SelectedIndex switch { 1 => "etc", 2 => "itd", _ => "magnitude" };
        string PlaneName() => planes[Math.Max(plane.SelectedIndex, 0)];

        void DrawSpectrum()
        {
            spectrumCanvas.Children.Clear();
            var series = new List<(string Title, double[] X, double[] Values, Brush Brush)>();
            if (plot != null && selectedRow is int row && row < plot.Y.Length)
                series.Add(($"{plot.Y[row]:0}° {plot.YLabel.Split(" (")[0].ToLowerInvariant()}", plot.X, plot.Values[row], accent));
            if (directions != null)
                for (var slot = 0; slot < pinned.Count; slot++)
                    if (pinned[slot] < directions.Values.Length)
                        series.Add((directions.Title(pinned[slot]), directions.X, directions.Values[pinned[slot]], new SolidColorBrush(PinColors[slot % PinColors.Length])));
            if (plot == null || series.Count == 0) { spectrum.Visibility = Visibility.Collapsed; return; }
            spectrum.Visibility = Visibility.Visible;
            spectrumTitle.Text = (bothEars ? $"{(ear == "right" ? "Right" : "Left")} ear: " : "") + string.Join(", ", series.Select(x => x.Title));
            if (spectrumCanvas.ActualWidth < 50) return;
            var bounds = new Rect(62, 4, Math.Max(spectrumCanvas.ActualWidth - 62 - 84, 10), spectrumCanvas.Height - 26);
            var logarithmicAxis = Logarithmic() && series.All(x => x.X[0] > 0);
            double Axis(double value) => logarithmicAxis ? Math.Log10(value) : value;
            double xLow = series.Min(x => Axis(x.X[0])), xHigh = Math.Max(series.Max(x => Axis(x.X[^1])), xLow + 1e-6);
            double low = series.Min(x => x.Values.Min()), high = Math.Max(series.Max(x => x.Values.Max()), low + 1);
            double SX(double v) => bounds.X + (Axis(v) - xLow) / (xHigh - xLow) * bounds.Width;
            double SY(double v) => bounds.Bottom - (v - low) / (high - low) * bounds.Height;
            foreach (var line in series)
            {
                var polyline = new Polyline { Stroke = line.Brush, StrokeThickness = 1.5 };
                for (var i = 0; i < line.Values.Length; i++) polyline.Points.Add(new Point(SX(line.X[i]), SY(line.Values[i])));
                spectrumCanvas.Children.Add(polyline);
            }
            Stroke(spectrumCanvas, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom);
            Stroke(spectrumCanvas, bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom);
            foreach (var tick in XTicks(xLow, xHigh, bounds.Width))
            {
                var value = logarithmicAxis ? Math.Pow(10, tick) : tick;
                Label(spectrumCanvas, plot.Frequency ? FrequencyText(value) : $"{value:0.##}", bounds.X + (tick - xLow) / (xHigh - xLow) * bounds.Width - 30, bounds.Bottom + 4, 60, TextAlignment.Center);
            }
            foreach (var tick in AxisTicks(low, high, 3))
                Label(spectrumCanvas, $"{tick:0}", bounds.Left - 56, SY(tick) - 8, 50, TextAlignment.Right);
        }

        void DrawITD()
        {
            canvas.Children.Clear();
            if (itd is not { } curve || curve.X.Length == 0 || canvas.ActualWidth < 50 || canvas.ActualHeight < 50) return;
            var bounds = new Rect(62, 4, Math.Max(canvas.ActualWidth - 62 - 24, 10), Math.Max(canvas.ActualHeight - 4 - 46, 10));
            var limit = Math.Max(curve.Y.Max(value => Math.Abs(value)) * 1.1, 100);
            double SX(double v) => bounds.X + (v + 180) / 360 * bounds.Width;
            double SY(double v) => bounds.Y + (limit - v) / (2 * limit) * bounds.Height;
            Stroke(canvas, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom);
            Stroke(canvas, bounds.Left, bounds.Bottom, bounds.Right, bounds.Bottom);
            Stroke(canvas, bounds.Left, SY(0), bounds.Right, SY(0));
            var line = new Polyline { Stroke = accent, StrokeThickness = 1.5 };
            for (var i = 0; i < curve.X.Length; i++) line.Points.Add(new Point(SX(curve.X[i]), SY(curve.Y[i])));
            canvas.Children.Add(line);
            for (var tick = -180.0; tick <= 180; tick += 45)
            {
                Stroke(canvas, SX(tick), bounds.Bottom, SX(tick), bounds.Bottom + 4);
                Label(canvas, $"{tick:0}", SX(tick) - 30, bounds.Bottom + 6, 60, TextAlignment.Center);
            }
            foreach (var tick in AxisTicks(-limit, limit, Math.Max((int)(bounds.Height / 45), 2)))
                Label(canvas, $"{tick:0}", bounds.Left - 56, SY(tick) - 8, 50, TextAlignment.Right);
            Label(canvas, "Azimuth (deg)", bounds.Left, bounds.Bottom + 24, bounds.Width, TextAlignment.Center, muted: false);
            Label(canvas, "ITD (µs)", 2, bounds.Bottom, bounds.Height, TextAlignment.Center, -90, muted: false);
        }

        (double X, double Y, double Depth) Project(double x, double y, double z, Point center, double radius)
        {
            double azimuth = cameraAzimuth * Math.PI / 180, elevation = cameraElevation * Math.PI / 180;
            var right = (-Math.Sin(azimuth), Math.Cos(azimuth), 0.0);
            var up = (-Math.Sin(elevation) * Math.Cos(azimuth), -Math.Sin(elevation) * Math.Sin(azimuth), Math.Cos(elevation));
            var toward = (Math.Cos(elevation) * Math.Cos(azimuth), Math.Cos(elevation) * Math.Sin(azimuth), Math.Sin(elevation));
            return (center.X + (x * right.Item1 + y * right.Item2) * radius, center.Y - (x * up.Item1 + y * up.Item2 + z * up.Item3) * radius,
                    x * toward.Item1 + y * toward.Item2 + z * toward.Item3);
        }

        (double X, double Y, double Z) Direction(int index)
        {
            double azimuth = directions!.Azimuth[index] * Math.PI / 180, elevation = directions.Elevation[index] * Math.PI / 180;
            return (Math.Cos(elevation) * Math.Cos(azimuth), Math.Cos(elevation) * Math.Sin(azimuth), Math.Sin(elevation));
        }

        int? NearestDirection(Point location)
        {
            if (directions == null) return null;
            var center = new Point(sphereCanvas.ActualWidth / 2, sphereCanvas.ActualHeight / 2);
            var radius = Math.Max(Math.Min(sphereCanvas.ActualWidth, sphereCanvas.ActualHeight) / 2 - 16, 10) * zoom;
            return Enumerable.Range(0, directions.Azimuth.Length)
                .Select(i => { var d = Direction(i); var p = Project(d.X, d.Y, d.Z, center, radius); return (Index: i, p.X, p.Y, p.Depth); })
                .Where(p => p.Depth > -0.15 && Math.Abs(p.X - location.X) < 10 && Math.Abs(p.Y - location.Y) < 10)
                .OrderByDescending(p => p.Depth).Select(p => (int?)p.Index).FirstOrDefault();
        }

        void DrawSphere()
        {
            sphereCanvas.Children.Clear();
            sphereCanvas.Visibility = showsDirections.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            if (directions == null || sphereCanvas.Visibility != Visibility.Visible || sphereCanvas.ActualHeight < 50) return;
            var center = new Point(sphereCanvas.ActualWidth / 2, sphereCanvas.ActualHeight / 2);
            var radius = Math.Max(Math.Min(sphereCanvas.ActualWidth, sphereCanvas.ActualHeight) / 2 - 16, 10) * zoom;
            var count = directions.Azimuth.Length;
            var dot = Math.Clamp(42 / Math.Sqrt(count), 1.3, 5.5);
            var broadband = directions.Values.Select(levels => 10 * Math.Log10(Math.Max(levels.Average(v => Math.Pow(10, v / 10)), 1e-30))).ToArray();
            double bandLow = broadband.Min(), bandHigh = Math.Max(broadband.Max(), bandLow + 1e-9);
            int? column = hoveredColumn is int hovered && plot != null && hovered < plot.X.Length ? directions.Nearest(plot.X[hovered]) : null;
            Brush PointBrush(int index) => column is int c
                ? CellBrush(directions.Values[index][c])
                : CellBrush(scale.Low + (broadband[index] - bandLow) / (bandHigh - bandLow) * (scale.High - scale.Low));
            var outline = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * radius, Height = 2 * radius, Stroke = mutedTextBrush, StrokeThickness = 1, Opacity = 0.4 };
            Canvas.SetLeft(outline, center.X - radius); Canvas.SetTop(outline, center.Y - radius); sphereCanvas.Children.Add(outline);
            foreach (var latitude in new[] { -60.0, -30, 0, 30, 60 })
            {
                var ring = new Polyline { Stroke = mutedTextBrush, StrokeThickness = 0.75, Opacity = latitude == 0 ? 0.35 : 0.15 };
                for (var step = 0; step <= 72; step++)
                {
                    double azimuth = step * 5 * Math.PI / 180, elevation = latitude * Math.PI / 180;
                    var p = Project(Math.Cos(elevation) * Math.Cos(azimuth), Math.Cos(elevation) * Math.Sin(azimuth), Math.Sin(elevation), center, radius);
                    ring.Points.Add(new Point(p.X, p.Y));
                }
                sphereCanvas.Children.Add(ring);
            }
            var projected = Enumerable.Range(0, count).Select(i => { var d = Direction(i); return Project(d.X, d.Y, d.Z, center, radius); }).ToArray();
            void DrawPoint(int index, double opacity)
            {
                var ellipse = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * dot, Height = 2 * dot, Fill = PointBrush(index), Opacity = opacity };
                Canvas.SetLeft(ellipse, projected[index].X - dot); Canvas.SetTop(ellipse, projected[index].Y - dot); sphereCanvas.Children.Add(ellipse);
            }
            void DrawPlane(bool front)
            {
                for (var i = 1; i < directions.Plane.Length; i++)
                {
                    int first = directions.Plane[i - 1], second = directions.Plane[i];
                    if ((projected[first].Depth + projected[second].Depth >= 0) != front) continue;
                    var a = Direction(first); var b = Direction(second);
                    if (Math.Acos(Math.Clamp(a.X * b.X + a.Y * b.Y + a.Z * b.Z, -1, 1)) * 180 / Math.PI >= 45) continue;
                    sphereCanvas.Children.Add(new Line { X1 = projected[first].X, Y1 = projected[first].Y, X2 = projected[second].X, Y2 = projected[second].Y,
                        Stroke = accent, StrokeThickness = front ? 2.5 : 1.5, Opacity = front ? 1 : 0.35 });
                }
            }
            var order = Enumerable.Range(0, count).OrderBy(i => projected[i].Depth).ToArray();
            foreach (var index in order.Where(i => projected[i].Depth < 0)) DrawPoint(index, 0.25);
            DrawPlane(false);
            if (mesh is { Extent: > 0 } model)
            {
                double azimuthRadians = cameraAzimuth * Math.PI / 180, elevationRadians = cameraElevation * Math.PI / 180;
                double[] toward = [Math.Cos(elevationRadians) * Math.Cos(azimuthRadians), Math.Cos(elevationRadians) * Math.Sin(azimuthRadians), Math.Sin(elevationRadians)];
                double[] up = [-Math.Sin(elevationRadians) * Math.Cos(azimuthRadians), -Math.Sin(elevationRadians) * Math.Sin(azimuthRadians), Math.Cos(elevationRadians)];
                double[] right = [-Math.Sin(azimuthRadians), Math.Cos(azimuthRadians), 0];
                double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
                var light = Enumerable.Range(0, 3).Select(k => toward[k] * 0.8 + up[k] * 0.45 - right[k] * 0.35).ToArray();
                var lightLength = Math.Sqrt(Dot(light, light));
                var meshScale = radius * 0.4 / model.Extent;
                var earSign = (model.Side ?? ear) == "right" ? -1.0 : 1.0;
                var pinna = model.Vertices.Max(v => -v[1] * earSign);
                var screen = model.Vertices.Select(v => new Point(center.X + Dot(v, right) * meshScale, center.Y - Dot(v, up) * meshScale)).ToArray();
                var accentColor = accent.Color;
                foreach (var face in Enumerable.Range(0, model.Faces.Length).Where(i => Dot(model.Normals[i], toward) > 0)
                             .OrderBy(i => model.Faces[i].Sum(v => Dot(model.Vertices[v], toward))))
                {
                    var corners = model.Faces[face];
                    var shade = 0.32 + 0.6 * Math.Max(Dot(model.Normals[face], light) / lightLength, 0);
                    var gray = (byte)Math.Round(255 * shade);
                    var color = ColorHelper.FromArgb(255, gray, gray, gray);
                    if (corners.Average(v => model.Vertices[v][1]) * earSign > pinna)
                        color = ColorHelper.FromArgb(255, (byte)((gray + accentColor.R) / 2), (byte)((gray + accentColor.G) / 2), (byte)((gray + accentColor.B) / 2));
                    var brush = new SolidColorBrush(color);
                    sphereCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Polygon { Fill = brush, Stroke = brush, StrokeThickness = 0.5,
                        Points = { screen[corners[0]], screen[corners[1]], screen[corners[2]] } });
                }
            }
            else if (meshEar != null)
            {
                var head = radius * 0.34;
                var headShape = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * head, Height = 2 * head, Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 170, 170, 170)) };
                Canvas.SetLeft(headShape, center.X - head); Canvas.SetTop(headShape, center.Y - head); sphereCanvas.Children.Add(headShape);
                var nose = Project(0.4, 0, 0, center, radius);
                if (nose.Depth > -0.2)
                {
                    var angle = Math.Atan2(nose.Y - center.Y, nose.X - center.X);
                    Point NosePoint(double distance, double side) => new(center.X + Math.Cos(angle) * head * distance - Math.Sin(angle) * head * side, center.Y + Math.Sin(angle) * head * distance + Math.Cos(angle) * head * side);
                    sphereCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Polygon { Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 150, 150, 150)),
                        Points = { NosePoint(0.82, 0.16), NosePoint(1.18, 0), NosePoint(0.82, -0.16) } });
                }
                foreach (var side in new[] { 1.0, -1.0 })
                {
                    var earPoint = Project(0, side * 0.34, 0, center, radius);
                    var earShape = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = head * 0.22, Height = head * 0.44, Opacity = earPoint.Depth < -0.05 ? 0.35 : 0.9,
                        Fill = (side > 0) == (ear == "left") ? accent : new SolidColorBrush(ColorHelper.FromArgb(255, 115, 115, 115)) };
                    Canvas.SetLeft(earShape, earPoint.X - head * 0.11); Canvas.SetTop(earShape, earPoint.Y - head * 0.22); sphereCanvas.Children.Add(earShape);
                }
            }
            foreach (var index in order.Where(i => projected[i].Depth >= 0)) DrawPoint(index, count > 500 ? 0.55 : 1);
            DrawPlane(true);
            void Ring(int index, Brush brush, double gap, double thickness)
            {
                var ring = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * (dot + gap), Height = 2 * (dot + gap), Stroke = brush, StrokeThickness = thickness };
                Canvas.SetLeft(ring, projected[index].X - dot - gap); Canvas.SetTop(ring, projected[index].Y - dot - gap); sphereCanvas.Children.Add(ring);
            }
            if (selectedRow is int row && row < directions.Plane.Length) Ring(directions.Plane[row], primaryTextBrush, 3, 1.5);
            for (var slot = 0; slot < pinned.Count; slot++) if (pinned[slot] < count) Ring(pinned[slot], new SolidColorBrush(PinColors[slot % PinColors.Length]), 4, 2.5);
            foreach (var (text, x, y, z) in new[] { ("Front", 1.12, 0.0, 0.0), ("Left", 0.0, 1.12, 0.0), ("Up", 0.0, 0.0, 1.12) })
            {
                var p = Project(x, y, z, center, radius);
                Label(sphereCanvas, text, p.X - 30, p.Y - 8, 60, TextAlignment.Center);
            }
            var heading = column is int shown ? (plot!.Frequency ? $"{directions.X[shown] / 1000:0.##} kHz" : $"{directions.X[shown]:0.##} ms") : "Broadband";
            Label(sphereCanvas, heading, 0, 0, sphereCanvas.ActualWidth, TextAlignment.Center);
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
                ["action"] = action, ["source"] = source, ["ear"] = ear, ["plane"] = PlaneName(),
                ["display"] = DisplayName(), ["log_frequency"] = logarithmic.IsOn,
                ["smoothing"] = smoothingValues[Math.Max(smoothing.SelectedIndex, 0)], ["range"] = ranges[Math.Max(dynamicRange.SelectedIndex, 0)], ["normalize"] = normalize.IsOn
            };
            (double Low, double High)? bounds = range.SelectedIndex switch { 1 => (0, 3000), 2 => (3000, 18000), 3 => (minimum.Value, maximum.Value), _ => null };
            if (bounds is { } b && double.IsFinite(b.Low) && double.IsFinite(b.High)) { request["min_frequency"] = b.Low; request["max_frequency"] = b.High; }
            if (upsampled.Visibility == Visibility.Visible && upsampled.IsChecked == true) request["upsampled"] = true;
            if (DisplayName() == "itd") request["itd_method"] = itdMethods[Math.Max(itdMethod.SelectedIndex, 0)];
            return request;
        }

        async Task LoadDirections()
        {
            if (showsDirections.IsChecked != true && pinned.Count == 0) { directions = null; DrawSphere(); return; }
            using var snapshot = CaptureTools(tools);
            if (meshEar != ear && meshLoading != ear)
            {
                var wanted = ear;
                meshLoading = wanted;
                HRTFMesh? loaded;
                try { loaded = HRTFMesh.Read(await RequestPythonAsync("hrtf", new { action = "mesh", source, ear = wanted }, lifetime)); }
                catch (OperationCanceledException) { return; }
                catch (Exception) { loaded = null; }
                if (meshLoading == wanted) meshLoading = null;
                if (wanted == ear) { mesh = loaded; meshEar = wanted; DrawSphere(); }
            }
            var requested = ++directionsRevision;
            var request = Request("directions");
            if (DisplayName() == "itd") request["display"] = "magnitude";
            request.Remove("itd_method");
            try
            {
                var result = HRTFDirections.Read(await RequestPythonAsync("hrtf", request, lifetime));
                if (lifetime.IsCancellationRequested || requested != directionsRevision) return;
                if (directions == null || !directions.Azimuth.SequenceEqual(result.Azimuth)) pinned.Clear();
                directions = result;
                DrawSphere(); DrawSpectrum();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested && requested == directionsRevision) hrtfStatus.Text = error.Message; }
        }

        async Task Load()
        {
            using var snapshot = CaptureTools(tools);
            var requested = ++revision;
            hrtfStatus.Text = "Loading HRTF…";
            try
            {
                if (DisplayName() == "itd")
                {
                    var result = await RequestPythonAsync("hrtf", Request("itd"), lifetime);
                    if (lifetime.IsCancellationRequested || requested != revision) return;
                    double[] Numbers(JsonElement array) => array.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                    itd = (Numbers(result.GetProperty("x")), Numbers(result.GetProperty("y")));
                    plot = null; selectedRow = null;
                    export.IsEnabled = true;
                    hrtfStatus.Text = $"{itd.Value.X.Length} directions";
                    DrawITD(); DrawSpectrum();
                }
                else
                {
                    var result = HRTFPlot.Read(await RequestPythonAsync("hrtf", Request("plot"), lifetime));
                    if (lifetime.IsCancellationRequested || requested != revision) return;
                    plot = result; itd = null;
                    if (!locked.IsOn) scale = (result.Minimum, Math.Max(result.Maximum, result.Minimum + 0.001));
                    if (selectedRow >= result.Y.Length) selectedRow = null;
                    export.IsEnabled = true;
                    hrtfStatus.Text = $"{result.Y.Length} directions";
                    Draw(); DrawSpectrum();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (lifetime.IsCancellationRequested || requested != revision) return;
                plot = null; itd = null; export.IsEnabled = false; canvas.Children.Clear(); spectrum.Visibility = Visibility.Collapsed;
                hrtfStatus.Text = error.Message;
            }
            await LoadDirections();
        }

        var remembered = appPreferences.HRTFViewer;
        plane.SelectedIndex = Math.Max(0, Array.IndexOf(planes, remembered.Plane));
        earBox.SelectedIndex = remembered.Ear == "right" ? 1 : 0;
        display.SelectedIndex = remembered.Display switch { "etc" => 1, "itd" when remembered.Plane == "horizontal" => 2, _ => 0 };
        range.SelectedIndex = Math.Clamp(remembered.FrequencyRange, 0, 3);
        minimum.Value = remembered.MinimumFrequency;
        maximum.Value = remembered.MaximumFrequency;
        logarithmic.IsOn = remembered.LogFrequency;
        smoothing.SelectedIndex = Math.Max(0, Array.IndexOf(smoothingValues, remembered.Smoothing));
        dynamicRange.SelectedIndex = Array.IndexOf(ranges, remembered.DynamicRange) is var rangeIndex and >= 0 ? rangeIndex : 2;
        normalize.IsOn = remembered.Normalize;
        locked.IsOn = remembered.LockScale;
        upsampled.IsChecked = remembered.ShowUpsampled;
        itdMethod.SelectedIndex = Math.Max(0, Array.IndexOf(itdMethods, remembered.ItdMethod));
        showsDirections.IsChecked = remembered.ShowsDirections;
        if (remembered.LockScale && remembered.LockedScale is [var lockedLow, var lockedHigh] && lockedLow < lockedHigh) scale = (lockedLow, lockedHigh);
        void Remember()
        {
            remembered.Plane = PlaneName();
            remembered.Ear = earBox.SelectedIndex == 1 ? "right" : "left";
            remembered.Display = DisplayName();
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
            remembered.ItdMethod = itdMethods[Math.Max(itdMethod.SelectedIndex, 0)];
            remembered.ShowsDirections = showsDirections.IsChecked == true;
            SaveAppPreferences();
        }

        var updating = false;
        void UpdateVisibility()
        {
            updating = true;
            if (PlaneName() != "horizontal" && display.SelectedIndex == 2) display.SelectedIndex = 0;
            range.IsEnabled = display.SelectedIndex == 0;
            minimum.Visibility = maximum.Visibility = display.SelectedIndex == 0 && range.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            logarithmic.IsEnabled = smoothing.IsEnabled = display.SelectedIndex == 0;
            itdMethod.Visibility = display.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            earBox.IsEnabled = bothEars && display.SelectedIndex != 2;
            ear = bothEars && earBox.SelectedIndex == 1 ? "right" : "left";
            updating = false;
        }
        async void Changed() { if (lifetime.IsCancellationRequested || updating) return; UpdateVisibility(); Remember(); await Load(); }
        display.SelectionChanged += (_, _) =>
        {
            if (display.SelectedIndex == 2 && PlaneName() != "horizontal") { display.SelectedIndex = 0; return; }
            Changed();
        };
        foreach (var box in new[] { earBox, plane, range, smoothing, dynamicRange, itdMethod }) box.SelectionChanged += (_, _) => Changed();
        range.SelectionChanged += (_, _) => { if (range.SelectedIndex == 3 && !updating) optionsButton.Flyout.ShowAt(optionsButton); };
        foreach (var number in new[] { minimum, maximum }) number.ValueChanged += (_, _) => Changed();
        foreach (var toggle in new[] { logarithmic, normalize }) toggle.Toggled += (_, _) => Changed();
        upsampled.Click += (_, _) => Changed();
        showsDirections.Click += async (_, _) => { Remember(); DrawSphere(); await LoadDirections(); };
        locked.Toggled += (_, _) => { if (locked.IsOn) Remember(); else Changed(); };
        canvas.SizeChanged += (_, _) => { if (itd != null) DrawITD(); else Draw(); };
        spectrumCanvas.SizeChanged += (_, _) => DrawSpectrum();
        sphereCanvas.SizeChanged += (_, _) => DrawSphere();
        canvas.PointerMoved += (_, e) =>
        {
            if (plot == null || CellAt(e.GetCurrentPoint(canvas).Position) is not { } cell) { readoutHost.Visibility = Visibility.Collapsed; return; }
            var x = plot.X[cell.Column];
            readout.Text = $"{(plot.Frequency ? (x >= 1000 ? $"{x / 1000:0.##} kHz" : $"{x:0} Hz") : $"{x:0.##} ms")} · {plot.Y[cell.Row]:0}° · {plot.Values[cell.Row][cell.Column]:0.0} dB";
            readoutHost.Visibility = Visibility.Visible;
            if (hoveredColumn != cell.Column) { hoveredColumn = cell.Column; DrawSphere(); }
        };
        canvas.PointerExited += (_, _) => { readoutHost.Visibility = Visibility.Collapsed; if (hoveredColumn != null) { hoveredColumn = null; DrawSphere(); } };
        canvas.PointerPressed += (_, e) => { if (plot == null) return; selectedRow = CellAt(e.GetCurrentPoint(canvas).Position)?.Row; Draw(); DrawSpectrum(); DrawSphere(); };
        sphereCanvas.ManipulationMode = Microsoft.UI.Xaml.Input.ManipulationModes.TranslateX | Microsoft.UI.Xaml.Input.ManipulationModes.TranslateY | Microsoft.UI.Xaml.Input.ManipulationModes.Scale | Microsoft.UI.Xaml.Input.ManipulationModes.Rotate;
        sphereCanvas.ManipulationDelta += (_, e) =>
        {
            if (e.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
            cameraAzimuth -= e.Delta.Translation.X * 0.5 + e.Delta.Rotation;
            cameraElevation = Math.Clamp(cameraElevation + e.Delta.Translation.Y * 0.5, -89, 89);
            zoom = Math.Clamp(zoom * e.Delta.Scale, 0.6, 3);
            dragged = true;
            DrawSphere();
        };
        sphereCanvas.PointerWheelChanged += (_, e) =>
        {
            var point = e.GetCurrentPoint(sphereCanvas);
            var delta = point.Properties.MouseWheelDelta;
            if (e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Control)) zoom = Math.Clamp(zoom * Math.Pow(1.1, delta / 120.0), 0.6, 3);
            else if (point.Properties.IsHorizontalMouseWheel) cameraAzimuth -= delta * 0.25;
            else cameraElevation = Math.Clamp(cameraElevation - delta * 0.25, -89, 89);
            e.Handled = true;
            DrawSphere();
        };
        sphereCanvas.PointerPressed += (_, e) =>
        {
            if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch) { dragged = false; return; }
            dragOrigin = e.GetCurrentPoint(sphereCanvas).Position; dragStart = (cameraAzimuth, cameraElevation); dragged = false;
            sphereCanvas.CapturePointer(e.Pointer);
        };
        sphereCanvas.PointerMoved += (_, e) =>
        {
            var position = e.GetCurrentPoint(sphereCanvas).Position;
            if (dragOrigin is Point origin)
            {
                double dx = position.X - origin.X, dy = position.Y - origin.Y;
                if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 3) return;
                dragged = true;
                cameraAzimuth = dragStart.Azimuth - dx * 0.5;
                cameraElevation = Math.Clamp(dragStart.Elevation + dy * 0.5, -89, 89);
                DrawSphere();
                return;
            }
            if (directions != null && NearestDirection(position) is int index)
            {
                var value = hoveredColumn is int c && plot != null && c < plot.X.Length ? directions.Values[index][directions.Nearest(plot.X[c])] : directions.Values[index].Average();
                ToolTipService.SetToolTip(sphereCanvas, $"{directions.Title(index)} · {value:0.0} dB");
            }
        };
        sphereCanvas.PointerReleased += (_, e) =>
        {
            var position = e.GetCurrentPoint(sphereCanvas).Position;
            sphereCanvas.ReleasePointerCapture(e.Pointer);
            var click = !dragged; dragOrigin = null; dragged = false;
            if (!click || NearestDirection(position) is not int index) return;
            if (pinned.Remove(index) == false) { pinned.Add(index); if (pinned.Count > 6) pinned.RemoveAt(0); }
            DrawSphere(); DrawSpectrum();
        };
        closeSpectrum.Click += (_, _) => { selectedRow = null; pinned.Clear(); Draw(); DrawSpectrum(); DrawSphere(); };
        export.Click += async (_, _) =>
        {
            try
            {
                var subject = DisplayName() == "itd" ? "itd" : ear;
                var picker = new FileSavePicker { SuggestedFileName = $"{System.IO.Path.GetFileNameWithoutExtension(source)}_{subject}_{PlaneName()}{(Request("export").ContainsKey("upsampled") ? "_upsampled" : "")}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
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
                bothEars = catalog.GetProperty("ears").GetInt32() > 1;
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
