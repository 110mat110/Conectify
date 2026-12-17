using Conectify.Database;
using Conectify.Services.Library;
using Conectify.Services.Shelly;
using Conectify.Services.Shelly.Components;
using Conectify.Services.Shelly.Services;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
// The dashboard is shown in the Things page's Panel (Source metadata), which runs on another port -
// another origin. Antiforgery would send X-Frame-Options: SAMEORIGIN and the browser would refuse the frame.
builder.Services.AddAntiforgery(options => options.SuppressXFrameOptionsHeader = true);
builder.Services.AddControllers();
builder.Services.AddDbContext<ConectifyDb>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DatabaseString")));
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddTransient<IShellyService, ShellyService>();
builder.Services.AddSingleton<WebsocketCache>();
builder.Services.AddTransient<ShellyFactory>();
// Gen1 devices have no outbound websocket - they are polled over HTTP.
builder.Services.AddHttpClient<ShellyGen1Client>(client => client.Timeout = ShellyGen1Client.RequestTimeout);
builder.Services.AddSingleton<ShellyGen1Service>();
builder.Services.AddHostedService(services => services.GetRequiredService<ShellyGen1Service>());
builder.Services.UseConectifyWebsocket<Configuration, DeviceData>();
builder.Logging.AddRemoteLogging();

var app = builder.Build();
await app.Services.ConnectToConectifyServer();
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    // Swagger in Development only, the same as in the other services.
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.Services.GetRequiredService<IServicesWebsocketClient>().OnIncomingEvent += OnEvent;
async void OnEvent(Conectify.Database.Models.Values.Event action)
{
    // An exception escaping an async void handler takes the whole process down, with every connected Shelly.
    try
    {
        using var scope = app.Services.CreateScope();
        var shellyService = scope.ServiceProvider.GetRequiredService<IShellyService>();
        await shellyService.SendValueToShelly(action);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Could not send event {id} to shelly", action.Id);
    }
}

app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
app.MapControllers();
app.UseWebSockets();
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
