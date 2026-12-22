using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Tests;

public class DisplayTests
{
    private static readonly IReadOnlyList<DisplayInfo> Setup =
    [
        new(1, @"\\.\DISPLAY1", "DELL U2720Q", new(0, 0, 3840, 2160), new(0, 0, 3840, 2112), IsPrimary: false),
        new(2, @"\\.\DISPLAY2", "Odyssey G9", new(3840, 0, 8960, 1440), new(3840, 0, 8960, 1392), IsPrimary: true),
        new(5, @"\\.\DISPLAY5", "", new(-1920, 0, 0, 1080), new(-1920, 0, 0, 1040), IsPrimary: false),
    ];

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("5", 5)]
    [InlineData(" 2 ", 2)]
    [InlineData("primary", 2)]
    [InlineData("PRIMARY", 2)]
    [InlineData("main", 2)]
    [InlineData(@"\\.\display5", 5)]
    [InlineData("dell u2720q", 1)]
    [InlineData("Odyssey", 2)]
    public void Find_MatchesNumberNameAndPrimary(string spec, int expected)
    {
        Assert.Equal(expected, Displays.Find(spec, Setup)?.Number);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("LG")]
    public void Find_ReturnsNullForNothingOrMissing(string? spec)
    {
        Assert.Null(Displays.Find(spec, Setup));
    }

    [Fact]
    public void Find_PrimaryFallsBackToFirstWhenNoneFlagged()
    {
        var noPrimary = Setup.Select(d => d with { IsPrimary = false }).ToList();
        Assert.Equal(1, Displays.Find("primary", noPrimary)?.Number);
    }

    [Theory]
    [InlineData(@"\\.\DISPLAY1", 1)]
    [InlineData(@"\\.\DISPLAY12", 12)]
    [InlineData("WinDisc", null)]
    public void ParseNumber(string device, int? expected) => Assert.Equal(expected, Displays.ParseNumber(device));

    [Fact]
    public void Label_ShowsNumberNameSizeAndPrimary()
    {
        Assert.Equal("Display 2 — Odyssey G9 (5120×1440, primary)", Setup[1].Label);
        Assert.Equal("Display 5 (1920×1080)", Setup[2].Label);
    }

    [Fact]
    public void GetAll_ReturnsTheConnectedDisplays()
    {
        var all = Displays.GetAll();
        Assert.NotEmpty(all);
        Assert.Single(all, d => d.IsPrimary);
        Assert.All(all, d => Assert.True(d.Bounds.Width > 0 && d.Bounds.Height > 0));
    }
}
