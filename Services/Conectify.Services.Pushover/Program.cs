using Conectify.Services.Library;
using Conectify.Services.Pushover;
using Conectify.Shared.Library;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.UseConectifyWebsocket<Configuration, DeviceData>();

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
await app.Services.ConnectToConectifyServer();
var ws = app.Services.GetRequiredService<IServicesWebsocketClient>();
var config = app.Services.GetRequiredService<Configuration>();
var logger = app.Services.GetRequiredService<ILogger<Program>>();
// One client for the process - a new HttpClient per message exhausts sockets.
var pushoverClient = new HttpClient();
// An async lambda on an event is async void: an exception that escaped it (Pushover unreachable) would end the process.
ws.OnIncomingEvent += async (ws_Event) =>
{
    if (config.SensorId != ws_Event.DestinationId)
    {
        return;
    }

    try
    {
        await Tracing.Trace(async () =>
        {
            var parameters = new Dictionary<string, string>
            {
                ["token"] = config.Token,
                ["user"] = config.ClientKey,
                ["message"] = ws_Event.StringValue,
            };
            using var response = await pushoverClient.PostAsync("https://api.pushover.net/1/messages.json", new FormUrlEncodedContent(parameters));
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Pushover refused message {EventId}: {StatusCode}", ws_Event.Id, response.StatusCode);
            }
        }, ws_Event.Id, "Sending to pushover");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Could not send message {EventId} to Pushover", ws_Event.Id);
    }
};

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();
app.Run();
