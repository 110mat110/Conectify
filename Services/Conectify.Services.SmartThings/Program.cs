using Conectify.Database;
using Conectify.Database.Models.Values;
using Conectify.Services.SmartThings;
using Conectify.Services.SmartThings.Components;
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
// Points at the local bridge sidecar, not the Samsung cloud.
var bridgeAddress = builder.Configuration["BridgeAddress"] ?? "http://smartthings-bridge:8080";
builder.Services.AddHttpClient<SmartThingsService>(client => client.BaseAddress = new Uri(bridgeAddress.TrimEnd('/') + "/"));
builder.Services.UseConectifyWebsocket<SmartThingsConfiguration, DeviceData>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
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
    // Disposed every time - otherwise each minute left a DbContext behind.
    await using var scope = app.Services.CreateAsyncScope();
    var service = scope.ServiceProvider.GetRequiredService<SmartThingsService>();

    // Register first so an air conditioner added from the UI since the last tick gets its
    // Conectify sensors/actuators; registration is idempotent. A failure here (bridge not up
    // yet, a unit still handshaking) must not stop the value refresh for the units that are up.
    try
    {
        await service.RegisterAllDevices(default);
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Registering SmartThings devices failed");
    }

    try
    {
        await service.RefreshAllCapabilities(default);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Refreshing SmartThings capabilities failed");
    }
}

// Runs registration + refresh straight away, then every minute on the timer above.
Timer_ElapsedAsync(null, null!);
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
