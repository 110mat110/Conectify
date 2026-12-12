namespace Conectify.Server.Controllers;

using Conectify.Server.Services;
using Conectify.Shared.Library.Models;
using Microsoft.AspNetCore.Mvc;

[Route("api/[controller]")]
[ApiController]
public class ActuatorsController(IActuatorService service, ILogger<ActuatorsController> logger) : DeviceControllerBase<ApiActuator>(logger, service)
{
    /// <summary>All actuators of one device.</summary>
    [HttpGet("by-device/{id}")]
    public async Task<IActionResult> GetAllDevices(Guid id, CancellationToken ct = default)
    {
        try
        {
            return new ObjectResult(await service.GetAllActuatorsPerDevice(id, ct));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Loading actuators of device {DeviceId} failed", id);
            return this.Problem("Cannot load actuators of the device");
        }
    }
}
