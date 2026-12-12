using System.Timers;
using Conectify.Database.Models.Values;
using Conectify.Server.Caches;
using Conectify.Shared.Library;

namespace Conectify.Server.Services;

public interface IDeviceStatusService
{
    public Task CheckIfAlive();
}

public class DeviceStatusService : IDeviceStatusService, IDisposable
{
    private readonly IServiceScopeFactory serviceScopeFactory;
    private readonly ISubscribersCache subscribersCache;
    private readonly Configuration configuration;
    private readonly ILogger<DeviceStatusService> logger;
    private readonly System.Timers.Timer aTimer;

    public DeviceStatusService(IServiceScopeFactory serviceScopeFactory, ISubscribersCache subscribersCache, Configuration configuration, ILogger<DeviceStatusService> logger)
    {
        this.serviceScopeFactory = serviceScopeFactory;
        this.subscribersCache = subscribersCache;
        this.configuration = configuration;
        this.logger = logger;

        aTimer = new System.Timers.Timer(new TimeSpan(1, 0, 0));
        // Hook up the Elapsed event for the timer. 
        aTimer.Elapsed += OnTimedEvent;
        aTimer.AutoReset = true;
        aTimer.Enabled = true;
    }

    // async void: an exception that escaped here would end the whole process.
    private async void OnTimedEvent(object? sender, ElapsedEventArgs e)
    {
        try
        {
            await CheckIfAlive();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "CheckIfAlive failed");
        }
    }

    public async Task CheckIfAlive()
    {
        var allDevices = subscribersCache.AllSubscribers();
        var targets = allDevices.Where(x => x.DeviceId != Guid.Empty).DistinctBy(x => x.DeviceId).ToList();
        logger.LogInformation("CheckIfAlive: pinging {DeviceCount} connected device(s)", targets.Count);

        foreach (var device in targets)
        {
            var command = new Event()
            {
                Type = Constants.Events.Command,
                DestinationId = device.DeviceId,
                Id = Guid.NewGuid(),
                Name = Constants.Commands.ActivityCheck,
                NumericValue = 0,
                SourceId = configuration.DeviceId,
                TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Unit = string.Empty,
                StringValue = string.Empty
            };

            await using var scope = serviceScopeFactory.CreateAsyncScope();

            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();

            await dataService.ProcessEntity(command, configuration.DeviceId, default);
        }
    }

    public void Dispose()
    {
        aTimer.Stop();
        aTimer.Dispose();
        GC.SuppressFinalize(this);
    }
}
