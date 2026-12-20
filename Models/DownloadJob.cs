namespace QuickSave.Models;

public enum JobStatus { Queued, Running, Done, Failed, Cancelled }

public record DownloadProgress(double Percent, string Stage, string? Speed = null, string? Eta = null);

public record JobSnapshot(
    JobStatus Status, double Percent, string Stage, string? Speed, string? Eta, string? Error);

/// <summary>One background download. All state changes go through a lock.</summary>
public class DownloadJob
{
    private readonly object gate = new();
    private JobStatus status = JobStatus.Queued;
    private double percent;
    private string stage = "Waiting for a free slot…";
    private string? speed, eta, error, filePath;

    public string Id { get; } = Guid.NewGuid().ToString("N"); // unguessable
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
    public CancellationTokenSource Cts { get; } = new();

    public string? FilePath { get { lock (gate) return filePath; } }

    public bool IsActive
    {
        get { lock (gate) return status is JobStatus.Queued or JobStatus.Running; }
    }

    public JobSnapshot Snapshot()
    {
        lock (gate) return new JobSnapshot(status, percent, stage, speed, eta, error);
    }

    public void SetRunning()
    {
        lock (gate) { status = JobStatus.Running; stage = "Starting…"; }
    }

    public void Report(DownloadProgress p)
    {
        lock (gate)
        {
            if (status != JobStatus.Running) return;
            percent = Math.Max(percent, p.Percent); // never move backwards
            stage = p.Stage;
            speed = p.Speed;
            eta = p.Eta;
        }
    }

    public void Complete(string path)
    {
        lock (gate)
        {
            filePath = path; percent = 100; stage = "Done"; speed = eta = null;
            status = JobStatus.Done;
        }
    }

    public void Fail(string message)
    {
        lock (gate) { error = message; status = JobStatus.Failed; }
    }

    public void MarkCancelled()
    {
        lock (gate) { error = "Download cancelled."; status = JobStatus.Cancelled; }
    }

    public void Cancel()
    {
        try { Cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}