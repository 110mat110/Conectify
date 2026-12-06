using System.Diagnostics;
using Conectify.Shared.Library.Mapping;
using Conectify.Services.Automatization.Database;
using Conectify.Services.Automatization.Models.Database;
using Conectify.Services.Automatization.Models.DTO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Conectify.Services.Automatization.Services;

public interface IAutomatizationCache
{
    /// <summary>
    /// Raised whenever the set of cached rules or their parameters changed, so that consumers such as
    /// <see cref="IRuleScheduler"/> can re-read the cache instead of polling it.
    /// </summary>
    event Action? RulesChanged;

    Task<Guid> AddNewRule(Rule rule, CancellationToken cancellationToken);
    Task<RuleDTO?> GetRuleByIdAsync(Guid id, CancellationToken ct = default);
    Task<IEnumerable<RuleDTO>> GetRulesByTypeIdAsync(Guid ruleTypeId);
    Task<IEnumerable<RuleDTO>> GetRulesForSourceAsync(Guid sourceId, CancellationToken ct = default);
    Task Reload(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Loads every rule and connection. Called once at startup, before the service starts processing
    /// events, afterwards the cache reloads itself every 10 minutes.
    /// </summary>
    Task LoadAsync();

    Task<IEnumerable<RuleDTO>> GetAllRulesAsync();
    Task<OutputPointDTO?> GetOutputPointById(Guid sourceId);
    Task<InputPointDTO?> GetInputPointById(Guid destinationId);

    bool ConnectionExist(Guid sourceId, Guid destinationId);
    Task ReloadConnections();

    Task<IEnumerable<InputPointDTO>> GetNextInputs(Guid outputId);
    Task<IEnumerable<OutputPointDTO>> GetPreviousOutputs(Guid inputId);
}

public class AutomatizationCache : IAutomatizationCache
{
    private readonly IServiceProvider services;
    private readonly IMapper mapper;
    private readonly ILogger<AutomatizationCache>? logger;
    private IDictionary<Guid, RuleDTO> cache = new Dictionary<Guid, RuleDTO>();
    private List<Tuple<Guid, Guid>> connections = [];
    private DateTime lastReload;
    private readonly TimeSpan cacheLongevity = new(0, 10, 0);

    private bool reloading = false;

    public event Action? RulesChanged;

    /// <summary>
    /// Loads nothing, see <see cref="LoadAsync"/>. Loading here deadlocked the start of the service: the
    /// container holds its lock for the cache while the constructor runs, and a function port asks the
    /// container for the cache while it initializes - from another thread, after the first await.
    /// </summary>
    public AutomatizationCache(IServiceProvider services, IMapper mapper, ILogger<AutomatizationCache>? logger = null)
    {
        this.services = services;
        this.mapper = mapper;
        this.logger = logger;
    }

    public async Task<RuleDTO?> GetRuleByIdAsync(Guid id, CancellationToken ct = default)
    {
        await ReloadIfNeeded();

        if (cache.TryGetValue(id, out RuleDTO? rule))
        {
            return rule;
        }

        await Reload(id, ct);

        return cache.TryGetValue(id, out RuleDTO? value) ? value : null;
    }

    public async Task<IEnumerable<RuleDTO>> GetRulesForSourceAsync(Guid sourceId, CancellationToken ct = default)
    {
        await ReloadIfNeeded();
        return cache.Where(x => x.Value.SourceSensorId == sourceId).Select(x => x.Value);
    }

    public async Task<IEnumerable<RuleDTO>> GetRulesByTypeIdAsync(Guid ruleTypeId)
    {
        await ReloadIfNeeded();
        return cache.Where(x => x.Value.RuleTypeId == ruleTypeId).Select(x => x.Value);
    }

    public async Task<Guid> AddNewRule(Rule rule, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        var automatizationDb = scope.ServiceProvider.GetRequiredService<AutomatizationDb>();
        await automatizationDb.Set<Rule>().AddAsync(rule, cancellationToken);
        await automatizationDb.SaveChangesAsync(cancellationToken);

        var dto = ToDto(rule);
        await dto.InitializeAsync(services, null);

        cache.TryAdd(dto.Id, dto);
        RulesChanged?.Invoke();
        return rule.Id;
    }

    /// <summary>
    /// The mapper cannot build the output points, they need the service provider. Without this a rule
    /// that was just created would have no outputs to connect to and its inputs would not know which
    /// rule to run.
    /// </summary>
    private RuleDTO ToDto(Rule rule)
    {
        var dto = mapper.Map<RuleDTO>(rule);

        dto.Outputs = (rule.OutputConnectors ?? [])
            .Select(output => new OutputPointDTO(output.Id, services) { Index = output.Index })
            .ToList();

        foreach (var input in dto.Inputs)
        {
            input.Rule = dto;
        }

        return dto;
    }

