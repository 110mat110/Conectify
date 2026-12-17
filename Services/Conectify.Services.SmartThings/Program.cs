using Conectify.Database;
using Conectify.Database.Models.Values;
using Conectify.Services.SmartThings;
using Conectify.Services.SmartThings.Services;
using Microsoft.EntityFrameworkCore;
using Conectify.Services.Library;
using System.Timers;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Blazor UI: the air conditioners are added and removed here, not in config.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
// The dashboard is shown in the Things page's Panel (Source metadata), which runs on another port -
// another origin. Antiforgery would send X-Frame-Options: SAMEORIGIN and the browser would refuse the frame.
builder.Services.AddAntiforgery(options => options.SuppressXFrameOptionsHeader = true);
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddDbContext<ConectifyDb>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DatabaseString")));
// A typed client: one pooled handler for the process instead of a new connection per request.
builder.Services.AddHttpClient<SmartThingsService>(client => client.BaseAddress = SmartThingsService.ApiAddress);
builder.Services.AddScoped<SmartThingsAuthService>();
builder.Services.UseConectifyWebsocket<SmartThingsConfiguration, DeviceData>();

var app = builder.Build();

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();
var logger = app.Services.GetRequiredService<ILogger<Program>>();

// Before the SmartThings devices: their switches are registered under this service's own device, and
// the websocket is where the server sends the commands for them.
await app.Services.ConnectToConectifyServer();
app.Services.GetRequiredService<IServicesWebsocketClient>().OnIncomingEvent += OnEvent;

// async void (an event handler): an exception that escaped here would end the whole process.
async void OnEvent(Event evnt)
{
    try
    {
        await using var scope = app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<SmartThingsService>();
        await service.HandleActionAsync(evnt, default);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Could not pass event {EventId} to SmartThings", evnt.Id);
    }
}

var timer = new System.Timers.Timer(60 * 1000);
timer.Elapsed += Timer_ElapsedAsync;
timer.AutoReset = true;
timer.Enabled = true;

// async void (a timer handler): an exception that escaped here would end the whole process.
async void Timer_ElapsedAsync(object? sender, ElapsedEventArgs e)
{
    try
    {
        // Disposed every time - otherwise each minute left a DbContext behind.
        await using var scope = app.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<SmartThingsService>();
        await service.RefreshAllCapabilities(default);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Refreshing SmartThings capabilities failed");
    }
}

try
{
    await using var scope = app.Services.CreateAsyncScope();
    var service = scope.ServiceProvider.GetRequiredService<SmartThingsService>();
    await service.RegisterAllDevices(default);
}
catch (Exception ex)
{
    // SmartThings unreachable at start - the devices registered before still get their values.
    logger.LogError(ex, "Registering SmartThings devices failed");
}

Timer_ElapsedAsync(null, null!);
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
