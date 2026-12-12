using Conectify.Service.History.Services;
using Microsoft.AspNetCore.Mvc;

namespace Conectify.Service.History.Controllers;

[Route("api/[controller]")]
[ApiController]
public class DeviceController(IDeviceCachingService deviceCachingService) : ControllerBase
{
    [HttpGet("sensors")]
    public IEnumerable<Guid> ActiveSensors()
    {
        return deviceCachingService.GetActiveSensors();
    }

    [HttpGet("actuators")]
    public Task<IEnumerable<Guid>> ActiveActuators(CancellationToken ct)
    {
        return deviceCachingService.GetActiveActuatorsAsync(ct);
    }

    [HttpGet("reset")]
    public async Task<IActionResult> Reset(CancellationToken ct)
    {
        await deviceCachingService.ResetAsync(ct);
        return Ok();
    }
}
