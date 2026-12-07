using System.Diagnostics;
using System.Diagnostics.Metrics;
using Conectify.Shared.Library.Mapping;
using Conectify.Services.Automatization.Database;
using Conectify.Services.Automatization.Models;
using Conectify.Services.Automatization.Models.ApiModels;
using Conectify.Services.Automatization.Models.Database;
using Conectify.Services.Automatization.Models.DTO;
using Conectify.Services.Automatization.Rules;
using Conectify.Services.Library;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Microsoft.EntityFrameworkCore;

namespace Conectify.Services.Automatization.Services;

public class RuleService(IAutomatizationCache automatizationCache, IMapper mapper, AutomatizationDb database, IConnectorService connectorService, IDeviceData configuration, IServiceProvider services, ILogger<RuleService> logger)
{
    public async Task<GetRuleApiModel> AddNewRule(Guid behaviourId, Guid? functionId, CancellationToken cancellationToken)
    {
        logger.LogInformation("AddNewRule: behaviourId={BehaviourId} functionId={FunctionId}", behaviourId, functionId);
        var behaviour = BehaviorFactory.GetRuleBehaviorByTypeId(behaviourId, services) ?? throw new Exception($"Behaviour {behaviourId} does not exist");

        if (functionId is not null && !await database.Functions.AnyAsync(x => x.Id == functionId, cancellationToken))
        {
            throw new ArgumentException("Function does not exist!");
        }

        var inputs = new List<InputPoint>();
        int inputIndex = 0;
        foreach (var input in behaviour.Inputs)
        {
            for (int i = 0; i < input.Item2.Def; i++)
                inputs.Add(new InputPoint()
                {
                    Index = inputIndex++,
                    Type = input.Item1,
                });
        }
        var outputs = new List<OutputPoint>();

        for (int i = 0; i < behaviour.Outputs.Def; i++)
            outputs.Add(new OutputPoint()
            {
                Index = i,
            });

        var rule = new Rule()
        {
            ParametersJson = "{}",
            RuleType = behaviourId,
            X = 0,
            Y = 0,
            FunctionId = functionId,
            InputConnectors = inputs,
            OutputConnectors = outputs
        };

        await AddExtraParamsToModel(rule, cancellationToken);
        _ = await automatizationCache.AddNewRule(rule, cancellationToken);
        logger.LogInformation("AddNewRule: created rule {RuleId} type={RuleType}", rule.Id, behaviourId);

        return mapper.Map<GetRuleApiModel>(rule);
    }

    public async Task<Guid> AddInput(AddInputApiModel apiInput, CancellationToken ct = default)
    {
        var input = mapper.Map<InputPoint>(apiInput);
        var rule = await automatizationCache.GetRuleByIdAsync(input.RuleId, ct) ?? throw new ArgumentException("Rule does not exist!");

        var behavior = BehaviorFactory.GetRuleBehaviorByTypeId(rule.RuleTypeId, services);

        if (!rule.CanAddInput(behavior, input.Type))
        {
            throw new Exception("Cannot add new input");
        }

        input.RuleId = rule.Id;

        await database.InputConnectors.AddAsync(input, ct);
        await database.SaveChangesAsync(ct);

        // The running rule has to know the new pin too, otherwise nothing can be connected to it and the
        // rule does not read it until the next full reload of the cache.
        await automatizationCache.Reload(rule.Id, ct);

        return input.Id;
    }

    public async Task<Guid> AddOutput(AddOutputApiModel apiOutput, CancellationToken ct = default)
    {
        var output = mapper.Map<OutputPoint>(apiOutput);
        var rule = await automatizationCache.GetRuleByIdAsync(output.RuleId, ct) ?? throw new ArgumentException("Rule does not exist!");

        var behavior = BehaviorFactory.GetRuleBehaviorByTypeId(rule.RuleTypeId, services);
        if (!rule.CanAddOutput(behavior))
        {
            throw new Exception("Cannot add new output");
        }

        output.RuleId = rule.Id;

        await database.OutputConnectors.AddAsync(output, ct);
        await database.SaveChangesAsync(ct);

        // Same as for an input: a pin the cache does not know cannot be connected and never fires.
        await automatizationCache.Reload(rule.Id, ct);

        return output.Id;
    }

    public async Task<IEnumerable<GetRuleApiModel>> GetAllRules()
    {
        var result = await database.Set<Rule>().AsNoTracking().Include(i => i.InputConnectors).Include(i => i.OutputConnectors).ProjectTo<GetRuleApiModel>(mapper).ToListAsync();

        return result;
    }

