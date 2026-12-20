namespace QuickSave.Services;

public class JobCleanupService : BackgroundService
{
    private readonly DownloadJobManager jobs;

    public JobCleanupService(DownloadJobManager jobs) => this.jobs = jobs;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                jobs.Sweep();
        }
        catch (OperationCanceledException) { /* app is shutting down */ }
    }
}
