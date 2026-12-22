using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Tests;

public class LaunchOptionsTests
{
    [Fact]
    public void NoArgs_OpensDeviceList()
    {
        var o = LaunchOptions.Parse([]);
        Assert.Null(o.Target);
        Assert.False(o.ShowHelp);
    }

    [Theory]
    [InlineData(new[] { "10.10.35.106" }, "10.10.35.106", false)]
    [InlineData(new[] { "--connect", "Lab server" }, "Lab server", false)]
    [InlineData(new[] { "-c", "kvm", "-f" }, "kvm", true)]
    [InlineData(new[] { "--fullscreen", "--connect=kvm.lan" }, "kvm.lan", true)]
    [InlineData(new[] { "/connect", "kvm", "/fullscreen" }, "kvm", true)]
    public void ParsesTargetsAndFlags(string[] args, string target, bool fullscreen)
    {
        var o = LaunchOptions.Parse(args);
        Assert.False(o.ShowHelp);
        Assert.Equal(target, o.Target);
        Assert.Equal(fullscreen, o.Fullscreen);
    }

    [Theory]
    [InlineData("jetkvm://10.10.35.106", "10.10.35.106", false)]
    [InlineData("jetkvm://10.10.35.106/", "10.10.35.106", false)]
    [InlineData("jetkvm://Lab%20Server/?fullscreen=1", "Lab Server", true)]
    [InlineData("JETKVM://kvm?fs=true", "kvm", true)]
    [InlineData("jetkvm:kvm?fullscreen=0", "kvm", false)]
    public void ParsesUrls(string url, string target, bool fullscreen)
    {
        var o = LaunchOptions.Parse([url]);
        Assert.False(o.ShowHelp);
        Assert.Equal(target, o.Target);
        Assert.Equal(fullscreen, o.Fullscreen);
    }

    [Fact]
    public void BuildUrl_RoundTrips()
    {
        var url = LaunchOptions.BuildUrl("Lab Server #2", fullscreen: true);
        var o = LaunchOptions.Parse([url]);
        Assert.Equal("Lab Server #2", o.Target);
        Assert.True(o.Fullscreen);
    }

    [Theory]
    [InlineData("--bogus")]
    [InlineData("--connect")]
    public void BadArgs_ShowHelpWithError(string arg)
    {
        var o = LaunchOptions.Parse([arg]);
        Assert.True(o.ShowHelp);
        Assert.NotNull(o.Error);
    }

    [Fact]
    public void Help_HasNoError()
    {
        var o = LaunchOptions.Parse(["--help"]);
        Assert.True(o.ShowHelp);
        Assert.Null(o.Error);
    }
}
