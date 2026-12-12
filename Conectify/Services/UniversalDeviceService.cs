namespace Conectify.Server.Services;

using System;
using System.Collections.Generic;
using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Database.Interfaces;
using Conectify.Database.Models;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Services;
using Microsoft.EntityFrameworkCore;

public interface IUniversalDeviceService<TApi>
{
    Task<Guid> AddKnownDevice(TApi apiDevice, CancellationToken ct = default);
    Task<bool> TryAddUnknownDevice(Guid deviceId, Guid parentId = default, CancellationToken ct = default);
    Task<IEnumerable<TApi>> GetAllDevices(CancellationToken ct = default);
    Task<TApi?> GetSpecificDevice(Guid id, CancellationToken ct = default);
    Task<bool> AddMetadata(ApiMetadataConnector apiModel, CancellationToken ct = default);
    Task<IEnumerable<ApiMetadata>> GetMetadata(Guid deviceId, CancellationToken ct = default);
    Task<IEnumerable<TApi>> Filter(ApiFilter filter, CancellationToken ct = default);
}

public abstract class UniversalDeviceService<TDbs, TApi>(ConectifyDb database, IMapper mapper, ILogger<UniversalDeviceService<TDbs, TApi>> logger, IHttpFactory httpProvider, Configuration configuration) : IUniversalDeviceService<TApi> where TDbs : class, IEntity, IDevice
{
    public async Task<Guid> AddKnownDevice(TApi apiDevice, CancellationToken ct = default)
    {
        var device = mapper.Map<TDbs>(apiDevice);
        device.IsKnown = true;
        //await NotifyAboutNewDevice(ct);
        await database.AddOrUpdateAsync(device, ct);
        await database.SaveChangesAsync(ct);
        return device.Id;
    }

    private async Task NotifyAboutNewDevice(CancellationToken ct)
    {
        using var response = await httpProvider.HttpClient.SendAsync(new HttpRequestMessage(HttpMethod.Get, configuration.HistoryService + "/api/device/reset"), ct);
    }

    public abstract Task<bool> TryAddUnknownDevice(Guid deviceId, Guid parentId = default, CancellationToken ct = default);

    public async Task<TApi?> GetSpecificDevice(Guid id, CancellationToken ct = default)
    {
        var dbsModel = await database.Set<TDbs>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);

        if (dbsModel is null)
            return default;

        return mapper.Map<TApi>(dbsModel);
    }

    public virtual async Task<IEnumerable<TApi>> GetAllDevices(CancellationToken ct = default)
    {
        return await database.Set<TDbs>().AsNoTracking().ProjectTo<TApi>(mapper).ToListAsync(ct);
    }

    /// <summary>
    /// Exclusive metadata: the item has at most one, which gets updated. Not exclusive: the item can have
    /// more of them as long as their min-max ranges do not overlap - the one with the given id is updated
    /// (that is how one is edited), otherwise a new one is added.
    /// </summary>
    /// <returns>False when the item or the metadata type does not exist, or the range overlaps another one.</returns>
    public async Task<bool> AddMetadata(ApiMetadataConnector apiModel, CancellationToken ct = default)
    {
        var metadataType = await database.Set<Metadata>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == apiModel.MetadataId, ct);
        if (metadataType is null || await database.Set<TDbs>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == apiModel.DeviceId, ct) is null)
        {
            logger.LogWarning("Not found device or metadata for import");
            return false;
        }

        var incomingMetadata = mapper.Map<MetadataConnector<TDbs>>(apiModel);
        // Only this item's metadata of this type. The id alone used to be enough to match - and to overwrite
        // a metadata of another item that happened to be sent with it.
        var existingMetadataList = await database.Set<MetadataConnector<TDbs>>()
            .Where(x => x.MetadataId == apiModel.MetadataId && x.DeviceId == apiModel.DeviceId)
            .ToListAsync(ct);

        var target = metadataType.Exclusive
            ? existingMetadataList.FirstOrDefault()
            : existingMetadataList.FirstOrDefault(x => apiModel.Id != Guid.Empty && x.Id == apiModel.Id);

        // The one being edited does not count - it used to, so a non-exclusive metadata could not be edited at all.
        if (!metadataType.Exclusive && existingMetadataList.Any(range => range != target && Overlaps(range, incomingMetadata)))
        {
            return false;
        }

        if (target is null)
        {
            // A new one never takes over the id it was sent with when that id is already taken.
            if (incomingMetadata.Id == Guid.Empty || await database.Set<MetadataConnector<TDbs>>().AnyAsync(x => x.Id == incomingMetadata.Id, ct))
            {
                incomingMetadata.Id = Guid.NewGuid();
            }

            await database.AddAsync(incomingMetadata, ct);
        }
        else
        {
            target.NumericValue = incomingMetadata.NumericValue;
            target.Unit = incomingMetadata.Unit;
            target.StringValue = incomingMetadata.StringValue;
            target.MinVal = incomingMetadata.MinVal;
            target.MaxVal = incomingMetadata.MaxVal;
            target.TypeValue = incomingMetadata.TypeValue;
        }

        await database.SaveChangesAsync(ct);

        return true;
    }

    private static bool Overlaps(MetadataConnector<TDbs> range, MetadataConnector<TDbs> other) =>
        (other.MinVal ?? int.MinValue) <= (range.MaxVal ?? int.MaxValue) &&
        (other.MaxVal ?? int.MaxValue) >= (range.MinVal ?? int.MinValue);

    public virtual async Task<IEnumerable<ApiMetadata>> GetMetadata(Guid deviceId, CancellationToken ct = default)
    {
        return await database.Set<MetadataConnector<TDbs>>().Where(x => x.DeviceId == deviceId).AsNoTracking().ProjectTo<ApiMetadata>(mapper).ToListAsync(ct);
    }

    public abstract Task<IEnumerable<TApi>> Filter(ApiFilter filter, CancellationToken ct = default);
}
