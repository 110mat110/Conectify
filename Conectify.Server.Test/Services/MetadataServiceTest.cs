using Conectify.Shared.Library.Mapping;
using Conectify.Database;
using Conectify.Database.Models;
using Conectify.Server.Services;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Maps;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Conectify.Server.Test.Services;

public class MetadataServiceTest
{
    private readonly DbContextOptions<ConectifyDb> dbContextoptions;
    private readonly IMapper mapper;

    public MetadataServiceTest()
    {
        dbContextoptions = new DbContextOptionsBuilder<ConectifyDb>()
            .UseInMemoryDatabase(databaseName: "Test-" + Guid.NewGuid().ToString())
            .ConfigureWarnings(x => x.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<MetadataProfile>();
        }).CreateMapper();
    }

    [Fact]
    public async Task ItShallAddNewMetadataWithId()
    {
        var service = new MetadataService(new ConectifyDb(dbContextoptions), mapper);
        var id = Guid.NewGuid();
        var apiMetadta = new ApiBasicMetadata()
        {
            Id = id,
            Name = "Name",
        };

        var result = await service.AddNewMetadata(apiMetadta);
        Assert.True(result);
        var metadata = new ConectifyDb(dbContextoptions).Metadatas.FirstOrDefault();
        Assert.NotNull(metadata);
        Assert.Equal(id, metadata!.Id);
    }

    [Fact]
    public async Task ItShallAddNewMetadataWithoutId()
    {
        var service = new MetadataService(new ConectifyDb(dbContextoptions), mapper);
        var apiMetadta = new ApiBasicMetadata()
        {
            Name = "Name",
        };

        var result = await service.AddNewMetadata(apiMetadta);
        Assert.True(result);
        var metadata = new ConectifyDb(dbContextoptions).Metadatas.FirstOrDefault();
        Assert.NotNull(metadata);
        Assert.NotEqual(Guid.Empty, metadata!.Id);
    }

    [Fact]
    public async Task ItShallReadAllMetadata()
    {
        var db = new ConectifyDb(dbContextoptions);
        db.Metadatas.Add(new Database.Models.Metadata() { Id = Guid.NewGuid() });
        db.Metadatas.Add(new Database.Models.Metadata() { Id = Guid.NewGuid() });
        db.SaveChanges();

        var service = new MetadataService(new ConectifyDb(dbContextoptions), mapper);

        var metadatas = await service.GetAllMetadata();
        Assert.Equal(2, metadatas.Count());
    }

    [Fact]
    public async Task ItShallPersistRemovalOfDeviceMetadataById()
    {
        var db = new ConectifyDb(dbContextoptions);
        var connectorId = Guid.NewGuid();
        db.DeviceMetadata.Add(new MetadataConnector<Device>() { Id = connectorId, DeviceId = Guid.NewGuid(), MetadataId = Guid.NewGuid() });
        db.SaveChanges();

        var result = await new MetadataService(new ConectifyDb(dbContextoptions), mapper).Remove(connectorId);

        Assert.True(result);
        Assert.Empty(new ConectifyDb(dbContextoptions).DeviceMetadata);
    }

    [Fact]
    public async Task ItShallPersistRemovalOfSensorAndActuatorMetadataById()
    {
        var db = new ConectifyDb(dbContextoptions);
        var sensorConnectorId = Guid.NewGuid();
        var actuatorConnectorId = Guid.NewGuid();
        db.SensorMetadata.Add(new MetadataConnector<Sensor>() { Id = sensorConnectorId, DeviceId = Guid.NewGuid(), MetadataId = Guid.NewGuid() });
        db.ActuatorMetadatas.Add(new MetadataConnector<Actuator>() { Id = actuatorConnectorId, DeviceId = Guid.NewGuid(), MetadataId = Guid.NewGuid() });
        db.SaveChanges();

        Assert.True(await new MetadataService(new ConectifyDb(dbContextoptions), mapper).Remove(sensorConnectorId));
        Assert.True(await new MetadataService(new ConectifyDb(dbContextoptions), mapper).Remove(actuatorConnectorId));

        var check = new ConectifyDb(dbContextoptions);
        Assert.Empty(check.SensorMetadata);
        Assert.Empty(check.ActuatorMetadatas);
    }

    [Fact]
    public async Task ItShallPersistRemovalByMetadataAndDevice()
    {
        var db = new ConectifyDb(dbContextoptions);
        var deviceId = Guid.NewGuid();
        var metadataId = Guid.NewGuid();
        var otherMetadataId = Guid.NewGuid();
        db.SensorMetadata.Add(new MetadataConnector<Sensor>() { Id = Guid.NewGuid(), DeviceId = deviceId, MetadataId = metadataId });
        db.SensorMetadata.Add(new MetadataConnector<Sensor>() { Id = Guid.NewGuid(), DeviceId = deviceId, MetadataId = otherMetadataId });
        db.SaveChanges();

        var result = await new MetadataService(new ConectifyDb(dbContextoptions), mapper).Remove(metadataId, deviceId);

        Assert.True(result);
        var remaining = Assert.Single(new ConectifyDb(dbContextoptions).SensorMetadata);
        Assert.Equal(otherMetadataId, remaining.MetadataId);
    }

    [Fact]
    public async Task ItShallReturnFalseWhenRemovingUnknownMetadata()
    {
        var result = await new MetadataService(new ConectifyDb(dbContextoptions), mapper).Remove(Guid.NewGuid());

        Assert.False(result);
    }
}