    public async Task<IEnumerable<ConnectionApiModel>> GetAllConnections()
    {
        return await database.Set<RuleConnector>().ProjectTo<ConnectionApiModel>(mapper).ToListAsync();
    }

    public async Task<bool> EditRule(Guid ruleId, EditRuleApiModel apiRule, CancellationToken cancellationToken = default)
    {
        logger.LogInformation("EditRule: ruleId={RuleId}", ruleId);
        var rule = await database.Set<Rule>().FirstOrDefaultAsync(x => x.Id == ruleId, cancellationToken: cancellationToken);
        if (rule is null)
        {
            logger.LogWarning("EditRule: rule {RuleId} not found", ruleId);
            return false;
        }

        rule.ParametersJson = apiRule.Parameters;
        rule.X = apiRule.X;
        rule.Y = apiRule.Y;

        await AddExtraParamsToModel(rule, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);

        await automatizationCache.Reload(ruleId, cancellationToken);

        return true;
    }

    public async Task<bool> SetConnection(Guid sourceId, Guid destinationId, CancellationToken ct = default)
    {
        logger.LogInformation("SetConnection: source={SourceId} destination={DestinationId}", sourceId, destinationId);
        var sourcePoint = await automatizationCache.GetOutputPointById(sourceId);
        var destinationPoint = await automatizationCache.GetInputPointById(destinationId);

        if (sourcePoint is null || destinationPoint is null)
        {
            logger.LogWarning("SetConnection: point not found — source={SourceId} (found={SourceFound}) destination={DestinationId} (found={DestFound})",
                sourceId, sourcePoint is not null, destinationId, destinationPoint is not null);
            return false;
        }

        if (automatizationCache.ConnectionExist(sourceId, destinationId))
        {
            logger.LogInformation("SetConnection: connection already exists, removing instead");
            return await RemoveConnection(sourceId, destinationId,ct);
        }

        var connection = new RuleConnector()
        {
            SourceRuleId = sourceId,
            TargetRuleId = destinationId,
        };

        await database.Set<RuleConnector>().AddAsync(connection, ct);
        await database.SaveChangesAsync(ct);

        await automatizationCache.ReloadConnections();
        return true;
    }

    public async Task<bool> RemoveConnection(Guid sourceId, Guid destinationId, CancellationToken ct = default)
    {
        var rule = await database.Set<RuleConnector>().FirstOrDefaultAsync(x => x.SourceRuleId == sourceId && x.TargetRuleId == destinationId, ct);

        if (rule is not null)
        {
            database.Set<RuleConnector>().Remove(rule);
            await database.SaveChangesAsync(ct);


            await automatizationCache.ReloadConnections();
            return true;
        }
        return false;
    }

    public async Task<bool> AddCustomInput(AddActuatorApiModel actuator, CancellationToken cancellationToken = default)
    {
        var apiSensor = new ApiSensor()
        {
            Id = Guid.NewGuid(),
            Name = actuator.ActuatorName + "-Sensor",
            SourceDeviceId = configuration.Device.Id,
        };
        var apiActuator = new ApiActuator()
        {
            Id = Guid.NewGuid(),
            Name = actuator.ActuatorName,
            SensorId = apiSensor.Id,
            SourceDeviceId = configuration.Device.Id,
        };
        await connectorService.RegisterDevice(configuration.Device, [apiSensor], [apiActuator], cancellationToken);

        var rule = new Rule()
        {
            Id = Guid.NewGuid(),
            Name = apiActuator.Name,
            ParametersJson = "{\"SourceSensorId\" : \"" + apiActuator.Id + "\"}",
            RuleType = new UserInputRuleBehaviour(services).GetId(),
            Description = "Automatically created from UI",
            FunctionId = actuator.FunctionId,
        };

        await automatizationCache.AddNewRule(rule, cancellationToken);

        return true;
    }

    private async Task AddExtraParamsToModel(Rule? rule, CancellationToken cancellationToken)
    {
        if (rule is null) return;

        var behaviour = BehaviorFactory.GetRuleBehaviorByTypeId(rule.RuleType, services);

        if (behaviour is null) return;

        await behaviour.SetParameters(rule, cancellationToken);
    }

    public async Task<bool> Remove(Guid ruleId, CancellationToken ct)
    {
        logger.LogInformation("Remove: ruleId={RuleId}", ruleId);
        var rule = await database.Rules.FirstOrDefaultAsync(x => x.Id == ruleId, ct);

        if (rule is null)
        {
            logger.LogWarning("Remove: rule {RuleId} not found", ruleId);
            return false;
        }

        database.Rules.Remove(rule);
        await database.SaveChangesAsync(ct);
        await automatizationCache.Reload(ruleId, ct);
        logger.LogInformation("Remove: rule {RuleId} deleted", ruleId);

        return true;
    }

