using System.Text.Json;

namespace Pinna2HRTF.Windows;

public partial class MainWindow
{
    sealed class ViewerWorkerLane
    {
        public readonly SemaphoreSlim Gate = new(1);
        public CLIWorker? Worker;
        public string? EnvironmentKey;
        public int Requests;

        public void Stop()
        {
            Worker?.Dispose();
            Worker = null;
            EnvironmentKey = null;
        }
    }

    readonly ViewerWorkerLane geometryValueWorker = new(), geometryPreviewWorker = new();

    readonly ViewerWorkerLane hrtfWorker = new(), statusWorker = new();

    async Task<JsonElement> RequestViewerWorkerAsync(ViewerWorkerLane lane, object request, CancellationToken token)
    {
        var tools = EffectiveTools();
        var environmentKey = JsonSerializer.Serialize(tools);
        var hrtf = lane == hrtfWorker;
        var command = lane == statusWorker ? "status-worker" : hrtf ? "hrtf-worker" : "geometry-worker";
        await lane.Gate.WaitAsync(token);
        var requests = ++lane.Requests;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (lane.EnvironmentKey != environmentKey || lane.Worker?.IsRunning != true)
                {
                    lane.Stop();
                    using var snapshot = CaptureTools(tools);
                    lane.Worker = new CLIWorker(CliProcess("-B", "-u", "-m", "HRTFCalculation", command),
                        Guid.Empty, TimeSpan.FromSeconds(180), keepAliveOnCommandError: true, responseLimit: (hrtf ? 128 : 8) * 1024 * 1024);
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
        finally
        {
            lane.Gate.Release();
            if (lane == geometryValueWorker || lane == geometryPreviewWorker)
                _ = StopWorkerLaterAsync(lane, TimeSpan.FromMinutes(2), () => lane.Requests == requests);
        }
    }

    async Task StopWorkerLaterAsync(ViewerWorkerLane lane, TimeSpan delay, Func<bool> unused)
    {
        try
        {
            await Task.Delay(delay, editorLifetime.Token);
            await lane.Gate.WaitAsync(editorLifetime.Token);
            try { if (unused()) await Task.Run(lane.Stop); }
            finally { lane.Gate.Release(); }
        }
        catch (OperationCanceledException) { }
    }
}
