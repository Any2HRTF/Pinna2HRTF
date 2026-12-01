using Microsoft.UI.Xaml.Controls;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly CheckBox spatialUpsamplingBox = new() { Content = "Spatial HRTF upsampling" };
    readonly CheckBox spatialNormalizeBox = new() { Content = "Normalize spatial output" };
    readonly TextBox spatialSubdivisionsBox = new();
}
