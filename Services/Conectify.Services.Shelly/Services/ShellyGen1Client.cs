using Conectify.Services.Shelly.Models.Gen1;
using Newtonsoft.Json;
using System.Net;

namespace Conectify.Services.Shelly.Services;

/// <summary>The HTTP API of a Gen1 device - GET requests answered with JSON.</summary>
public class ShellyGen1Client(HttpClient http)
{
    /// <summary>On the LAN a device answers within milliseconds - one that takes longer is as good as away.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    public Task<Gen1DeviceInfo> GetDeviceInfo(string address, CancellationToken ct = default) => Get<Gen1DeviceInfo>(address, "shelly", ct);

    public Task<Gen1Settings> GetSettings(string address, CancellationToken ct = default) => Get<Gen1Settings>(address, "settings", ct);

    public Task<Gen1Status> GetStatus(string address, CancellationToken ct = default) => Get<Gen1Status>(address, "status", ct);

    /// <returns>The relay's state after the command.</returns>
    public Task<Gen1Relay> SetRelay(string address, int channel, bool on, CancellationToken ct = default) =>
        Get<Gen1Relay>(address, $"relay/{channel}?turn={(on ? "on" : "off")}", ct);

    /// <summary>
    /// The address as host or host:port - what is typed on the dashboard may come with "http://" or a trailing slash.
    /// Null when it is no address at all, or carries a path.
    /// </summary>
    public static string? NormalizeAddress(string? input)
    {
        var address = input?.Trim() ?? string.Empty;
        foreach (var scheme in new[] { "http://", "https://" })
        {
            if (address.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                address = address[scheme.Length..];
            }
        }

        address = address.TrimEnd('/');
        if (address.Length == 0 || !Uri.TryCreate($"http://{address}/", UriKind.Absolute, out var uri)
            || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }

        return uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
    }

    private async Task<T> Get<T>(string address, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://{address}/{path}");

        // A Gen1 device serves two connections at a time. One kept open here between polls would leave its own web UI
        // (and its action URLs) a single one.
        request.Headers.ConnectionClose = true;

        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new HttpRequestException("the device asks for a login - turn off restricted login in its web UI, the service cannot sign in",
                null, response.StatusCode);
        }

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(ct);
        return JsonConvert.DeserializeObject<T>(body)
            ?? throw new JsonSerializationException($"GET /{path} answered without JSON");
    }
}
