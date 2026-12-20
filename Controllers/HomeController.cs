using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using QuickSave.Models;
using QuickSave.Services;
using QuickSave.Utilities;

namespace QuickSave.Controllers;

public class HomeController : Controller
{
    private readonly IMediaService mediaService;
    private readonly DownloadJobManager jobs;

    public HomeController(IMediaService mediaService, DownloadJobManager jobs)
    {
        this.mediaService = mediaService;
        this.jobs = jobs;
    }

    [HttpGet]
    public IActionResult Index() => View();

    [HttpGet]
    public IActionResult Privacy() => View();

    [HttpGet]
    // Step 1: read the video title and thumbnail
    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("downloads")]
    public async Task<IActionResult> Download(string? url, CancellationToken ct)
    {
        if (!UrlValidator.IsValid(url))
        {
            ViewData["Error"] = "Please paste a valid YouTube or Instagram link (https).";
            return View("Index");
        }

        MediaDetails? media = await mediaService.GetMediaAsync(url!, ct);
        if (media == null)
        {
            ViewData["Error"] = "Couldn't read that video. It may be private, removed or unsupported.";
            return View("Index");
        }

        return View("Preview", media);
    }

    // Step 2 (with JavaScript): start a background download and return its id
    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("downloads")]
    public IActionResult StartDownload(string? url)
    {
        if (!UrlValidator.IsValid(url))
            return BadRequest(new { error = "Invalid or unsupported link." });

        DownloadJob? job = jobs.TryStart(url!);
        if (job == null)
            return StatusCode(503, new { error = "The server is busy. Try again in a minute." });

        return Json(new { id = job.Id });
    }

    // Polled by the page every ~700 ms
    [HttpGet]
    public IActionResult Progress(string? id)
    {
        DownloadJob? job = id == null ? null : jobs.Get(id);
        if (job == null)
            return NotFound(new { error = "This download has expired." });

        JobSnapshot s = job.Snapshot();
        Response.Headers.CacheControl = "no-store";

        return Json(new
        {
            status = s.Status.ToString().ToLowerInvariant(),
            percent = Math.Round(s.Percent, 1),
            stage = s.Stage,
            speed = s.Speed,
            eta = s.Eta,
            error = s.Error
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Cancel(string? id)
    {
        jobs.Get(id ?? "")?.Cancel();
        return Ok();
    }

    // Sends the finished file. Single use: the file is deleted afterwards.
    [HttpGet]
    public IActionResult GetFile(string? id)
    {
        DownloadJob? job = id == null ? null : jobs.Get(id);
        string? path = job?.FilePath;

        if (job == null || job.Snapshot().Status != JobStatus.Done ||
            path == null || !System.IO.File.Exists(path))
        {
            ViewData["Error"] = "That download has expired. Paste the link again to start over.";
            return View("Index");
        }

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                    FileShare.Read, 4096, useAsync: true);

        Response.OnCompleted(() =>
        {
            jobs.Remove(job);
            return Task.CompletedTask;
        });

        return File(stream, "video/mp4", "QuickSave.mp4");
    }

    // Step 2 (without JavaScript): old all-in-one download, no progress bar
    [HttpPost, ValidateAntiForgeryToken, EnableRateLimiting("downloads")]
    public async Task<IActionResult> SaveVideo(string? url, CancellationToken ct)
    {
        if (!UrlValidator.IsValid(url))
        {
            ViewData["Error"] = "Invalid or unsupported link.";
            return View("Index");
        }

        string? filePath = await mediaService.DownloadVideoAsync(url!, null, ct);
        if (filePath == null)
        {
            ViewData["Error"] = "Download failed or the video is too large (200 MB max).";
            return View("Index");
        }

        string dir = Path.GetDirectoryName(filePath)!;
        Response.OnCompleted(() =>
        {
            YtDlpService.TryDelete(dir);
            return Task.CompletedTask;
        });

        var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                                    FileShare.Read, 4096, useAsync: true);
        return File(stream, "video/mp4", "QuickSave.mp4");
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}