using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Database.Models;
using Conectify.Shared.Library.Models;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Conectify.Server.Services;

public interface IMetadataService
{
    public Task<IEnumerable<ApiBasicMetadata>> GetAllMetadata(CancellationToken ct = default);

    public Task<bool> AddNewMetadata(ApiBasicMetadata metadata, CancellationToken ct = default);

    public Task<ApiBasicMetadata?> GetMetadataByCode(string code, CancellationToken ct = default);

    public Task<bool> Remove(Guid metadataId, Guid deviceId, CancellationToken ct = default);
    public Task<bool> Remove(Guid id, CancellationToken ct = default);

}

public class MetadataService : IMetadataService
{
    private readonly ConectifyDb database;
    private readonly IMapper mapper;

    public MetadataService(ConectifyDb database, IMapper mapper)
    {
        this.database = database;
        this.mapper = mapper;
    }
    public async Task<bool> AddNewMetadata(ApiBasicMetadata metadata, CancellationToken ct = default)
    {
        if (metadata.Id == Guid.Empty)
        {
            metadata.Id = Guid.NewGuid();
        }

        var dbModel = mapper.Map<Metadata>(metadata);
        await database.Set<Metadata>().AddAsync(dbModel, ct);

        await database.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IEnumerable<ApiBasicMetadata>> GetAllMetadata(CancellationToken ct = default)
    {
        return await database.Set<Metadata>().ProjectTo<ApiBasicMetadata>(mapper).ToListAsync(ct);
    }

    public async Task<ApiBasicMetadata?> GetMetadataByCode(string code, CancellationToken ct = default)
    {
        var metadata = await database.Set<Metadata>().FirstOrDefaultAsync(metadata => metadata.Code.Equals(code, StringComparison.CurrentCultureIgnoreCase), ct);
        return mapper.Map<ApiBasicMetadata>(metadata);
    }

    public async Task<bool> Remove(Guid metadataId, Guid deviceId, CancellationToken ct = default)
    {
        return await RemoveFirst<Device>(x => x.MetadataId == metadataId && x.DeviceId == deviceId, ct)
            || await RemoveFirst<Actuator>(x => x.MetadataId == metadataId && x.DeviceId == deviceId, ct)
            || await RemoveFirst<Sensor>(x => x.MetadataId == metadataId && x.DeviceId == deviceId, ct);
    }

    public async Task<bool> Remove(Guid id, CancellationToken ct = default)
    {
        return await RemoveFirst<Device>(x => x.Id == id, ct)
            || await RemoveFirst<Actuator>(x => x.Id == id, ct)
            || await RemoveFirst<Sensor>(x => x.Id == id, ct);
    }

    private async Task<bool> RemoveFirst<T>(Expression<Func<MetadataConnector<T>, bool>> predicate, CancellationToken ct)
    {
        var metadata = await database.Set<MetadataConnector<T>>().FirstOrDefaultAsync(predicate, ct);
        if (metadata is null)
        {
            return false;
        }

        database.Set<MetadataConnector<T>>().Remove(metadata);
        await database.SaveChangesAsync(ct);
        return true;
    }
}
