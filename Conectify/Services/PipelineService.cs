namespace Conectify.Server.Services;

using System.Diagnostics.Metrics;
using System.Linq;
using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Database.Models;
using Conectify.Database.Models.Values;
using Conectify.Server.Caches;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Websocket;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

public interface IPipelineService
{
    Task ResendEventToSubscribers(Event e);

    Task SetPreference(Guid deviceId, IEnumerable<ApiPreference> apiPreferences, CancellationToken ct = default);

    Task SetSubscribeToAll(Guid deviceId, bool sub, CancellationToken ct = default);

}

public class PipelineService(ConectifyDb conectifyDb, ISubscribersCache subscribersCache, IWebSocketService webSocketService, IMapper mapper, ILogger<PipelineService> logger, IMeterFactory meterFactory) : IPipelineService
{
    private readonly Histogram<double> resendDuration = meterFactory.Create("CustomMeters")
        .CreateHistogram<double>("PipelineService_ResendEventToSubscribers_Duration", "ms", "Duration of ResendEventToSubscribers in milliseconds");

    public async Task SetPreference(Guid deviceId, IEnumerable<ApiPreference> apiPreferences, CancellationToken ct = default)
    {
        var device = await conectifyDb
            .Set<Device>()
            .Include(i => i.Preferences)
            .FirstOrDefaultAsync(x => x.Id == deviceId && x.IsKnown, ct);

        if (device is null) return;

        var preferences = mapper.Map<List<Preference>>(apiPreferences);
        foreach (var preference in preferences)
        {
            preference.SubscriberId = deviceId;
        }

        var filteredPreferences = preferences
            .Where(newPref => !device.Preferences.Any(existingPref =>
                existingPref.SubscibeeId == newPref.SubscibeeId &&
                existingPref.EventType == newPref.EventType))
            .ToList();

        // Adding them puts them into device.Preferences too (EF fixes up the navigation).
        await conectifyDb.AddRangeAsync(filteredPreferences, ct);
        device.SubscribeToAll = device.Preferences.Any(x => x.EventType == Constants.Events.All);
        conectifyDb.Update(device);
        await conectifyDb.SaveChangesAsync(ct);

        await subscribersCache.UpdateSubscriber(deviceId, ct);
    }

    public async Task SetSubscribeToAll(Guid deviceId, bool sub, CancellationToken ct = default)
    {
        var device = await conectifyDb.Set<Device>().FirstOrDefaultAsync(x => x.Id == deviceId && x.IsKnown, cancellationToken: ct);

        if (device is null) return;

        device.SubscribeToAll = sub;

        await conectifyDb.SaveChangesAsync(ct);
        await subscribersCache.UpdateSubscriber(deviceId, ct);
    }

    public IEnumerable<Subscriber> GetAllSubscribers() => subscribersCache.AllSubscribers();

    public async Task ResendEventToSubscribers(Event evnt)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Tracing.Trace(async () =>
        {
            var apiModel = mapper.Map<WebsocketEvent>(evnt);

            if (apiModel is null)
            {
                return;
            }

            IEnumerable<Guid> targetingSubscribers = await GetTargetsForEvent(evnt);

            // All at once, so a subscriber that is slow to take the event does not hold it up for the others.
            await Task.WhenAll(targetingSubscribers.Distinct().Select(subscriber =>
            {
                logger.LogInformation("Sending from pipeline to {subscriber}", subscriber);
                return webSocketService.SendToDeviceAsync(subscriber, apiModel);
            }));
        }, evnt.Id, "Resending to subscribers");
        sw.Stop();
        resendDuration.Record(sw.Elapsed.TotalMilliseconds);
    }

    private async Task<IEnumerable<Guid>> GetTargetsForEvent(Event evnt)
    {
        var allSubs = GetAllSubscribers().ToList();
        var subs = allSubs
            .Where(x => x.IsSubedToAll || x.Preferences.Any(x => x.EventType == Constants.Events.All || (x.EventType == evnt.Type && (x.SubscibeeId is null || x.SubscibeeId == evnt.SourceId))))
            .Select(x => x.DeviceId)
            .ToList();

        logger.LogDebug("GetTargets: eventId={EventId} type={Type} sourceId={SourceId} broadcastSubscribers={Count} totalCachedSubscribers={Total}",
            evnt.Id, evnt.Type, evnt.SourceId, subs.Count, allSubs.Count);

        if (evnt.DestinationId.HasValue)
        {
            var destinationId = evnt.DestinationId.Value;

            // A device addressing itself (the services' ConnectionWatchdog) needs no lookup - a device id never changes
            // owner. An actuator or sensor can: a Shelly taken over by the Shelly service is re-registered under it. The
            // subscribers cache is built when a device connects, so it kept the old owner for as long as that one stayed
            // connected, and the command went to a device that ignored it. The database is what knows the current owner.
            Guid? sourceDeviceId = allSubs.Any(x => x.DeviceId == destinationId)
                ? destinationId
                : await FindSourceDeviceId(destinationId);

            if (sourceDeviceId.HasValue)
            {
                logger.LogInformation("Added destination {DeviceId}", sourceDeviceId.Value);
                subs.Add(sourceDeviceId.Value);
            }
        }

        logger.LogInformation("GetTargets: eventId={EventId} final recipients={Recipients}",
            evnt.Id, string.Join(", ", subs));

        return subs;
    }

    private async Task<Guid?> FindSourceDeviceId(Guid destinationId)
    {
        var actuator = await conectifyDb.Set<Actuator>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == destinationId);
        if (actuator is not null)
        {
            logger.LogDebug("FindSourceDeviceId: {DestinationId} is actuator — sourceDeviceId={SourceDeviceId}", destinationId, actuator.SourceDeviceId);
            return actuator.SourceDeviceId;
        }

        var sensor = await conectifyDb.Set<Sensor>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == destinationId);
        if (sensor is not null)
        {
            logger.LogDebug("FindSourceDeviceId: {DestinationId} is sensor — sourceDeviceId={SourceDeviceId}", destinationId, sensor.SourceDeviceId);
            return sensor.SourceDeviceId;
        }

        var device = await conectifyDb.Set<Device>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == destinationId);
        if (device is not null)
        {
            logger.LogDebug("FindSourceDeviceId: {DestinationId} is device", destinationId);
            return device.Id;
        }

        logger.LogWarning("FindSourceDeviceId: {DestinationId} not found as actuator, sensor, or device", destinationId);
        return null;
    }

}
