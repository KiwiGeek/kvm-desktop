using System.IO;
using JetKVM.Desktop.Views;

namespace JetKVM.Desktop.Tests;

public class IconTests
{
    [Fact]
    public void EveryLogoParsesAndFitsItsBox()
    {
        Assert.NotEmpty(OsIcons.All);
        foreach (var os in OsIcons.All)
        {
            var g = System.Windows.Media.Geometry.Parse(os.PathData);
            Assert.False(g.Bounds.IsEmpty, os.Key);
            // Simple Icons draw in a 24×24 box.
            Assert.InRange(g.Bounds.Left, -0.5, 24.5);
            Assert.InRange(g.Bounds.Right, -0.5, 24.5);
            Assert.InRange(g.Bounds.Top, -0.5, 24.5);
            Assert.InRange(g.Bounds.Bottom, -0.5, 24.5);
        }
    }

    [Fact]
    public void IconKeysAreUnique()
    {
        var keys = DeviceIcons.Kinds.Select(k => k.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void UnknownKeysFallBackToDefault()
    {
        Assert.Equal("kvm", DeviceIcons.KindOf(null).Key);
        Assert.Equal("kvm", DeviceIcons.KindOf("no-such-icon").Key);
        Assert.Equal("ubuntu", DeviceIcons.KindOf("ubuntu").Key);
        Assert.Equal("allinone", DeviceIcons.KindOf("mac").Key); // old key still works
    }

    [Fact]
    public void FluentGlyph_KeepsSymbolsAboveFFFFWhole()
    {
        // WPF-UI's SymbolIcon truncates these to half a surrogate pair (blank/garbled icon).
        string? tower = null, server = null;
        var t = new Thread(() =>
        {
            tower = new FluentGlyph { Symbol = Wpf.Ui.Controls.SymbolRegular.DesktopTower24 }.Text;
            server = new FluentGlyph { Symbol = Wpf.Ui.Controls.SymbolRegular.Server24 }.Text;
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Equal(0xF011B, char.ConvertToUtf32(tower!, 0));
        Assert.Equal(2, tower!.Length);
        Assert.Equal(char.ConvertFromUtf32((int)Wpf.Ui.Controls.SymbolRegular.Server24), server);
    }

    [Theory]
    [InlineData("builtin:macos", "macos")]
    [InlineData("BUILTIN:Omarchy", "omarchy")]
    [InlineData("builtin:nope", null)]
    [InlineData(@"C:\pics\a.png", null)]
    [InlineData(null, null)]
    public void CardArt_FindsBuiltInReferences(string? reference, string? key) =>
        Assert.Equal(key, CardArt.Find(reference)?.Key);

    [Fact]
    public void CardArt_EveryEntryHasAnAsset()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JetKVM.Desktop", "Assets", "CardArt");
        foreach (var art in CardArt.All)
            Assert.True(File.Exists(Path.Combine(dir, art.Key + ".jpg")), art.Key);
    }

    [Fact]
    public void BuiltInArt_IsNeverDeletedAsAnOwnedPicture() =>
        Assert.False(JetKVM.Desktop.Core.CardPictures.IsOwned("builtin:macos"));
}