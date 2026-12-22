using System.IO;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Tests;

public class DeviceTests
{
    [Theory]
    [InlineData("192.168.1.50", "192.168.1.50", "http://192.168.1.50/")]
    [InlineData(" 192.168.1.50/ ", "192.168.1.50", "http://192.168.1.50/")]
    [InlineData("kvm.lan:8080", "kvm.lan:8080", "http://kvm.lan:8080/")]
    [InlineData("https://kvm.lan/", "https://kvm.lan", "https://kvm.lan/")]
    [InlineData("http://10.0.0.5:80", "http://10.0.0.5", "http://10.0.0.5/")]
    public void NormalizesHosts(string input, string normalized, string baseUri)
    {
        Assert.True(Device.TryNormalizeHost(input, out var n, out var error), error);
        Assert.Equal(normalized, n);
        Assert.Equal(baseUri, Device.BuildBaseUri(n).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://kvm")]
    [InlineData("http://")]
    public void RejectsBadHosts(string input)
    {
        Assert.False(Device.TryNormalizeHost(input, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Password_IsEncryptedAndRoundTrips()
    {
        var d = new Device();
        d.SetPassword("s3cret!");
        Assert.NotNull(d.ProtectedPassword);
        Assert.DoesNotContain("s3cret", d.ProtectedPassword);
        Assert.Equal("s3cret!", d.GetPassword());
        d.SetPassword("");
        Assert.Null(d.ProtectedPassword);
        Assert.Null(d.GetPassword());
    }

    [Fact]
    public void Store_FindsByNameHostAndId()
    {
        var path = Path.Combine(Path.GetTempPath(), $"jetkvm-test-{Guid.NewGuid():N}.json");
        try
        {
            var store = new DeviceStore(path);
            var a = new Device { Name = "Lab", Host = "192.168.1.50" };
            var b = new Device { Name = "Rack 2", Host = "https://kvm2.lan:8443" };
            store.Upsert(a);
            store.Upsert(b);

            Assert.Equal(a.Id, store.Find("lab")?.Id);
            Assert.Equal(a.Id, store.Find("192.168.1.50")?.Id);
            Assert.Equal(a.Id, store.Find("http://192.168.1.50/")?.Id);
            Assert.Equal(b.Id, store.Find("RACK 2")?.Id);
            Assert.Equal(b.Id, store.Find("kvm2.lan:8443")?.Id);
            Assert.Equal(b.Id, store.Find(b.Id.ToString())?.Id);
            Assert.Null(store.Find("192.168.1.51"));

            a.Name = "Lab A";
            store.Upsert(a);
            Assert.Equal(2, store.Load().Count);
            store.Remove(b.Id);
            Assert.Single(store.Load());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
