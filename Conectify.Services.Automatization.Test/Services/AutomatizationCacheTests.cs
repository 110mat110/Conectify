using Conectify.Shared.Library.Mapping;
using Conectify.Services.Automatization.Database;
using Conectify.Services.Automatization.Mapper;
using Conectify.Services.Automatization.Models.Database;
using Conectify.Services.Automatization.Rules;
using Conectify.Services.Automatization.Services;
using Conectify.Services.Library;
using Conectify.Shared.Library.Models.Values;
using Conectify.Shared.Maps;
using FakeItEasy;
using Newtonsoft.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Conectify.Services.Automatization.Test.Services;

public class AutomatizationCacheTests
{
    private readonly IMapper mapper;

    public AutomatizationCacheTests()
    {
        mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<EventProfile>();
            cfg.AddProfile<RuleProfile>();
            cfg.AddProfile<ActuatorProfile>();
        }).CreateMapper();
    }

    [Fact]
    public async Task GetRuleByIdAsync_ExistingRule_ReturnsRule()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var ruleId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = ruleId,
                RuleType = new AndRuleBehaviour(default!).GetId(),
                ParametersJson = "{}"
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var result = await cache.GetRuleByIdAsync(ruleId);

        Assert.NotNull(result);
        Assert.Equal(ruleId, result.Id);
    }

    [Fact]
    public async Task GetRuleByIdAsync_NonExistingRule_ReturnsNull()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var result = await cache.GetRuleByIdAsync(Guid.NewGuid());

        Assert.Null(result);
    }

    [Fact]
    public async Task AddNewRule_AddsRuleToDatabase()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var rule = new Rule
        {
            Id = Guid.NewGuid(),
            RuleType = new AndRuleBehaviour(default!).GetId(),
            ParametersJson = "{}"
        };

        var result = await cache.AddNewRule(rule, default);

        Assert.Equal(rule.Id, result);
        using (var context = new AutomatizationDb(contextOptions))
        {
            var dbRule = await context.Rules.FindAsync(rule.Id);
            Assert.NotNull(dbRule);
        }
    }

    [Fact]
    public async Task Reload_RemovesDeletedRule()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var ruleId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = ruleId,
                RuleType = new AndRuleBehaviour(default!).GetId(),
                ParametersJson = "{}"
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var rule = await cache.GetRuleByIdAsync(ruleId);
        Assert.NotNull(rule);

        using (var context = new AutomatizationDb(contextOptions))
        {
            var dbRule = await context.Rules.FindAsync(ruleId);
            context.Rules.Remove(dbRule!);
            await context.SaveChangesAsync();
        }

        await cache.Reload(ruleId, default);
        var deletedRule = await cache.GetRuleByIdAsync(ruleId);
        Assert.Null(deletedRule);
    }


    [Fact]
    public async Task GetRulesByTypeIdAsync_ReturnsMatchingRules()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var ruleTypeId = new AndRuleBehaviour(default!).GetId();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = Guid.NewGuid(),
                RuleType = ruleTypeId,
                ParametersJson = "{}"
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var rules = await cache.GetRulesByTypeIdAsync(ruleTypeId);

        Assert.NotEmpty(rules);
    }

    [Fact]
    public async Task GetOutputPointById_ExistingOutput_ReturnsOutput()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var outputId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = Guid.NewGuid(),
                RuleType = new AndRuleBehaviour(default!).GetId(),
                ParametersJson = "{}",
                OutputConnectors = [new OutputPoint { Id = outputId }]
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var output = await cache.GetOutputPointById(outputId);

        Assert.NotNull(output);
        Assert.Equal(outputId, output.Id);
    }

    [Fact]
    public async Task GetInputPointById_ExistingInput_ReturnsInput()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var inputId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = Guid.NewGuid(),
                RuleType = new AndRuleBehaviour(default!).GetId(),
                ParametersJson = "{}",
                InputConnectors = [new InputPoint { Id = inputId }]
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var input = await cache.GetInputPointById(inputId);

        Assert.NotNull(input);
        Assert.Equal(inputId, input.Id);
    }

    [Fact]
    public async Task ConnectionExist_ExistingConnection_ReturnsTrue()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();

        using (var context = new AutomatizationDb(contextOptions))
        {
            context.Set<RuleConnector>().Add(new RuleConnector
            {
                SourceRuleId = sourceId,
                TargetRuleId = targetId
            });
            context.SaveChanges();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        await cache.LoadAsync();
        var exists = cache.ConnectionExist(sourceId, targetId);

        Assert.True(exists);
    }

    [Fact]
    public void ConnectionExist_NonExistingConnection_ReturnsFalse()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var exists = cache.ConnectionExist(Guid.NewGuid(), Guid.NewGuid());

        Assert.False(exists);
    }

    [Fact]
    public async Task ReloadConnections_LoadsAllConnections()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var sourceId = Guid.NewGuid();
        var targetId = Guid.NewGuid();

        using (var context = new AutomatizationDb(contextOptions))
        {
            context.Set<RuleConnector>().Add(new RuleConnector
            {
                SourceRuleId = sourceId,
                TargetRuleId = targetId
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        await cache.ReloadConnections();

        var exists = cache.ConnectionExist(sourceId, targetId);
        Assert.True(exists);
    }

    [Fact]
    public async Task GetNextInputs_ReturnsConnectedInputs()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var outputId = Guid.NewGuid();
        var inputId = Guid.NewGuid();

        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = Guid.NewGuid(),
                RuleType = new AndRuleBehaviour(default!).GetId(),
                ParametersJson = "{}",
                InputConnectors = [new InputPoint { Id = inputId }],
                OutputConnectors = [new OutputPoint { Id = outputId }]
            });
            context.Set<RuleConnector>().Add(new RuleConnector
            {
                SourceRuleId = outputId,
                TargetRuleId = inputId
            });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        var inputs = await cache.GetNextInputs(outputId);

        Assert.NotEmpty(inputs);
    }

    /// <summary>
    /// The service starts the way Program.cs does it: the cache comes from the container, then it loads.
    /// A function port asks the container for the cache while it is being loaded. When the cache loaded in
    /// its constructor, the container still held its lock for it, so the service never got to listen.
    /// </summary>
    [Fact]
    public async Task Startup_WithAFunctionPort_LoadsWithoutBlockingTheContainer()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        // Like the real server, the last value comes back later, on another thread.
        var connector = A.Fake<IConnectorService>();
        A.CallTo(() => connector.LoadLastValue(A<Guid>._, A<CancellationToken>._))
            .ReturnsLazily(async () =>
            {
                await Task.Delay(20);
                return (ApiEvent?)new ApiEvent { NumericValue = 21 };
            });

        var constructed = 0;
        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        services.AddSingleton(connector);
        // Built a second time only when the container is asked again while it builds the first one.
        services.AddSingleton<IAutomatizationCache>(sp => Interlocked.Increment(ref constructed) == 1
            ? new AutomatizationCache(sp, mapper)
            : throw new InvalidOperationException("The cache was asked for while it was being built"));
        var serviceProvider = services.BuildServiceProvider();

        var sourceId = Guid.NewGuid();
        var portId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            await context.Rules.AddAsync(new Rule
            {
                Id = sourceId,
                RuleType = new InputRuleBehaviour(default!).GetId(),
                ParametersJson = JsonConvert.SerializeObject(new { SourceSensorId = Guid.NewGuid(), Name = "Kitchen", Event = "all" }),
                InputConnectors = [],
                OutputConnectors = [new OutputPoint { Id = Guid.NewGuid() }]
            });
            await context.Rules.AddAsync(new Rule
            {
                Id = portId,
                RuleType = FunctionPortBehaviourIds.Input,
                ParametersJson = "{}",
                InputConnectors = [new InputPoint { Id = Guid.NewGuid(), Type = InputTypeEnum.Value }],
                OutputConnectors = [new OutputPoint { Id = Guid.NewGuid() }]
            });
            await context.SaveChangesAsync();
        }

        var start = Task.Run(async () =>
        {
            var cache = serviceProvider.GetRequiredService<IAutomatizationCache>();
            await cache.LoadAsync();
            return await cache.GetAllRulesAsync();
        });

        var rules = await start.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(new[] { sourceId, portId }.Order(), rules.Select(x => x.Id).Order());
        Assert.Equal(1, constructed);
    }

    [Fact]
    public async Task LoadAsync_ARuleThatCannotBeInitialized_DoesNotHideTheOthers()
    {
        var contextOptions = new DbContextOptionsBuilder<AutomatizationDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(services => new AutomatizationDb(contextOptions));
        var serviceProvider = services.BuildServiceProvider();

        var unknownId = Guid.NewGuid();
        var andId = Guid.NewGuid();
        using (var context = new AutomatizationDb(contextOptions))
        {
            // A behaviour this version does not know, e.g. one removed from the code.
            await context.Rules.AddAsync(new Rule { Id = unknownId, RuleType = Guid.NewGuid(), ParametersJson = "{}" });
            await context.Rules.AddAsync(new Rule { Id = andId, RuleType = new AndRuleBehaviour(default!).GetId(), ParametersJson = "{}" });
            await context.SaveChangesAsync();
        }

        var cache = new AutomatizationCache(serviceProvider, mapper);
        await cache.LoadAsync();
        var rules = await cache.GetAllRulesAsync();

        Assert.Contains(rules, x => x.Id == andId);
        // Still listed, so it can be seen on the board and deleted, it only never runs.
        Assert.Contains(rules, x => x.Id == unknownId && x.RuleBehaviour is null);
    }
}