    /// <summary>
    /// Sends a value into a rule the way a real event would, so that an automatization can be tried out
    /// from the UI. Everything behind the rule reacts for real - an OUTPUT rule reached by the value
    /// switches its device. Null when the rule does not exist.
    /// </summary>
    public async Task<TestValueResultApiModel?> SendTestValue(Guid ruleId, TestValueApiModel test, CancellationToken ct = default)
    {
        var rule = await automatizationCache.GetRuleByIdAsync(ruleId, ct);

        if (rule is null)
        {
            logger.LogWarning("SendTestValue: rule {RuleId} not found", ruleId);
            return null;
        }

        var evnt = new AutomatisationEvent()
        {
            Id = Guid.NewGuid(),
            Name = "Test value",
            Type = string.IsNullOrWhiteSpace(test.Type) ? Constants.Events.Value : test.Type.Trim(),
            NumericValue = test.NumericValue,
            StringValue = test.StringValue ?? string.Empty,
            Unit = test.Unit ?? string.Empty,
            // A source rule passes the event on unchanged, so it looks as if its sensor had sent it.
            SourceId = rule.SourceSensorId ?? rule.Id,
            TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        logger.LogInformation("SendTestValue: rule {RuleId} mode={Mode} type={Type} numeric={NumericValue} string={StringValue}",
            ruleId, test.Mode, evnt.Type, evnt.NumericValue, evnt.StringValue);

        var before = await SnapshotOutputs();
        string? error = null;

        try
        {
            if (test.Mode == TestValueMode.Output)
            {
                if (!rule.Outputs.Any())
                {
                    error = "The block has no outputs to send the value from.";
                }
                else
                {
                    await rule.SetAllOutputs(evnt, trigger: true);
                }
            }
            else
            {
                await rule.OnTrigger(evnt, default, services.GetService<IMeterFactory>()!);
            }
        }
        catch (Exception ex)
        {
            // The value got as far as it could, what it reached until then is still worth showing.
            logger.LogWarning(ex, "SendTestValue: rule {RuleId} failed", ruleId);
            error = ex.Message;
        }

        var after = await SnapshotOutputs();

        return new TestValueResultApiModel()
        {
            Error = error,
            // An output that took the value holds a new event. A real event arriving meanwhile shows up
            // here as well, there is no telling the two apart.
            Reached = after
                .Where(output => output.Value.Event is not null && (!before.TryGetValue(output.Key, out var old) || !ReferenceEquals(old.Event, output.Value.Event)))
                .Select(output => output.Key)
                .ToList(),
            Values = ToOutputValues(after),
        };
    }

    /// <summary>Last values of all outputs, what a rule reading them would get right now.</summary>
    public async Task<IEnumerable<OutputValueApiModel>> GetOutputValues()
    {
        return ToOutputValues(await SnapshotOutputs());
    }

    private async Task<Dictionary<Guid, (Guid RuleId, AutomatisationEvent? Event)>> SnapshotOutputs()
    {
        var rules = await automatizationCache.GetAllRulesAsync();
        var snapshot = new Dictionary<Guid, (Guid RuleId, AutomatisationEvent? Event)>();

        foreach (var rule in rules)
        {
            foreach (var output in rule.Outputs)
            {
                snapshot[output.Id] = (rule.Id, output.Event);
            }
        }

        return snapshot;
    }

    private static List<OutputValueApiModel> ToOutputValues(Dictionary<Guid, (Guid RuleId, AutomatisationEvent? Event)> snapshot)
    {
        return snapshot
            .Where(output => output.Value.Event is not null)
            .Select(output => new OutputValueApiModel()
            {
                OutputId = output.Key,
                RuleId = output.Value.RuleId,
                Name = output.Value.Event!.Name,
                Type = output.Value.Event.Type,
                NumericValue = output.Value.Event.NumericValue,
                StringValue = output.Value.Event.StringValue,
                Unit = output.Value.Event.Unit,
                TimeCreated = output.Value.Event.TimeCreated,
            })
            .ToList();
    }

    public async Task<GetRuleApiModel?> GetRule(Guid ruleId)
    {
        var result = await database.Set<Rule>().AsNoTracking().Include(i => i.InputConnectors).Include(i => i.OutputConnectors).ProjectTo<GetRuleApiModel>(mapper).FirstOrDefaultAsync(x => x.Id == ruleId);

        return result;
    }
}
