using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    const string UpdateFeed = "https://api.github.com/repos/Any2HRTF/Pinna2HRTF/releases?per_page=100";
    static readonly string[] UpdateChannels = ["main", "beta", "alpha"];
    static readonly HttpClient updateClient = CreateUpdateClient();
    bool checkingForUpdates, reportsUpdateResult;
    DateTime lastUpdateAttempt = DateTime.MinValue;

    static HttpClient CreateUpdateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Pinna2HRTF");
        return client;
    }

    string UpdateChannel
    {
        get
        {
            if (UpdateChannels.Contains(appPreferences.UpdateChannel)) return appPreferences.UpdateChannel;
            var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            return version.Contains("alpha", StringComparison.OrdinalIgnoreCase) ? "alpha" :
                version.Contains("beta", StringComparison.OrdinalIgnoreCase) ? "beta" : "main";
        }
    }

    bool UpdateMustWait => editorWindows.Count > 0 || projects.Any(project => ProjectBusy(project.Id));

    void CheckForUpdatesIfDue()
    {
        if (!workspaceReady || shutdownCleanupDone || !appPreferences.CheckForUpdates || preferencesLoadError != null || UpdateMustWait ||
            DateTime.UtcNow - lastUpdateAttempt < TimeSpan.FromHours(1) ||
            (DateTime.UtcNow - appPreferences.LastUpdateCheck).Duration() < TimeSpan.FromDays(1)) return;
        _ = ObserveUiTaskAsync(CheckForUpdatesAsync(false), "Update check");
    }

    async Task CheckForUpdatesAsync(bool reportResult)
    {
        if (reportResult) reportsUpdateResult = true;
        if (checkingForUpdates) return;
        checkingForUpdates = true;
        lastUpdateAttempt = DateTime.UtcNow;
        JsonElement? reply = null;
        try
        {
            using var releases = JsonDocument.Parse(await updateClient.GetStringAsync(UpdateFeed, editorLifetime.Token));
            reply = await RequestPythonAsync("project", new { action = "update-check", releases = releases.RootElement, platform = "windows", channel = UpdateChannel });
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        finally { checkingForUpdates = false; }
        var reports = reportsUpdateResult;
        reportsUpdateResult = false;
        if (shutdownCleanupDone) return;
        if (reply is not { } result)
        {
            if (reports) await ShowDialogAsync(new ContentDialog { Title = "Couldn't check for updates", Content = "Check your internet connection and try again.", CloseButtonText = "OK" });
            return;
        }
        if (!reports && UpdateMustWait) { lastUpdateAttempt = DateTime.MinValue; return; }
        if (!reports && !appPreferences.CheckForUpdates) return;
        appPreferences.LastUpdateCheck = DateTime.UtcNow;
        SaveAppPreferences();
        var current = result.GetProperty("current").GetString();
        var update = result.GetProperty("update");
        if (update.ValueKind == JsonValueKind.Null)
        {
            if (reports) await ShowDialogAsync(new ContentDialog { Title = "You're up to date", Content = $"Pinna2HRTF {current} is the newest version.", CloseButtonText = "OK" });
            return;
        }
        if (reports || update.GetProperty("tag").GetString() != appPreferences.SkippedUpdate) await OfferUpdateAsync(update, current);
    }

    async Task OfferUpdateAsync(JsonElement update, string? current)
    {
        var channel = update.GetProperty("channel").GetString();
        var note = channel switch { "alpha" => " This is an alpha version for testing.", "beta" => " This is a beta version for testing.", _ => "" };
        var stop = new CheckBox { Content = "Don't check for updates automatically" };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = $"You have {current}.{note}", TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap });
        if (appPreferences.CheckForUpdates) content.Children.Add(stop);
        var choice = await ShowDialogAsync(new ContentDialog {
            Title = $"Pinna2HRTF {update.GetProperty("version").GetString()} is available", Content = content,
            PrimaryButtonText = "Download", SecondaryButtonText = "Skip this version", CloseButtonText = "Later", DefaultButton = ContentDialogButton.Primary
        });
        if (shutdownCleanupDone) return;
        if (stop.IsChecked == true) appPreferences.CheckForUpdates = false;
        if (choice == ContentDialogResult.Secondary) appPreferences.SkippedUpdate = update.GetProperty("tag").GetString() ?? "";
        SaveAppPreferences();
        if (choice == ContentDialogResult.Primary) OpenExternal(update.GetProperty("url").GetString()!);
    }
}
