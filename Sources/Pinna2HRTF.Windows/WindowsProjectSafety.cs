using Microsoft.UI.Xaml.Controls;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    sealed record RemovalPlan(string? Root, string? Identity, string Reason, string? SettingsRevision = null)
    { public bool CanRecycle => Root != null && Identity != null; }
    readonly SemaphoreSlim dialogGate = new(1);
    async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await dialogGate.WaitAsync();
        try
        {
            if (shutdownCleanupDone || Root.XamlRoot == null) return ContentDialogResult.None;
            dialog.XamlRoot ??= Root.XamlRoot;
            return await dialog.ShowAsync();
        }
        finally { dialogGate.Release(); }
    }
    RemovalPlan PlanRemoval(ProjectRecord project)
    {
        RemovalPlan ListOnly(string reason) => new(null, null, reason);
        try
        {
            if (string.IsNullOrWhiteSpace(project.SaveLocation) || !Directory.Exists(project.SaveLocation)) return ListOnly("The saved folder is missing; remove the list entry only.");
            if (project.FolderProvenance == "Imported")
                return ListOnly("This project was imported from an existing folder. Its files stay on disk.");
            var created = project.FolderProvenance == "Created" && !string.IsNullOrEmpty(project.OwnedFolderIdentity);
            if (!created && string.IsNullOrWhiteSpace(project.SettingsRevision))
                return ListOnly("There are no verified project settings for this save location. Its files stay on disk.");
            var candidate = PathIdentity.Read(project.SaveLocation);
            if (created && candidate.Id != project.OwnedFolderIdentity) return ListOnly("The folder identity changed. Its files stay on disk.");
            var root = Path.GetPathRoot(candidate.Path)!;
            var drive = new DriveInfo(root);
            if (candidate.Path.StartsWith(@"\\") || drive.DriveType != DriveType.Fixed) return ListOnly("Folder recycling is not enabled for this storage location.");
            if (candidate.Path.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase)) return ListOnly("A drive root is protected.");
            foreach (var protectedRoot in PathIdentity.KnownFolders())
                if (PathIdentity.Contains(candidate.Path, PathIdentity.Resolve(protectedRoot))) return ListOnly("This folder is, or contains, a protected user or system location.");
            var runtime = PathIdentity.Resolve(packageRoot); var state = PathIdentity.Resolve(appData);
            if (candidate.Path.Equals(PathIdentity.Resolve(Path.Combine(state, "Projects")), StringComparison.OrdinalIgnoreCase))
                return ListOnly("The app's project collection folder is protected.");
            if (PathIdentity.Contains(candidate.Path, runtime) || PathIdentity.Contains(runtime, candidate.Path) ||
                PathIdentity.Contains(candidate.Path, state) || PathIdentity.Contains(state, candidate.Path) &&
                !PathIdentity.Contains(Path.Combine(state, "Projects"), candidate.Path)) return ListOnly("The app/runtime location is protected.");
            return new(candidate.Path, candidate.Id, "Recycling moves every item in this folder, including files that Pinna2HRTF did not generate.",
                created ? null : project.SettingsRevision);
        }
        catch (Exception error) { return ListOnly("Folder safety could not be established: " + error.Message); }
    }
    async Task<RemovalPlan> SharedFolderPlanAsync(RemovalPlan plan, ProjectRecord project, ProjectRecord[] list)
    {
        if (!plan.CanRecycle) return plan;
        try
        {
            var reply = await RequestPythonAsync("project", new { action = "recycle-plan", path = plan.Root, owned = plan.SettingsRevision == null,
                settings_revision = plan.SettingsRevision, other_projects = OtherProjects(project, list) });
            return reply.GetProperty("identity").GetString() == plan.Identity ? plan : new(null, null, "The folder identity changed. Its files stay on disk.");
        }
        catch (Exception error) { return new(null, null, error.Message + " Its files stay on disk."); }
    }
    ProjectRecord? ExistingProjectRoot(string folder)
    {
        var incoming = PathIdentity.Resolve(folder);
        foreach (var project in projects.Where(p => !string.IsNullOrWhiteSpace(p.SaveLocation)))
        {
            try { if (string.Equals(PathIdentity.Resolve(project.SaveLocation), incoming, StringComparison.OrdinalIgnoreCase)) return project; }
            catch (Exception error) when (error is IOException or ArgumentException or System.ComponentModel.Win32Exception or UnauthorizedAccessException) { }
        }
        return null;
    }
    void RecordCreatedFolder(ProjectRecord project)
    {
        project.FolderProvenance = "Created";
        project.OwnedFolderIdentity = PathIdentity.Read(project.SaveLocation).Id;
    }
    void EnsureProjectRoot(ProjectRecord project)
    {
        if (Directory.Exists(project.SaveLocation)) return;
        Directory.CreateDirectory(project.SaveLocation); RecordCreatedFolder(project); Persist();
    }
}
