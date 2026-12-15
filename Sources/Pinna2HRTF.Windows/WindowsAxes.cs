using HelixToolkit.SharpDX;
using Microsoft.UI;
using System.Numerics;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    event Action? AxesPreferenceChanged;
    static readonly object WorldAxesTag = new();

    static (Vector3 Origin, float Length)? RawAxesFrame(Viewport3DX viewport)
    {
        var models = viewport.Items.OfType<MeshGeometryModel3D>();
        var length = 0f;
        foreach (var model in models)
        {
            if (model.Geometry is not { } geometry) continue;
            var bounds = geometry.Bound;
            var extent = Vector3.Max(Vector3.Abs(bounds.Minimum), Vector3.Abs(bounds.Maximum));
            var radius = Math.Max(extent.X, Math.Max(extent.Y, extent.Z));
            if (float.IsFinite(radius)) length = Math.Max(length, radius);
        }
        return float.IsFinite(length) && length > 0 ? (Vector3.Zero, length * 1.5f) : null;
    }

    (Vector3 Origin, float Length)? MainAxesFrame() => pressureVisual != null ? RawAxesFrame(meshViewport)
        : !scanAlignmentMode && currentMesh is { } mesh ? MeshAxesFrame(mesh) : null;

    static (Vector3 Origin, float Length) MeshAxesFrame(MeshData mesh)
    {
        var origin = mesh.ToDisplay(Vector3.Zero);
        return (origin, (origin.Length() + (float)mesh.MaximumDimension) * 1.5f);
    }

    void RefreshViewerAxes() => AxesPreferenceChanged?.Invoke();

    ToggleButton AxesToggle(Viewport3DX viewport, Func<bool>? alsoShown = null, Func<(Vector3 Origin, float Length)?>? frame = null)
    {
        var toggle = new ToggleButton
        {
            Content = "Axes", FontSize = 12, Width = 88, Height = 28, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(8, 4, 8, 4), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(toggle, "Show axes");
        ToolTipService.SetToolTip(toggle, "Show the coordinate axes and orientation indicator");
        var axes = new GroupModel3D { Tag = WorldAxesTag, IsHitTestVisible = false };
        (Vector3 Origin, float Length)? shownFrame = null;
        void Sync()
        {
            toggle.IsChecked = appPreferences.ShowAxes;
            viewport.ShowCoordinateSystem = appPreferences.ShowAxes || alsoShown?.Invoke() == true;
            var next = appPreferences.ShowAxes ? (frame == null ? RawAxesFrame(viewport) : frame()) : null;
            if (next == shownFrame) return;
            shownFrame = next;
            viewport.Items.Remove(axes);
            axes.Children.Clear();
            if (next is not { } reference) return;
            foreach (var (direction, color) in new[] { (Vector3.UnitX, Colors.Red), (Vector3.UnitY, Colors.Green), (Vector3.UnitZ, Colors.Blue) })
            {
                var line = new LineBuilder();
                line.AddLine(reference.Origin - direction * reference.Length, reference.Origin + direction * reference.Length);
                axes.Children.Add(new LineGeometryModel3D { Geometry = line.ToLineGeometry3D(), Color = color, Thickness = 1.5, IsHitTestVisible = false });
            }
            viewport.Items.Add(axes);
        }
        toggle.Click += (_, _) => { appPreferences.ShowAxes = toggle.IsChecked == true; SaveAppPreferences(); AxesPreferenceChanged?.Invoke(); };
        toggle.Loaded += (_, _) => { AxesPreferenceChanged -= Sync; AxesPreferenceChanged += Sync; Sync(); };
        toggle.Unloaded += (_, _) =>
        {
            AxesPreferenceChanged -= Sync;
            viewport.Items.Remove(axes);
            shownFrame = null;
        };
        Sync();
        return toggle;
    }
}
