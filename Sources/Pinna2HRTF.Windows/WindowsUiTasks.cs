using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    static void AddEditorSaveShortcut(Microsoft.UI.Xaml.UIElement root, Func<Task> save, Func<bool>? isActive = null)
    {
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var shortcut = new Microsoft.UI.Xaml.Input.KeyboardAccelerator {
            Key = global::Windows.System.VirtualKey.S,
            Modifiers = global::Windows.System.VirtualKeyModifiers.Control
        };
        shortcut.Invoked += async (_, args) =>
        {
            if (isActive?.Invoke() == false) return;
            args.Handled = true;
            await save();
        };
        root.KeyboardAccelerators.Add(shortcut);
    }

    async Task ObserveUiTaskAsync(Task task, string operation, ProjectRecord? project = null)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (project != null) queuedStages.Remove(project.Id);
            try { AppendLog(operation + " failed: " + error, project?.Id); if (!shutdownCleanupDone) RefreshPipelineStatus(); } catch { }
        }
    }
    void ProtectEditorClose(Microsoft.UI.Xaml.Window window, Microsoft.UI.Xaml.Controls.Button cancel, Func<bool> busy, Func<bool> dirty)
    {
        var confirmed = false;
        var prompting = false;
        async Task RequestCloseAsync()
        {
            if (prompting || busy()) return;
            if (dirty())
            {
                prompting = true;
                try
                {
                    var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog {
                        Title = "Discard unsaved changes?", PrimaryButtonText = "Discard",
                        CloseButtonText = "Keep editing", DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
                        XamlRoot = ((Microsoft.UI.Xaml.FrameworkElement)window.Content).XamlRoot
                    };
                    if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary) return;
                }
                finally { prompting = false; }
            }
            confirmed = true;
            window.Close();
        }
        cancel.Click += async (_, _) => await RequestCloseAsync();
        window.AppWindow.Closing += async (_, args) =>
        {
            if (confirmed || shutdownCleanupDone || !busy() && !dirty()) return;
            args.Cancel = true;
            await RequestCloseAsync();
        };
    }

    void WriteRuntimeInfo()
    {
        try
        {
            var info = new { culture = CultureInfo.CurrentCulture.Name, uiCulture = CultureInfo.CurrentUICulture.Name,
                os = Environment.OSVersion.VersionString, runtime = RuntimeInformation.FrameworkDescription,
                app = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                packageRoot, profile = appData, layout = "Windows" };
            File.WriteAllText(Path.Combine(appData, "runtime-info.json"), JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
