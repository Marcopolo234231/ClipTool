using System.Windows.Input;
using ClipTool.Core;

namespace ClipTool.Services;

public enum HotkeyAction { Screenshot, Record, Clip, Replay, RecordPause }

/// <summary>
/// Alle globalen Hotkeys von ClipTool. Liegt dieselbe Taste in OBS schon auf derselben Funktion, belegt
/// ClipTool sie nicht. Sonst würden beide reagieren und z.B. ein Clip doppelt gespeichert.
/// </summary>
public sealed class HotkeyCenter : IDisposable
{
    private sealed class Slot
    {
        public required HotkeyAction Action { get; init; }
        public required string Label { get; init; }
        public required Func<string> Text { get; init; }
        public required Func<Task> Run { get; init; }
        /// <summary>OBS-Funktionen, die dasselbe machen: Name in der OBS-Datei → Name in den OBS-Einstellungen.</summary>
        public (string Id, string Label)[] Obs { get; init; } = Array.Empty<(string, string)>();
        public HotkeyManager? Manager;
        public string Status = "";
    }

    private readonly AppController _ctl;
    private readonly List<Slot> _slots;
    private bool _suspended;

    private string? _obsProfile;
    private string? _obsFile;
    private DateTime _obsFileTime;
    private ObsHotkeys? _obsHotkeys;

    public HotkeyCenter(AppController ctl)
    {
        _ctl = ctl;
        // Reihenfolge = Vorrang, falls zweimal dieselbe Taste eingestellt ist
        _slots = new()
        {
            new() { Action = HotkeyAction.Screenshot, Label = "Screenshot", Text = () => ctl.Settings.ScreenshotHotkey, Run = ctl.TakeScreenshotAsync },
            new()
            {
                Action = HotkeyAction.Record, Label = "Aufnahme", Text = () => ctl.Settings.RecordHotkey, Run = ctl.ToggleRecordAsync,
                Obs = new[] { (ObsHotkeys.StartRecord, "Aufnahme starten"), (ObsHotkeys.StopRecord, "Aufnahme beenden") },
            },
            new()
            {
                Action = HotkeyAction.Clip, Label = "Clip", Text = () => ctl.Settings.ClipHotkey, Run = ctl.SaveClipAsync,
                Obs = new[] { (ObsHotkeys.SaveReplay, "Wiederholung speichern") },
            },
            new()
            {
                Action = HotkeyAction.Replay, Label = "Replay-Puffer", Text = () => ctl.Settings.ReplayHotkey,
                Run = () => ctl.ToggleReplayAsync(announce: true),
                Obs = new[] { (ObsHotkeys.StartReplay, "Wiederholungspuffer starten"), (ObsHotkeys.StopReplay, "Wiederholungspuffer beenden") },
            },
            new()
            {
                Action = HotkeyAction.RecordPause, Label = "Pause", Text = () => ctl.Settings.RecordPauseHotkey, Run = ctl.ToggleRecordPauseAsync,
                Obs = new[] { (ObsHotkeys.PauseRecord, "Aufnahme pausieren"), (ObsHotkeys.UnpauseRecord, "Aufnahme fortsetzen") },
            },
        };
    }

    /// <summary>Zeile für die Einstellungen: aktiv, aus oder warum es nicht geht.</summary>
    public string Describe(HotkeyAction action)
    {
        var slot = _slots.First(s => s.Action == action);
        if (string.IsNullOrWhiteSpace(slot.Text())) return "Hotkey ist aus.";
        return slot.Status != "" ? slot.Status : "Aktiv: " + slot.Text();
    }

    /// <summary>Hotkeys kurz loslassen (z.B. während man in den Einstellungen eine neue Taste wählt).</summary>
    public void Suspend()
    {
        _suspended = true;
        foreach (var s in _slots) s.Manager?.Unregister();
    }

    /// <summary>Geänderte Tasten übernehmen, ausser man wählt gerade eine neue (dann passiert es danach).</summary>
    public void Refresh()
    {
        if (!_suspended) Apply();
    }

