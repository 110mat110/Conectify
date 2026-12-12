using System.Collections.Concurrent;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Shared.Library;

namespace Conectify.Service.History.Services;

public interface IDeviceCachingService
{
    Task<IEnumerable<Guid>> GetActiveActuatorsAsync(CancellationToken ct = default);

    IEnumerable<Guid> GetActiveSensors();

    void ObserveSensorFromEvent(Event value);

    Task ResetAsync(CancellationToken ct = default);
}

/// <summary>
/// Written by the websocket events and read by the API at the same time, so both caches are concurrent dictionaries
/// and are replaced as a whole, never emptied and filled again in place.
/// </summary>
public class DeviceCachingService(IConnectorService connectorService, ILogger<DeviceCachingService> logger) : IDeviceCachingService
{
    private ConcurrentDictionary<Guid, DateTime> sensorsCache = new();
    private ConcurrentDictionary<Guid, DateTime> actuatorCache = new();

    public void ObserveSensorFromEvent(Event value)
    {
        Tracing.Trace(() =>
        {
            if (value.Type == Constants.Events.Value || value.Type == Constants.Events.Action)
            {
                sensorsCache[value.SourceId] = DateTime.UtcNow;
            }
        }, value.Id, "Observing sensor from event");
    }

    public IEnumerable<Guid> GetActiveSensors()
    {
        ReloadSensors(Guid.NewGuid());
        return [.. sensorsCache.Keys];
    }

    public async Task<IEnumerable<Guid>> GetActiveActuatorsAsync(CancellationToken ct = default)
    {
        await ReloadActuators(Guid.NewGuid(), ct);
        return [.. actuatorCache.Keys];
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        var tracingId = Guid.NewGuid();
        await Tracing.Trace(async () =>
        {
            ReloadSensors(tracingId);
            await ReloadActuators(tracingId, ct);
        }, tracingId, "Reset device cache");
    }

    private Task ReloadActuators(Guid traceId, CancellationToken ct)
    {
        return Tracing.Trace(async () =>
        {
            try
            {
                var actuators = await connectorService.LoadAllActuators(ct);
                actuatorCache = new ConcurrentDictionary<Guid, DateTime>(actuators.DistinctBy(x => x.Id).Select(x => KeyValuePair.Create(x.Id, DateTime.UtcNow)));
                logger.LogInformation("ReloadActuators: loaded {Count} actuator(s) into cache", actuatorCache.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The server is not reachable - the last known list is better than none.
                logger.LogWarning(ex, "ReloadActuators: could not load actuators, keeping {Count} cached", actuatorCache.Count);
            }
        }, traceId, "Reload Actuators");
    }

    private void ReloadSensors(Guid traceId)
    {
        Tracing.Trace(() =>
        {
            var yesterday = DateTime.UtcNow.AddDays(-1);
            var before = sensorsCache.Count;
            sensorsCache = new ConcurrentDictionary<Guid, DateTime>(sensorsCache.Where(sensor => sensor.Value >= yesterday));
            logger.LogInformation("ReloadSensors: {After} active sensor(s) ({Evicted} evicted)", sensorsCache.Count, before - sensorsCache.Count);
        }, traceId, "Reload Sensors");
    }
}
