namespace Conectify.Server.Caches;

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Microsoft.EntityFrameworkCore;

public interface ISubscribersCache
{
    Subscriber? GetSubscriber(Guid deviceId);

    bool RemoveSubscriber(Guid deviceId);

    IEnumerable<Subscriber> AllSubscribers();

    Task<Subscriber?> UpdateSubscriber(Guid deviceId, CancellationToken ct = default);
}

public class SubscribersCache(IServiceProvider serviceProvider, IMapper mapper) : ISubscribersCache
{
    // Every connection reads and changes this from its own thread.
    private readonly ConcurrentDictionary<Guid, Subscriber> subscribers = new();

    // Created once, on first use. An up-down counter: a plain counter must never go down, exporters drop the -1.
    private UpDownCounter<int>? subscribersCounter;
    private bool subscribersCounterResolved;

    private void CountSubscribers(int change)
    {
        if (!subscribersCounterResolved)
        {
            subscribersCounter = serviceProvider.GetService<IMeterFactory>()?.Create("CustomMeters").CreateUpDownCounter<int>("subs_count");
            subscribersCounterResolved = true;
        }
        subscribersCounter?.Add(change);
    }

    public IEnumerable<Subscriber> AllSubscribers() => subscribers.Values;

    public Subscriber? GetSubscriber(Guid deviceId)
    {
        subscribers.TryGetValue(deviceId, out Subscriber? value);
        return value;
    }

    public bool RemoveSubscriber(Guid deviceId)
    {
        var result = subscribers.TryRemove(deviceId, out _);

        if (result)
        {
            CountSubscribers(-1);
            return true;
        }
        return false;
    }

    public async Task<Subscriber?> UpdateSubscriber(Guid deviceId, CancellationToken ct = default)
    {
        using var scope = serviceProvider.CreateScope();
        await using var db = scope.ServiceProvider.GetRequiredService<ConectifyDb>();

        var device = await db.Devices.AsNoTracking().Include(x => x.Preferences).FirstOrDefaultAsync(x => x.Id == deviceId, ct);

        if (device is not null)
        {
            var sub = mapper.Map<Subscriber>(device);

            if(sub is null)
            {
                return null;
            }

            if (!subscribers.TryAdd(deviceId, sub))
            {
                subscribers[deviceId] = sub;
            }
            else
            {
                CountSubscribers(1);
            }
            return sub;
        }

        return null;
    }
}
