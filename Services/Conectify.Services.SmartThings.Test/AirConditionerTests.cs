using System.Formats.Cbor;
using System.Text.Json.Nodes;
using Conectify.Services.SmartThings.Local;

namespace Conectify.Services.SmartThings.Test;

public class AirConditionerTests
{
    // As read from an AR60F09C1AWNEU (WindFree Comfort, TP1X_RAC) over the local session.
    private static Dictionary<string, JsonNode?> RealUnit(string power = "Off", string mode = "Auto") => new()
    {
        ["/power/vs/0"] = JsonNode.Parse($$"""{"x.com.samsung.da.power":"{{power}}","operationNumber":"2","displayCondition":"Enable"}"""),
        ["/mode/vs/0"] = JsonNode.Parse($$"""{"x.com.samsung.da.modes":["{{mode}}"],"workingMode":"{{mode}}","x.com.samsung.da.supportedModes":["Auto","Cool","Dry","Wind","Heat"]}"""),
        ["/temperatures/vs/0"] = JsonNode.Parse("""
            {"x.com.samsung.da.items":[{"x.com.samsung.da.id":"0","x.com.samsung.da.description":"Temperature",
             "x.com.samsung.da.current":"23.0","x.com.samsung.da.desired":"24.0","x.com.samsung.da.minimum":"16",
             "x.com.samsung.da.maximum":"30","x.com.samsung.da.increment":"1","x.com.samsung.da.unit":"Celsius"}]}
            """),
        ["/humidity/vs/0"] = JsonNode.Parse("""{"x.com.samsung.da.humidity":"0","x.com.samsung.da.fivepercentHumidity":"29"}"""),
        ["/wind/strength/vs/0"] = JsonNode.Parse("""{"x.com.samsung.da.modes":"0"}"""),
        ["/wind/direction/vs/0"] = JsonNode.Parse("""{"x.com.samsung.da.modes":"Fix"}"""),
    };

    [Fact]
    public void ItShallFlattenTheRealUnit()
    {
        var state = AirConditioner.Flatten(RealUnit(), "db6c6a04-cedb-a8e5-1df8-c04911741cf7", "Samsung Room A/C", online: true);

        Assert.Equal("db6c6a04-cedb-a8e5-1df8-c04911741cf7", state.Di);
        Assert.Equal("off", state.Power);
        Assert.Equal("off", state.HvacMode); // off wins over the mode it would run in
        Assert.Equal(23f, state.CurrentTemperature);
        Assert.Equal(24f, state.TargetTemperature);
        Assert.Equal(16f, state.MinTemperature);
        Assert.Equal(30f, state.MaxTemperature);
        Assert.Equal(1f, state.TemperatureStep);
        Assert.Equal("C", state.TemperatureUnit);
        Assert.Equal(29f, state.Humidity);
        Assert.Null(state.FanMode); // the unit names no fan speeds
        Assert.Equal("off", state.SwingMode);
        Assert.True(AirConditioner.IsAirConditioner(RealUnit()));
    }

    [Theory]
    [InlineData("Heat", "heat")]
    [InlineData("Cool", "cool")]
    [InlineData("Dry", "dry")]
    [InlineData("Wind", "fan_only")]
    [InlineData("AIComfort", "auto")]
    [InlineData("SomethingNew", "auto")]
    public void ItShallNormaliseTheModeWhileOn(string deviceMode, string expected)
    {
        var state = AirConditioner.Flatten(RealUnit(power: "On", mode: deviceMode), "di", "AC", online: true);

        Assert.Equal("on", state.Power);
        Assert.Equal(expected, state.HvacMode);
    }

    [Theory]
    [InlineData("""{"x.com.samsung.da.humidity":"0"}""", null)]   // no sensor: a constant 0
    [InlineData("""{"x.com.samsung.da.humidity":"50"}""", 50f)]
    [InlineData("""{"x.com.samsung.da.humidity":"0","x.com.samsung.da.fivepercentHumidity":"0"}""", 0f)]
    [InlineData("""{}""", null)]
    public void ItShallReadTheHumidityTheWayLocalthingsDoes(string rep, float? expected)
    {
        var resources = RealUnit();
        resources["/humidity/vs/0"] = JsonNode.Parse(rep);

        Assert.Equal(expected, AirConditioner.Flatten(resources, "di", "AC", online: true).Humidity);
    }

