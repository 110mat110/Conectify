using Conectify.Services.SmartThings.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace Conectify.Services.SmartThings.Test;

public sealed class ApplianceStoreTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "conectify-smartthings-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(directory, "data", "appliances.json");

    private ApplianceStore Open() => new(FilePath, NullLogger.Instance);

    [Fact]
    public void ItShallKeepTheListAcrossARestart()
    {
        var added = Open().Add(" 192.168.0.142 ", "Living room");

        var reopened = Assert.Single(Open().All());
        Assert.Equal(added, reopened);
        Assert.Equal("192.168.0.142", reopened.Ip);
        Assert.Equal("Living room", reopened.Name);
    }

    [Fact]
    public void ItShallRenameInsteadOfAddingAnAddressTwice()
    {
        var store = Open();
        var first = store.Add("192.168.0.142", null);
        Assert.Equal("192.168.0.142", first.Name); // no name: the address stands in

        var second = store.Add("192.168.0.142", "Bedroom");
        var third = store.Add("192.168.0.142", "  ");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Bedroom", third.Name); // an empty name keeps the old one
        Assert.Single(Open().All());
    }

    [Theory]
    [InlineData("")]
    [InlineData("ac.home")]
    [InlineData("192.168.1")]
    [InlineData("::1")]
    [InlineData("192.168.0.300")]
    public void ItShallRefuseAnythingButAnIpv4Address(string address)
    {
        Assert.Throws<ArgumentException>(() => Open().Add(address, null));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void ItShallRemoveAUnit()
    {
        var store = Open();
        var kept = store.Add("192.168.0.142", "A");
        var removed = store.Add("192.168.0.143", "B");

        Assert.True(store.Remove(removed.Id));
        Assert.False(store.Remove(removed.Id));
        Assert.Equal(new[] { kept }, Open().All());
    }

    [Fact]
    public void ItShallStartEmptyFromABrokenFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ not json");

        Assert.Empty(Open().All());
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
