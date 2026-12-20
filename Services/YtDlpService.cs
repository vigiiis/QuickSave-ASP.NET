using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using QuickSave.Models;

namespace QuickSave.Services;

public class YtDlpService : IMediaService
{
    public static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "quicksave");

    private readonly ILogger<YtDlpService> logger;

    public YtDlpService(ILogger<YtDlpService> logger) => this.logger = logger;

    // ---------- video details ----------

    public async Task<MediaDetails?> GetMediaAsync(string url, CancellationToken ct = default)
    {
        var info = NewProcess("--no-playlist", "-J", "--", url);

        var (exitCode, output, error) = await RunAsync(info, TimeSpan.FromSeconds(30), ct);
        if (exitCode != 0)
        {
            logger.LogWarning("yt-dlp info failed: {Error}", error);
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(output);
            JsonElement root = doc.RootElement;

            return new MediaDetails
            {
                Title = GetString(root, "title") ?? "Untitled",
                Platform = GetString(root, "extractor_key") ?? "",
                ThumbnailUrl = GetString(root, "thumbnail") ?? "",
                OriginalUrl = url
            };
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Could not parse yt-dlp output");
            return null;
        }
    }

    // ---------- download with progress ----------

    public async Task<string?> DownloadVideoAsync(
        string url, Action<DownloadProgress>? onProgress = null, CancellationToken ct = default)
    {
        string dir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string filePath = Path.Combine(dir, "video.mp4");

        // One machine-readable line per progress update, easy to parse.
        const string template =
            "download:QSPROG|%(progress.status)s|%(progress.downloaded_bytes)s|" +
            "%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|" +
            "%(progress._speed_str)s|%(progress._eta_str)s";

        var info = NewProcess(
            "--no-playlist",
            "--newline",
            "--progress-template", template,
            "--max-filesize", "200M",
            "-f", "bv[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/b",
            "--merge-output-format", "mp4",
            "-o", filePath,
            "--", url);

        // A merged download fetches video first, then audio, then merges.
        // Bar layout: video 0-88%, audio 88-96%, merge 96-99%, done 100%.
        int stream = 0;
        long lastBytes = 0;

        void OnLine(string line)
        {
            if (onProgress == null) return;

            if (line.StartsWith("QSPROG|", StringComparison.Ordinal))
            {
                var p = line.Split('|');
                if (p.Length < 7) return;

                long done = ParseLong(p[2]) ?? 0;
                long total = ParseLong(p[3]) ?? ParseLong(p[4]) ?? 0;

                if (done < lastBytes) stream++;   // bytes went down: a new stream started
                lastBytes = done;

                double fraction = total > 0 ? Math.Min(1.0, (double)done / total) : 0;
                double percent = stream == 0 ? fraction * 88 : 88 + fraction * 8;
                string stage = stream == 0 ? "Downloading video" : "Downloading audio";

                onProgress(new DownloadProgress(percent, stage, Clean(p[5]), Clean(p[6])));
            }
            else if (line.StartsWith("[Merger]", StringComparison.Ordinal) ||
                     line.StartsWith("[VideoRemuxer]", StringComparison.Ordinal))
            {
                onProgress(new DownloadProgress(97, "Merging video and audio"));
            }
        }

        var (exitCode, error) = await RunStreamingAsync(info, TimeSpan.FromMinutes(5), OnLine, ct);

        if (exitCode != 0 || !File.Exists(filePath))
        {
            if (!string.IsNullOrWhiteSpace(error))
                logger.LogWarning("yt-dlp download failed: {Error}", error);
            TryDelete(dir);
            return null;
        }

        return filePath; // the caller deletes the parent folder when finished
    }

    // ---------- helpers ----------

    private static ProcessStartInfo NewProcess(params string[] args)
    {
        var info = new ProcessStartInfo("yt-dlp")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("--js-runtimes");
        info.ArgumentList.Add("node");
        foreach (var a in args) info.ArgumentList.Add(a);
        return info;
    }

    /// <summary>Runs a process and collects all output. Used for short calls.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        ProcessStartInfo info, TimeSpan timeout, CancellationToken ct)
    {
        using var process = Process.Start(info)!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            var outTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = process.StandardError.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);
            return (process.ExitCode, await outTask, await errTask);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return (-1, "", "Timed out or cancelled");
        }
    }

    /// <summary>Runs a process and hands each stdout line to a callback as it arrives.</summary>
    private static async Task<(int ExitCode, string Error)> RunStreamingAsync(
        ProcessStartInfo info, TimeSpan timeout, Action<string> onLine, CancellationToken ct)
    {
        using var process = Process.Start(info)!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);

        try
        {
            var errTask = process.StandardError.ReadToEndAsync(cts.Token);

            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(cts.Token)) != null)
                onLine(line);

            await process.WaitForExitAsync(cts.Token);
            return (process.ExitCode, await errTask);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return (-1, "Timed out or cancelled");
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static long? ParseLong(string s) =>
        long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string? Clean(string s)
    {
        s = s.Trim();
        return s.Length == 0 || s.Equals("NA", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase) ? null : s;
    }

    internal static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch { /* best effort */ }
    }
}