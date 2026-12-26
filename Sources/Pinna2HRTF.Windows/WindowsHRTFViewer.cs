using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Vector3 = System.Numerics.Vector3;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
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
        _ = StopWorkerLaterAsync(hrtfWorker, TimeSpan.FromSeconds(30), () => hrtfLifetime == null);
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
        var display = new ComboBox { Header = "Display", ItemsSource = new[] { "Magnitude Spectrum", "Energy–Time Curve" }, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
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
        var options = new StackPanel { Spacing = 10, Width = 300, Children = { minimum, maximum, logarithmic, smoothing, dynamicRange, normalize, locked } };
        var optionsButton = new DropDownButton { Content = new SymbolIcon(Symbol.Setting), VerticalAlignment = VerticalAlignment.Bottom, Flyout = new Flyout { Content = options, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft } };
        var exportIcon = new SymbolIcon(Symbol.Save);
        var activeExports = 0;
        var export = new Button { Content = exportIcon, IsEnabled = false, VerticalAlignment = VerticalAlignment.Bottom };
        ToolTipService.SetToolTip(optionsButton, "Options");
        ToolTipService.SetToolTip(export, "Export PNG…");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { showsDirections, optionsButton, export } };
        pressureToolbar.Child = ViewerToolbar([(earBox, 70, 120), (plane, 75, 180), (display, 110, 240), (range, 75, 160), (upsampled, 0, 0), (actions, 0, 0)]);
        pressureToolbar.Visibility = Visibility.Visible;

        var layout = new Grid { Padding = new Thickness(12, 16, 12, 12), RowSpacing = 10 };
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.ColumnDefinitions.Add(new());
        var sphereColumn = new ColumnDefinition { Width = new GridLength(0), MaxWidth = 292 };
        layout.ColumnDefinitions.Add(sphereColumn);
        var canvas = new Canvas { Background = new SolidColorBrush(Colors.Transparent) };
        layout.Children.Add(canvas);
        var sphereCanvas = new Canvas { Background = new SolidColorBrush(Colors.Transparent), Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0) };
        ToolTipService.SetToolTip(sphereCanvas, "Drag to rotate. Click a direction to compare its spectrum.");
        var sphereHost = new Grid { Margin = sphereCanvas.Margin, Visibility = Visibility.Collapsed };
        sphereCanvas.Margin = new Thickness(0);
        sphereHost.Children.Add(sphereCanvas);
        Grid.SetColumn(sphereHost, 1);
        layout.Children.Add(sphereHost);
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
        HRTFDirections? directions = null; var pinned = new List<int>(); int? hoveredColumn = null; var directionsRevision = 0;
        double cameraAzimuth = 35, cameraElevation = 20, zoom = 1; HRTFMesh? mesh = null; string? meshEar = null; Point? dragOrigin = null; (double Azimuth, double Elevation) dragStart = default; var dragged = false;
        Rect area = default; double[] columns = [], rows = [];

        bool Logarithmic() => logarithmic.IsOn && plot is { Frequency: true } current && current.X[0] > 0;
        double PX(double value) => area.X + (value - columns[0]) / (columns[^1] - columns[0]) * area.Width;
        double PY(double value) => area.Bottom - (value - rows[0]) / (rows[^1] - rows[0]) * area.Height;
        int PaletteIndex(double value)
        {
            var fraction = (value - scale.Low) / Math.Max(scale.High - scale.Low, 1e-9);
            return Math.Clamp((int)Math.Round(fraction * (palette.Length - 1)), 0, palette.Length - 1);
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

        WriteableBitmap? heatmap = null;
        HRTFPlot? rendered = null;
        var selection = new Rectangle { Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 1.5 };
        void Highlight()
        {
            selection.Visibility = Visibility.Collapsed;
            if (selectedRow is not int row || row + 1 >= rows.Length) return;
            selection.Width = area.Width;
            selection.Height = Math.Max(0, PY(rows[row]) - PY(rows[row + 1]));
            Canvas.SetLeft(selection, area.X);
            Canvas.SetTop(selection, PY(rows[row + 1]));
            selection.Visibility = Visibility.Visible;
        }
        void Draw()
        {
            canvas.Children.Clear();
            if (plot == null || canvas.ActualWidth < 50 || canvas.ActualHeight < 50) return;
            area = new Rect(62, 4, Math.Max(canvas.ActualWidth - 62 - 84, 10), Math.Max(canvas.ActualHeight - 4 - 46, 10));
            columns = CellEdges(Logarithmic() ? plot.X.Select(Math.Log10).ToArray() : plot.X);
            rows = CellEdges(plot.Y);
            if (rendered != plot || heatmap == null)
            {
                var width = Math.Clamp(Math.Max(plot.X.Length, 1024), 1, 4096);
                var height = Math.Clamp(Math.Max(plot.Y.Length, 512), 1, 2048);
                var pixels = new uint[width * height];
                var colors = palette.Select(b => 0xff000000u | ((uint)b.Color.R << 16) | ((uint)b.Color.G << 8) | b.Color.B).ToArray();
                int Edge(double[] edges, int index, int size) =>
                    (int)Math.Round(size * (edges[index] - edges[0]) / (edges[^1] - edges[0]));
                var xs = Enumerable.Range(0, columns.Length).Select(i => Edge(columns, i, width)).ToArray();
                for (int r = 0; r < plot.Y.Length; r++)
                {
                    int start = height - Edge(rows, r + 1, height), end = height - Edge(rows, r, height);
                    if (end <= start) continue;
                    for (int c = 0; c < plot.X.Length; c++)
                    {
                        var color = colors[PaletteIndex(plot.Values[r][c])];
                        Array.Fill(pixels, color, start * width + xs[c], xs[c + 1] - xs[c]);
                    }
                    for (int y = start + 1; y < end; y++) Array.Copy(pixels, start * width, pixels, y * width, width);
                }
                heatmap = new WriteableBitmap(width, height);
                using (var stream = heatmap.PixelBuffer.AsStream()) stream.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pixels.AsSpan()));
                rendered = plot;
            }
            var image = new Image { Source = heatmap, Width = area.Width, Height = area.Height, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, area.Left); Canvas.SetTop(image, area.Top);
            canvas.Children.Add(image);
            canvas.Children.Add(selection);
            Highlight();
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
        string DisplayName() => display.SelectedIndex == 1 ? "etc" : "magnitude";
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

        (double X, double Y, double Depth)[] projected = [];
        int? NearestDirection(Point location)
        {
            if (directions == null || projected.Length != directions.Azimuth.Length) return null;
            int? best = null;
            double distance = 100;
            for (int i = 0; i < projected.Length; i++)
            {
                var p = projected[i];
                if (p.Depth < 0) continue;
                var dx = p.X - location.X; var dy = p.Y - location.Y;
                var squared = dx * dx + dy * dy;
                if (squared < distance) { best = i; distance = squared; }
            }
            return best;
        }

        Viewport3DX? viewport = null;
        sphereHost.Unloaded += (_, _) =>
        {
            if (lifetime.IsCancellationRequested) viewport?.Dispose();
        };
        var camera = new OrthographicCamera { NearPlaneDistance = 0.1, FarPlaneDistance = 10 };
        var cloud = new PointGeometryModel3D { Color = Colors.White, Figure = PointFigure.Ellipse };
        var points = new PointGeometry3D();
        HRTFDirections? grid = null;
        HRTFMesh? shownMesh = null;
        MeshGeometryModel3D? head = null;
        double[] broadband = [];
        Vector3[] vectors = [];
        double bandLow = 0, bandHigh = 1;
        var planeLines = new LineGeometryModel3D { Color = accent.Color, Thickness = 2 };
        void DrawSphere()
        {
            if (lifetime.IsCancellationRequested) return;
            var visible = showsDirections.IsChecked == true;
            sphereHost.Visibility = sphereCanvas.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            sphereColumn.Width = visible ? new GridLength(0.65, GridUnitType.Star) : new GridLength(0);
            if (!visible || directions == null || sphereCanvas.ActualHeight < 50 || sphereCanvas.ActualWidth < 10) return;
            if (viewport == null)
            {
                viewport = new Viewport3DX { EffectsManager = meshViewport.EffectsManager, Camera = camera,
                    ShowCoordinateSystem = false, ShowViewCube = false, IsHitTestVisible = false, UseDefaultGestures = false };
                EvenMeshLighting.Install(viewport);
                viewport.Items.Add(cloud);
                viewport.Items.Add(planeLines);
                sphereHost.Children.Insert(0, viewport);
            }
            sphereCanvas.Children.Clear();
            var center = new Point(sphereCanvas.ActualWidth / 2, sphereCanvas.ActualHeight / 2);
            var radius = Math.Max(Math.Min(sphereCanvas.ActualWidth, sphereCanvas.ActualHeight) / 2 - 16, 10) * zoom;
            var count = directions.Azimuth.Length;
            var dot = Math.Clamp(42 / Math.Sqrt(count), 1.3, 5.5);
            if (grid != directions)
            {
                grid = directions;
                vectors = Enumerable.Range(0, count).Select(i => { var d = Direction(i); return new Vector3((float)d.X,(float)d.Y,(float)d.Z); }).ToArray();
                projected = new (double,double,double)[count];
                points = new PointGeometry3D { Positions = new Vector3Collection(vectors), Colors = new Color4Collection() };
                cloud.Size = new global::Windows.Foundation.Size(2 * dot, 2 * dot);
                broadband = directions.Values.Select(levels => 10 * Math.Log10(Math.Max(levels.Average(v => Math.Pow(10, v / 10)), 1e-30))).ToArray();
                bandLow = broadband.Min();
                bandHigh = Math.Max(broadband.Max(), bandLow + 1e-9);
                var lines = new LineBuilder();
                for (int i = 1; i < directions.Plane.Length; i++)
                {
                    var a = vectors[directions.Plane[i - 1]]; var b = vectors[directions.Plane[i]];
                    if (Vector3.Dot(a,b) > Math.Cos(Math.PI / 4)) lines.AddLine(a,b);
                }
                planeLines.Geometry = lines.ToLineGeometry3D();
            }
            if (shownMesh != mesh)
            {
                if (head != null) viewport.Items.Remove(head);
                head = null;
                shownMesh = mesh;
                if (mesh is { Extent: > 0 } model)
                {
                    var geometry = new MeshGeometry3D { Positions = new Vector3Collection(), Indices = new IntCollection(), Colors = new Color4Collection() };
                    var sign = (model.Side ?? ear) == "right" ? -1 : 1;
                    var threshold = model.Vertices.Max(v => -v[1] * sign);
                    foreach (var face in model.Faces)
                    {
                        var tint = face.Average(i => model.Vertices[i][1]) * sign > threshold;
                        foreach (var i in face)
                        {
                            var v = model.Vertices[i];
                            geometry.Positions.Add(new Vector3((float)v[0],(float)v[1],(float)v[2]) * (float)(0.4/model.Extent));
                            geometry.Indices.Add(geometry.Indices.Count);
                            geometry.Colors.Add(tint ? new Color4(.35f,.7f,1,1) : new Color4(.8f,.8f,.8f,1));
                        }
                    }
                    MeshLoader.CalculateNormals(geometry);
                    head = NativeEditor.Model(geometry, colors:true);
                    if (head.Material is DiffuseMaterial material) material.EnableUnLit = false;

                    viewport.Items.Add(head);
                }
            }
            var bg = viewerBackgroundBrush.Color;
            viewport.BackgroundColor = bg;
            float az = (float)(cameraAzimuth * Math.PI / 180), el = (float)(cameraElevation * Math.PI / 180);
            var toward = new Vector3(MathF.Cos(el)*MathF.Cos(az),MathF.Cos(el)*MathF.Sin(az),MathF.Sin(el));
            var right = new Vector3(-MathF.Sin(az),MathF.Cos(az),0);
            var up = Vector3.Cross(toward,right);
            camera.Position = toward * 4;
            camera.LookDirection = -camera.Position;
            camera.UpDirection = up;
            camera.Width = sphereCanvas.ActualWidth / radius;
            int? column = hoveredColumn is int hovered && plot != null && hovered < plot.X.Length ? directions.Nearest(plot.X[hovered]) : null;
            var colors = new Color4Collection(count);
            for (int i = 0; i < count; i++)
            {
                var v = vectors[i];
                var depth = Vector3.Dot(v,toward);
                projected[i] = (center.X + radius * Vector3.Dot(v,right), center.Y - radius * Vector3.Dot(v,up), depth);
                var value = column is int c ? directions.Values[i][c] : scale.Low + (broadband[i]-bandLow)/(bandHigh-bandLow)*(scale.High-scale.Low);
                var color = palette[PaletteIndex(value)].Color;
                var opacity = depth < 0 ? .25f : count > 500 ? .65f : 1f;
                colors.Add(new Color4((bg.R+(color.R-bg.R)*opacity)/255f,(bg.G+(color.G-bg.G)*opacity)/255f,(bg.B+(color.B-bg.B)*opacity)/255f,1));
            }
            points.Colors = colors;
            cloud.Geometry = points;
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
            if (mesh == null)
            {
                var fallbackRadius = radius * 0.34;
                var headShape = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 2 * fallbackRadius, Height = 2 * fallbackRadius, Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 170, 170, 170)) };
                Canvas.SetLeft(headShape, center.X - fallbackRadius); Canvas.SetTop(headShape, center.Y - fallbackRadius); sphereCanvas.Children.Add(headShape);
                var nose = Project(0.4, 0, 0, center, radius);
                if (nose.Depth > -0.2)
                {
                    var angle = Math.Atan2(nose.Y - center.Y, nose.X - center.X);
                    Point NosePoint(double distance, double side) => new(center.X + Math.Cos(angle) * fallbackRadius * distance - Math.Sin(angle) * fallbackRadius * side, center.Y + Math.Sin(angle) * fallbackRadius * distance + Math.Cos(angle) * fallbackRadius * side);
                    sphereCanvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Polygon { Fill = new SolidColorBrush(ColorHelper.FromArgb(255, 150, 150, 150)),
                        Points = { NosePoint(0.82, 0.16), NosePoint(1.18, 0), NosePoint(0.82, -0.16) } });
                }
                foreach (var side in new[] { 1.0, -1.0 })
                {
                    var earPoint = Project(0, side * 0.34, 0, center, radius);
                    var earShape = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = fallbackRadius * 0.22, Height = fallbackRadius * 0.44, Opacity = earPoint.Depth < -0.05 ? 0.35 : 0.9,
                        Fill = (side > 0) == (ear == "left") ? accent : new SolidColorBrush(ColorHelper.FromArgb(255, 115, 115, 115)) };
                    Canvas.SetLeft(earShape, earPoint.X - fallbackRadius * 0.11); Canvas.SetTop(earShape, earPoint.Y - fallbackRadius * 0.22); sphereCanvas.Children.Add(earShape);
                }
            }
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
            return request;
        }

        var meshCache = new Dictionary<string, HRTFMesh>();
        async Task LoadDirections()
        {
            var requested = ++directionsRevision;
            if (showsDirections.IsChecked != true && pinned.Count == 0) { directions = null; DrawSphere(); return; }
            using var snapshot = CaptureTools(tools);
            try
            {
                var reply = await RequestPythonAsync("hrtf", Request("directions"), lifetime);
                var result = await Task.Run(() => HRTFDirections.Read(reply), lifetime);
                if (lifetime.IsCancellationRequested || requested != directionsRevision) return;
                if (directions == null || !directions.Azimuth.SequenceEqual(result.Azimuth) || !directions.Elevation.SequenceEqual(result.Elevation)) pinned.Clear();
                directions = result;
                DrawSphere(); DrawSpectrum();
                if (meshEar == ear) return;
                var wanted = ear;
                if (!meshCache.TryGetValue(wanted, out var loaded))
                {
                    try
                    {
                        var meshReply = await RequestPythonAsync("hrtf", new { action = "mesh", source, ear = wanted }, lifetime);
                        loaded = await Task.Run(() => HRTFMesh.Read(meshReply), lifetime);
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception) { loaded = null; }
                    if (loaded != null) meshCache[wanted] = loaded;
                }
                if (lifetime.IsCancellationRequested || requested != directionsRevision || wanted != ear) return;
                mesh = loaded;
                meshEar = wanted;
                DrawSphere();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested && requested == directionsRevision) hrtfStatus.Text = error.Message; }
        }

        async Task Load()
        {
            using var snapshot = CaptureTools(tools);
            var requested = ++revision;
            directionsRevision++;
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
            await LoadDirections();
        }

        var remembered = appPreferences.HRTFViewer;
        plane.SelectedIndex = Math.Max(0, Array.IndexOf(planes, remembered.Plane));
        earBox.SelectedIndex = remembered.Ear == "right" ? 1 : 0;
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
            remembered.ShowsDirections = showsDirections.IsChecked == true;
            SaveAppPreferences();
        }

        var updating = false;
        void UpdateVisibility()
        {
            updating = true;
            range.IsEnabled = display.SelectedIndex == 0;
            minimum.Visibility = maximum.Visibility = display.SelectedIndex == 0 && range.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            logarithmic.IsEnabled = smoothing.IsEnabled = display.SelectedIndex == 0;
            earBox.IsEnabled = bothEars;
            ear = bothEars && earBox.SelectedIndex == 1 ? "right" : "left";
            updating = false;
        }
        async void Changed() { if (lifetime.IsCancellationRequested || updating) return; UpdateVisibility(); Remember(); await Load(); }
        foreach (var box in new[] { earBox, plane, display, range, smoothing, dynamicRange }) box.SelectionChanged += (_, _) => Changed();
        range.SelectionChanged += (_, _) => { if (range.SelectedIndex == 3 && !updating) optionsButton.Flyout.ShowAt(optionsButton); };
        foreach (var number in new[] { minimum, maximum }) number.ValueChanged += (_, _) => Changed();
        foreach (var toggle in new[] { logarithmic, normalize }) toggle.Toggled += (_, _) => Changed();
        upsampled.Click += (_, _) => Changed();
        showsDirections.Click += async (_, _) => { Remember(); DrawSphere(); await LoadDirections(); };
        locked.Toggled += (_, _) => { if (locked.IsOn) Remember(); else Changed(); };
        canvas.SizeChanged += (_, _) => Draw();
        spectrumCanvas.SizeChanged += (_, _) => DrawSpectrum();
        sphereCanvas.SizeChanged += (_, _) => DrawSphere();
        bool redrawPending = false;
        void QueueSphere()
        {
            if (redrawPending) return;
            redrawPending = true;
            CompositionTarget.Rendering += Render;
            void Render(object? sender, object args)
            {
                CompositionTarget.Rendering -= Render;
                redrawPending = false;
                DrawSphere();
            }
        }
        canvas.PointerMoved += (_, e) =>
        {
            if (plot == null || CellAt(e.GetCurrentPoint(canvas).Position) is not { } cell) { readoutHost.Visibility = Visibility.Collapsed; return; }
            var x = plot.X[cell.Column];
            readout.Text = $"{(plot.Frequency ? (x >= 1000 ? $"{x / 1000:0.##} kHz" : $"{x:0} Hz") : $"{x:0.##} ms")} · {plot.Y[cell.Row]:0}° · {plot.Values[cell.Row][cell.Column]:0.0} dB";
            readoutHost.Visibility = Visibility.Visible;
            if (hoveredColumn != cell.Column) { hoveredColumn = cell.Column; QueueSphere(); }
        };
        canvas.PointerExited += (_, _) => { readoutHost.Visibility = Visibility.Collapsed; if (hoveredColumn != null) { hoveredColumn = null; QueueSphere(); } };
        canvas.PointerPressed += (_, e) => { if (plot == null) return; selectedRow = CellAt(e.GetCurrentPoint(canvas).Position)?.Row; Highlight(); DrawSpectrum(); QueueSphere(); };
        sphereCanvas.ManipulationMode = Microsoft.UI.Xaml.Input.ManipulationModes.TranslateX | Microsoft.UI.Xaml.Input.ManipulationModes.TranslateY | Microsoft.UI.Xaml.Input.ManipulationModes.Scale | Microsoft.UI.Xaml.Input.ManipulationModes.Rotate;
        sphereCanvas.ManipulationDelta += (_, e) =>
        {
            if (e.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Touch) return;
            cameraAzimuth -= e.Delta.Translation.X * 0.5 + e.Delta.Rotation;
            cameraElevation = Math.Clamp(cameraElevation + e.Delta.Translation.Y * 0.5, -89, 89);
            zoom = Math.Clamp(zoom * e.Delta.Scale, 0.6, 3);
            dragged = true;
            QueueSphere();
        };
        sphereCanvas.PointerWheelChanged += (_, e) =>
        {
            var point = e.GetCurrentPoint(sphereCanvas);
            var delta = point.Properties.MouseWheelDelta;
            if (e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Control)) zoom = Math.Clamp(zoom * Math.Pow(1.1, delta / 120.0), 0.6, 3);
            else if (point.Properties.IsHorizontalMouseWheel) cameraAzimuth -= delta * 0.25;
            else cameraElevation = Math.Clamp(cameraElevation - delta * 0.25, -89, 89);
            e.Handled = true;
            QueueSphere();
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
                QueueSphere();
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
        closeSpectrum.Click += (_, _) => { selectedRow = null; pinned.Clear(); Highlight(); DrawSpectrum(); DrawSphere(); };
        export.Click += async (_, _) =>
        {
            try
            {
                var picker = new FileSavePicker { SuggestedFileName = $"{System.IO.Path.GetFileNameWithoutExtension(source)}_{ear}_{PlaneName()}{(Request("export").ContainsKey("upsampled") ? "_upsampled" : "")}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeChoices.Add("PNG image", new List<string> { ".png" });
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                var file = await picker.PickSaveFileAsync();
                if (file == null || lifetime.IsCancellationRequested) return;
                using var snapshot = CaptureTools(tools);
                var request = Request("export"); request["output"] = file.Path;
                if (++activeExports == 1) export.Content = new ProgressRing { Width = 20, Height = 20, IsActive = true };
                try
                {
                    await RequestPythonAsync("hrtf", request, lifetime);
                    if (!lifetime.IsCancellationRequested) hrtfStatus.Text = "Saved " + file.Name;
                }
                finally
                {
                    if (--activeExports == 0 && !lifetime.IsCancellationRequested) export.Content = exportIcon;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested) hrtfStatus.Text = error.Message; }
        };

        using (CaptureTools(tools))
        {
            try
            {
                hrtfStatus.Text = "Loading HRTF…";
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
