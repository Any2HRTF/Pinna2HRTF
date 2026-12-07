using Microsoft.UI.Xaml.Controls;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly ToggleSwitch spatialUpsamplingBox = new();
    readonly ToggleSwitch spatialNormalizeBox = new();
    readonly TextBox spatialSubdivisionsBox = new();
}
