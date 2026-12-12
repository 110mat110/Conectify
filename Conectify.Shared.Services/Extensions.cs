using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Conectify.Shared.Services;
public static class Extensions
{
    /// <summary>Marks a collection that already has the telemetry, see <see cref="AddTelemetry"/>.</summary>
    private sealed class TelemetryRegistered;

    /// <summary>
    /// Adds metrics, tracing and their OTLP exporters. Safe to call more than once (UseConectifyWebsocket calls it
    /// too) - a second call used to register every exporter again, so everything was exported twice.
    /// </summary>
    public static IServiceCollection AddTelemetry(this IServiceCollection service)
    {
        if (service.Any(x => x.ServiceType == typeof(TelemetryRegistered)))
        {
            return service;
        }
        service.AddSingleton<TelemetryRegistered>();

        service.AddOpenTelemetry()
        .WithMetrics(x => x.AddRuntimeInstrumentation().AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "CustomMeters"))
        .WithTracing(x => x.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().SetSampler<AlwaysOnSampler>());

        service.Configure<OpenTelemetryLoggerOptions>(logging => logging.AddOtlpExporter());
        service.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddOtlpExporter());
        service.ConfigureOpenTelemetryTracerProvider(tracer => tracer.AddAspNetCoreInstrumentation().AddSource("CustomTracing").AddOtlpExporter());

        return service;
    }

    public static ILoggingBuilder AddRemoteLogging(this ILoggingBuilder builder)
    {
        return builder.AddOpenTelemetry(x =>
        {
            x.IncludeScopes = true;
            x.IncludeFormattedMessage = true;
        });
    }
}
