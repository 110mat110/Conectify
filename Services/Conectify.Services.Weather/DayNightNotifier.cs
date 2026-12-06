using Conectify.Services.Library;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models.Websocket;

namespace Conectify.Services.Weather;

/// <summary>
/// Sends 1 at sunrise and 0 at sunset, plus the current state once on start, so that the value is
/// right even when the service was down during a sunrise or sunset.
/// </summary>
public class DayNightNotifier(
    IServicesWebsocketClient websocketClient,
    Configuration configuration,
    TimeProvider timeProvider,
    ILogger<DayNightNotifier> logger) : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);
    private static readonly TimeSpan PolarRecheckInterval = TimeSpan.FromHours(12);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var sentAt = await SendCurrentState(stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var transition = SunCalculator.GetNextTransition(sentAt, configuration.Latitude, configuration.Longitude);
                if (transition is null)
                {
                    logger.LogInformation("No sunrise or sunset in the next two days, checking again in {Interval}", PolarRecheckInterval);
                    await Task.Delay(PolarRecheckInterval, timeProvider, stoppingToken);
                    sentAt = timeProvider.GetUtcNow();
                    continue;
                }

                var isDay = SunCalculator.IsDay(sentAt, configuration.Latitude, configuration.Longitude);
                logger.LogInformation("Next {Event} at {Time:u}", isDay ? "sunset" : "sunrise", transition.Value);

                await DelayUntil(transition.Value, stoppingToken);
                sentAt = await SendCurrentState(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // the service is shutting down
        }
    }

    /// <summary>
    /// Waits in steps of at most an hour: one long timer would drift from the wall clock whenever the
    /// clock is adjusted, and could even fire a moment before the sun actually crosses the horizon.
    /// </summary>
    private async Task DelayUntil(DateTimeOffset time, CancellationToken ct)
    {
        TimeSpan remaining;
        while ((remaining = time - timeProvider.GetUtcNow()) > TimeSpan.Zero)
        {
            await Task.Delay(remaining < MaxDelay ? remaining : MaxDelay, timeProvider, ct);
        }
    }

    /// <summary>
    /// Keeps trying until the server gets the value, otherwise it would stay wrong for half a day.
    /// Returns the time the sent state is valid for.
    /// </summary>
    private async Task<DateTimeOffset> SendCurrentState(CancellationToken ct)
    {
        while (true)
        {
            var now = timeProvider.GetUtcNow();
            var isDay = SunCalculator.IsDay(now, configuration.Latitude, configuration.Longitude);

            var value = new WebsocketEvent()
            {
                Name = "Is day",
                NumericValue = isDay ? 1 : 0,
                StringValue = string.Empty,
                SourceId = configuration.IsDaySensorId,
                TimeCreated = now.ToUnixTimeMilliseconds(),
                Unit = string.Empty,
                Type = Constants.Events.Value,
            };

            if (await websocketClient.SendMessageAsync(value, ct))
            {
                logger.LogInformation("Is day set to {IsDay}", isDay ? 1 : 0);
                return now;
            }

            logger.LogWarning("Could not send is day value, trying again in {Interval}", RetryInterval);
            await Task.Delay(RetryInterval, timeProvider, ct);
        }
    }
}
