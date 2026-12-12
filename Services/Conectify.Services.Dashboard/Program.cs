using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Services.Dashboard.Mapper;
using Conectify.Services.Dashboard.Services;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
// No websocket and no device on the server, on purpose: the service only stores how the dashboards are
// laid out. The values shown on them reach the browser over its own websocket to the server.
builder.Services.AddTransient<DashboardService>();
builder.Services.AddTelemetry();
builder.Services.AddHealthChecks();
builder.Logging.AddRemoteLogging();
builder.Services.AddDbContext<ConectifyDb>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DatabaseString")));
builder.Services.AddMapping(typeof(DashboardProfile).Assembly);
var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();
// The Docker HEALTHCHECK asks for /health; registered health checks alone do not answer it.
app.MapHealthChecks("/health");
app.MapControllers();
app.UseCors(options => options.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
app.Run();
