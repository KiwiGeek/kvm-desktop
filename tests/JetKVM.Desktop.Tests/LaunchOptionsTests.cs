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
    [InlineData(new[] { "192.168.1.50" }, "192.168.1.50", false)]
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
    [InlineData("jetkvm://192.168.1.50", "192.168.1.50", false)]
    [InlineData("jetkvm://192.168.1.50/", "192.168.1.50", false)]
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
    [InlineData("--display")]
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

    [Theory]
    [InlineData(new[] { "kvm", "--display", "2" }, "2")]
    [InlineData(new[] { "-c", "kvm", "-f", "-d", "primary" }, "primary")]
    [InlineData(new[] { "--display=DELL U2720Q", "kvm" }, "DELL U2720Q")]
    [InlineData(new[] { "/monitor", "3", "kvm" }, "3")]
    [InlineData(new[] { "kvm" }, null)]
    [InlineData(new[] { "kvm", "--display=" }, null)]
    public void ParsesDisplay(string[] args, string? display)
    {
        var o = LaunchOptions.Parse(args);
        Assert.False(o.ShowHelp);
        Assert.Equal("kvm", o.Target);
        Assert.Equal(display, o.Display);
    }

    [Theory]
    [InlineData("jetkvm://kvm/?fullscreen=1&display=2", true, "2")]
    [InlineData("jetkvm://kvm?display=DELL%20U2720Q", false, "DELL U2720Q")]
    [InlineData("jetkvm://kvm?monitor=primary&fs=1", true, "primary")]
    [InlineData("jetkvm://kvm?display=", false, null)]
    public void ParsesDisplayInUrls(string url, bool fullscreen, string? display)
    {
        var o = LaunchOptions.Parse([url]);
        Assert.Equal("kvm", o.Target);
        Assert.Equal(fullscreen, o.Fullscreen);
        Assert.Equal(display, o.Display);
    }

    [Fact]
    public void CommandLineDisplay_WinsOverNothingInUrl()
    {
        var o = LaunchOptions.Parse(["--display", "3", "jetkvm://kvm?fullscreen=1"]);
        Assert.Equal("3", o.Display);
        Assert.True(o.Fullscreen);
    }

    [Fact]
    public void BuildUrl_WithDisplay_RoundTrips()
    {
        var url = LaunchOptions.BuildUrl("Lab", fullscreen: true, display: "LG HDR 4K");
        var o = LaunchOptions.Parse([url]);
        Assert.Equal("Lab", o.Target);
        Assert.True(o.Fullscreen);
        Assert.Equal("LG HDR 4K", o.Display);
    }
}