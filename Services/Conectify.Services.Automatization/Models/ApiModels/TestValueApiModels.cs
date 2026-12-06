using Conectify.Shared.Library;

namespace Conectify.Services.Automatization.Models.ApiModels;

/// <summary>Where a test value sent from the UI enters a rule.</summary>
public enum TestValueMode
{
    /// <summary>The rule runs as if the value arrived on its trigger input, its own logic decides what happens.</summary>
    Run,

    /// <summary>
    /// The outputs of the rule take the value and pass it on, the rule itself does not run. Needed for
    /// rules that ignore what arrives - time rules, set value - and to fake the state of any block.
    /// </summary>
    Output,
}

public class TestValueApiModel
{
    public TestValueMode Mode { get; set; }

    /// <summary>Type of the event, an ON EVENT rule filtering on a type only lets that one through.</summary>
    public string Type { get; set; } = Constants.Events.Value;

    public float? NumericValue { get; set; }

    public string StringValue { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;
}

/// <summary>The last value an output of a rule holds, the one every input connected to it reads.</summary>
public class OutputValueApiModel
{
    public Guid OutputId { get; set; }

    public Guid RuleId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public float? NumericValue { get; set; }

    public string StringValue { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;

    public long TimeCreated { get; set; }
}

public class TestValueResultApiModel
{
    /// <summary>Why the test value got stuck, empty when everything it reached ran through.</summary>
    public string? Error { get; set; }

    /// <summary>Outputs that took a new value while the test ran, the path the value went through.</summary>
    public IEnumerable<Guid> Reached { get; set; } = [];

    /// <summary>Last values of all outputs after the test.</summary>
    public IEnumerable<OutputValueApiModel> Values { get; set; } = [];
}
