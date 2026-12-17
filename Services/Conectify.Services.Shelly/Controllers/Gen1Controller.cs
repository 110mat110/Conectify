using Conectify.Services.Shelly.Services;
using Microsoft.AspNetCore.Mvc;

namespace Conectify.Services.Shelly.Controllers;

[Route("api/gen1")]
[ApiController]
public class Gen1Controller(ShellyGen1Service gen1) : ControllerBase
{
    /// <summary>
    /// For the action URLs of Gen1 devices (Output switched ON / OFF, Button switched ON): polls them at once, so a
    /// change made on the device shows up right away rather than with the next poll, up to a few seconds later.
    /// </summary>
    [HttpGet("changed")]
    public IActionResult Changed()
    {
        gen1.PollAllNow();
        return Ok();
    }
}
