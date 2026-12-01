using System.Text.Json;
namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    sealed class ProjectStatus(JsonElement reply)
    {
        static JsonElement Member(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;
        static string? Text(JsonElement parent, string name) => Member(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
        static bool Flag(JsonElement parent, string name) => Member(parent, name).ValueKind == JsonValueKind.True;
        JsonElement StageEntry(Stage stage) => Member(Member(reply, "stages"), stage.Value);
        JsonElement SideEntry(string side) => Member(Member(reply, "sides"), side);

        public bool Done(Stage stage) => Flag(StageEntry(stage), "complete") && !Flag(StageEntry(stage), "outdated");
        public string? BlockedReason(Stage stage) => Text(StageEntry(stage), "blocked_reason");
        public string? SourceEar(string side) => Text(SideEntry(side), "source_ear");
        public string? PreprocessingMesh(string side) => Text(SideEntry(side), "preprocessing_mesh");
        public bool EarEditCurrent(string side) => Flag(SideEntry(side), "ear_edit_current");
        public bool Fittable(string side) => Flag(SideEntry(side), "fittable");
        public bool FitCurrent(string side) => Flag(SideEntry(side), "fit_current");
        public string Summary => Text(reply, "summary") ?? "";
        public string NumCalc => Text(reply, "numcalc_status") ?? "";
        public string? OutputFolder => Text(reply, "output_folder");
        public bool ScanPreparationCurrent => Flag(reply, "scan_preparation_current");
        public bool PreprocessingNeedsRerun => Flag(reply, "preprocessing_needs_rerun");
        public IEnumerable<string> IssueIds => Member(reply, "issues") is { ValueKind: JsonValueKind.Array } issues
            ? issues.EnumerateArray().Select(issue => Text(issue, "id") ?? "").ToArray()
            : Array.Empty<string>();
        public IEnumerable<Artifact> Artifacts => Member(reply, "artifacts") is { ValueKind: JsonValueKind.Array } entries
            ? entries.EnumerateArray().Where(entry => Text(entry, "path") != null).Select(entry =>
            {
                var title = Text(entry, "title") ?? "";
                var side = title.Contains("left", StringComparison.OrdinalIgnoreCase) ? "left" : title.Contains("right", StringComparison.OrdinalIgnoreCase) ? "right" : null;
                return new Artifact(title, Text(entry, "path")!, side);
            }).ToArray()
            : Array.Empty<Artifact>();
        public string InputsKey => (Member(reply, "artifacts") is { ValueKind: JsonValueKind.Array } items ? items.GetRawText() : "") + string.Join("|", new[] { "left", "right" }.Select(side => SourceEar(side) + ":" + PreprocessingMesh(side)));
    }

    sealed record StatusSnapshot(string Revision, ProjectStatus? Status, string? Error, DateTime Checked);
    readonly Dictionary<Guid, StatusSnapshot> statusSnapshots = [];
    readonly HashSet<Guid> pendingStatus = [];

    string StatusRevision(ProjectRecord p) => JsonSerializer.Serialize(new {
        p.LeftEar, p.RightEar, p.SaveLocation, p.Settings, p.PreservedConfigJSON,
        Failed = FailedStages(p.Id).Select(stage => stage.Value).Order().ToArray()
    });

    StatusSnapshot? CurrentSnapshot(ProjectRecord project)
    {
        var revision = StatusRevision(project);
        statusSnapshots.TryGetValue(project.Id, out var saved);
        if ((saved == null || saved.Revision != revision || DateTime.UtcNow - saved.Checked > TimeSpan.FromSeconds(3)) && !pendingStatus.Contains(project.Id))
            _ = RefreshStatusSnapshotAsync(project, false);
        return saved != null && saved.Revision == revision ? saved : null;
    }

    ProjectStatus? CurrentStatus(ProjectRecord project) => CurrentSnapshot(project)?.Status;

    object StatusRequest(ProjectRecord project, Stage? stage = null)
    {
        var meshes = new Dictionary<string, object>();
        foreach (var side in new[] { "left", "right" })
            if (ManualPosition(project, side) is { } position) meshes[side] = new { path = position.MeshPath, identity = position.MeshIdentity };
        var values = ProjectDocument.FormValues(project);
        values["ear_model.method"] = CurrentEarModel(project) ?? "";
        return new {
            action = stage == null ? "status" : "verify-outputs",
            stage = stage?.Value,
            config = ProjectDocument.Build(project, environment),
            stage_outcomes = FailedStages(project.Id).ToDictionary(failed => failed.Value, _ => "failed"),
            microphone_meshes = meshes,
            form_values = values,
            other_projects = projects.Where(other => other.Id != project.Id).Select(other => new { name = other.Name, save_location = other.SaveLocation }).ToArray(),
            include_solver_results = true
        };
    }

    async Task<ProjectStatus?> RefreshStatusSnapshotAsync(ProjectRecord project, bool decisive)
    {
        using var tools = CaptureTools();
        var toolRevision = toolEnvironmentRevision;
        if (!decisive && !pendingStatus.Add(project.Id)) return null;
        var revision = StatusRevision(project);
        ProjectStatus? status = null;
        string? error = null;
        try
        {
            var request = StatusRequest(project);
            status = new ProjectStatus(await Task.Run(() => RequestPythonAsync("project", request)));
        }
        catch (Exception failure) { error = failure.Message; }
        finally { if (!decisive) pendingStatus.Remove(project.Id); }
        if (!shutdownCleanupDone && toolEnvironmentRevision == toolRevision && projects.Contains(project) && StatusRevision(project) == revision)
        {
            var inputAvailabilityChanged = !statusSnapshots.TryGetValue(project.Id, out var previous) || previous.Revision != revision ||
                previous.Status?.InputsKey != status?.InputsKey;
            statusSnapshots[project.Id] = new(revision, status, error, DateTime.UtcNow);
            if (decisive && error != null) AppendLog("Could not check project status: " + error, project.Id);
            if (inputAvailabilityChanged && selectedProject == project) { RefreshArtifacts(); RefreshGeometry(); }
        }
        if (!shutdownCleanupDone) RefreshPipelineStatus();
        return status;
    }

    async Task VerifyStageOutputsAsync(ProjectRecord project, Stage stage)
    {
        var request = StatusRequest(project, stage);
        var verification = await Task.Run(() => RequestPythonAsync("project", request));
        if (verification.GetProperty("valid").GetBoolean()) return;
        throw new IOException(verification.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString() : "The stage outputs are incomplete.");
    }
}
