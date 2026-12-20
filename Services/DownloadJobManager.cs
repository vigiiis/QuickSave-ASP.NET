using System.Collections.Concurrent;
using QuickSave.Models;

namespace QuickSave.Services;

/// <summary>
/// Runs downloads in the background and tracks their progress in memory.
/// Register as a singleton. Works on a single server instance.
/// </summary>
public class DownloadJobManager
{
    private const int MaxRunning = 2;    // yt-dlp processes at the same time
    private const int MaxActive = 12;    // running + waiting jobs allowed
    private static readonly TimeSpan JobTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OrphanAge = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, DownloadJob> jobs = new();
    private readonly SemaphoreSlim slots = new(MaxRunning);
    private readonly IMediaService media;
    private readonly ILogger<DownloadJobManager> logger;

    public DownloadJobManager(IMediaService media, ILogger<DownloadJobManager> logger)
    {
        this.media = media;
        this.logger = logger;
    }

    /// <summary>Starts a job, or returns null when the server is too busy.</summary>
    public DownloadJob? TryStart(string url)
    {
        if (jobs.Values.Count(j => j.IsActive) >= MaxActive) return null;

        var job = new DownloadJob();
        jobs[job.Id] = job;
        _ = Task.Run(() => RunAsync(job, url));
        return job;
    }

    public DownloadJob? Get(string id) => jobs.TryGetValue(id, out var job) ? job : null;

    public void Remove(DownloadJob job)
    {
        jobs.TryRemove(job.Id, out _);
        string? path = job.FilePath;
        if (path != null) YtDlpService.TryDelete(Path.GetDirectoryName(path)!);
    }

    /// <summary>Deletes expired jobs and leftover folders. Called every minute.</summary>
    public void Sweep()
    {
        var now = DateTime.UtcNow;

        foreach (var job in jobs.Values)
        {
            if (now - job.CreatedAt > JobTtl)
            {
                job.Cancel();
                Remove(job);
            }
        }

        // Folders left behind by crashes or restarts
        if (Directory.Exists(YtDlpService.TempRoot))
        {
            foreach (var dir in Directory.GetDirectories(YtDlpService.TempRoot))
            {
                if (now - Directory.GetCreationTimeUtc(dir) > OrphanAge)
                    YtDlpService.TryDelete(dir);
            }
        }
    }

    private async Task RunAsync(DownloadJob job, string url)
    {
        try
        {
            await slots.WaitAsync(job.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            job.MarkCancelled();
            return;
        }

        try
        {
            job.SetRunning();

            string? path = await media.DownloadVideoAsync(url, job.Report, job.Cts.Token);

            if (job.Cts.IsCancellationRequested)
            {
                if (path != null) YtDlpService.TryDelete(Path.GetDirectoryName(path)!);
                job.MarkCancelled();
            }
            else if (path == null)
            {
                job.Fail("The download failed, or the video is larger than 200 MB.");
            }
            else
            {
                job.Complete(path);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Download job {JobId} crashed", job.Id);
            job.Fail("Something went wrong while downloading.");
        }
        finally
        {
            slots.Release();
        }
    }
}