using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pinna2HRTF.Windows;

internal sealed class GeneratedOutputManifest
{
    internal enum OutputStage { ScanPreparation = -1, Inference = 0, Preprocessing, Numcalc, Postprocessing }
    internal sealed class ResetResult
    {
        public int Deleted { get; set; }
        public int ProtectedInputs { get; set; }
        public int Modified { get; set; }
        public int NonEmpty { get; set; }
        public int Errors { get; set; }
        public string[] Kept { get; set; } = [];
        public string[] Messages { get; set; } = [];
        public string[] Conflicts { get; set; } = [];
        public string? Recovery { get; set; }
        public string? Failure { get; set; }
        public bool Success => Errors == 0 && Failure == null;
        public string Summary(OutputStage? stage)
        {
            if (Failure != null) return "Could not reset outputs: " + Failure;
            var lines = new List<string> { $"Outputs reset ({(stage == null ? "all" : stage == OutputStage.Numcalc ? "NumCalc onward" : stage + " onward")}): deleted {Deleted}, kept modified {Modified}, kept input files {ProtectedInputs}, kept non-empty folders {NonEmpty}, errors {Errors}." };
            if (Kept.Length > 0) lines.Add("Kept modified files: " + string.Join(", ", Kept.Select(path => Path.GetFileName(path))));
            lines.AddRange(Messages);
            return string.Join(Environment.NewLine, lines);
        }
    }

    readonly string root;
    readonly string rootIdentity;
    readonly JsonElement context;
    readonly Func<object, Task<JsonElement>> send;
    readonly Func<CLIWorker> openWorker;
    readonly object gate = new();
    CLIWorker? session;
    public string Token { get; private set; } = "";
    public string[] Inputs { get; private set; } = [];

    public GeneratedOutputManifest(string root, JsonElement context, Func<object, Task<JsonElement>> send, Func<CLIWorker> openWorker)
    {
        this.root = PathIdentity.Resolve(root);
        rootIdentity = PathIdentity.Read(this.root).Id;
        this.context = context;
        this.send = send;
        this.openWorker = openWorker;
    }

    void CheckRoot()
    {
        if (PathIdentity.Read(root).Id != rootIdentity) throw new IOException("The project folder was replaced.");
    }

    object Request(string action, OutputStage? stage = null)
    {
        var request = JsonObject.Create(context)!;
        request["action"] = action;
        request["root"] = root;
        request["stage"] = stage?.ToString();
        return request;
    }

    public HashSet<OutputStage> Reconcile()
    {
        lock (gate)
        {
            if (session != null || !Directory.Exists(root)) return [];
            CheckRoot();
            var result = send(Request("status")).GetAwaiter().GetResult();
            return result.GetProperty("stages").EnumerateArray()
                .Select(value => Enum.Parse<OutputStage>(value.GetString()!.Replace("-", ""), true)).ToHashSet();
        }
    }

    public void Begin(OutputStage stage)
    {
        lock (gate)
        {
            if (session != null) throw new IOException("Project outputs are busy.");
            CheckRoot();
            var worker = openWorker();
            try
            {
                var reply = worker.RequestAsync(Request("begin", stage), CancellationToken.None).GetAwaiter().GetResult();
                if (!reply.GetProperty("ready").GetBoolean()) throw new IOException("Could not start output tracking.");
                Token = reply.GetProperty("token").GetString()!;
                Inputs = reply.GetProperty("inputs").EnumerateArray().Select(input => input.GetString() ?? "").ToArray();
                session = worker;
            }
            catch { worker.Dispose(); throw; }
        }
    }

    public void Complete()
    {
        lock (gate)
        {
            if (session == null) return;
            try
            {
                var reply = session.RequestAsync(new { action = "complete" }, CancellationToken.None).GetAwaiter().GetResult();
                if (!reply.GetProperty("complete").GetBoolean()) throw new IOException("Could not finish output tracking.");
            }
            finally { ReleaseForRecovery(); }
        }
    }

    public void ReleaseForRecovery()
    {
        lock (gate) { session?.Dispose(); session = null; }
    }

    public ResetResult Reset(OutputStage? stage, string? recovery = null, bool preview = false)
    {
        if (!Directory.Exists(root)) return new();
        CheckRoot();
        var request = (JsonObject)Request(preview ? "preflight" : "reset", stage);
        request["recovery"] = recovery;
        var result = send(request).GetAwaiter().GetResult();
        return new ResetResult {
            Conflicts = result.TryGetProperty("conflicts", out var paths) ? paths.Deserialize<string[]>()! : [],
            Recovery = result.TryGetProperty("recovery", out var token) ? token.GetString() : null,
            Deleted = result.GetProperty("deleted").GetInt32(), Modified = result.GetProperty("modified").GetInt32(),
            ProtectedInputs = result.GetProperty("protectedInputs").GetInt32(), NonEmpty = result.GetProperty("nonEmpty").GetInt32(),
            Errors = result.GetProperty("errors").GetInt32(),
            Kept = result.GetProperty("kept").EnumerateArray().Select(value => value.GetString() ?? "").ToArray(),
            Messages = result.GetProperty("messages").EnumerateArray().Select(value => value.GetString() ?? "").ToArray()
        };
    }
}
