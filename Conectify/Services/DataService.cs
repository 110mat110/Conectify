namespace Conectify.Server.Services;

using Conectify.Database;
using Conectify.Shared.Library;
using Conectify.Shared.Services.Data;
using Database.Models.Values;
using System.Diagnostics;
using System.Diagnostics.Metrics;

public interface IDataService
{
    Task InsertJsonModel(string rawJson, Guid deviceId, CancellationToken ct = default);
    Task ProcessEntity(Event mapedEntity, Guid deviceId, CancellationToken ct = default);
}

public class DataService(ILogger<DataService> logger, ConectifyDb database, IPipelineService pipelineService, IDeviceService deviceService, ISensorService sensorService, IMeterFactory meterFactory) : IDataService
{
    private readonly Histogram<double> validateDuration = meterFactory.Create("CustomMeters").CreateHistogram<double>("validate_device", "ms");
    private readonly Histogram<double> saveDuration = meterFactory.Create("CustomMeters").CreateHistogram<double>("saving_new_to_db", "ms");

    public async Task InsertJsonModel(string rawJson, Guid deviceId, CancellationToken ct = default)
    {
        try
        {
            var e = SharedDataService.DeserializeJson(rawJson);

            if (e == null)
            {
                logger.LogError("Could not deserialize incoming event {message}", rawJson);
                return;
            }

            await ProcessEntity(e, deviceId, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not process incoming event from device {DeviceId}", deviceId);
            database.ChangeTracker.Clear();
        }
    }

    public async Task ProcessEntity(Event e, Guid deviceId, CancellationToken ct = default)
    {
        try
        {
            if (await ValidateAndRepairEvent(e, deviceId, ct))
            {
                await Tracing.Trace(async () =>
                {
                    await pipelineService.ResendEventToSubscribers(e);
                    await SaveToDatabase(e, ct);
                }, e.SourceId, "Processing Event");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not process event {EventId} from device {DeviceId}", e.Id, deviceId);
            // An event that failed to save must not stay tracked and fail the next save too.
            database.ChangeTracker.Clear();
        }
    }

    private async Task<bool> ValidateAndRepairEvent(Event? evnt, Guid deviceId, CancellationToken ct = default)
    {
        if (evnt == null)
        {
            return false;
        }

        if (evnt.Id == Guid.Empty)
        {
            evnt.Id = Guid.NewGuid();
        }
        var sw = Stopwatch.StartNew();

        await Tracing.Trace(async () =>
        {
            if (evnt.Type is Constants.Events.Value)
            {
                await sensorService.TryAddUnknownDevice(evnt.SourceId, deviceId, ct);
            }

            if (evnt.Type is Constants.Events.Command)
            {
                await deviceService.TryAddUnknownDevice(evnt.SourceId, evnt.SourceId, ct);
            }
        }, evnt.Id, "Processing and validating Event");

        sw.Stop();
        validateDuration.Record(sw.Elapsed.TotalMilliseconds);

        return true;
    }

    private async Task SaveToDatabase(Event mapedEntity, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        await Tracing.Trace(async () =>
        {
            await database.Events.AddAsync(mapedEntity, ct);
            await database.SaveChangesAsync(ct);
            database.ChangeTracker.Clear();

            logger.LogInformation("Saved to database");
        }, mapedEntity.Id, "Saving event to DB");

        sw.Stop();
        saveDuration.Record(sw.Elapsed.TotalMilliseconds);
    }
}
