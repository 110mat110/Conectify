using Conectify.Services.Automatization.Models;
using Conectify.Services.Automatization.Models.ApiModels;
using Conectify.Services.Automatization.Models.Database;
using Conectify.Services.Automatization.Models.DTO;
using Conectify.Services.Library;
using Newtonsoft.Json;
using System.Globalization;

namespace Conectify.Services.Automatization.Rules;

public class CallLinkRuleBehavior(IServiceProvider serviceProvider) : IRuleBehavior
{
    // Shared - a new HttpClient per call (never disposed) used up sockets.
    private static readonly HttpClient Client = new();

    public MinMaxDef Outputs => new(0, 0, 0);

    public IEnumerable<Tuple<InputTypeEnum, MinMaxDef>> Inputs => [
            new(InputTypeEnum.Value, new(1,1,1)),
            new(InputTypeEnum.Trigger, new(0,1,1)),
            new(InputTypeEnum.Parameter, new(0,0,0))
        ];
    public string DisplayName() => "Call HTTP";

    public async Task Execute(RuleDTO masterRule, AutomatisationEvent triggerValue, CancellationToken ct = default)
    {
        var options = JsonConvert.DeserializeObject<CallLinkRuleOptions>(masterRule.ParametersJson);
        var address = options?.Http ?? throw new Exception("Invalid URL");
        var valueInput = masterRule.Inputs.FirstOrDefault(x => x.Type == InputTypeEnum.Value);
        var valueEvent = valueInput is null ? null : await valueInput.GetEvent(serviceProvider);
        // Invariant culture: "1.5" in a URL, never "1,5".
        address = address.Replace("{numericValue}", valueEvent?.NumericValue?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        address = address.Replace("{stringValue}", valueEvent?.StringValue ?? string.Empty);

        using var response = await Client.GetAsync(address, ct);
    }

    public Guid GetId() => Guid.Parse("dbb05c98-9112-460f-be89-7fe399cb5a58");

    public Task InitializationValue(RuleDTO rule, RuleDTO? oldDTO)
    {
        return Task.CompletedTask;
    }

    public Task SetParameters(Rule rule, CancellationToken cancellationToken)
    {
        var options = JsonConvert.DeserializeObject<CallLinkRuleOptions>(rule.ParametersJson);

        rule.Name = $"Call {options?.Http}";
        rule.Description = $"Will call {options?.Http}";

        return Task.CompletedTask;
    }

    internal class CallLinkRuleOptions
    {
        public string Http { get; set; } = string.Empty;
    }
}
