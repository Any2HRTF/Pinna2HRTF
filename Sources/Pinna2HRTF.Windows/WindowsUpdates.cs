using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml.Controls;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    const string UpdateFeed = "https://api.github.com/repos/Any2HRTF/Pinna2HRTF/releases?per_page=100";
    static readonly string[] UpdateChannels = ["stable", "beta", "alpha"];
    static readonly HttpClient updateClient = CreateUpdateClient();
    bool checkingForUpdates, reportsUpdateResult;
    DateTime lastUpdateAttempt = DateTime.MinValue;
    static readonly TimeSpan UpdateProgressDelay = TimeSpan.FromMilliseconds(500);
    UpdateWindow? updateWindow;
    CancellationTokenSource? updateCancellation;
    bool installingUpdate, restartAfterUpdate, removedOldUpdates;
    string? stagedUpdate;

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
                version.Contains("beta", StringComparison.OrdinalIgnoreCase) ? "beta" : "stable";
        }
    }

    bool UpdateMustWait => editorWindows.Count > 0 || projects.Any(project => ProjectBusy(project.Id));

    void CheckForUpdatesIfDue()
    {
        if (!removedOldUpdates)
        {
            removedOldUpdates = true;
            _ = Task.Run(UpdateDownload.RemoveLeftovers);
        }
        if (!workspaceReady || shutdownCleanupDone || !appPreferences.CheckForUpdates || preferencesLoadError != null || UpdateMustWait ||
            DateTime.UtcNow - lastUpdateAttempt < TimeSpan.FromHours(1) ||
            (DateTime.UtcNow - appPreferences.LastUpdateCheck).Duration() < TimeSpan.FromDays(1)) return;
        _ = ObserveUiTaskAsync(CheckForUpdatesAsync(false), "Update check");
    }

    async Task CheckForUpdatesAsync(bool reportResult)
    {
        if (installingUpdate || stagedUpdate != null)
        {
            if (reportResult) ShowUpdateWindow();
            return;
        }
        if (reportResult)
        {
            reportsUpdateResult = true;
            _ = ObserveUiTaskAsync(ShowCheckProgressAsync(), "Update check");
        }
        if (checkingForUpdates) return;
        checkingForUpdates = true;
        lastUpdateAttempt = DateTime.UtcNow;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
        updateCancellation = cancellation;
        JsonElement? reply = null;
        try
        {
            using var releases = JsonDocument.Parse(await updateClient.GetStringAsync(UpdateFeed, cancellation.Token));
            reply = await RequestPythonAsync("project", new { action = "update-check", releases = releases.RootElement, platform = "windows", channel = UpdateChannel }, cancellation.Token);
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        finally { checkingForUpdates = false; updateCancellation = null; }
        var reports = reportsUpdateResult;
        reportsUpdateResult = false;
        if (shutdownCleanupDone || cancellation.IsCancellationRequested) return;
        CloseUpdateWindow();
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
        var package = UpdateInstaller.CanInstall ? ReadPackage(update) : null;
        var version = update.GetProperty("version").GetString()!;
        var stop = new CheckBox { Content = "Don't check for updates automatically" };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = $"You have {current}.{note}", TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap });
        if (appPreferences.CheckForUpdates) content.Children.Add(stop);
        var choice = await ShowDialogAsync(new ContentDialog {
            Title = $"Pinna2HRTF {version} is available", Content = content,
            PrimaryButtonText = package == null ? "Download" : "Install update", SecondaryButtonText = "Skip this version", CloseButtonText = "Later", DefaultButton = ContentDialogButton.Primary
        });
        if (shutdownCleanupDone) return;
        if (stop.IsChecked == true) appPreferences.CheckForUpdates = false;
        if (choice == ContentDialogResult.Secondary) appPreferences.SkippedUpdate = update.GetProperty("tag").GetString() ?? "";
        SaveAppPreferences();
        if (choice != ContentDialogResult.Primary) return;
        var page = update.GetProperty("url").GetString()!;
        if (package == null) OpenExternal(page); else await InstallUpdateAsync(package, version, page);
    }

    static UpdatePackage? ReadPackage(JsonElement update) =>
        update.TryGetProperty("installer", out var installer) && installer.ValueKind == JsonValueKind.Object
            ? new(new Uri(installer.GetProperty("url").GetString()!), installer.GetProperty("size").GetInt64(), installer.GetProperty("sha256").GetString()!)
            : null;

    async Task ShowCheckProgressAsync()
    {
        await Task.Delay(UpdateProgressDelay, editorLifetime.Token);
        if (!checkingForUpdates || !reportsUpdateResult) return;
        ShowUpdateWindow();
    }

    void ShowUpdateWindow()
    {
        if (updateWindow == null)
        {
            updateWindow = new UpdateWindow(Root, UpdateWindowDismissed, () => _ = ObserveUiTaskAsync(RestartForUpdateAsync(), "Update"));
            if (stagedUpdate == null) updateWindow.ShowActivity("Checking for updates…");
            else updateWindow.ShowReady("The update is ready to install.");
        }
        updateWindow.Show();
    }

    void CloseUpdateWindow()
    {
        updateWindow?.Close();
        updateWindow = null;
    }

    void UpdateWindowDismissed(UpdateWindow window, bool cancelled)
    {
        if (ReferenceEquals(updateWindow, window)) updateWindow = null;
        if (!cancelled) return;
        reportsUpdateResult = false;
        updateCancellation?.Cancel();
    }

    async Task InstallUpdateAsync(UpdatePackage package, string version, string page)
    {
        if (installingUpdate || stagedUpdate != null) return;
        installingUpdate = true;
        var title = $"Downloading Pinna2HRTF {version}…";
        var download = new UpdateDownload(package, new Progress<long>(received => { if (installingUpdate) updateWindow?.ShowDownload(title, received, package.Size); }));
        try
        {
            while (true)
            {
                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(editorLifetime.Token);
                updateCancellation = cancellation;
                ShowUpdateWindow();
                updateWindow?.ShowActivity(title);
                Exception failure;
                try
                {
                    stagedUpdate = await Task.Run(() => download.RunAsync(cancellation.Token));
                    if (cancellation.IsCancellationRequested) { stagedUpdate = null; return; }
                    installingUpdate = false;
                    updateWindow?.ShowReady($"Pinna2HRTF {version} is ready to install.");
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception error) { failure = error; }
                finally { updateCancellation = null; }
                CloseUpdateWindow();
                if (shutdownCleanupDone) return;
                var interrupted = failure is HttpRequestException;
                var choice = await ShowDialogAsync(new ContentDialog {
                    Title = interrupted ? "Couldn't download the update" : "Couldn't install the update",
                    Content = interrupted ? "Check your internet connection and try again." : failure.Message,
                    PrimaryButtonText = "Try again", SecondaryButtonText = "Open download page", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
                });
                if (choice == ContentDialogResult.Secondary) OpenExternal(page);
                if (choice != ContentDialogResult.Primary) return;
            }
        }
        finally
        {
            installingUpdate = false;
            if (stagedUpdate == null) download.RemoveFiles();
        }
    }

    async Task RestartForUpdateAsync()
    {
        updateWindow = null;
        restartAfterUpdate = true;
        if (HasWorkToConfirm) await ConfirmQuitAsync();
        else QuitConfirmed();
        if (!shutdownCleanupDone) restartAfterUpdate = false;
    }

    void InstallStagedUpdate()
    {
        if (stagedUpdate is { } setup && Environment.ProcessPath is { } app) UpdateInstaller.RunAfterExit(setup, app, restartAfterUpdate);
    }
}
