using System.Globalization;
using System.Net.Http.Headers;
using Conectify.Database;
using Conectify.Database.Models.Values;
using Conectify.Shared.Library;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;

namespace Conectify.Server.Services;

public interface IUpdateService
{
    Task ChipUpdated(Guid deviceId);
    Task<string> GetLatestVersionFromGit();
    Task<string> GetLatestVersionUrl(Guid deviceId, CancellationToken ct = default);
    Task RegisterDeviceAsync(Guid deviceId, string softwareName, string chipVersion, CancellationToken ct = default);
}

public class UpdateService(ConectifyDb conectifyDb, Configuration configuration, IServiceScopeFactory serviceScopeFactory, ILogger<UpdateService> logger) : IUpdateService
{
    private const string BuildsOwner = "110mat110";
    private const string BuildsRepo = "ConectifyBuilds";

    // One client for the process - a new HttpClient per request exhausts sockets.
    private static readonly HttpClient GitHubClient = CreateGitHubClient();

    public async Task RegisterDeviceAsync(Guid deviceId, string softwareName, string chipVersion, CancellationToken ct = default)
    {
        var fullSwName = $"{softwareName}-{chipVersion}";
        logger.LogInformation("RegisterDeviceAsync: deviceId={DeviceId} software={Software} chip={Chip}", deviceId, fullSwName, chipVersion);

        if (!await conectifyDb.DeviceVersions.AnyAsync(x => x.DeviceId == deviceId, ct) && await conectifyDb.Devices.AnyAsync(x => x.Id == deviceId, ct))
        {
            var software = await conectifyDb.Softwares.FirstOrDefaultAsync(x => x.Name == fullSwName, ct);

            if (software != null)
            {
                await conectifyDb.DeviceVersions.AddAsync(new Database.Models.Updates.DeviceVersion { DeviceId = deviceId, Software = software, ChipVersion = chipVersion, LastUpdate = DateTime.MinValue }, ct);
                await conectifyDb.SaveChangesAsync(ct);
                logger.LogInformation("RegisterDeviceAsync: registered device {DeviceId} with software {Software}", deviceId, fullSwName);
            }
            else
            {
                logger.LogWarning("RegisterDeviceAsync: software {Software} not found for device {DeviceId}", fullSwName, deviceId);
            }
        }
    }

    public async Task<string> GetLatestVersionUrl(Guid deviceId, CancellationToken ct = default)
    {
        var software = await conectifyDb.DeviceVersions.Include(x => x.Software).ThenInclude(x => x.Versions).FirstOrDefaultAsync(x => x.DeviceId == deviceId, ct);

        if (software is not null)
        {
            // The newest build - an update is offered when it was released after the device was last updated.
            var swVersion = software.Software.Versions.OrderByDescending(x => x.ReleaseDate).FirstOrDefault();

            if (swVersion is not null && swVersion.ReleaseDate > software.LastUpdate)
            {
                logger.LogInformation("GetLatestVersionUrl: update available for device {DeviceId}, url={Url}", deviceId, swVersion.Url);
                return swVersion.Url;
            }
        }

        logger.LogDebug("GetLatestVersionUrl: no update available for device {DeviceId}", deviceId);
        return string.Empty;
    }

    public async Task ChipUpdated(Guid deviceId)
    {
        var deviceVersion = await conectifyDb.DeviceVersions.FirstOrDefaultAsync(x => x.DeviceId == deviceId);

        if (deviceVersion is not null)
        {
            deviceVersion.LastUpdate = DateTime.UtcNow;
            await conectifyDb.SaveChangesAsync();
        }
    }

    public async Task<string> GetLatestVersionFromGit()
    {
        string token = configuration.GitToken; // GitHub personal access token for authentication

        if (string.IsNullOrEmpty(token))
        {
            return "error";
        }

        try
        {
            // List files in the repository
            var files = await ListFiles(token);

            foreach (var folder in files.Where(f => f["type"]!.ToString() == "dir"))
            {
                string filePath = folder["path"]!.ToString();
                logger.LogInformation("GetLatestVersionFromGit: processing folder {FilePath}", filePath);

                // Get last modification date for each file
                var lastModifiedDate = await GetLastModifiedDate(filePath, token);
                if (lastModifiedDate is null)
                {
                    logger.LogWarning("GetLatestVersionFromGit: no commits found for folder {FilePath}", filePath);
                    continue;
                }

                var date = lastModifiedDate.Value;
                var url = BuildUrl(filePath);
                var sw = await conectifyDb.Softwares.Include(x => x.Versions).FirstOrDefaultAsync(x => x.Name == filePath);
                if (sw is not null)
                {
                    if (!sw.Versions.Any(x => x.ReleaseDate == date))
                    {
                        sw.Versions.Add(new Database.Models.Updates.SoftwareVersion()
                        {
                            Id = Guid.NewGuid(),
                            ReleaseDate = date,
                            Software = sw,
                            Url = url
                        });
                    }
                }
                else
                {
                    var newSw = new Database.Models.Updates.Software()
                    {
                        Id = Guid.NewGuid(),
                        Name = filePath,
                        Versions =
                        [
                            new Database.Models.Updates.SoftwareVersion()
                            {
                                Id = Guid.NewGuid(),
                                ReleaseDate = date,
                                Url = url
                            }
                        ]
                    };
                    await conectifyDb.AddAsync(newSw);
                }
            }
            await conectifyDb.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "GetLatestVersionFromGit: failed to scrape GitHub");
            return "git error";
        }

        foreach (var device in await conectifyDb.DeviceVersions.ToListAsync())
        {
            var command = new Event()
            {
                Type = Constants.Events.Command,
                DestinationId = device.DeviceId,
                Id = Guid.NewGuid(),
                Name = Constants.Commands.UpdateAvaliable,
                NumericValue = 0,
                SourceId = configuration.DeviceId,
                TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Unit = string.Empty,
                StringValue = string.Empty
            };

            await using var scope = serviceScopeFactory.CreateAsyncScope();

            var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();

            await dataService.ProcessEntity(command, configuration.DeviceId, default);
        }

        return "done";
    }

    private static string BuildUrl(string filePath)
        => $"https://raw.githubusercontent.com/{BuildsOwner}/{BuildsRepo}/main/{filePath}/{filePath}.bin";

    private static HttpClient CreateGitHubClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Mozilla", "5.0"));
        return client;
    }

    private static async Task<JArray> GetGitHubArray(string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using HttpResponseMessage response = await GitHubClient.SendAsync(request);
        response.EnsureSuccessStatusCode();

        string content = await response.Content.ReadAsStringAsync();
        return JArray.Parse(content);
    }

    private static Task<JArray> ListFiles(string token)
        => GetGitHubArray($"https://api.github.com/repos/{BuildsOwner}/{BuildsRepo}/contents/", token);

    /// <summary>UTC date of the last commit touching the folder, null when it has none.</summary>
    private static async Task<DateTime?> GetLastModifiedDate(string filePath, string token)
    {
        JArray commits = await GetGitHubArray($"https://api.github.com/repos/{BuildsOwner}/{BuildsRepo}/commits?path={filePath}", token);

        if (commits.Count == 0)
        {
            return null;
        }

        var dateToken = commits[0]["commit"]!["committer"]!["date"]!;
        // Json.NET has usually parsed the ISO date already; otherwise parse it independently of the server culture.
        var date = dateToken.Type == JTokenType.Date
            ? dateToken.Value<DateTime>()
            : DateTime.Parse(dateToken.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        return date.ToUniversalTime();
    }
}
