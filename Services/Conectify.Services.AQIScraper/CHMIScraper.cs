using System.Globalization;
using Conectify.Services.Library;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models.Websocket;
using HtmlAgilityPack;

namespace Conectify.Services.AQIScraper;

public class CHMIScraper(IServicesWebsocketClient websocketClient, Configuration configuration, ILogger<CHMIScraper> logger)
{
    private const string AqiPageUrl = "https://www.chmi.cz/files/portal/docs/uoco/web_generator/aqindex_slide3h3/mp_TOPOA_CZ.html";

    // One client for the process - a new HttpClient on every reading exhausts sockets.
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.Add("User-Agent", "Conectify AQI scraper");
        return client;
    }

    public async Task LoadNewValues()
    {
        // Everything inside the try: the page being down must not end the process (this runs from a timer).
        try
        {
            string res = await Client.GetStringAsync(AqiPageUrl);
            HtmlDocument pageDocument = new();
            pageDocument.LoadHtml(res);

            var status = pageDocument.DocumentNode.SelectSingleNode("//body//div[@id='main']//div[@id='content']//table[2]//tr[last()]//td[2]//span").InnerText;
            string aqi = pageDocument.DocumentNode.SelectSingleNode("//body//div[@id='main']//div[@id='content']//table[2]//tr[last()]//td[5]").InnerText;

            var AQI = float.Parse(aqi.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture);

            var value = new WebsocketEvent()
            {
                Name = "AQI",
                NumericValue = AQI,
                StringValue = status,
                SourceId = configuration.SensorId,
                TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Unit = "PM10",
                Type = Constants.Events.Value,
            };
            logger.LogInformation("Got values! AQI is {AQI}", AQI);
            await websocketClient.SendMessageAsync(value);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to scrape AQI");
        }
    }
}