    /// <summary>Alle Hotkeys (neu) registrieren.</summary>
    public void Apply()
    {
        _suspended = false;
        // Zuerst alle loslassen, damit man Tasten untereinander tauschen kann
        foreach (var s in _slots) s.Manager?.Unregister();
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _slots)
        {
            var old = s.Status;
            try { s.Status = Register(s, used); }
            catch (Exception ex) { s.Status = "⚠ Hotkey-Fehler: " + ex.Message; }
            if (s.Status != "" && s.Status != old) Log.Write($"Hotkey {s.Label}: {s.Status}");
        }
    }

    private string Register(Slot slot, Dictionary<string, string> used)
    {
        var text = slot.Text();
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (!HotkeyManager.TryParse(text, out var mods, out var key)) return $"⚠ „{text}“ ist keine gültige Taste.";
        if (!used.TryAdd(HotkeyManager.Format(mods, key), slot.Label))
            return $"⚠ „{text}“ ist hier schon für {used[HotkeyManager.Format(mods, key)]} eingestellt. Nimm eine andere Taste.";

        var conflicts = _obsHotkeys?.FindConflicts(KeyInterop.VirtualKeyFromKey(key), ToObs(mods), slot.Obs.Select(o => o.Id));
        if (conflicts is { Count: > 0 })
        {
            var names = string.Join(" und ", slot.Obs.Where(o => conflicts.Contains(o.Id)).Select(o => $"„{o.Label}“"));
            var missing = slot.Obs.Where(o => !conflicts.Contains(o.Id)).Select(o => o.Label).FirstOrDefault();
            return missing == null
                ? $"Aktiv: {text} (über OBS, dort liegt die Taste auch auf {names}). Es passiert also nur einmal."
                : $"⚠ „{text}“ liegt in OBS nur auf {names}. Leg sie in OBS auch auf „{missing}“, oder nimm hier eine andere Taste.";
        }

        slot.Manager ??= new HotkeyManager();
        if (!slot.Manager.Register(text, () => OnPressed(slot)))
            return $"⚠ „{text}“ konnte nicht belegt werden (wird schon von einem anderen Programm benutzt?).";
        if (slot.Obs.Length > 0 && _ctl.ObsConnected && _obsHotkeys == null)
            return $"Aktiv: {text}. ⚠ Die Hotkeys von OBS konnten nicht gelesen werden. Nimm hier eine andere Taste als in OBS, sonst passiert es doppelt.";
        return "";
    }

    private void OnPressed(Slot slot)
    {
        // Wurde die Taste gerade eben in OBS belegt? Dann hat OBS schon reagiert.
        if (RefreshObsHotkeys() && slot.Manager?.IsRegistered != true) return;
        _ = slot.Run();
    }

    // ================= Hotkeys aus OBS =================

    /// <summary>Welches Profil in OBS gerade aktiv ist (beim Verbinden und wenn man es wechselt).</summary>
    public void SetObsProfile(string? profile)
    {
        _obsProfile = profile;
        _obsFile = null;
        _obsHotkeys = null;
        if (!RefreshObsHotkeys() && !_suspended) Apply();
    }

    /// <summary>Liest die OBS-Hotkeys neu, wenn sich die Datei geändert hat. True = neu gelesen und angewendet.</summary>
    public bool RefreshObsHotkeys()
    {
        if (string.IsNullOrEmpty(_obsProfile)) return false;
        try
        {
            _obsFile ??= ObsHotkeys.FindProfileFile(_obsProfile, ObsHotkeys.ProfileFolders(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ObsLauncher.FindObs(_ctl.Settings.ObsPath)));
            if (_obsFile == null) return false;
            var time = File.GetLastWriteTimeUtc(_obsFile);
            if (_obsHotkeys != null && time == _obsFileTime) return false;
            _obsHotkeys = ObsHotkeys.Parse(File.ReadAllText(_obsFile));
            _obsFileTime = time;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // OBS schreibt gerade → beim nächsten Mal
        }
        if (!_suspended) Apply();
        return true;
    }

    private static HotkeyModifiers ToObs(ModifierKeys m)
    {
        var r = HotkeyModifiers.None;
        if (m.HasFlag(ModifierKeys.Shift)) r |= HotkeyModifiers.Shift;
        if (m.HasFlag(ModifierKeys.Control)) r |= HotkeyModifiers.Control;
        if (m.HasFlag(ModifierKeys.Alt)) r |= HotkeyModifiers.Alt;
        if (m.HasFlag(ModifierKeys.Windows)) r |= HotkeyModifiers.Windows;
        return r;
    }

    public void Dispose()
    {
        foreach (var s in _slots) s.Manager?.Dispose();
    }
}
