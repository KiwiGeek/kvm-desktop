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
}
