using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Views;

public enum DeviceReachability { Checking, Online, Offline }

/// <summary>A device card in the main window.</summary>
public sealed class DeviceItem(Device device) : INotifyPropertyChanged
{
    private DeviceReachability _status = DeviceReachability.Checking;

    public Device Device { get; } = device;

    public string Name => Device.DisplayName;

    public string Host => Device.Host;

    /// <summary>The card's faded background picture, if any.</summary>
    public Brush? CardBrush { get; } = DeviceIcons.LoadImage(device.CardImage, 640) is { } image
        ? new ImageBrush(image) { Stretch = Stretch.UniformToFill }
        : null;

    public double CardImageOpacity => Device.CardImageOpacity is > 0 and <= 1 ? Device.CardImageOpacity : Device.DefaultCardImageOpacity;

    public DeviceReachability Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusBrush));
        }
    }

    public string StatusText => Status switch
    {
        DeviceReachability.Online => "Online",
        DeviceReachability.Offline => "Offline",
        _ => "Checking…",
    };

    public Brush StatusBrush => (Brush)Application.Current.Resources[Status switch
    {
        DeviceReachability.Online => "OnlineBrush",
        DeviceReachability.Offline => "OfflineBrush",
        _ => "PendingBrush",
    }];

    public string LastConnectedText
    {
        get
        {
            if (Device.LastConnected is not { } t) return "";
            var ago = DateTime.Now - t.ToLocalTime();
            return ago.TotalMinutes < 1 ? "· used just now"
                : ago.TotalHours < 1 ? $"· used {(int)ago.TotalMinutes} min ago"
                : ago.TotalDays < 1 ? $"· used {(int)ago.TotalHours} h ago"
                : ago.TotalDays < 30 ? $"· used {(int)ago.TotalDays} d ago"
                : $"· used {t.ToLocalTime():d}";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
