using System.Text.Json;

namespace JetKVM.Desktop.Native;

/// <summary>Target keyboard LEDs from JetKVM HID RPC 0x32 or getKeyboardLedState.</summary>
internal readonly record struct KeyboardLedState(bool NumLock, bool CapsLock, bool ScrollLock)
{
    public const byte NumLockMask = 1 << 0;
    public const byte CapsLockMask = 1 << 1;
    public const byte ScrollLockMask = 1 << 2;

    public static KeyboardLedState FromHid(byte bits) => new(
        (bits & NumLockMask) != 0,
        (bits & CapsLockMask) != 0,
        (bits & ScrollLockMask) != 0);

    public static bool TryParse(JsonElement element, out KeyboardLedState state)
    {
        state = default;
        if (element.ValueKind != JsonValueKind.Object) return false;
        if (!element.TryGetProperty("caps_lock", out _) && !element.TryGetProperty("num_lock", out _))
            return false;
        state = new KeyboardLedState(
            Flag(element, "num_lock"),
            Flag(element, "caps_lock"),
            Flag(element, "scroll_lock"));
        return true;
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
