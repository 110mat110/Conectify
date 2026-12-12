using Conectify.Services.Library;
using Conectify.Services.MQTTTasker;
using Conectify.Services.MQTTTasker.Services;
using Conectify.Shared.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Logging.AddRemoteLogging();
builder.Services.UseConectifyWebsocket<Configuration, DeviceData>();
// A hosted service: started and stopped with the app, reconnects to the broker on its own.
builder.Services.AddHostedService<MqttService>();
builder.Services.AddTransient<IValueService, ValueService>();
builder.Services.AddSwaggerGen();

var app = builder.Build();

await app.Services.ConnectToConectifyServer();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthorization();

app.MapControllers();

app.Run();
