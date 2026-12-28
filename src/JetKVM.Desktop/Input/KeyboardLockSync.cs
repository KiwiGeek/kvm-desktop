using System.Runtime.InteropServices;

namespace JetKVM.Desktop.Input;

/// <summary>
/// Reads and sets this PC's Caps Lock and Num Lock lights. Injected toggles are tagged so the
/// session can ignore them instead of sending them to the target.
/// </summary>
internal static class KeyboardLockSync
{
    public static bool CapsLockOn => (NativeMethods.GetKeyState(NativeMethods.VK_CAPITAL) & 1) != 0;

    public static bool NumLockOn => (NativeMethods.GetKeyState(NativeMethods.VK_NUMLOCK) & 1) != 0;

    public static (bool Caps, bool Num) Read() => (CapsLockOn, NumLockOn);

    public static bool IsLockKey(int vk) => vk is NativeMethods.VK_CAPITAL or NativeMethods.VK_NUMLOCK;

    public static bool IsOurInjectedLock(RawKey key) =>
        key.Injected && key.ExtraInfo == NativeMethods.LockSyncExtraInfo && IsLockKey(key.Vk);

    /// <summary>True when either lock light differs from the target.</summary>
    public static (bool Caps, bool Num) NeedsToggle(bool localCaps, bool localNum, bool targetCaps, bool targetNum) =>
        (localCaps != targetCaps, localNum != targetNum);

    public static void Apply(bool capsLock, bool numLock)
    {
        SetLock(NativeMethods.VK_CAPITAL, scan: 0x3A, extended: false, capsLock);
        SetLock(NativeMethods.VK_NUMLOCK, scan: 0x45, extended: true, numLock);
    }

    private static void SetLock(int vk, ushort scan, bool extended, bool on)
    {
        if (((NativeMethods.GetKeyState(vk) & 1) != 0) == on) return;
        uint flags = extended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;
        Send(vk, scan, flags);
        Send(vk, scan, flags | NativeMethods.KEYEVENTF_KEYUP);
    }

    private static void Send(int vk, ushort scan, uint flags)
    {
        var input = new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    wScan = scan,
                    dwFlags = flags,
                    dwExtraInfo = NativeMethods.LockSyncExtraInfo,
                },
            },
        };
        NativeMethods.SendInput(1, [input], Marshal.SizeOf<NativeMethods.INPUT>());
    }
}
