using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Input;
using ClipTool.Core;

namespace ClipTool.Services;

/// <summary>
/// Fängt Tasten ab, solange man in einem Hotkey-Feld ist. So kommt die Taste sicher im Feld an, auch wenn ein
/// anderes Programm sie belegt hat, und OBS macht beim Einstellen nicht gleich einen Clip.
/// Läuft nur, solange das Feld den Fokus hat. Es wird nichts mitgeschrieben.
/// </summary>
public sealed class KeyCapture : IDisposable
{
    private readonly TextBox _box;
    private readonly Action<ModifierKeys, Key> _pressed;
    private readonly Action _released;
    private readonly HookProc _proc; // Feld, damit der Garbage Collector den Rückruf nicht wegräumt
    private IntPtr _hook;
    private int _downVk;

    public KeyCapture(TextBox box, Action<ModifierKeys, Key> pressed, Action released)
    {
        _box = box;
        _pressed = pressed;
        _released = released;
        _proc = OnKey;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero) Log.Write("Tasten abfangen ging nicht, Fehler " + Marshal.GetLastWin32Error());
    }

    private IntPtr OnKey(int code, IntPtr wParam, IntPtr lParam)
    {
        // Zur Sicherheit: nie Tasten schlucken, wenn das Feld nicht wirklich aktiv ist
        if (code < 0 || !_box.IsKeyboardFocused) return CallNextHookEx(_hook, code, wParam, lParam);

        int vk = Marshal.ReadInt32(lParam);
        int msg = wParam.ToInt32();
        if (msg is WM_KEYUP or WM_SYSKEYUP)
        {
            if (vk == _downVk)
            {
                _downVk = 0;
                _box.Dispatcher.BeginInvoke(_released);
            }
        }
        else
        {
            var key = KeyInterop.KeyFromVirtualKey(vk);
            var mods = CurrentModifiers();
            if (key != Key.None && !IsPassThrough(mods, key))
            {
                // Beim Gedrückthalten nur einmal melden, aber alles schlucken
                if (vk != _downVk)
                {
                    _downVk = vk;
                    _box.Dispatcher.BeginInvoke(() => _pressed(mods, key));
                }
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Zusatztasten allein, Tab (weiter zum nächsten Feld, Alt+Tab) und Alt+F4 behalten ihre normale Wirkung.</summary>
    public static bool IsPassThrough(ModifierKeys mods, Key key)
        => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
               or Key.LWin or Key.RWin or Key.Tab
           || (key == Key.F4 && mods.HasFlag(ModifierKeys.Alt));

    private static ModifierKeys CurrentModifiers()
    {
        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;
        var m = ModifierKeys.None;
        if (Down(0x10)) m |= ModifierKeys.Shift;
        if (Down(0x11)) m |= ModifierKeys.Control;
        if (Down(0x12)) m |= ModifierKeys.Alt;
        if (Down(0x5B) || Down(0x5C)) m |= ModifierKeys.Windows;
        return m;
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private const int WH_KEYBOARD_LL = 13, WM_KEYUP = 0x0101, WM_SYSKEYUP = 0x0105;
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
