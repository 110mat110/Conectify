using Conectify.Services.Automatization.Models;
using Conectify.Services.Automatization.Models.ApiModels;
using Conectify.Services.Automatization.Models.Database;
using Conectify.Services.Automatization.Models.DTO;

namespace Conectify.Services.Automatization.Rules;

public class AndRuleBehaviour(IServiceProvider serviceProvider) : IRuleBehavior
{
    public MinMaxDef Outputs => new(1, 1, 1);

    public IEnumerable<Tuple<InputTypeEnum, MinMaxDef>> Inputs => [
            new(InputTypeEnum.Value, new(2,2,10)),
            new(InputTypeEnum.Trigger, new(0,1,1)),
            new(InputTypeEnum.Parameter, new(0,0,0))
        ];

    public async Task Execute(RuleDTO masterRule, AutomatisationEvent trigger, CancellationToken ct)
    {
        // Only the value inputs take part. The trigger input just says when to evaluate - a trigger
        // carrying 0 (or anything but 1) used to make the result false even with every value true.
        // Read once and awaited - a lazy query with .Result blocked a thread for every input.
        var inputs = new List<AutomatisationEvent?>();
        foreach (var input in masterRule.Inputs.Where(x => x.Type == InputTypeEnum.Value))
        {
            inputs.Add(await input.GetEvent(serviceProvider));
        }

        // Nothing to compare is false, not "all of nothing is true".
        var allTrue = inputs.Count > 0 && inputs.All(x => x is not null && x.NumericValue == 1);
        var outputValue = new AutomatisationEvent()
        {
            Name = "AndRuleResult",
            NumericValue = allTrue ? 1 : 0,
            StringValue = allTrue ? "true" : "false",
            Unit = "",
            TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SourceId = masterRule.Id
        };

        await masterRule.SetAllOutputs(outputValue);

        return;
    }

    public string DisplayName() => "AND";

    public Guid GetId()
    {
        return Guid.Parse("28ff4530-887b-48d1-a4fa-38dc839257a4");
    }

    public async Task InitializationValue(RuleDTO rule, RuleDTO? oldDTO)
    {
        if (await rule.SetAllOutputs(oldDTO))
        {
            return;
        }

        var outputValue = new AutomatisationEvent()
        {
            Name = "AndRuleResult",
            NumericValue = 0,
            StringValue = "false",
            Unit = "",
            TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            SourceId = rule.Id
        };

        await rule.SetAllOutputs(outputValue, false);
        return;
    }


    public Task SetParameters(Rule rule, CancellationToken cancellationToken)
    {
        rule.Name = "AND";
        rule.Description = "AND";
        return Task.CompletedTask;
    }
}
