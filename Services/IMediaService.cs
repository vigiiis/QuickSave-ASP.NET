using QuickSave.Models;

namespace QuickSave.Services;

public interface IMediaService
{
    Task<MediaDetails?> GetMediaAsync(string url, CancellationToken ct = default);

    Task<string?> DownloadVideoAsync(
        string url,
        Action<DownloadProgress>? onProgress = null,
        CancellationToken ct = default);
}