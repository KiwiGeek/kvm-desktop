using System.Runtime.InteropServices;

namespace JetKVM.Desktop.Core;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>A connected monitor.</summary>
/// <param name="Number">The N in \\.\DISPLAYN: usually the number Windows Settings shows for the display.</param>
/// <param name="DeviceName">GDI device name, e.g. \\.\DISPLAY2.</param>
/// <param name="FriendlyName">Monitor model from its EDID, e.g. "DELL U2720Q" (may be empty).</param>
public sealed record DisplayInfo(int Number, string DeviceName, string FriendlyName, PixelRect Bounds, PixelRect WorkArea, bool IsPrimary)
{
    public string Label =>
        $"Display {Number}" + (FriendlyName.Length > 0 ? $" — {FriendlyName}" : "") +
        $" ({Bounds.Width}×{Bounds.Height}{(IsPrimary ? ", primary" : "")})";
}

/// <summary>
/// Lists monitors and resolves a user's display choice ("2", "primary", "DELL U2720Q", "\\.\DISPLAY2").
/// </summary>
public static class Displays
{
    public const string Primary = "primary";

    public static IReadOnlyList<DisplayInfo> GetAll()
    {
        var names = FriendlyNames();
        var list = new List<DisplayInfo>();
        MonitorEnumProc proc = (hMonitor, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(hMonitor, ref mi))
            {
                var device = mi.szDevice ?? "";
                var number = ParseNumber(device) ?? list.Count + 1;
                list.Add(new DisplayInfo(number, device, names.GetValueOrDefault(device, ""),
                    mi.rcMonitor.ToPixelRect(), mi.rcWork.ToPixelRect(), (mi.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        };
        EnumDisplayMonitors(0, 0, proc, 0);
        GC.KeepAlive(proc);
        list.Sort((a, b) => a.Number.CompareTo(b.Number));
        return list;
    }

    /// <summary>The display a choice refers to, or null if the choice is empty or matches nothing.</summary>
    public static DisplayInfo? Find(string? spec, IReadOnlyList<DisplayInfo> displays)
    {
        var s = spec?.Trim() ?? "";
        if (s.Length == 0) return null;
        if (s.Equals(Primary, StringComparison.OrdinalIgnoreCase) || s.Equals("main", StringComparison.OrdinalIgnoreCase))
            return displays.FirstOrDefault(d => d.IsPrimary) ?? displays.FirstOrDefault();
        if (int.TryParse(s, out var n))
            return displays.FirstOrDefault(d => d.Number == n);
        return displays.FirstOrDefault(d => d.DeviceName.Equals(s, StringComparison.OrdinalIgnoreCase))
            ?? displays.FirstOrDefault(d => d.FriendlyName.Equals(s, StringComparison.OrdinalIgnoreCase))
            ?? displays.FirstOrDefault(d => d.FriendlyName.Length > 0 && d.FriendlyName.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    public static DisplayInfo? Find(string? spec) => string.IsNullOrWhiteSpace(spec) ? null : Find(spec, GetAll());

    /// <summary>How a choice reads in the UI: "Display 2", "the primary display", or the name as typed.</summary>
    public static string Describe(string spec) =>
        spec.Equals(Primary, StringComparison.OrdinalIgnoreCase) ? "the primary display"
        : int.TryParse(spec, out var n) ? $"Display {n}"
        : $"\"{spec}\"";

    internal static int? ParseNumber(string deviceName)
    {
        const string prefix = @"\\.\DISPLAY";
        return deviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(deviceName.AsSpan(prefix.Length), out var n) ? n : null;
    }

    // ------------------------------------------------------------------ friendly names (EDID model)

    private static unsafe Dictionary<string, string> FriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out var pathCount, out var modeCount) != 0) return result;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            fixed (DISPLAYCONFIG_PATH_INFO* pp = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* mp = modes)
            {
                if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, pp, ref modeCount, mp, 0) != 0) return result;
            }
            for (var i = 0; i < pathCount; i++)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                source.header.size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME);
                source.header.adapterId = paths[i].sourceAdapterId;
                source.header.id = paths[i].sourceId;
                if (DisplayConfigGetDeviceInfo(&source.header) != 0) continue;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                target.header.size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME);
                target.header.adapterId = paths[i].targetAdapterId;
                target.header.id = paths[i].targetId;
                if (DisplayConfigGetDeviceInfo(&target.header) != 0) continue;

                var gdi = new string(source.viewGdiDeviceName);
                var friendly = new string(target.monitorFriendlyDeviceName);
                if (gdi.Length > 0 && friendly.Length > 0) result.TryAdd(gdi, friendly);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Pre-Windows 7: no names, numbers still work.
        }
        return result;
    }

    // ------------------------------------------------------------------ interop

    private const int MONITORINFOF_PRIMARY = 1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixelRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    // Only the fields we read; offsets per wingdi.h (72 bytes).
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        [FieldOffset(0)] public LUID sourceAdapterId;
        [FieldOffset(8)] public uint sourceId;
        [FieldOffset(20)] public LUID targetAdapterId;
        [FieldOffset(28)] public uint targetId;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public fixed char viewGdiDeviceName[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        public fixed char monitorFriendlyDeviceName[64];
        public fixed char monitorDevicePath[128];
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdc, nint lprcMonitor, nint dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern unsafe int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, DISPLAYCONFIG_PATH_INFO* pathArray,
        ref uint numModeInfoArrayElements, DISPLAYCONFIG_MODE_INFO* modeInfoArray, nint currentTopologyId);

    [DllImport("user32.dll")]
    private static extern unsafe int DisplayConfigGetDeviceInfo(DISPLAYCONFIG_DEVICE_INFO_HEADER* requestPacket);
}
