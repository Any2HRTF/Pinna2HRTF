using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    event Action? AxesPreferenceChanged;

    ToggleButton AxesToggle(Viewport3DX viewport, Func<bool>? alsoShown = null)
    {
        var toggle = new ToggleButton
        {
            Content = "Axes", FontSize = 12, Width = 88, Height = 28, MinWidth = 0, MinHeight = 0,
            Padding = new Thickness(8, 4, 8, 4), HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(toggle, "Show axes");
        ToolTipService.SetToolTip(toggle, "Show axes in head coordinates: origin between the ear canals, X forward, Y left, Z up");
        void Sync()
        {
            toggle.IsChecked = appPreferences.ShowAxes;
            viewport.ShowCoordinateSystem = appPreferences.ShowAxes || alsoShown?.Invoke() == true;
        }
        toggle.Click += (_, _) => { appPreferences.ShowAxes = toggle.IsChecked == true; SaveAppPreferences(); AxesPreferenceChanged?.Invoke(); };
        toggle.Loaded += (_, _) => { AxesPreferenceChanged -= Sync; AxesPreferenceChanged += Sync; Sync(); };
        toggle.Unloaded += (_, _) => AxesPreferenceChanged -= Sync;
        Sync();
        return toggle;
    }
}