    private async Task ReloadIfNeeded()
    {
        if (DateTime.UtcNow.Subtract(lastReload).CompareTo(cacheLongevity) > 0)
        {
            await Reload();
        }
    }

    public async Task Reload(Guid id, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var automatizationDb = scope.ServiceProvider.GetRequiredService<AutomatizationDb>();
        var rule = await automatizationDb.Set<Rule>().AsNoTracking().Include(x => x.OutputConnectors).Include(x => x.InputConnectors).FirstOrDefaultAsync(x => x.Id == id, ct);

        if (rule is null)
        {
            cache.Remove(id);
            RulesChanged?.Invoke();
            return;
        }

        var dto = ToDto(rule);
        cache.TryGetValue(id, out var oldDto);
        await dto.InitializeAsync(services, oldDto);

        cache.Remove(id);
        cache.Add(dto.Id, dto);
        RulesChanged?.Invoke();
    }

    public Task LoadAsync() => Reload();

    private async Task Reload()
    {
        // Rules being initialized read the cache, that must not start another reload.
        if (reloading) return;
        reloading = true;

        try
        {
            Debug.WriteLine("Reloading");
            await ReloadRules();
            await ReloadConnections();
            Debug.WriteLine("Done reloading");
        }
        finally
        {
            // A failed reload left this set for good, the cache then never loaded again.
            reloading = false;
        }
    }

    public async Task<IEnumerable<RuleDTO>> GetAllRulesAsync()
    {
        await ReloadIfNeeded();
        return [.. cache.Values];
    }

    public async Task<OutputPointDTO?> GetOutputPointById(Guid sourceId)
    {
        await ReloadIfNeeded();
        var ids = cache.Values.SelectMany(x => x.Outputs.Select(o => o.Id)).ToList();
        return cache.Values.SelectMany(x => x.Outputs).FirstOrDefault(x => x.Id == sourceId);
    }

    public async Task<InputPointDTO?> GetInputPointById(Guid destinationId)
    {
        await ReloadIfNeeded();
        return cache.SelectMany(x => x.Value.Inputs).FirstOrDefault(x => x.Id == destinationId);
    }

    public async Task<IEnumerable<InputPointDTO>> GetNextInputs(Guid outputId)
    {
        await ReloadIfNeeded();

        var inputIds = connections.Where(x => x.Item1 == outputId).Select(x => x.Item2).ToList();

        return cache.SelectMany(x => x.Value.Inputs).Where(x => inputIds.Contains(x.Id));
    }

    public async Task<IEnumerable<OutputPointDTO>> GetPreviousOutputs(Guid inputId)
    {
        await ReloadIfNeeded();

        var outputIds = connections.Where(x => x.Item2 == inputId).Select(x => x.Item1).ToList();

        return cache.SelectMany(x => x.Value.Outputs).Where(x => outputIds.Contains(x.Id));

    }

    public bool ConnectionExist(Guid sourceId, Guid destinationId)
    {
        return connections.Any(x => x.Item1 == sourceId && x.Item2 == destinationId);
    }

    public async Task ReloadConnections()
    {
        using var scope = services.CreateScope();
        var automatizationDb = scope.ServiceProvider.GetRequiredService<AutomatizationDb>();
        // Swapped only once loaded: emptied first, every event handled during the query found no connection
        // and went nowhere.
        connections = await automatizationDb.Set<RuleConnector>().AsNoTracking().Select(x => new Tuple<Guid, Guid>(x.SourceRuleId, x.TargetRuleId)).ToListAsync();
    }

    private async Task ReloadRules()
    {
        using var scope = services.CreateScope();
        var automatizationDb = scope.ServiceProvider.GetRequiredService<AutomatizationDb>();
        var dbrules = await automatizationDb.Set<Rule>().AsNoTracking().Include(x => x.OutputConnectors).Include(x => x.InputConnectors).ToListAsync();

        var tempcache = dbrules.Select(ToDto).ToDictionary(x => x.Id);

        foreach (var d in tempcache.Values)
        {
            cache.TryGetValue(d.Id, out var oldDto);

            try
            {
                await d.InitializeAsync(services, oldDto);
            }
            catch (Exception ex)
            {
                // One broken rule stopped the whole load, so no rule ran at all. It stays in the cache to be
                // seen on the board, a rule whose behaviour is unknown never runs.
                logger?.LogError(ex, "Rule {RuleId} of type {RuleType} could not be initialized", d.Id, d.RuleTypeId);
            }
        }

        // Swapped, not cleared: whoever still reads the old dictionary may finish with it.
        cache = tempcache;
        lastReload = DateTime.UtcNow;
        RulesChanged?.Invoke();
    }
}
