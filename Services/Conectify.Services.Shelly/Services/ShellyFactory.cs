using Conectify.Database;
using Conectify.Services.Library;
using Conectify.Services.Shelly.Models.Shelly;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Conectify.Services.Shelly.Services;

public class ShellyFactory(IConnectorService connectorService, Configuration configuration, ConectifyDb conectifyDb)
{
    private static readonly Dictionary<string, Type> shellyTypes = new()
    {
        { "S3SW-001X8EU", typeof(Shelly1G3)},
        { "SNSN-0024X", typeof(ShellyI4)},
        { "S3SW-002P16EU", typeof(Shelly2PMG3) },
        { "SPSW-003XE16EU", typeof(Shelly3Pro) },
        { "SNPM-001PCEU16", typeof(ShellyPmG3) },
        { "S3EM-003CXCEU63", typeof(Shelly3EM) },
        {"SPSW-201PE15UL", typeof(Shelly1PMPro) },

        // Gen1 - polled over HTTP, they have no outbound websocket. Plug, Plug S, Plug US, Plug E.
        { "SHPLG-1", typeof(ShellyPlugGen1) },
        { "SHPLG-S", typeof(ShellyPlugGen1) },
        { "SHPLG-U1", typeof(ShellyPlugGen1) },
        { "SHPLG2-1", typeof(ShellyPlugGen1) },
    };

    /// <summary>A Gen1 model (type from GET /shelly) this service can poll.</summary>
    public static bool IsGen1Model(string model) =>
        shellyTypes.TryGetValue(model, out var type) && type.IsAssignableTo(typeof(ShellyGen1));

    /// <summary>
    /// The Gen1 device a stored row holds, null for a Gen2+ device - those carry no Gen1 model code - and for a row
    /// that cannot be read.
    /// </summary>
    public static ShellyGen1? ReadGen1(Database.Models.Shelly.Shelly row)
    {
        try
        {
            var json = JObject.Parse(row.Json);
            var model = json.Value<string>(nameof(ShellyGen1.Model));
            if (model is null || !IsGen1Model(model))
            {
                return null;
            }

            return json.ToObject(shellyTypes[model]) as ShellyGen1;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <param name="address">Gen1 only: where the device is polled - it is stored with the device.</param>
    public async Task<IShelly?> GetShelly(string model, string id, string name, string? address = null)
    {
        IShelly? shelly = null;

        if (!shellyTypes.TryGetValue(model, out Type? shellyType))
        {
            throw new NotSupportedException($"We do not support {model}");
        }

        var shellyDb = conectifyDb.Shellys.FirstOrDefault(x => x.ShellyId == id);

        if (shellyDb is not null)
        {
            shelly = JsonConvert.DeserializeObject(shellyDb.Json, shellyType) as IShelly;

            // A 2PM saved before slat control / position existed gets them now - they are registered and saved below.
            if (shelly is Shelly2PMG3 twoPm)
            {
                twoPm.Tilt ??= CoverTilt.Create();
                twoPm.CoverPositionSensorId ??= Guid.NewGuid();
            }
        }


        if (shelly is null)
        {
            object[] parameters = [name, id];
            shelly = Activator.CreateInstance(shellyType, parameters) as IShelly;
        }

        if (shelly is ShellyGen1 gen1)
        {
            gen1.Model = model;
            if (!string.IsNullOrWhiteSpace(address))
            {
                gen1.Address = address;
            }
        }

        if (shelly is not null)
        {
            await ConnectToConectify(shelly);

            var serializedShelly = JsonConvert.SerializeObject(shelly);

            if (shellyDb is null)
            {
                await conectifyDb.Shellys.AddAsync(new Database.Models.Shelly.Shelly()
                {

                    ShellyId = id,
                    Json = serializedShelly
                });
            }
            else
            {
                shellyDb.Json = serializedShelly;
            }

            await conectifyDb.SaveChangesAsync();
        }

        return shelly;
    }

    private async Task ConnectToConectify(IShelly shelly)
    {
        List<ApiSensor> sensors = [];
        List<ApiActuator> actuators = [];
        List<Tuple<Guid, MetadataServiceConnector>> metadatas = [];

        foreach (var power in shelly.Powers)
        {
            sensors.Add(new ApiSensor()
            {
                Id = power.SensorId,
                Name = $"{shelly.Name} PWR-{power.ShellyId}",
                SourceDeviceId = configuration.DeviceId,
            });
        }

        foreach (var sw in shelly.Switches)
        {
            sensors.Add(new ApiSensor()
            {
                Id = sw.SensorId,
                Name = $"{shelly.Name} SW-{sw.ShellyId}",
                SourceDeviceId = configuration.DeviceId,
            });
            actuators.Add(new ApiActuator()
            {
                Id = sw.ActuatorId,
                SensorId = sw.SensorId,
                Name = $"{shelly.Name} SW-{sw.ShellyId}",
                SourceDeviceId = configuration.DeviceId
            });
            metadatas.Add(new(sw.SensorId, new MetadataServiceConnector()
            {
                MaxVal = 101,
                MinVal = 60,
                StringValue = "#cccccc",
                MetadataName = "Threshold"
            }));
            if (sw.Power is not null)
            {
                sensors.Add(new ApiSensor()
                {
                    Id = sw.Power.SensorId,
                    Name = $"{shelly.Name} SW-{sw.ShellyId} Power",
                    SourceDeviceId = configuration.DeviceId
                });
            }
        }

        if (shelly.Tilt is not null)
        {
            sensors.Add(new ApiSensor()
            {
                Id = shelly.Tilt.SensorId,
                Name = $"{shelly.Name} Tilt",
                SourceDeviceId = configuration.DeviceId
            });
            actuators.Add(new ApiActuator()
            {
                Id = shelly.Tilt.ActuatorId,
                SensorId = shelly.Tilt.SensorId,
                Name = $"{shelly.Name} Tilt",
                SourceDeviceId = configuration.DeviceId
            });
        }

        if (shelly.CoverPositionSensorId is Guid positionSensorId)
        {
            sensors.Add(new ApiSensor()
            {
                Id = positionSensorId,
                Name = $"{shelly.Name} Position",
                SourceDeviceId = configuration.DeviceId
            });
        }

        foreach (var sw in shelly.DetachedInputs)
        {
            sensors.Add(new ApiSensor()
            {
                Id = sw.SensorId,
                Name = $"{shelly.Name} DI-{sw.ShellyId}",
                SourceDeviceId = configuration.DeviceId
            });
        }

        await connectorService.RegisterSensors(sensors);
        await connectorService.RegisterActuators(actuators);
        await connectorService.SendMetadataForSensor(metadatas);
    }
}

