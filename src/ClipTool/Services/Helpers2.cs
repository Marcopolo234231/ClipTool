using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ClipTool.Core;
using NAudio.Wave;

namespace ClipTool.Services;

/// <summary>Datei in die Zwischenablage legen, so dass man sie z.B. in Discord mit Strg+V einfügen kann.</summary>
public static class ClipboardHelper
{
    public static void CopyFile(string path)
        => Retry(() => Clipboard.SetFileDropList(new StringCollection { path }),
            "Die Zwischenablage ist gerade blockiert. Die Datei liegt aber im Export-Ordner.");

    public static void CopyText(string text)
        => Retry(() => Clipboard.SetText(text), "Die Zwischenablage ist gerade blockiert. Versuch es nochmals.");

    private static void Retry(Action copy, string error)
    {
        // Die Zwischenablage ist manchmal kurz von einem anderen Programm blockiert → ein paar Mal probieren
        for (int i = 0; i < 5; i++)
        {
            try
            {
                copy();
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(100);
            }
        }
        throw new Exception(error);
    }
}

/// <summary>Spielt den kurzen "Pling" ab, wenn ein Clip gespeichert wurde.</summary>
public static class SoundPlayerHelper
{
    public static void PlayClipSound()
    {
        try
        {
            var file = Path.Combine(AppContext.BaseDirectory, "Assets", "clip.wav");
            if (!File.Exists(file)) return;
            var reader = new AudioFileReader(file) { Volume = 0.6f };
            var output = new WaveOutEvent();
            output.Init(reader);
            output.PlaybackStopped += (_, _) =>
            {
                output.Dispose();
                reader.Dispose();
            };
            output.Play();
        }
        catch (Exception ex)
        {
            Log.Write("Ton abspielen: " + ex.Message);
        }
    }
}

/// <summary>
/// Globale Tastenkombination (funktioniert auch, wenn ein Spiel im Vordergrund ist).
/// Nutzt ein unsichtbares Windows-Fenster, das nur Nachrichten empfängt.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;
    private const int HotkeyId = 0x4C54;

    private readonly HwndSource _source;
    private Action? _onPressed;
    private bool _registered;

    public HotkeyManager()
    {
        var p = new HwndSourceParameters("ClipToolHotkeys")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3), // HWND_MESSAGE: unsichtbar, nur für Nachrichten
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    /// <summary>Registriert z.B. "F9" oder "Ctrl+Shift+S". Gibt false zurück, wenn die Taste schon belegt ist.</summary>
    public bool Register(string text, Action onPressed)
    {
        Unregister();
        if (!TryParse(text, out var mods, out var key)) return false;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        _registered = RegisterHotKey(_source.Handle, HotkeyId, ToNative(mods) | MOD_NOREPEAT, vk);
        if (_registered) _onPressed = onPressed;
        return _registered;
    }

    public bool IsRegistered => _registered;

    public void Unregister()
    {
        if (_registered) UnregisterHotKey(_source.Handle, HotkeyId);
        _registered = false;
        _onPressed = null;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            _onPressed?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static uint ToNative(ModifierKeys m)
    {
        uint r = 0;
        if (m.HasFlag(ModifierKeys.Alt)) r |= MOD_ALT;
        if (m.HasFlag(ModifierKeys.Control)) r |= MOD_CONTROL;
        if (m.HasFlag(ModifierKeys.Shift)) r |= MOD_SHIFT;
        if (m.HasFlag(ModifierKeys.Windows)) r |= MOD_WIN;
        return r;
    }

    public static bool TryParse(string text, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "strg": mods |= ModifierKeys.Control; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "win": mods |= ModifierKeys.Windows; break;
                default:
                    if (!Enum.TryParse(raw, true, out key)) return false;
                    break;
            }
        }
        return key != Key.None;
    }

    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
