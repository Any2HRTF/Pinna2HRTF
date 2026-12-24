using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Pinna2HRTF.Windows;

internal sealed record UpdatePackage(Uri Url, long Size, string Sha256);

internal sealed class DamagedUpdateException() : Exception("The downloaded file is damaged.");

internal sealed class UpdateDownload(UpdatePackage package, IProgress<long> progress)
{
    const int AttemptsWithoutProgress = 4;
    static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3), StallTimeout = TimeSpan.FromSeconds(30);
    const string FolderPrefix = "Pinna2HRTF-update-";
    static readonly TimeSpan LeftoverAge = TimeSpan.FromDays(1);
    static readonly HttpClient client = CreateClient();
    readonly string folder = Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N"));

    string PartialFile => Path.Combine(folder, "download.partial");
    string Installer => Path.Combine(folder, "Pinna2HRTF-Setup.exe");

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Pinna2HRTF");
        return client;
    }

    public async Task<string> RunAsync(CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        var failures = 0;
        while (true)
        {
            var before = ReceivedBytes();
            try
            {
                await ReceiveAsync(token);
                await VerifyAsync(token);
                File.Move(PartialFile, Installer, true);
                return Installer;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                failures = ReceivedBytes() > before ? 1 : failures + 1;
                if (failures >= AttemptsWithoutProgress) throw new HttpRequestException("The download was interrupted.", error);
                await Task.Delay(RetryDelay, token);
            }
        }
    }

    public void RemoveFiles() => Remove(folder);

    public static void RemoveLeftovers()
    {
        foreach (var leftover in Directory.EnumerateDirectories(Path.GetTempPath(), FolderPrefix + "*"))
            if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(leftover) > LeftoverAge) Remove(leftover);
    }

    static void Remove(string path)
    {
        try { Directory.Delete(path, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    long ReceivedBytes() => File.Exists(PartialFile) ? new FileInfo(PartialFile).Length : 0;

    async Task ReceiveAsync(CancellationToken token)
    {
        var received = ReceivedBytes();
        if (received == package.Size) return;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        stall.CancelAfter(StallTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, package.Url);
        if (received > 0) request.Headers.Range = new RangeHeaderValue(received, null);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) File.Delete(PartialFile);
        response.EnsureSuccessStatusCode();
        var resumes = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == received;
        if (!resumes) received = 0;
        await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
        await using var target = new FileStream(PartialFile, resumes ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
        var buffer = new byte[1 << 17];
        while (true)
        {
            stall.CancelAfter(StallTimeout);
            var count = await source.ReadAsync(buffer, stall.Token);
            if (count == 0) break;
            received += count;
            if (received > package.Size) break;
            await target.WriteAsync(buffer.AsMemory(0, count), token);
            progress.Report(received);
        }
        if (received < package.Size) throw new IOException("The download was interrupted.");
    }

    async Task VerifyAsync(CancellationToken token)
    {
        await using var file = File.OpenRead(PartialFile);
        var intact = file.Length == package.Size &&
            Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase);
        if (intact) return;
        await file.DisposeAsync();
        File.Delete(PartialFile);
        throw new DamagedUpdateException();
    }
}

internal static class UpdateInstaller
{
    const int ShuttingDown = 0x2000;
    const string InstallAfterExit = """
        $ErrorActionPreference = 'SilentlyContinue'
        $app, $setup, $folder, $relaunch, $process = $env:P2H_UPDATE_APP, $env:P2H_UPDATE_SETUP, $env:P2H_UPDATE_FOLDER, $env:P2H_UPDATE_RELAUNCH, $env:P2H_UPDATE_PROCESS
        Get-ChildItem Env:P2H_UPDATE_* | Remove-Item
        Wait-Process -Id $process
        $arguments = '/SP- /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /DIR="' + $folder + '"'
        $installation = Start-Process -FilePath $setup -ArgumentList $arguments -PassThru
        if ($installation) { $installation.WaitForExit() }
        Remove-Item -LiteralPath (Split-Path -Parent $setup) -Recurse -Force
        if ($relaunch -eq 'yes') { Start-Process -FilePath $app -WorkingDirectory $folder }
        """;

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

    public static bool CanInstall => Directory.EnumerateFiles(AppContext.BaseDirectory, "unins*.exe").Any();

    public static void RunAfterExit(string setup, string app, bool relaunch)
    {
        if (GetSystemMetrics(ShuttingDown) != 0) return;
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", InstallAfterExit }) start.ArgumentList.Add(argument);
        start.Environment["P2H_UPDATE_APP"] = app;
        start.Environment["P2H_UPDATE_SETUP"] = setup;
        start.Environment["P2H_UPDATE_FOLDER"] = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(app)!);
        start.Environment["P2H_UPDATE_RELAUNCH"] = relaunch ? "yes" : "no";
        start.Environment["P2H_UPDATE_PROCESS"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Process.Start(start)?.Dispose();
    }
}
