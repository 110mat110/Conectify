namespace Conectify.Server.Mapper;

using Conectify.Database.Models;
using Conectify.Server.Caches;
using Conectify.Shared.Library.Mapping;

public class SubscriberProfile : IMappingProfile
{
    public void Configure(MapperConfiguration configuration)
    {
        configuration.CreateMap<Device, Subscriber>(x => new Subscriber
        {
            DeviceId = x.Id,
            IsSubedToAll = x.SubscribeToAll,
            Preferences = (x.Preferences ?? new List<Preference>()).ToList(),
        });
    }
}
