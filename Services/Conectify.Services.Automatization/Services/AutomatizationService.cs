using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Shared.Library;
using System.Diagnostics.Metrics;

namespace Conectify.Services.Automatization.Services;

public interface IAutomatizationService
{
    void StartServiceAsync();
}

public class AutomatizationService(IAutomatizationCache automatizationCache,
                             IRuleScheduler ruleScheduler,
                             IServicesWebsocketClient websocketClient,
                             IMeterFactory meterFactory,
                             ILogger<AutomatizationService> logger) : IAutomatizationService
{
    private readonly Histogram<double> allRulesProcessingTime = meterFactory.Create("CustomMeters").CreateHistogram<double>("All_Rules_Processing_Time", "ms");
    // One instrument tagged with the source, not a new instrument for every source id.
    private readonly Histogram<double> ruleProcessingTime = meterFactory.Create("CustomMeters").CreateHistogram<double>("Rule_Processing_Time", "ms");

    public void StartServiceAsync()
    {
        logger.LogInformation("AutomatizationService starting");
        websocketClient.OnIncomingEvent += WebsocketClient_OnIncomingEvent;
        websocketClient.ConnectAsync();

        // Time based rules are driven by the scheduler, which sleeps until the closest occurrence is
        // due instead of re-evaluating every rule on a fixed tick.
        ruleScheduler.Start();

        logger.LogInformation("AutomatizationService started");
    }

    // async void (an event handler): an exception that escaped here would end the whole process.
    private async void WebsocketClient_OnIncomingEvent(Event evnt)
    {
        try
        {
            await ProcessEvent(evnt);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Processing of event {EventId} failed", evnt.Id);
        }
    }

    private async Task ProcessEvent(Event evnt)
    {
        string name = string.Empty;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Tracing.Trace(async () =>
        {
            if (evnt.Type == Constants.Events.Action && evnt.DestinationId is not null)
            {
                name = evnt.DestinationId.Value.ToString();
                var sourceRules = await automatizationCache.GetRulesForSourceAsync(evnt.DestinationId.Value);
                logger.LogInformation("Event {EventId} type=Action destinationId={DestinationId} matched {RuleCount} rule(s)",
                    evnt.Id, evnt.DestinationId.Value, sourceRules.Count());
                foreach (var sourceRule in sourceRules)
                {
                    await sourceRule.InsertEvent(evnt, default, meterFactory);
                }
            }
            else
            {
                name = evnt.SourceId.ToString();
                var sourceRules = await automatizationCache.GetRulesForSourceAsync(evnt.SourceId);
                logger.LogInformation("Event {EventId} type={EventType} sourceId={SourceId} matched {RuleCount} rule(s)",
                    evnt.Id, evnt.Type, evnt.SourceId, sourceRules.Count());
                foreach (var sourceRule in sourceRules)
                {
                    await sourceRule.InsertEvent(evnt, default, meterFactory);
                }
            }
        }, evnt.Id, "Rule processing");

        sw.Stop();
        allRulesProcessingTime.Record(sw.Elapsed.TotalMilliseconds);
        ruleProcessingTime.Record(sw.Elapsed.TotalMilliseconds, new KeyValuePair<string, object?>("source", name));
    }
}
