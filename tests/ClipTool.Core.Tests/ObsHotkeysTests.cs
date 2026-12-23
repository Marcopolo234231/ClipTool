namespace ClipTool.Core.Tests;

/// <summary>Prüft, ob ClipTool erkennt, dass eine Taste in OBS schon belegt ist (sonst gäbe es doppelte Clips).</summary>
public class ObsHotkeysTests : IDisposable
{
    private const int F8 = 0x77, F10 = 0x79;
    private readonly string _dir = Directory.CreateTempSubdirectory("cliptool-obs-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    // So schreibt OBS die Datei: JSON in einer Zeile, Zeilenumbrüche als \n
    private const string Ini = "\uFEFF[General]\r\nName=Mein Profil\r\n\r\n[Hotkeys]\r\n" +
        "ReplayBuffer={\\n    \"ReplayBuffer.Save\": [\\n        {\\n            \"key\": \"OBS_KEY_F8\"\\n        }\\n    ]\\n}\r\n" +
        "OBSBasic.StartRecording={\"bindings\":[{\"control\":true,\"key\":\"OBS_KEY_F10\"}]}\r\n" +
        "OBSBasic.StopRecording={\"bindings\":[]}\r\n" +
        "Kaputt={\"bindings\":[\r\n\r\n[Output]\r\nMode=Advanced\r\n";

    private static List<string> Find(int vk, HotkeyModifiers mods, params string[] names)
        => ObsHotkeys.Parse(Ini).FindConflicts(vk, mods, names);

    [Fact]
    public void Gleiche_Taste_fuer_Clip_wird_erkannt()
        => Assert.Equal(new[] { ObsHotkeys.SaveReplay }, Find(F8, HotkeyModifiers.None, ObsHotkeys.SaveReplay));

    [Fact]
    public void Andere_Taste_oder_andere_Funktion_ist_kein_Konflikt()
    {
        Assert.Empty(Find(F10, HotkeyModifiers.None, ObsHotkeys.SaveReplay));
        Assert.Empty(Find(F8, HotkeyModifiers.None, ObsHotkeys.StartRecord, ObsHotkeys.StopRecord));
    }

    [Fact]
    public void OBS_reagiert_auch_mit_zusaetzlichen_Zusatztasten()
        => Assert.Single(Find(F8, HotkeyModifiers.Control, ObsHotkeys.SaveReplay));

    [Fact]
    public void Fehlende_Zusatztaste_ist_kein_Konflikt()
    {
        Assert.Empty(Find(F10, HotkeyModifiers.None, ObsHotkeys.StartRecord));
        Assert.Equal(new[] { ObsHotkeys.StartRecord },
            Find(F10, HotkeyModifiers.Control, ObsHotkeys.StartRecord, ObsHotkeys.StopRecord));
    }

    [Theory]
    [InlineData("OBS_KEY_A", 0x41)]
    [InlineData("OBS_KEY_1", 0x31)]
    [InlineData("OBS_KEY_NUM5", 0x65)]
    [InlineData("OBS_KEY_F24", 0x87)]
    [InlineData("OBS_KEY_NUMPLUS", 0x6B)]
    [InlineData("OBS_KEY_NONE", null)]
    [InlineData("Quatsch", null)]
    public void Tastennamen(string name, int? vk) => Assert.Equal(vk, ObsHotkeys.ToVirtualKey(name));

    [Fact]
    public void Profil_wird_ueber_den_Namen_gefunden()
    {
        var profiles = Path.Combine(_dir, "obs-studio", "basic", "profiles");
        Directory.CreateDirectory(Path.Combine(profiles, "Untitled"));
        Directory.CreateDirectory(Path.Combine(profiles, "Mein_Profil"));
        File.WriteAllText(Path.Combine(profiles, "Untitled", "basic.ini"), "[General]\nName=Unbenannt\n");
        var file = Path.Combine(profiles, "Mein_Profil", "basic.ini");
        File.WriteAllText(file, Ini);

        var folders = ObsHotkeys.ProfileFolders(_dir, null);
        Assert.Equal(file, ObsHotkeys.FindProfileFile("Mein Profil", folders));
        Assert.Null(ObsHotkeys.FindProfileFile("Gibt es nicht", folders));
    }

    [Fact]
    public void Portables_OBS_wird_zuerst_angeschaut()
    {
        var obs = Path.Combine(_dir, "OBS");
        Directory.CreateDirectory(obs);
        var exe = Path.Combine(obs, "bin", "64bit", "obs64.exe");
        Assert.Single(ObsHotkeys.ProfileFolders(_dir, exe));

        File.WriteAllText(Path.Combine(obs, "portable_mode.txt"), "");
        var folders = ObsHotkeys.ProfileFolders(_dir, exe);
        Assert.Equal(Path.Combine(obs, "config", "obs-studio", "basic", "profiles"), folders[0]);
        Assert.Equal(2, folders.Count);
    }

    [Fact]
    public void Pause_und_Profilwechsel_werden_gemeldet()
    {
        static string Pause(string state) => "{\"op\":5,\"d\":{\"eventType\":\"RecordStateChanged\",\"eventData\":" +
            "{\"outputActive\":false,\"outputState\":\"" + state + "\",\"outputPath\":null}}}";
        var paused = new List<bool>();
        var records = 0;
        string? profile = null;
        using var obs = new ObsWebSocketClient();
        obs.RecordPauseChanged += paused.Add;
        obs.RecordStateChanged += (_, _) => records++;
        obs.ProfileChanged += p => profile = p;

        obs.HandleMessage(Pause("OBS_WEBSOCKET_OUTPUT_PAUSED"));
        obs.HandleMessage(Pause("OBS_WEBSOCKET_OUTPUT_RESUMED"));
        obs.HandleMessage("{\"op\":5,\"d\":{\"eventType\":\"CurrentProfileChanged\",\"eventData\":{\"profileName\":\"Stream\"}}}");

        Assert.Equal(new[] { true, false }, paused);
        Assert.Equal(0, records); // Pause ist kein Stopp
        Assert.Equal("Stream", profile);
    }
}
