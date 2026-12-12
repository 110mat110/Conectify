using Conectify.Database;
using Conectify.Services.UI.Services;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;

// No websocket, on purpose: the service answers what the cubes look like when a page opens (the latest
// values from History, names and metadata from the database). From then on the browser gets the values
// over its own websocket to the server.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks();
builder.Services.AddTelemetry();
builder.Logging.AddRemoteLogging();

builder.Services.AddDbContext<ConectifyDb>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DatabaseString")));

builder.Services.AddHttpClient();
builder.Services.AddSingleton<IDeviceMetadataCachingService, DeviceMetadataCachingService>();
builder.Services.AddTransient<IHistoryHttpClient, HistoryHttpClient>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthorization();
app.UseHealthChecks("/health");
app.MapControllers();
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
