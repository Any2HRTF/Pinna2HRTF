using System.Text.Json;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    sealed class GeometryWorkerLane
    {
        public readonly SemaphoreSlim Gate = new(1);
        public CLIWorker? Worker;
        public string? EnvironmentKey;

        public void Stop()
        {
            Worker?.Dispose();
            Worker = null;
            EnvironmentKey = null;
        }
    }

    readonly GeometryWorkerLane geometryValueWorker = new(), geometryPreviewWorker = new();

    async Task<JsonElement> RequestGeometryWorkerAsync(string action, object request, CancellationToken token)
    {
        var tools = EffectiveTools();
        var environmentKey = JsonSerializer.Serialize(tools);
        var lane = action == "head-preview" ? geometryPreviewWorker : geometryValueWorker;
        await lane.Gate.WaitAsync(token);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (lane.EnvironmentKey != environmentKey || lane.Worker?.IsRunning != true)
                {
                    lane.Stop();
                    using var snapshot = CaptureTools(tools);
                    lane.Worker = new CLIWorker(CliProcess("-B", "-u", "-m", "HRTFCalculation", "geometry-worker"),
                        Guid.Empty, TimeSpan.FromSeconds(180), keepAliveOnCommandError: true);
                    lane.EnvironmentKey = environmentKey;
                }
                var worker = lane.Worker!;
                try
                {
                    var reply = await worker.RequestAsync(request, editorLifetime.Token);
                    token.ThrowIfCancellationRequested();
                    return reply;
                }
                catch (CLIWorker.CommandFailure) { throw; }
                catch (IOException) when (attempt == 0 && !token.IsCancellationRequested)
                {
                    if (ReferenceEquals(lane.Worker, worker)) lane.Stop();
                }
            }
        }
        finally { lane.Gate.Release(); }
    }
}
