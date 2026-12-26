using Igevo.Vernetzt.Core.Interfaces.Services;

namespace Igevo.Vernetzt.Server.Services;

/// <summary>
/// Keeps the social media drafts up to date: creates due drafts and withdraws approvals of changed content.
/// </summary>
public class SocialMediaBackgroundService(IServiceProvider serviceProvider, ILogger<SocialMediaBackgroundService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = serviceProvider.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<ISocialPostService>().SyncAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Error during social media synchronization");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown
        }
    }
}
