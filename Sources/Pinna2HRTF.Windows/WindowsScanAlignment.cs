using HelixToolkit;
using HelixToolkit.Maths;
using HelixToolkit.SharpDX;
using HelixToolkit.WinUI.SharpDX;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Numerics;
using System.Text.Json;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    string? alignmentWorkspace;
    string? alignmentSource;
    string? alignmentSourceHash;
    JsonElement? pendingAlignment;
    Guid? alignmentProjectId;
    Guid? alignmentSessionProject;
    string? alignmentSessionSource;
    ToolEnvironment? alignmentTools;
    int alignmentGeneration;
    bool alignmentSaving;
    bool alignmentPreviewing;
    bool alignmentDiscardPromptOpen;
    readonly HashSet<string> activeAlignmentWorkspaces = [];
    readonly CheckBox coordinateToggle = new() { Content = "Show axes and plane", IsChecked = true };
    readonly ProgressRing alignmentLoadingRing = new() { Width = 20, Height = 20, IsActive = false, Visibility = Visibility.Collapsed };
    readonly List<LineGeometryModel3D> alignmentAxes = [];
    MeshGeometryModel3D? alignmentPlane;

    static bool IsGeneratedAlignment(ProjectRecord project, string path) =>
        (!string.IsNullOrWhiteSpace(project.SaveLocation) && SamePath(path, Path.Combine(project.SaveLocation, "MeshEdits", "AlignedScan.ply")))
        || ProjectDocument.ReadAlignmentOriginal(path) != null;

    static string ResolveAlignmentSource(ProjectRecord project)
    {
        var scan = project.Settings.ScanPreparation;
        var recorded = scan.OriginalScanPath;
        var generated = IsGeneratedAlignment(project, scan.ScanPath);
        if (!generated) return scan.ScanPath;
        if (!string.IsNullOrWhiteSpace(recorded) && !IsGeneratedAlignment(project, recorded) && File.Exists(recorded)) return recorded;
        var original = ProjectDocument.ReadAlignmentOriginal(scan.ScanPath);
        if (original != null && !IsGeneratedAlignment(project, original)) return original;
        return !string.IsNullOrWhiteSpace(recorded) && !IsGeneratedAlignment(project, recorded) ? recorded : "";
    }

    async Task<bool> ConfirmCancelAlignmentAsync()
    {
        if (!scanAlignmentMode) return true;
        if (alignmentSaving || alignmentDiscardPromptOpen) return false;
        var session = alignmentGeneration;
        if (scanAlignmentLandmarks.Count != 0)
        {
            var dialog = new ContentDialog
            {
                Title = "Discard unsaved alignment?", PrimaryButtonText = "Discard",
                CloseButtonText = "Keep editing", DefaultButton = ContentDialogButton.Close, XamlRoot = Root.XamlRoot
            };
            alignmentDiscardPromptOpen = true;
            try { if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return false; }
            finally { alignmentDiscardPromptOpen = false; }
        }
        if (!scanAlignmentMode || session != alignmentGeneration || alignmentSaving) return false;
        EndScanAlignment();
        RefreshArtifacts();
        RefreshPipelineStatus();
        return true;
    }

    void UpdateAlignmentSaveEnabled()
    {
        UpdateAlignmentGuide();
        applyScanAlignmentButton.IsEnabled = ShowingAlignedMesh && !alignmentSaving && !alignmentPreviewing;
        RefreshWorkflow();
    }

    void ClearAlignmentPreview()
    {
        alignmentGeneration++;
        pendingAlignment = null; alignmentProjectId = null;
        if (alignmentWorkspace != null && !activeAlignmentWorkspaces.Contains(alignmentWorkspace)) DeleteEditorWorkspace(alignmentWorkspace);
        alignmentWorkspace = null; alignmentSource = null; alignmentSourceHash = null;
        applyScanAlignmentButton.IsEnabled = false;
        ClearAlignmentReference();
    }

    void ClearAlignmentReference()
    {
        foreach (var axis in alignmentAxes) meshViewport.Items.Remove(axis);
        alignmentAxes.Clear();
        if (alignmentPlane != null) meshViewport.Items.Remove(alignmentPlane);
        alignmentPlane = null;
    }

    bool ShowingAlignedMesh => pendingAlignment != null && alignmentWorkspace != null
        && currentMesh != null && SamePath(currentMesh.Path, Path.Combine(alignmentWorkspace, "aligned.ply"));

    void RefreshAlignmentMarkers()
    {
        foreach (var marker in scanAlignmentMarkerVisuals)
        {
            meshViewport.Items.Remove(marker);
            meshVisuals.Remove(marker);
        }
        scanAlignmentMarkerVisuals.Clear();
        if (!scanAlignmentMode || currentMesh == null) return;
        var points = scanAlignmentLandmarks.ToArray();
        if (ShowingAlignedMesh)
            points = pendingAlignment!.Value.GetProperty("aligned_points").EnumerateArray()
                .Select(p => new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle())).ToArray();
        else if (!SamePath(currentMesh.Path, alignmentSessionSource)) return;
        for (var index = 0; index < points.Length; index++)
        {
            var color = AlignmentLandmarks[index].Color;
            var marker = new MeshGeometryModel3D
            {
                Geometry = MeshLoader.CreateSphere(currentMesh.ToDisplay(points[index]), currentMesh.MaximumDimension * 0.006),
                Material = new PhongMaterial { DiffuseColor = color, EmissiveColor = color },
                IsHitTestVisible = false
            };
            meshViewport.Items.Add(marker);
            meshVisuals.Add(marker);
            scanAlignmentMarkerVisuals.Add(marker);
        }
    }

    void UpdateAlignmentAxes()
    {
        ClearAlignmentReference();
        meshViewport.ShowCoordinateSystem = appPreferences.ShowAxes || (scanAlignmentMode && coordinateToggle.IsChecked == true);
        if (!scanAlignmentMode || coordinateToggle.IsChecked != true || currentMesh == null) return;
        var (start, meshLength) = MeshAxesFrame(currentMesh);
        var length = Math.Max(meshLength, (float)(750 * currentMesh.Scale));
        foreach(var (direction,color) in new[]{(Vector3.UnitX,Colors.Red),(Vector3.UnitY,Colors.Green),(Vector3.UnitZ,Colors.Blue)})
        {
            var builder=new LineBuilder();builder.AddLine(start - direction * length, start + direction * length);
            var line=new LineGeometryModel3D{Geometry=builder.ToLineGeometry3D(),Color=color,Thickness=3,IsHitTestVisible=false};
            alignmentAxes.Add(line);meshViewport.Items.Add(line);
        }
        if (!ShowingAlignedMesh) return;
        var half = (float)(currentMesh.MaximumDimension * 0.65);
        var x = Vector3.UnitX * half;
        var y = Vector3.UnitY * half;
        var geometry = new MeshGeometry3D
        {
            Positions = new Vector3Collection { start - x - y, start + x - y, start + x + y, start - x + y },
            Indices = new IntCollection { 0, 1, 2, 0, 2, 3 }
        };
        MeshLoader.CalculateNormals(geometry);
        alignmentPlane = new MeshGeometryModel3D
        {
            Geometry = geometry,
            Material = new PhongMaterial
            {
                DiffuseColor = new Color4(0.82f, 0.82f, 0.82f, 0.17f),
                EmissiveColor = new Color4(0.48f, 0.48f, 0.48f, 1f)
            },
            CullMode = SharpDX.Direct3D11.CullMode.None,
            IsTransparent = true,
            IsHitTestVisible = false
        };
        meshViewport.Items.Add(alignmentPlane);
    }

    void RestartAlignmentPicks()
    {
        if (!scanAlignmentMode || alignmentSaving || alignmentSessionSource is not string source) return;
        var preview = alignmentWorkspace == null ? null : Path.Combine(alignmentWorkspace, "aligned.ply");
        ResetScanAlignmentPicks();
        alignmentLoadingRing.IsActive = false;
        alignmentLoadingRing.Visibility = Visibility.Collapsed;
        SelectAlignmentArtifact(new Artifact("Full-head scan alignment", source));
        if (artifacts.FirstOrDefault(item => SamePath(item.Path, preview)) is { } discarded) artifacts.Remove(discarded);
        UpdateAlignmentAxes();
        RefreshWorkflow();
    }

    (string Path, long Size, DateTime Modified)? retainedAlignmentMesh;

    void KeepSavedAlignmentVisible(string destination)
    {
        if (!ShowingAlignedMesh || currentMesh is not { } preview) return;
        try
        {
            var file = new FileInfo(destination);
            retainedAlignmentMesh = (destination, file.Length, file.LastWriteTimeUtc);
            currentMesh = new MeshData(destination, preview.Geometry, preview.Center, preview.Scale, preview.MaximumDimension);
            selectedArtifactPath = destination;
            selectedArtifactSide = null;
            selectedArtifactText.Text = file.Name;
            SaveMeshCamera();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    bool IsRetainedAlignmentMesh(Artifact artifact)
    {
        if (retainedAlignmentMesh is not { } saved || !SamePath(artifact.Path, saved.Path)
            || !SamePath(currentMesh?.Path, saved.Path) || !SamePath(selectedArtifactPath, saved.Path)) return false;
        try
        {
            var file = new FileInfo(saved.Path);
            return file.Length == saved.Size && file.LastWriteTimeUtc == saved.Modified;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    async Task PreviewOrSaveAlignmentAsync(bool previewOnly = false)
    {
        using var tools = CaptureTools(alignmentTools);
        var project=selectedProject;
        if(!scanAlignmentMode||project==null||alignmentSessionProject!=project.Id||alignmentDiscardPromptOpen||runs.ContainsKey(project.Id)||outputOperations.Contains(project.Id))return;
        if (alignmentPreviewing || alignmentSaving || (previewOnly ? pendingAlignment != null : pendingAlignment == null)) return;
        var reservation = projectOperations.TryReserve(project.Id);
        if (reservation == null) return;
        var session = alignmentGeneration;
        var originalRoot = project.SaveLocation;
        var workspace = alignmentWorkspace;
        var originalSource = alignmentSource;
        var originalHash = alignmentSourceHash;
        string? savedDestination = null;
        try
        {
            if (workspace != null) activeAlignmentWorkspaces.Add(workspace);
            applyScanAlignmentButton.IsEnabled = false;
            alignmentSaving = pendingAlignment != null;
            alignmentPreviewing = previewOnly;
            UpdateAlignmentGuide();
            RefreshWorkflow();
            if(pendingAlignment is { } aligned)
            {
                scanAlignmentStatus.Text = "Saving alignment…";
                alignmentLoadingRing.IsActive = true;
                alignmentLoadingRing.Visibility = Visibility.Visible;
                if(alignmentProjectId!=project.Id||alignmentWorkspace==null||alignmentSource==null)throw new IOException("The project changed; restart alignment.");
                var destination=Path.Combine(originalRoot,"MeshEdits","AlignedScan.ply");
                var operation=new Dictionary<string,object>{["action"]="align",["points"]=scanAlignmentLandmarks.Select(p=>new[]{(double)p.X,p.Y,p.Z}).ToArray(),
                    ["transform"]=aligned.GetProperty("transform"),["alignment_method"]=aligned.GetProperty("alignment_method"),["landmark_labels"]=aligned.GetProperty("landmark_labels"),["aligned_points"]=aligned.GetProperty("aligned_points")};
                var staged = Path.Combine(workspace!, "saved-alignment.ply");
                await RunMeshEditorPythonAsync(new(){["action"]="save",["kind"]="alignment",["source"]=Path.Combine(workspace!,"aligned.ply"),
                    ["original_source"]=originalSource!,["original_sha256"]=originalHash!,["destination"]=staged,
                    ["alignment_preview"]=aligned.GetProperty("alignment_preview"),["operations"]=new[]{operation}}, editorLifetime.Token);
                if (shutdownCleanupDone || !projects.Contains(project) || project.SaveLocation != originalRoot) return;
                await PublishEditorPathsAsync(project, new() { [destination] = staged, [Path.ChangeExtension(destination, "json")] = Path.ChangeExtension(staged, "json") }, editorLifetime.Token,
                    new() { [destination] = File.GetLastWriteTimeUtc(staged) }, new() { [originalSource!] = originalHash! });
                var scan=project.Settings.ScanPreparation;scan.OriginalScanPath=originalSource!;scan.ScanPath=destination;scan.RotationDegrees="0";scan.Enabled=true;scan.ReviewedLeft=null;scan.ReviewedRight=null;
                project.Settings.Preprocessing.SourcePositionInputLeft=null;project.Settings.Preprocessing.SourcePositionInputRight=null;
                Persist();
                savedDestination = destination;
            }
            else
            {
                if(scanAlignmentLandmarks.Count!=AlignmentLandmarks.Length)return;
                ClearAlignmentPreview();alignmentProjectId=project.Id;
                alignmentSource=alignmentSessionSource;
                if (alignmentSource == null || !File.Exists(alignmentSource)) throw new IOException("The original scan is missing. Reopen alignment to locate it.");
                alignmentWorkspace=Path.Combine(Path.GetTempPath(),"pinna-align-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(alignmentWorkspace);
                workspace = alignmentWorkspace; activeAlignmentWorkspaces.Add(workspace); session = alignmentGeneration;
                var preview=Path.Combine(alignmentWorkspace,"aligned.ply");
                scanAlignmentStatus.Text = "Preparing alignment preview…";
                alignmentLoadingRing.IsActive = true;
                alignmentLoadingRing.Visibility = Visibility.Visible;
                var result=await RunMeshEditorPythonAsync(new(){["action"]="align",["source"]=alignmentSource,["original_source"]=alignmentSource,["output"]=preview,["points"]=scanAlignmentLandmarks.Select(p=>new[]{(double)p.X,p.Y,p.Z}).ToArray()});
                if(session != alignmentGeneration || selectedProject!=project || shutdownCleanupDone)return;
                alignmentSourceHash=result.GetProperty("source_sha256").GetString();
                pendingAlignment=result;
                SelectAlignmentArtifact(new Artifact("Alignment preview — unsaved",preview));
                if (!alignmentLoadingRing.IsActive) UpdateAlignmentInstruction();
            }
        }
        catch(Exception error){AppendLog("Scan alignment: " + error.Message, project.Id); if(selectedProject==project && session==alignmentGeneration)scanAlignmentStatus.Text=error.Message;}
        finally
        {
            if (session == alignmentGeneration && (pendingAlignment == null || ShowingAlignedMesh))
            {
                alignmentLoadingRing.IsActive = false;
                alignmentLoadingRing.Visibility = Visibility.Collapsed;
            }
            alignmentSaving = false;
            alignmentPreviewing = false;
            reservation.Dispose();
            if (workspace != null)
            {
                activeAlignmentWorkspaces.Remove(workspace);
                if (alignmentWorkspace != workspace) DeleteEditorWorkspace(workspace);
            }
            if (savedDestination == null && scanAlignmentMode) UpdateAlignmentSaveEnabled();
        }
        if (savedDestination == null) return;
        if (selectedProject == project && alignmentSessionProject == project.Id && session == alignmentGeneration)
        {
            KeepSavedAlignmentVisible(savedDestination);
            EndScanAlignment();
            SelectWorkflowStep(PreparationPage);
            RememberSelectedArtifact(savedDestination);
            LoadSelectedProject();
            RefreshArtifacts();
            AppendLog("Head alignment saved.", project.Id);
        }
        RefreshPipelineStatus();
    }
}
