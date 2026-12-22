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
    [InlineData("builtin:apple", "apple")]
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
        Assert.False(JetKVM.Desktop.Core.CardPictures.IsOwned("builtin:apple"));

    [Theory]
    [InlineData(null, "apple", "builtin:apple")]        // Automatic picks the matching art
    [InlineData(null, "omarchy", "builtin:omarchy")]
    [InlineData("", "apple", "builtin:apple")]
    [InlineData(null, "server", "builtin:server")]
    [InlineData(null, null, "builtin:kvm")]              // no icon = KVM
    [InlineData("none", "apple", null)]                 // explicitly no picture
    [InlineData("builtin:omarchy", "apple", "builtin:apple")]  // art can't be moved to another OS
    [InlineData("builtin:omarchy", "server", "builtin:server")]
    [InlineData(null, "mac", "builtin:allinone")]        // old key
    [InlineData(@"C:\p\me.png", "apple", @"C:\p\me.png")]
    public void CardArt_ResolvesAutomaticNoneAndExplicit(string? choice, string? icon, string? shown) =>
        Assert.Equal(shown, CardArt.Resolve(choice, icon));

    [Theory]
    [InlineData("builtin:apple", null, CardArt.DefaultArtOpacity)]
    [InlineData(@"C:\p\me.png", null, CardArt.DefaultPictureOpacity)]
    [InlineData("builtin:apple", 0.25, 0.25)]
    [InlineData(@"C:\p\me.png", 0.0, CardArt.DefaultPictureOpacity)] // out of range: default
    public void CardArt_OpacityDefaultsByKind(string picture, double? chosen, double expected) =>
        Assert.Equal(expected, CardArt.Opacity(picture, chosen));

    [Fact]
    public void EveryIconHasArt_AndEveryArtIsForARealIcon()
    {
        foreach (var kind in DeviceIcons.Kinds) Assert.NotNull(CardArt.ForIcon(kind.Key));
        foreach (var os in OsIcons.All) Assert.NotNull(CardArt.ForIcon(os.Key));
        foreach (var art in CardArt.All) Assert.Equal(art.Key, DeviceIcons.KindOf(art.Key).Key);
    }
}