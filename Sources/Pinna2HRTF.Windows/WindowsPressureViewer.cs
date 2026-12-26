using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Numerics;
using System.Text.Json;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    Border pressureToolbar = new(), pressureInfo = new();
    CancellationTokenSource? pressureLifetime;
    MeshGeometryModel3D? pressureVisual;

    void ClearPressureFrame()
    {
        if (pressureVisual != null) meshViewport.Items.Remove(pressureVisual);
        pressureVisual = null;
        pressureInfo.Visibility = Visibility.Collapsed;
    }

    void ClosePressurePreview()
    {
        if (pressureLifetime == null) return;
        pressureLifetime.Cancel();
        pressureLifetime.Dispose();
        pressureLifetime = null;
        ClearPressureFrame();
        pressureToolbar.Child = null;
        pressureToolbar.Visibility = Visibility.Collapsed;
        pressureInfo.Child = null;
    }

    void ResetPressureCamera()
    {
        if (pressureVisual?.Geometry is not MeshGeometry3D geometry) return;
        var bounds = geometry.Bound;
        var target = (bounds.Minimum + bounds.Maximum) / 2;
        var distance = Math.Max(Vector3.Distance(bounds.Minimum, bounds.Maximum) * 1.8f, .001f);
        var offset = new Vector3(0, selectedArtifactSide == "right" ? -distance : distance, distance * .08f);
        meshViewport.Camera = new PerspectiveCamera
        {
            Position = target + offset, LookDirection = -offset, UpDirection = Vector3.UnitZ, FieldOfView = 38,
            NearPlaneDistance = distance / 10000, FarPlaneDistance = distance * 100
        };
    }

    static ScrollViewer ViewerToolbar(IEnumerable<(FrameworkElement Control, double MinimumWidth, double MaximumWidth)> controls)
    {
        var toolbar = new Grid { ColumnSpacing = 8 };
        foreach (var (control, minimum, maximum) in controls)
        {
            toolbar.ColumnDefinitions.Add(minimum > 0 ? new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = minimum } : new ColumnDefinition { Width = GridLength.Auto });
            control.VerticalAlignment = VerticalAlignment.Bottom;
            if (maximum > 0) { control.MaxWidth = maximum; control.HorizontalAlignment = HorizontalAlignment.Left; }
            Grid.SetColumn(control, toolbar.ColumnDefinitions.Count - 1);
            toolbar.Children.Add(control);
        }
        return new ScrollViewer { Content = toolbar, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled };
    }

    async Task OpenPressureViewerAsync(Artifact artifact)
    {
        var tools = EffectiveTools();
        pressureLifetime = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        var token = pressureLifetime.Token;
        var source = artifact.Path;
        var ears = new Dictionary<string, string>();
        var appliedRememberedEar = false;
        var earBox = new ComboBox { Header = "Ear", ItemsSource = new[] { "Left Ear", "Right Ear" }, IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        string CurrentEar() => ears.FirstOrDefault(pair => string.Equals(System.IO.Path.GetFullPath(pair.Value), System.IO.Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase)).Key
            ?? (source.Replace('\\', '/').Contains("/Right/") ? "right" : "left");
        var steps = new ComboBox { Header = "Frequency", HorizontalAlignment = HorizontalAlignment.Stretch };
        var surfaces = new ComboBox { Header = "Surface", HorizontalAlignment = HorizontalAlignment.Stretch };
        var quantities = new ComboBox { Header = "Quantity", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Level", "Magnitude", "Phase", "Real", "Imaginary" }, SelectedIndex = 0 };
        var locked = new CheckBox { Content = "Lock color scale" };
        var refresh = new Button { Content = "Refresh", HorizontalAlignment = HorizontalAlignment.Right };
        ToolTipService.SetToolTip(refresh, "Check for newly calculated frequencies");
        var legend = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = primaryTextBrush, FontSize = 12 };
        pressureInfo.Child = legend;
        pressureToolbar.Child = ViewerToolbar([(earBox, 70, 160), (steps, 80, 200), (surfaces, 80, 190), (quantities, 70, 170), (locked, 0, 0), (refresh, 0, 0)]);
        pressureToolbar.Visibility = Visibility.Visible;

        var remembered = appPreferences.PressureViewer;
        if (((string[])quantities.ItemsSource).Contains(remembered.Quantity)) quantities.SelectedItem = remembered.Quantity;
        locked.IsChecked = remembered.LockScale;
        JsonElement[] catalog = [];
        PressureFrame? frame = null;
        string? loadedSurface = null;
        (double Low, double High)? colorRange = remembered.LockScale && remembered.LockedRange is [var rememberedLow, var rememberedHigh] && rememberedLow < rememberedHigh ? (rememberedLow, rememberedHigh) : null;

        double? StepFrequency(int index) => index >= 0 && index < catalog.Length && catalog[index].TryGetProperty("frequency", out var hz) && hz.ValueKind == JsonValueKind.Number ? hz.GetDouble() : null;
        void Remember()
        {
            remembered.Frequency = StepFrequency(steps.SelectedIndex) ?? remembered.Frequency;
            remembered.Surface = surfaces.SelectedItem as string ?? remembered.Surface;
            remembered.Quantity = quantities.SelectedItem as string ?? "Level";
            remembered.LockScale = locked.IsChecked == true;
            remembered.LockedRange = remembered.LockScale && colorRange is { } range ? [range.Low, range.High] : null;
            remembered.Ear = CurrentEar();
            SaveAppPreferences();
        }
        var changing = false;
        var revision = 0;

        bool IsCurrent(int requested) => !token.IsCancellationRequested && revision == requested;

        void ShowPressureError(string message)
        {
            frame = null;
            loadedSurface = null;
            ClearPressureFrame();
            RefreshViewerAxes();
            viewerInteractionHint.Visibility = resetViewButtonHost.Visibility = Visibility.Collapsed;
            ShowPreviewLoading(null);
            viewerPlaceholder.Text = message;
            viewerPlaceholder.TextWrapping = TextWrapping.Wrap;
            viewerPlaceholder.Visibility = Visibility.Visible;
        }

        void Recolor()
        {
            if (token.IsCancellationRequested || frame is not { } current) return;
            var quantity = quantities.SelectedItem as string ?? "Level";
            var geometry = current.Recolor(quantity, locked.IsChecked == true ? colorRange : null, out var range);
            colorRange = range;
            if (locked.IsChecked == true && (remembered.LockedRange is not [var storedLow, var storedHigh] || storedLow != range.Low || storedHigh != range.High)) Remember();
            if (pressureVisual != null) meshViewport.Items.Remove(pressureVisual);
            pressureVisual = NativeEditor.Model(geometry, colors: true);
            meshViewport.Items.Add(pressureVisual);
            RefreshViewerAxes();
            var surface = surfaces.SelectedItem as string;
            if (loadedSurface != surface) { ResetPressureCamera(); loadedSurface = surface; }
            var unit = quantity == "Level" ? "dB re 20 µPa" : quantity == "Phase" ? "rad" : "Pa";
            var note = quantity == "Level" ? "\nZero pressure uses a −160 dB display floor."
                : quantity == "Phase" ? "\nGray indicates undefined phase." : "";
            legend.Text = $"{range.Low:G5} – {range.High:G5} {unit}\nRaw solver pressure before SOFA normalization.{note}";
            pressureInfo.Visibility = Visibility.Visible;
            viewerPlaceholder.Visibility = Visibility.Collapsed;
            viewerInteractionHint.Visibility = resetViewButtonHost.Visibility = Visibility.Visible;
        }

        async Task Load()
        {
            if (token.IsCancellationRequested || changing || steps.SelectedIndex < 0 ||
                surfaces.SelectedItem is not string surface) return;
            using var snapshot = CaptureTools(tools);
            var requested = ++revision;
            frame = null;
            pressureInfo.Visibility = Visibility.Collapsed;
            ShowPreviewLoading("Loading pressure…");
            try
            {
                var step = catalog[steps.SelectedIndex].GetProperty("id").GetInt32();
                var result = await RequestPythonAsync("pressure", new { action = "frame", source, step, surface }, token);
                if (!IsCurrent(requested)) return;
                var decoded = await Task.Run(() => ReadPressureFrame(result), token);
                if (!IsCurrent(requested)) return;
                frame = decoded;
                Recolor();
                ShowPreviewLoading(null);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (IsCurrent(requested)) ShowPressureError(error.Message); }
        }

        void UpdateSurfaces()
        {
            var previous = surfaces.SelectedItem as string ?? remembered.Surface;
            var available = steps.SelectedIndex < 0 ? [] : catalog[steps.SelectedIndex].GetProperty("surfaces").EnumerateArray().Select(x => x.GetString()!).ToArray();
            surfaces.ItemsSource = available;
            surfaces.SelectedItem = available.Contains(previous) ? previous : available.FirstOrDefault();
        }

        async Task Inspect()
        {
            if (token.IsCancellationRequested) return;
            using var snapshot = CaptureTools(tools);
            var requested = ++revision;
            steps.IsEnabled = surfaces.IsEnabled = refresh.IsEnabled = false;
            frame = null;
            pressureInfo.Visibility = Visibility.Collapsed;
            ShowPreviewLoading("Finding calculated frequencies…");
            try
            {
                var result = await RequestPythonAsync("pressure", new { action = "inspect", source }, token);
                if (!IsCurrent(requested)) return;
                ears.Clear();
                if (result.TryGetProperty("ears", out var earPaths) && earPaths.ValueKind == JsonValueKind.Object)
                    foreach (var entry in earPaths.EnumerateObject()) if (entry.Value.GetString() is { } path) ears[entry.Name] = path;
                if (!appliedRememberedEar)
                {
                    appliedRememberedEar = true;
                    if (remembered.Ear is { } wanted && wanted != CurrentEar() && ears.TryGetValue(wanted, out var wantedPath)) { source = wantedPath; loadedSurface = null; await Inspect(); return; }
                }
                selectedArtifactSide = CurrentEar();
                changing = true;
                try { earBox.SelectedIndex = CurrentEar() == "right" ? 1 : 0; }
                finally { changing = false; }
                earBox.IsEnabled = ears.Count > 1;
                var previous = steps.SelectedIndex >= 0 ? catalog[steps.SelectedIndex].GetProperty("id").GetInt32() : -1;
                catalog = result.GetProperty("steps").EnumerateArray().ToArray();
                changing = true;
                try
                {
                    steps.ItemsSource = catalog.Select(step => step.TryGetProperty("frequency", out var hz) && hz.ValueKind == JsonValueKind.Number
                        ? $"{hz.GetDouble():G8} Hz" : $"Step {step.GetProperty("id")}").ToArray();
                    var current = Array.FindIndex(catalog, step => step.GetProperty("id").GetInt32() == previous);
                    if (current < 0 && remembered.Frequency is double frequency)
                        current = Enumerable.Range(0, catalog.Length).Where(index => StepFrequency(index) != null)
                            .OrderBy(index => Math.Abs(StepFrequency(index)!.Value - frequency)).DefaultIfEmpty(-1).First();
                    steps.SelectedIndex = catalog.Length > 0 ? Math.Max(0, current) : -1;
                    UpdateSurfaces();
                }
                finally { changing = false; }
                if (surfaces.SelectedItem == null) ShowPressureError("No calculated pressure steps are available.");
                else await Load();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (IsCurrent(requested)) ShowPressureError(error.Message); }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    refresh.IsEnabled = true;
                    steps.IsEnabled = surfaces.IsEnabled = catalog.Length > 0;
                }
            }
        }

        steps.SelectionChanged += async (_, _) =>
        {
            if (changing || token.IsCancellationRequested) return;
            changing = true;
            try { UpdateSurfaces(); }
            finally { changing = false; }
            Remember();
            await Load();
        };
        surfaces.SelectionChanged += async (_, _) => { if (!changing) Remember(); await Load(); };
        void UpdateColors()
        {
            colorRange = null;
            try { Recolor(); }
            catch (Exception error) { ShowPressureError(error.Message); }
        }
        quantities.SelectionChanged += (_, _) => { UpdateColors(); Remember(); };
        locked.Click += (_, _) => { UpdateColors(); Remember(); };
        refresh.Click += async (_, _) => await Inspect();
        earBox.SelectionChanged += async (_, _) =>
        {
            if (changing || token.IsCancellationRequested) return;
            var wanted = earBox.SelectedIndex == 1 ? "right" : "left";
            if (!ears.TryGetValue(wanted, out var path) || wanted == CurrentEar()) return;
            source = path;
            loadedSurface = null;
            if (locked.IsChecked != true) colorRange = null;
            Remember();
            await Inspect();
        };
        await Inspect();
    }

    sealed record PressureFrame(MeshGeometry3D Mesh, int[] Samples, double[] Real, double[] Imaginary)
    {
        public MeshGeometry3D Recolor(string quantity, (double Low, double High)? lockedRange, out (double Low, double High) range)
        {
            var values = Real.Zip(Imaginary, (r, i) => FieldColors.Value(quantity, r, i)).ToArray();
            range = lockedRange ?? FieldColors.Range(quantity, values);
            var (low, high) = range;
            var colors = values.Select(value => FieldColors.Color(quantity, value, low, high)).ToArray();
            var geometry = new MeshGeometry3D { Positions = Mesh.Positions, Indices = Mesh.Indices, Normals = Mesh.Normals, Colors = new Color4Collection(Samples.Length) };
            foreach (var sample in Samples)
            {
                var color = colors[sample];
                geometry.Colors.Add(new(color.X, color.Y, color.Z, color.W));
            }
            geometry.UpdateBounds();
            return geometry;
        }
    }

    static PressureFrame ReadPressureFrame(JsonElement frame)
    {
        var real = frame.GetProperty("real").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var imaginary = frame.GetProperty("imaginary").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        if (real.Length != imaginary.Length || real.Any(x => !double.IsFinite(x)) || imaginary.Any(x => !double.IsFinite(x)))
            throw new InvalidDataException("Invalid pressure values.");
        var points = frame.GetProperty("vertices").EnumerateArray().Select(x => x.EnumerateArray().Select(v => v.GetSingle()).ToArray()).ToArray();
        if (points.Any(p => p.Length != 3 || p.Any(v => !float.IsFinite(v))))
            throw new InvalidDataException("Invalid pressure coordinates.");
        var geometry = new MeshGeometry3D { Positions = new Vector3Collection(), Indices = new IntCollection() };
        var cell = frame.GetProperty("association").GetString() == "cell";
        var triangles = frame.GetProperty("triangles").EnumerateArray().ToArray();
        if (real.Length != (cell ? triangles.Length : points.Length) || points.Length == 0 || triangles.Length == 0)
            throw new InvalidDataException("Pressure data does not match the geometry.");
        var samples = new int[checked(triangles.Length * 3)];
        for (var face = 0; face < triangles.Length; face++)
        {
            var indices = triangles[face].EnumerateArray().Select(x => x.GetInt32()).ToArray();
            if (indices.Length != 3 || indices.Any(i => i < 0 || i >= points.Length)) throw new InvalidDataException("Invalid pressure face indices.");
            foreach (var index in indices)
            {
                var point = points[index];
                geometry.Positions.Add(new(point[0], point[1], point[2]));
                samples[geometry.Indices.Count] = cell ? face : index;
                geometry.Indices.Add(geometry.Indices.Count);
            }
        }
        MeshLoader.CalculateNormals(geometry);
        return new PressureFrame(geometry, samples, real, imaginary);
    }
}
