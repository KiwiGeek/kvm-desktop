using System.ComponentModel;
using System.Runtime.InteropServices;
using JetKVM.Desktop.Core;

namespace JetKVM.Desktop.Input;

public readonly record struct RawKey(int Vk, int ScanCode, bool Extended, bool Up, bool Injected, nint ExtraInfo = 0);

/// <summary>Something that wants keys while its window is in the foreground.</summary>
public interface IKeyboardSink
{
    /// <summary>The top-level window handle that must be in the foreground for this sink to get keys.</summary>
    nint WindowHandle { get; }

    /// <summary>Return true to swallow the key (Windows and the focused control never see it).</summary>
    bool OnKey(RawKey key);
}

/// <summary>
/// One process-wide WH_KEYBOARD_LL hook. It is the only way to stop Windows from acting on
/// Win, Win+X, Alt+Tab, Ctrl+Esc, ... before they reach the app, so they can be sent to the
/// target instead. Keys are routed to the sink whose window is in the foreground.
/// </summary>
public static class KeyboardHook
{
    private static readonly List<IKeyboardSink> Sinks = [];
    private static readonly NativeMethods.LowLevelKeyboardProc Proc = HookProc; // keep the delegate alive
    private static nint _hook;

    public static void Register(IKeyboardSink sink)
    {
        Sinks.Add(sink);
        if (_hook != 0) return;
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, Proc, NativeMethods.GetModuleHandle(null), 0);
        if (_hook == 0)
            Log.Error("SetWindowsHookEx failed", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    public static void Unregister(IKeyboardSink sink)
    {
        Sinks.Remove(sink);
        if (Sinks.Count > 0 || _hook == 0) return;
        NativeMethods.UnhookWindowsHookEx(_hook);
        _hook = 0;
    }

    private static nint HookProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && Sinks.Count > 0)
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                IKeyboardSink? target = null;
                foreach (var s in Sinks)
                    if (s.WindowHandle == fg) { target = s; break; }

                if (target != null)
                {
                    var k = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                    var key = new RawKey(
                        (int)k.vkCode,
                        (int)k.scanCode,
                        (k.flags & NativeMethods.LLKHF_EXTENDED) != 0,
                        (k.flags & NativeMethods.LLKHF_UP) != 0,
                        (k.flags & NativeMethods.LLKHF_INJECTED) != 0,
                        k.dwExtraInfo);
                    if (target.OnKey(key)) return 1;
                }
            }
            catch (Exception ex)
            {
                // Never let an exception escape a hook callback.
                Log.Error("Keyboard hook error", ex);
            }
        }
        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
