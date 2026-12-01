using Microsoft.UI.Xaml.Controls;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    async Task<bool> RecoverStaleReviewAsync(ProjectRecord project)
    {
        var side = project.Settings.ScanPreparation.Enabled && CurrentStatus(project) is { } status ? new[] { "left", "right" }.FirstOrDefault(candidate =>
            !string.IsNullOrWhiteSpace(project.Settings.ScanPreparation.EarEdit(candidate)) && !status.EarEditCurrent(candidate)) : null;
        if (side == null) return true;
        queuedStages.Remove(project.Id);
        var path = side == "left" ? project.Settings.ScanPreparation.ReviewedLeft : project.Settings.ScanPreparation.ReviewedRight;
        var dialog = new ContentDialog { Title = $"Saved {side} ear edit is out of date", Content = $"{path}\n\nReview this ear again, or explicitly use the current prepared ear. The saved mesh stays on disk.",
            PrimaryButtonText = "Review ear", SecondaryButtonText = "Use prepared ear", CloseButtonText = "Cancel" };
        var result = await ShowDialogAsync(dialog);
        if (!projects.Contains(project) || shutdownCleanupDone) return false;
        if (result == ContentDialogResult.Secondary && !ProjectBusy(project.Id))
        {
            if (side == "left") { project.Settings.ScanPreparation.ReviewedLeft = null; project.Settings.Preprocessing.SourcePositionInputLeft = null; }
            else { project.Settings.ScanPreparation.ReviewedRight = null; project.Settings.Preprocessing.SourcePositionInputRight = null; }
            Persist(); if (selectedProject == project) { LoadSelectedProject(); RefreshArtifacts(); }
        }
        else if (result == ContentDialogResult.Primary && selectedProject == project) await EditPreparedEarAsync(side);
        RefreshPipelineStatus(); return false;
    }
}
