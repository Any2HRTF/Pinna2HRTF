using Microsoft.UI.Xaml.Controls;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    async Task<bool> RecoverStaleReviewAsync(ProjectRecord project)
    {
        var side = project.Settings.ScanPreparation.Enabled && !project.Settings.ScanPreparation.UsesWholeHead && CurrentStatus(project) is { } status ? new[] { "left", "right" }.FirstOrDefault(candidate =>
            !string.IsNullOrWhiteSpace(project.Settings.ScanPreparation.EarEdit(candidate)) && !status.EarEditCurrent(candidate)) : null;
        if (side == null) return true;
        queuedStages.Remove(project.Id);
        var path = side == "left" ? project.Settings.ScanPreparation.ReviewedLeft : project.Settings.ScanPreparation.ReviewedRight;
        var dialog = new ContentDialog { Title = $"Saved {side} ear edit is out of date", Content = $"{path}\n\nEdit this ear again, or use the current prepared ear. The saved mesh stays on disk.",
            PrimaryButtonText = "Edit ear", SecondaryButtonText = "Use prepared ear", CloseButtonText = "Cancel" };
        var result = await ShowDialogAsync(dialog);
        if (!projects.Contains(project) || shutdownCleanupDone) return false;
        if (result == ContentDialogResult.Secondary) await UseOriginalEarAsync(project, side);
        else if (result == ContentDialogResult.Primary && selectedProject == project) await EditPreparedEarAsync(side);
        RefreshPipelineStatus(); return false;
    }
}
