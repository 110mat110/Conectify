using Conectify.Services.Dashboard.Models;
using Conectify.Services.Dashboard.Services;
using Microsoft.AspNetCore.Mvc;

// For more information on enabling Web API for empty projects, visit https://go.microsoft.com/fwlink/?LinkID=397860

namespace Conectify.Services.Dashboard.Controllers;
[Route("api/[controller]")]
[ApiController]
public class DashboardController(DashboardService dashboardService) : ControllerBase
{

    // GET: api/<DashboardController>
    [HttpGet("all/{userId}")]
    public async Task<IEnumerable<DashboardApi>> GetAll(Guid userId)
    {
        return await dashboardService.GetDashboards(userId);
    }

    // GET api/<DashboardController>/5
    [HttpGet("{id}")]
    public async Task<DashboardApi> Get(Guid id)
    {
        return await dashboardService.GetDashboard(id);
    }

    // POST api/<DashboardController>
    [HttpPost]
    public async Task<DashboardApi> Post([FromBody] AddDashboardApi dashboard)
    {
        return await dashboardService.Add(dashboard);
    }

    // PUT api/<DashboardController>/5
    [HttpPut("{id}")]
    public async Task Put(Guid id, [FromBody] EditDashboardApi dashboard)
    {
        await dashboardService.Edit(id, dashboard, default);
    }

    // DELETE api/<DashboardController>/5
    [HttpDelete("{id}")]
    public async Task Delete(Guid id)
    {
        await dashboardService.Remove(id);
    }

    private const long MaxMapSize = 10 * 1024 * 1024;

    // GET api/<DashboardController>/5/Map
    [HttpGet("{id}/Map")]
    public async Task<IActionResult> GetMap(Guid id)
    {
        var map = await dashboardService.GetMap(id);
        if (map == null)
        {
            return NotFound();
        }

        // The URL carries the version (?v=...), so the image itself never changes under one URL.
        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return File(map.Data, map.ContentType);
    }

    // PUT api/<DashboardController>/5/Map
    [HttpPut("{id}/Map")]
    [RequestSizeLimit(MaxMapSize + 64 * 1024)]
    public async Task<ActionResult<long>> PutMap(Guid id, IFormFile file)
    {
        if (file == null || file.Length == 0)
        {
            return BadRequest("No file uploaded");
        }

        if (file.Length > MaxMapSize)
        {
            return BadRequest($"Map image is larger than {MaxMapSize / 1024 / 1024} MB");
        }

        if (string.IsNullOrEmpty(file.ContentType) || !file.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Map must be an image");
        }

        using var stream = new MemoryStream();
        await file.CopyToAsync(stream);
        return await dashboardService.SetMap(id, file.ContentType, stream.ToArray());
    }

    // DELETE api/<DashboardController>/5/Map
    [HttpDelete("{id}/Map")]
    public async Task DeleteMap(Guid id)
    {
        await dashboardService.RemoveMap(id);
    }

    // POST api/<DashboardController>
    [HttpPost("{id}/Device")]
    public async Task<Guid> DevicePost(Guid id, [FromBody] AddDeviceApi device)
    {
        return await dashboardService.AddDevice(id, device, default);
    }

    // PUT api/<DashboardController>/5
    [HttpPut("{id}/Device")]
    public async Task Put(Guid id, [FromBody] EditDeviceApi dashboard)
    {
        await dashboardService.EditDevice(dashboard, default);
    }

    // DELETE api/<DashboardController>/5
    [HttpDelete("{id}/Device/{idDevice}")]
    public async Task Delete(Guid id, Guid idDevice)
    {
        await dashboardService.RemoveDevice(idDevice);
    }
}
