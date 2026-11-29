namespace Conectify.Database;

using Conectify.Database.Interfaces;
using Conectify.Database.Models;
using Conectify.Database.Models.Dashboard;
using Conectify.Database.Models.Shelly;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Updates;
using Conectify.Database.Models.Values;
using Microsoft.EntityFrameworkCore;

public class ConectifyDb(DbContextOptions<ConectifyDb> options) : DbContext(options)
{

    //Values
    public DbSet<Event> Events { get; set; } = null!;

    //Devices
    public DbSet<Device> Devices { get; set; } = null!;
    public DbSet<Sensor> Sensors { get; set; } = null!;
    public DbSet<Actuator> Actuators { get; set; } = null!;

    //Metadata
    public DbSet<Metadata> Metadatas { get; set; } = null!;
    public DbSet<MetadataConnector<Actuator>> ActuatorMetadatas { get; set; } = null!;
    public DbSet<MetadataConnector<Device>> DeviceMetadata { get; set; } = null!;
    public DbSet<MetadataConnector<Sensor>> SensorMetadata { get; set; } = null!;

    //Dashboard
    public DbSet<Dashboard> Dashboards { get; set; }
    public DbSet<User> Users { get; set; }

    public DbSet<DashboardDevice> DashboardsDevice { get; set; }

    public DbSet<DashboardMap> DashboardMaps { get; set; }

    //Automatic updated
    public DbSet<DeviceVersion> DeviceVersions { get; set; }
    public DbSet<Software> Softwares { get; set; }
    public DbSet<SoftwareVersion> SoftwareVersions { get; set; }

    //Shelly
    public DbSet<Shelly> Shellys { get; set; }

    //SmartThings
    public DbSet<SmartThing> SmartThings { get; set; }
    public DbSet<SmartThingsToken> SmartThingsTokens { get; set; }

    //Android
    public DbSet<AndroidWidgetItem> AndroidWidgetItems { get; set; }

    public async Task<T> AddOrUpdateAsync<T>(T entity, CancellationToken ct = default) where T : class, IEntity
    {
        if (await this.Set<T>().AnyAsync(d => d.Id == entity.Id, ct))
        {
            this.Update(entity);
        }
        else
        {
            await this.AddAsync(entity, ct);
        }

        return entity;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {

        modelBuilder.Entity<DeviceVersion>()
            .HasOne(bc => bc.Device)
            .WithMany(bc => bc.DeviceVersions)
            .HasForeignKey(bc => bc.DeviceId);
        modelBuilder.Entity<DeviceVersion>()
            .HasKey(x => x.DeviceId);

        modelBuilder.Entity<Preference>()
            .HasOne(bc => bc.Subscriber)
            .WithMany(b => b.Preferences)
            .HasForeignKey(bc => bc.SubscriberId);

        modelBuilder.Entity<DashboardMap>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.DashboardId).IsUnique();
            e.Property(x => x.ContentType).IsRequired();
            e.Property(x => x.Data).IsRequired();
            e.HasOne<Dashboard>()
                .WithOne()
                .HasForeignKey<DashboardMap>(x => x.DashboardId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AndroidWidgetItem>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.UserMail, x.WidgetType });
            e.Property(x => x.UserMail).IsRequired();
            e.Property(x => x.WidgetType).IsRequired();
            e.Property(x => x.SourceType).IsRequired();
        });
    }

}
