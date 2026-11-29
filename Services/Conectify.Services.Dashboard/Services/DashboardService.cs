using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Database.Models.Dashboard;
using Conectify.Services.Dashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace Conectify.Services.Dashboard.Services;

public class DashboardService(ConectifyDb conectifyDb, IMapper mapper, ILogger<DashboardService> logger)
{
    public async Task<DashboardApi> Add(AddDashboardApi addDashboardApi, CancellationToken cancellationToken = default)
    {
        if (!conectifyDb.Users.Any(x => x.Id == addDashboardApi.UserId))
        {
            logger.LogWarning("Add dashboard: user {UserId} not found", addDashboardApi.UserId);
            throw new ArgumentException("User with id {id} does not exist", addDashboardApi.UserId.ToString());
        }
        var dashboard = mapper.Map<Database.Models.Dashboard.Dashboard>(addDashboardApi);

        var entity = await conectifyDb.AddOrUpdateAsync(dashboard, cancellationToken);
        await conectifyDb.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Add dashboard: created dashboardId={DashboardId} for userId={UserId}", entity.Id, addDashboardApi.UserId);
        return mapper.Map<DashboardApi>(entity);
    }

    public async Task<IEnumerable<DashboardApi>> GetDashboards(Guid userId, CancellationToken cancellationToken = default)
    {
        var dashboardsDbs = await conectifyDb.Dashboards.Where(x => x.UserId == userId).OrderBy(x => x.Position).ToListAsync(cancellationToken);
        var dashboards = mapper.Map<IEnumerable<DashboardApi>>(dashboardsDbs).ToList();

        var dashboardIds = dashboards.Select(x => x.Id).ToList();
        var mapVersions = await conectifyDb.DashboardMaps
            .Where(x => dashboardIds.Contains(x.DashboardId))
            .Select(x => new { x.DashboardId, x.UploadedAt })
            .ToDictionaryAsync(x => x.DashboardId, x => x.UploadedAt, cancellationToken);

        foreach (var dashboard in dashboards)
        {
            var devices = await conectifyDb.DashboardsDevice.Where(x => x.DashBoardId == dashboard.Id).ProjectTo<DashboardDeviceApi>(mapper).ToListAsync(cancellationToken);
            dashboard.DashboardDevices = devices;
            dashboard.MapVersion = mapVersions.TryGetValue(dashboard.Id, out var version) ? version : null;
        }

        return dashboards;
    }

