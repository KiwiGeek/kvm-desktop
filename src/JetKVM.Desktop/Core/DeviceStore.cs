using System.IO;
using System.Text.Json;

namespace JetKVM.Desktop.Core;

/// <summary>Persists the device list as JSON under %LOCALAPPDATA%\JetKVMDesktop.</summary>
public sealed class DeviceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();

    public static DeviceStore Default { get; } = new(AppPaths.DevicesFile);

    public DeviceStore(string path) => _path = path;

    public event EventHandler? Changed;

    public List<Device> Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) return [];
                var json = File.ReadAllText(_path);
                return JsonSerializer.Deserialize<List<Device>>(json, JsonOptions) ?? [];
            }
            catch (Exception ex)
            {
                Log.Error("Failed to read device list", ex);
                return [];
            }
        }
    }

    public void Save(IEnumerable<Device> devices)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(devices.ToList(), JsonOptions));
            File.Move(tmp, _path, overwrite: true);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Upsert(Device device)
    {
        var all = Load();
        var i = all.FindIndex(d => d.Id == device.Id);
        if (i >= 0) all[i] = device; else all.Add(device);
        Save(all);
    }

    public void Remove(Guid id)
    {
        var all = Load();
        foreach (var d in all.Where(d => d.Id == id)) DeviceIconFiles.Delete(d.IconImage);
        all.RemoveAll(d => d.Id == id);
        Save(all);
    }

    /// <summary>Finds a device by name, host/IP, or id (case-insensitive).</summary>
    public Device? Find(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        var t = target.Trim();
        var all = Load();
        if (Guid.TryParse(t, out var id) && all.FirstOrDefault(d => d.Id == id) is { } byId) return byId;
        var byName = all.FirstOrDefault(d => string.Equals(d.Name, t, StringComparison.OrdinalIgnoreCase));
        if (byName != null) return byName;
        Uri? wanted = null;
        try { wanted = Device.BuildBaseUri(t); } catch (UriFormatException) { }
        return all.FirstOrDefault(d =>
            string.Equals(d.Host.Trim().TrimEnd('/'), t.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
            (wanted != null && SafeBase(d) is { } b && Uri.Compare(b, wanted, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0) ||
            (wanted != null && SafeBase(d) is { } b2 && string.Equals(b2.Host, wanted.Host, StringComparison.OrdinalIgnoreCase) && b2.Port == wanted.Port));
    }

    private static Uri? SafeBase(Device d)
    {
        try { return d.BaseUri; } catch (UriFormatException) { return null; }
    }
}
