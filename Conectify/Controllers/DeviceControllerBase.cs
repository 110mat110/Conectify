namespace Conectify.Server.Controllers;
using Conectify.Server.Services;
using Conectify.Shared.Library.Interfaces;
using Conectify.Shared.Library.Models;
using Microsoft.AspNetCore.Mvc;

[ApiController, Route("api/[controller]")]
public class DeviceControllerBase<TApi>(ILogger<DeviceControllerBase<TApi>> logger, IUniversalDeviceService<TApi> service) : ControllerBase where TApi : IApiModel
{
    [HttpPost()]
    public async Task<IActionResult> AddNew(TApi apiDevice, CancellationToken ct)
    {
        try
        {
            return new ObjectResult(await service.AddKnownDevice(apiDevice, ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Adding a device failed");
            return this.Problem("Cannot save the device");
        }
    }

    [HttpGet("all")]
    public async Task<IActionResult> GetAll(CancellationToken ct = default)
    {
        try
        {
            return new ObjectResult(await service.GetAllDevices(ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loading all devices failed");
            return this.Problem("Cannot load devices");
        }
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetSpecific(Guid id, CancellationToken ct = default)
    {
        try
        {
            var result = await service.GetSpecificDevice(id, ct);
            return result != null ? new ObjectResult(result) : NotFound();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loading {Id} failed", id);
            return this.Problem("Cannot load the device");
        }
    }

    [HttpPost("metadata")]
    public async Task<IActionResult> AddMetadata(ApiMetadataConnector metadata, [FromServices] IUiCacheNotifier uiCache, CancellationToken ct = default)
    {
        if (await service.AddMetadata(metadata, ct))
        {
            await uiCache.MetadataChanged(ct);
            return Ok();
        }
        return BadRequest();
    }

    [HttpGet("{id}/metadata")]
    public async Task<IActionResult> GetMetadata(Guid id, CancellationToken ct = default)
    {
        try
        {
            var result = await service.GetMetadata(id, ct);
            return result != null ? new ObjectResult(result) : NotFound();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loading metadata of {Id} failed", id);
            return this.Problem("Cannot load metadata");
        }
    }

    [HttpGet("filter")]
    public async Task<IActionResult> Filter([FromBody] ApiFilter filter, CancellationToken ct = default)
    {
        var result = await service.Filter(filter, ct);
        return result != null ? new ObjectResult(result) : NotFound();
    }
}