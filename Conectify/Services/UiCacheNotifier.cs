namespace Conectify.Server.Services;

using Conectify.Shared.Library.Services;

public interface IUiCacheNotifier
{
    /// <summary>
    /// Tells the UI service that metadata changed, so dashboards and the actuator list show the change on their next
    /// load rather than after its periodic cache refresh. Best effort - a failure never fails the metadata change.
    /// </summary>
    Task MetadataChanged(CancellationToken ct = default);
}

public class UiCacheNotifier(Configuration configuration, IHttpFactory httpProvider, ILogger<UiCacheNotifier> logger) : IUiCacheNotifier
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task MetadataChanged(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(configuration.UiService))
        {
            logger.LogDebug("UiService is not configured, the UI picks up metadata changes on its periodic refresh");
            return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);

            using var client = httpProvider.HttpClient;
            var response = await client.PostAsync(configuration.UiService.TrimEnd('/') + "/api/ui/refresh", null, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("UI service refused the metadata refresh: {status}", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not tell the UI service to refresh metadata: {message}", ex.Message);
        }
    }
}
