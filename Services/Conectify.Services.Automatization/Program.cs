using Conectify.Shared.Library.Mapping;
using Conectify.Services.Automatization;
using Conectify.Services.Automatization.Database;
using Conectify.Services.Automatization.Mapper;
using Conectify.Services.Automatization.Services;
using Conectify.Services.Library;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddDbContext<AutomatizationDb>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DatabaseString")));
builder.Services.AddMapping(typeof(RuleProfile).Assembly);
builder.Logging.AddRemoteLogging();
builder.Services.UseConectifyWebsocket<AutomatizationConfiguration, DeviceData>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IAutomatizationCache, AutomatizationCache>();
builder.Services.AddSingleton<IRuleScheduler, RuleScheduler>();
builder.Services.AddSingleton<IAutomatizationService, AutomatizationService>();
builder.Services.AddTransient<RuleService>();
builder.Services.AddTransient<FunctionService>();

var app = builder.Build();
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
await app.Services.ConnectToConectifyServer();
try
{
    // Before any event is processed. When this fails the cache tries again on its first use.
    await app.Services.GetRequiredService<IAutomatizationCache>().LoadAsync();
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "Automatization rules could not be loaded at startup");
}

try
{
    var automatizationService = app.Services.GetRequiredService<IAutomatizationService>();
    automatizationService.StartServiceAsync();
}
catch (Exception ex)
{
    Console.WriteLine(ex.Message);
}
// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseAuthorization();

app.MapControllers();
app.Run();