    public async Task<DashboardApi> GetDashboard(Guid dashboardId, CancellationToken cancellationToken = default)
    {
        var dbModel = await conectifyDb.Dashboards.FirstOrDefaultAsync(x => x.Id == dashboardId, cancellationToken) ?? throw new ArgumentException("Selected dashboard does not exist");
        var dashboard = mapper.Map<DashboardApi>(dbModel);

        var devices = await conectifyDb.DashboardsDevice.Where(x => x.DashBoardId == dashboardId).ProjectTo<DashboardDeviceApi>(mapper).ToListAsync(cancellationToken);
        dashboard.DashboardDevices = devices;
        dashboard.MapVersion = await conectifyDb.DashboardMaps
            .Where(x => x.DashboardId == dashboardId)
            .Select(x => (long?)x.UploadedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return dashboard;
    }

    public async Task Remove(Guid id, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Remove dashboard: dashboardId={DashboardId}", id);
        var devices = await conectifyDb.DashboardsDevice.Where(x => x.DashBoardId == id).ToListAsync(cancellationToken);
        conectifyDb.RemoveRange(devices);

        // The map row goes with the dashboard through the cascading FK.
        var dashboard = await conectifyDb.Dashboards.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (dashboard != null)
        {
            conectifyDb.Remove(dashboard);
        }

        await conectifyDb.SaveChangesAsync(cancellationToken);
    }

    public async Task Edit(Guid id, EditDashboardApi editDashboardApi, CancellationToken cancellationToken = default)
    {
        var dashboard = await conectifyDb.Dashboards.FirstOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new ArgumentException("Selected dashboard does not exist");

        dashboard.Background = editDashboardApi.Background;
        dashboard.Name = editDashboardApi.Name;
        dashboard.Type = editDashboardApi.Type;
        conectifyDb.Update(dashboard);
        await conectifyDb.SaveChangesAsync(cancellationToken);
    }

    public async Task<long> SetMap(Guid dashboardId, string contentType, byte[] data, CancellationToken cancellationToken = default)
    {
        if (!await conectifyDb.Dashboards.AnyAsync(x => x.Id == dashboardId, cancellationToken))
        {
            throw new ArgumentException("Selected dashboard does not exist");
        }

        var map = await conectifyDb.DashboardMaps.FirstOrDefaultAsync(x => x.DashboardId == dashboardId, cancellationToken);
        if (map == null)
        {
            map = new DashboardMap { Id = Guid.NewGuid(), DashboardId = dashboardId };
            await conectifyDb.DashboardMaps.AddAsync(map, cancellationToken);
        }

        map.ContentType = contentType;
        map.Data = data;
        map.UploadedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        await conectifyDb.SaveChangesAsync(cancellationToken);
        logger.LogInformation("SetMap: dashboardId={DashboardId} contentType={ContentType} size={Size}B", dashboardId, contentType, data.Length);
        return map.UploadedAt;
    }

    public async Task<DashboardMap?> GetMap(Guid dashboardId, CancellationToken cancellationToken = default)
    {
        return await conectifyDb.DashboardMaps.AsNoTracking().FirstOrDefaultAsync(x => x.DashboardId == dashboardId, cancellationToken);
    }

    public async Task RemoveMap(Guid dashboardId, CancellationToken cancellationToken = default)
    {
        var map = await conectifyDb.DashboardMaps.FirstOrDefaultAsync(x => x.DashboardId == dashboardId, cancellationToken);
        if (map == null)
        {
            return;
        }

        conectifyDb.DashboardMaps.Remove(map);
        await conectifyDb.SaveChangesAsync(cancellationToken);
        logger.LogInformation("RemoveMap: dashboardId={DashboardId}", dashboardId);
    }

    public async Task<Guid> AddDevice(Guid dashboardId, AddDeviceApi deviceApi, CancellationToken cancellationToken = default)
    {
        var device = mapper.Map<DashboardDevice>(deviceApi);
        device.DashBoardId = dashboardId;

        await conectifyDb.DashboardsDevice.AddAsync(device, cancellationToken);
        await conectifyDb.SaveChangesAsync(cancellationToken);

        logger.LogInformation("AddDevice: deviceId={DeviceId} sourceType={SourceType} added to dashboardId={DashboardId}", device.Id, deviceApi.SourceType, dashboardId);
        return device.Id;
    }

    public async Task EditDevice(EditDeviceApi deviceApi, CancellationToken cancellationToken = default)
    {
        var device = await conectifyDb.DashboardsDevice.FirstOrDefaultAsync(x => x.Id == deviceApi.Id, cancellationToken) ?? throw new ArgumentException("Device with id {id} does not exist", deviceApi.Id.ToString());

        device.PosX = deviceApi.PosX;
        device.PosY = deviceApi.PosY;

        await conectifyDb.SaveChangesAsync(cancellationToken);
    }

    public async Task RemoveDevice(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var device = await conectifyDb.DashboardsDevice.FirstOrDefaultAsync(x => x.Id == deviceId, cancellationToken) ?? throw new ArgumentException("Device with id {id} does not exist", deviceId.ToString());

        conectifyDb.DashboardsDevice.Remove(device);

        await conectifyDb.SaveChangesAsync(cancellationToken);
        logger.LogInformation("RemoveDevice: deviceId={DeviceId} removed from dashboardId={DashboardId}", deviceId, device.DashBoardId);
    }
}
