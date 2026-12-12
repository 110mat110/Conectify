using Conectify.Services.Library;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models.Websocket;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Remote;
using OpenQA.Selenium.Support.UI;

namespace Conectify.Services.OccupancyCheck;

/// <summary>
/// Runs as a hosted service: started from Program before app.Run() its endless loop kept the app from ever starting,
/// so /health was never served and the other hosted services (connection watchdog) never ran.
/// </summary>
public class OccupancyService(IServicesWebsocketClient websocketClient, Configuration configuration, ILogger<OccupancyService> logger) : BackgroundService
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryAfterError = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let the host finish starting first - creating the driver blocks.
        await Task.Yield();

        while (!stoppingToken.IsCancellationRequested)
        {
            IWebDriver? driver = null;
            try
            {
                ChromeOptions options = new();
                options.AddArgument("--ignore-ssl-errors=yes");
                options.AddArgument("--ignore-certificate-errors");

                driver = new RemoteWebDriver(new Uri("http://localhost:4444/wd/hub"), options);
                await CheckForLiveDevices(driver, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "OccupancyService: browser/selenium error");
            }
            finally
            {
                driver?.Quit();
            }

            // A Selenium that is down failed again at once - wait instead of spinning.
            await Task.Delay(RetryAfterError, stoppingToken);
        }
    }

    private async Task CheckForLiveDevices(IWebDriver driver, CancellationToken ct)
    {
        driver.Navigate().GoToUrl(configuration.IpToSearch);
        var login = new WebDriverWait(driver, WaitTimeout).Until(SeleniumExtras.WaitHelpers.ExpectedConditions.ElementIsVisible(By.ClassName("password-text")));
        login.SendKeys(configuration.Password);

        var searchedMacs = configuration.MacAdresses.Select(x => x.Replace("-", "").Replace(":", "").ToLower()).ToList();

        while (!ct.IsCancellationRequested)
        {
            var clients = new WebDriverWait(driver, WaitTimeout).Until(SeleniumExtras.WaitHelpers.ExpectedConditions.ElementIsVisible(By.Id("map-clients")));
            clients.Click();

            new WebDriverWait(driver, WaitTimeout).Until(SeleniumExtras.WaitHelpers.ExpectedConditions.ElementExists(By.ClassName("mac")));
            var macs = driver.FindElements(By.XPath("//tr")).Select(x => x.GetAttribute("data-key")).Where(x => !string.IsNullOrEmpty(x)).ToList();

            var matched = macs.Count(x => searchedMacs.Contains(x.ToLower()));
            var result = matched > 0;

            logger.LogInformation("Occupancy check: occupied={Occupied} matchedMacs={MatchedCount}/{TotalMacs}", result, matched, macs.Count);

            var value = new WebsocketEvent()
            {
                Name = "Occupancy",
                NumericValue = result ? 1 : 0,
                StringValue = !result ? "no one home" : "",
                SourceId = configuration.SensorId,
                TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Unit = "",
                Type = Constants.Events.Value,
            };
            await websocketClient.SendMessageAsync(value, ct);

            await Task.Delay(TimeSpan.FromSeconds(59), ct);

            driver.Navigate().Refresh();
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }
}
