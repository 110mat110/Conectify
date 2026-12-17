using Conectify.Database;
using Conectify.Database.Models.Values;
using Conectify.Services.SmartThings;
using Conectify.Services.SmartThings.Components;
using Conectify.Services.SmartThings.Local;
using Conectify.Services.SmartThings.Services;
using Microsoft.EntityFrameworkCore;
using Conectify.Services.Library;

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
builder.Services.UseConectifyWebsocket<SmartThingsConfiguration, DeviceData>();
// The air conditioners themselves: one CoAP-DTLS session each, on the LAN - no Samsung cloud.
builder.Services.AddSingleton<ApplianceManager>();
builder.Services.AddSingleton<IApplianceManager>(services => services.GetRequiredService<ApplianceManager>());
builder.Services.AddHostedService(services => services.GetRequiredService<ApplianceManager>());
builder.Services.AddScoped<SmartThingsService>();
// Pushes their values to Conectify as they change, and re-registers / re-sends everything every minute.
builder.Services.AddHostedService<AirConditionerSync>();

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

// Before the air conditioners: their switches are registered under this service's own device, and
// the websocket is where the server sends the commands for them. The hosted services above (the unit
// sessions and the sync) start with app.Run, after this.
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

app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
