using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using JetKVM.Desktop.Core;
using Wpf.Ui.Controls;

namespace JetKVM.Desktop.Views;

public sealed record DeviceIconKind(string Key, string Label, SymbolRegular Symbol);

public sealed record DeviceIconColor(string Key, string Label, Color From, Color To)
{
    public Brush Brush => new LinearGradientBrush(From, To, new Point(0, 0), new Point(1, 1));
}

/// <summary>The icons and tile colours a device can show, to tell machines apart at a glance.</summary>
public static class DeviceIcons
{
    public static readonly IReadOnlyList<DeviceIconKind> Kinds =
    [
        new("kvm", "KVM (default)", SymbolRegular.DesktopKeyboard24),
        new("desktop", "Desktop PC", SymbolRegular.Desktop24),
        new("tower", "Tower PC", SymbolRegular.DesktopTower24),
        new("mac", "Mac", SymbolRegular.DesktopMac24),
        new("laptop", "Laptop", SymbolRegular.Laptop24),
        new("server", "Server", SymbolRegular.Server24),
        new("nas", "NAS / storage", SymbolRegular.HardDrive24),
        new("database", "Database server", SymbolRegular.Database24),
        new("network", "Router / network", SymbolRegular.Router24),
        new("sbc", "Mini PC / board", SymbolRegular.DeveloperBoard24),
        new("media", "TV / media player", SymbolRegular.Tv24),
        new("gaming", "Gaming PC / console", SymbolRegular.Games24),
        new("lab", "Lab / test machine", SymbolRegular.Beaker24),
        new("workstation", "Dev workstation", SymbolRegular.Code24),
        new("cloud", "Hypervisor / VM host", SymbolRegular.CloudDesktop24),
        new("home", "Home", SymbolRegular.Home24),
        new("office", "Office", SymbolRegular.Building24),
        new("tools", "Workbench", SymbolRegular.WrenchScrewdriver24),
    ];

    public static readonly IReadOnlyList<DeviceIconColor> Colors =
    [
        new("blue", "Blue", C(0x1E5ADC), C(0x0A2A6E)),
        new("teal", "Teal", C(0x0E9F9A), C(0x064E4B)),
        new("green", "Green", C(0x2E9E48), C(0x13471F)),
        new("amber", "Amber", C(0xD98A0B), C(0x6B3F02)),
        new("red", "Red", C(0xD13C3C), C(0x5E1414)),
        new("pink", "Pink", C(0xD6458F), C(0x5C1438)),
        new("purple", "Purple", C(0x7B4BDB), C(0x341A6E)),
        new("slate", "Slate", C(0x5A6478), C(0x232934)),
    ];

    public static DeviceIconKind KindOf(string? key) => Kinds.FirstOrDefault(k => k.Key == key) ?? Kinds[0];

    public static DeviceIconColor ColorOf(string? key) => Colors.FirstOrDefault(c => c.Key == key) ?? Colors[0];

    /// <summary>Loads a picture without locking the file; null if it's missing or unreadable.</summary>
    public static ImageSource? LoadImage(string? path, int decodeWidth = 128)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't load icon picture {path}", ex);
            return null;
        }
    }

    /// <summary>Renders the device's tile to a bitmap, for the session window's taskbar icon.</summary>
    public static ImageSource RenderTile(Device device, int pixels = 64)
    {
        var view = new DeviceIconView { Width = pixels, Height = pixels };
        view.Show(device.Icon, device.IconColor, device.IconImage);
        view.Measure(new Size(pixels, pixels));
        view.Arrange(new Rect(0, 0, pixels, pixels));
        view.UpdateLayout();
        var rtb = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(view);
        rtb.Freeze();
        return rtb;
    }

    private static Color C(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}

/// <summary>A rounded tile with the device's icon on its colour, or its picture.</summary>
public sealed class DeviceIconView : Border
{
    public static readonly DependencyProperty DeviceProperty = DependencyProperty.Register(
        nameof(Device), typeof(Device), typeof(DeviceIconView),
        new PropertyMetadata(null, (d, e) =>
        {
            var v = (DeviceIconView)d;
            var device = e.NewValue as Device;
            v.Show(device?.Icon, device?.IconColor, device?.IconImage);
        }));

    public DeviceIconView()
    {
        Width = Height = 44;
        Show(null, null, null);
    }

    public Device? Device
    {
        get => (Device?)GetValue(DeviceProperty);
        set => SetValue(DeviceProperty, value);
    }

    public void Show(string? icon, string? color, string? imagePath)
    {
        var size = double.IsNaN(Width) ? 44 : Width;
        CornerRadius = new CornerRadius(Math.Round(size * 0.23));
        ClipToBounds = true;
        if (DeviceIcons.LoadImage(imagePath, (int)Math.Max(64, size * 2)) is { } image)
        {
            Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            Child = null;
            return;
        }
        Background = DeviceIcons.ColorOf(color).Brush;
        Child = new SymbolIcon
        {
            Symbol = DeviceIcons.KindOf(icon).Symbol,
            FontSize = Math.Round(size * 0.5),
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == WidthProperty && IsInitialized) Show(Device?.Icon, Device?.IconColor, Device?.IconImage);
    }
}
