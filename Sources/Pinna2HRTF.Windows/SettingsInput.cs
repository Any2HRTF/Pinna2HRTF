using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    readonly Dictionary<TextBox, (ProjectRecord? Project, string Text)> settingInputStarts = [];
    readonly HashSet<TextBox> committingSettingInputs = [];
    readonly Dictionary<(Guid Project, string Id), (string Draft, string Error)> invalidSettingDrafts = [];
    bool HasInvalidSettingDraft(TextBox box) => selectedProject != null && box.Tag is string id && invalidSettingDrafts.ContainsKey((selectedProject.Id, id));
    string? SettingDraftError(ProjectRecord p) => invalidSettingDrafts.FirstOrDefault(x => x.Key.Project == p.Id).Value.Error;
    void DraftError(TextBox box, ProjectRecord project, string id, string? error)
    {
        if (error == null) invalidSettingDrafts.Remove((project.Id, id));
        else invalidSettingDrafts[(project.Id, id)] = (box.Text, error);
        box.Description = error;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(box, error ?? "");
    }
    void RestoreSettingDrafts(ProjectRecord? project)
    {
        foreach (var pair in textSettings)
        {
            var box = pair.Value.Control;
            if (project != null && invalidSettingDrafts.TryGetValue((project.Id, pair.Key), out var draft))
            { box.Text = draft.Draft; box.Description = draft.Error; }
            else box.Description = null;
        }
    }

    void AttachSettingInput(TextBox box)
    {
        AttachNumericReset(box, async () => await CommitSettingInputAsync(box));
        box.GotFocus += (_, _) => RebaseSettingInput(box);
        box.LostFocus += async (_, _) => await CommitSettingInputAsync(box);
        box.KeyDown += SettingInputKeyDown;
    }

    void AttachNumericReset(TextBox box, Action commit)
    {
        var attached = new HashSet<Button>();
        void Find(DependencyObject parent)
        {
            for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, index);
                if (child is Button { Name: "DeleteButton" } clear && attached.Add(clear))
                {
                    ToolTipService.SetToolTip(clear, box.Tag is "head.radius_mm" or "mesh2hrtf.ear_distance" or "head.ear_offset" ? "Reset from meshes" : "Reset to default");
                    clear.Click += (_, _) => box.DispatcherQueue.TryEnqueue(() => { if (string.IsNullOrWhiteSpace(box.Text)) commit(); });
                }
                Find(child);
            }
        }
        box.Loaded += (_, _) => { if (box.Tag is string id && SettingsCatalog.IsNumeric(id)) { box.ApplyTemplate(); Find(box); } };
    }

    void RebaseSettingInput(TextBox box) => settingInputStarts[box] = (selectedProject, box.Text);

    void RebaseSettingInputs()
    {
        foreach (var box in settingControls.Values.OfType<TextBox>()) RebaseSettingInput(box);
    }

    bool HasSettingDraft(TextBox box) =>
        settingInputStarts.TryGetValue(box, out var start) && start.Project == selectedProject && start.Text != box.Text;

    async void SettingInputKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (!committingSettingInputs.Contains(box) && settingInputStarts.TryGetValue(box, out var start) && start.Project == selectedProject)
            {
                if (selectedProject != null && box.Tag is string id) DraftError(box, selectedProject, id, null);
                box.Text = box != headRadiusBox && selectedProject != null && box.Tag is string bindingId && textSettings.TryGetValue(bindingId, out var binding)
                    ? binding.Read(selectedProject) ?? binding.DefaultValue : start.Text;
                RebaseSettingInput(box);
                box.SelectAll();
            }
        }
        else if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            var project = selectedProject;
            await CommitSettingInputAsync(box);
            if (selectedProject == project && box.IsEnabled)
            {
                box.Focus(FocusState.Keyboard);
                box.SelectAll();
            }
        }
    }

    async Task CommitSettingInputAsync(TextBox box)
    {
        if (loading || box.Tag is not string id || !HasSettingDraft(box) ||
            selectedProject == null || !committingSettingInputs.Add(box)) return;
        var originalProject = selectedProject;
        try
        {
            if (SettingsCatalog.IsNumeric(id))
            {
                try
                {
                    var draft = box.Text;
                    if (string.IsNullOrWhiteSpace(draft) && textSettings.TryGetValue(id, out var defaults)) draft = defaults.DefaultValue;
                    var automatic = string.IsNullOrWhiteSpace(draft) && id is "head.radius_mm" or "mesh2hrtf.ear_distance" or "head.ear_offset";
                    var canonical = automatic ? "" : NumericInput.Canonical(draft, SettingsCatalog.IsInteger(id));
                    if (SameSettingValue(id, canonical, StoredSettingValue(originalProject, id)))
                    {
                        box.Text = canonical;
                        RebaseSettingInput(box);
                        DraftError(box, originalProject, id, null);
                        if (id is "head.radius_mm" or "head.ear_offset" or "mesh2hrtf.ear_distance") RefreshGeometry();
                        return;
                    }
                    if (textSettings.TryGetValue(id, out var binding) && !id.StartsWith("head.", StringComparison.Ordinal) && !id.StartsWith("torso.", StringComparison.Ordinal))
                    {
                        var candidate = System.Text.Json.JsonSerializer.Deserialize<ProjectRecord>(System.Text.Json.JsonSerializer.Serialize(originalProject))!;
                        binding.Write(candidate, canonical);
                        var messages = await FieldMessagesAsync(ProjectDocument.FormValues(candidate));
                        if (selectedProject != originalProject) return;
                        if (messages.TryGetValue(id, out var validation)) throw new InvalidDataException(validation);
                    }
                    box.Text = canonical;
                    DraftError(box, originalProject, id, null);
                }
                catch (Exception error) when (error is InvalidDataException or FormatException or OverflowException)
                { DraftError(box, originalProject, id, error.Message); RefreshPipelineStatus(); return; }
            }
            if (id is "project.name" or "project.save_location")
            {
                if (ProjectBusy(selectedProject.Id)) LoadSelectedProject();
                else ProjectEdited(this, new RoutedEventArgs());
            }
            else await HandleSettingChangeAsync(id);
        }
        catch (Exception error)
        {
            if (selectedProject == originalProject) DraftError(box, originalProject, id, error.Message);
            AppendLog("Could not commit the setting: " + error.Message);
        }
        finally
        {
            committingSettingInputs.Remove(box);
            if (!HasInvalidSettingDraft(box)) RebaseSettingInput(box);
        }
    }

    async Task<Dictionary<string, string>> FieldMessagesAsync(Dictionary<string, string> values)
    {
        var reply = await RequestPythonAsync("project", new { action = "check", form_values = values });
        return reply.GetProperty("fields").EnumerateObject().ToDictionary(field => field.Name, field => field.Value.GetString() ?? "");
    }

    void SetGeometryInputText(string text, TextBox? control = null)
    {
        var box = control ?? earDistanceBox;
        if (box.FocusState != FocusState.Unfocused && HasSettingDraft(box) && !geometryEditing) return;
        box.Text = text;
        RebaseSettingInput(box);
    }
}
