using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Conectify.Services.SmartThings.Local;

/// <summary>One air conditioner the user added in the UI.</summary>
public sealed record StoredAppliance(string Id, string Ip, string Name);

/// <summary>
/// The air conditioners added in the UI, kept as a small JSON file on a writable volume so the list
/// survives a restart. No database: the list is the service's own configuration.
/// </summary>
public sealed class ApplianceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string path;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private readonly List<StoredAppliance> items = [];

    public ApplianceStore(string path, ILogger logger)
    {
        this.path = path;
        this.logger = logger;
        Load();
    }

    public IReadOnlyList<StoredAppliance> All()
    {
        lock (gate)
        {
            return [.. items];
        }
    }

    /// <summary>
    /// Adds a unit by its IPv4 address. Adding an address already on the list renames that entry
    /// instead of adding it twice; an empty name keeps the old one (or falls back to the address).
    /// </summary>
    /// <exception cref="ArgumentException">The address is not an IPv4 address.</exception>
    public StoredAppliance Add(string ip, string? name)
    {
        var address = ParseAddress(ip);
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        lock (gate)
        {
            List<StoredAppliance> next = [.. items];
            var index = next.FindIndex(x => x.Ip == address);
            StoredAppliance appliance;
            if (index >= 0)
            {
                appliance = next[index] with { Name = name ?? next[index].Name };
                next[index] = appliance;
            }
            else
            {
                appliance = new StoredAppliance(Guid.NewGuid().ToString(), address, name ?? address);
                next.Add(appliance);
            }
            Commit(next);
            return appliance;
        }
    }

    public bool Remove(string id)
    {
        lock (gate)
        {
            List<StoredAppliance> next = [.. items];
            if (next.RemoveAll(x => x.Id == id) == 0)
            {
                return false;
            }
            Commit(next);
            return true;
        }
    }

    /// <summary>The address in its canonical dotted form. The units are reached over IPv4 only.</summary>
    public static string ParseAddress(string ip)
    {
        if (!IPAddress.TryParse(ip?.Trim(), out var address) || address.AddressFamily != AddressFamily.InterNetwork || ip.Trim().Count(c => c == '.') != 3)
        {
            throw new ArgumentException($"'{ip}' is not an IPv4 address such as 192.168.0.142.");
        }
        return address.ToString();
    }

    private void Load()
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<List<StoredAppliance>>(File.ReadAllText(path), JsonOptions) ?? [];
            foreach (var appliance in stored)
            {
                if (string.IsNullOrWhiteSpace(appliance.Id) || !IPAddress.TryParse(appliance.Ip, out _) || items.Any(x => x.Id == appliance.Id))
                {
                    continue;
                }
                items.Add(appliance with { Name = string.IsNullOrWhiteSpace(appliance.Name) ? appliance.Ip : appliance.Name });
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not read the air conditioner list from {Path}; starting with an empty one", path);
        }
    }

    /// <summary>Writes the new list, and only then makes it the current one - a failed write changes nothing.</summary>
    private void Commit(List<StoredAppliance> next)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        // Written beside the target and moved over it, so a crash mid-write cannot leave half a file.
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, JsonOptions));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }

        items.Clear();
        items.AddRange(next);
    }
}