    [Fact]
    public void ItShallNameTheFanSpeedFromTheUnitsOwnLabels()
    {
        var resources = RealUnit();
        resources["/wind/strength/vs/0"] = JsonNode.Parse("""
            {"x.com.samsung.da.modes":"0","x.com.samsung.da.supportedModes":["1","2","3","4","0"],
             "x.com.samsung.da.modesName":["Low","Mid","High","Turbo","Auto"]}
            """);

        Assert.Equal("auto", AirConditioner.Flatten(resources, "di", "AC", online: true).FanMode);
    }

    [Fact]
    public void ItShallPreferTheOcfTemperaturePairWhenTheUnitHasIt()
    {
        var resources = RealUnit();
        resources["/temperature/current/0"] = JsonNode.Parse("""{"temperature":25.5,"range":[18.0,30.0],"units":"C"}""");
        resources["/temperature/desired/0"] = JsonNode.Parse("""{"temperature":26.0,"range":[18.0,30.0],"units":"C"}""");

        var state = AirConditioner.Flatten(resources, "di", "AC", online: true);

        Assert.Equal(25.5f, state.CurrentTemperature);
        Assert.Equal(26f, state.TargetTemperature);
        Assert.Equal(18f, state.MinTemperature);
        Assert.Equal(("/temperature/desired/0", "{\"temperature\":22}"), Command("target_temperature", "22", resources));
    }

    [Fact]
    public void ItShallNotTakeAUnitWithoutModeOrTemperatureForAnAirConditioner()
    {
        var resources = RealUnit();
        resources.Remove("/mode/vs/0");
        Assert.False(AirConditioner.IsAirConditioner(resources));

        resources = RealUnit();
        resources.Remove("/temperatures/vs/0");
        Assert.False(AirConditioner.IsAirConditioner(resources));
    }

    [Theory]
    [InlineData("on", "On")]
    [InlineData("1", "On")]
    [InlineData("cool", "On")]
    [InlineData("off", "Off")]
    [InlineData("0", "Off")]
    public void ItShallSwitchThePower(string payload, string expected)
    {
        Assert.Equal(("/power/vs/0", $$"""{"x.com.samsung.da.power":"{{expected}}"}"""), Command("power", payload, RealUnit()));
    }

    [Theory]
    [InlineData("24", "24")]
    [InlineData("24.4", "24")]  // rounded to the unit's 1-degree step
    [InlineData("35", "30")]    // kept in the unit's range
    [InlineData("10", "16")]
    public void ItShallSetTheTargetTemperatureAsTheUnitWritesIt(string payload, string expected)
    {
        Assert.Equal(
            ("/temperatures/vs/0", $$"""{"x.com.samsung.da.items":[{"x.com.samsung.da.id":"0","x.com.samsung.da.desired":"{{expected}}"}]}"""),
            Command("target_temperature", payload, RealUnit()));
    }

    [Fact]
    public void ItShallKeepHalfDegreesOnAUnitWithAHalfDegreeStep()
    {
        var resources = RealUnit();
        resources["/temperatures/vs/0"]!["x.com.samsung.da.items"]![0]!["x.com.samsung.da.increment"] = "0.5";

        Assert.Equal("22.5", JsonNode.Parse(Command("target_temperature", "22.3", resources)!.Value.Body)!["x.com.samsung.da.items"]![0]!["x.com.samsung.da.desired"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("target_temperature", "warm")]
    [InlineData("fan_mode", "auto")]
    public void ItShallRefuseCommandsItCannotMap(string capability, string payload)
    {
        Assert.Null(AirConditioner.Command(capability, payload, RealUnit()));
    }

    [Fact]
    public void ItShallEncodeTheWriteBodyAsTheUnitAcceptedIt()
    {
        // The exact CBOR of the power-on POST the unit answered with 2.04.
        var writer = new CborWriter();
        writer.WriteStartMap(1);
        writer.WriteTextString("x.com.samsung.da.power");
        writer.WriteTextString("On");
        writer.WriteEndMap();

        var (_, body) = AirConditioner.Command("power", "on", RealUnit())!.Value;

        Assert.Equal(writer.Encode(), OcfCbor.Encode(body));
    }

    private static (string Href, string Body)? Command(string capability, string payload, Dictionary<string, JsonNode?> resources) =>
        AirConditioner.Command(capability, payload, resources) is { } command ? (command.Href, command.Body.ToJsonString()) : null;
}
