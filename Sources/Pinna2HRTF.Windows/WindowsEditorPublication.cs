namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    async Task PublishEditorFilesAsync(ProjectRecord project, Dictionary<string, byte[]> files, CancellationToken token,
        Dictionary<string, DateTime>? timestamps = null, Dictionary<string, string>? expectedInputs = null)
    {
        EnsureProjectRoot(project);
        _ = await OutputsForAsync(project);
        var workspace = Directory.CreateTempSubdirectory("pinna-editor-");
        try
        {
            var sources = new Dictionary<string, string>();
            foreach (var pair in files)
            {
                var source = Path.Combine(workspace.FullName, sources.Count.ToString());
                await File.WriteAllBytesAsync(source, pair.Value, token);
                sources.Add(pair.Key, source);
            }
            await PublishEditorPathsAsync(project, sources, token, timestamps, expectedInputs);
        }
        finally
        {
            DeleteEditorWorkspace(workspace.FullName);
        }
    }

    async Task PublishEditorPathsAsync(ProjectRecord project, Dictionary<string, string> files, CancellationToken token,
        Dictionary<string, DateTime>? timestamps = null, Dictionary<string, string>? expectedInputs = null)
    {
        EnsureProjectRoot(project);
        try
        {
            await RequestPythonAsync("project", new {
                action = "publish-editor", root = project.SaveLocation,
                files = files.Select(pair => new { source = pair.Value, destination = pair.Key }).ToArray(),
                expected = expectedInputs, timestamps = timestamps?.ToDictionary(pair => pair.Key, pair => pair.Value.Ticks),
                config = ProjectDocument.Build(project, environment), resetting = true, other_projects = OtherProjects(project, projects)
            }, token);
        }
        finally
        {
            FileFingerprints.Invalidate(files.Keys);
            statusSnapshots.Remove(project.Id);
        }
    }

    static void DeleteEditorWorkspace(string path)
    {
        try { Directory.Delete(path, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
