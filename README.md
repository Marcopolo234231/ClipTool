# ClipTool

> 🤖 **Dieses Projekt wurde komplett mit Claude (der KI von Anthropic) gebaut.** Der ganze Code, das Design und diese Anleitung sind von Claude geschrieben. Ich habe gesagt, was ich will, getestet und Fehler zurückgemeldet. Wenn etwas nicht geht, mach gerne ein Issue auf.

Ein Clip-Programm für Windows im Stil von Medal. **OBS** nimmt im Hintergrund auf (Replay-Puffer mit getrennten Tonspuren pro App), und **ClipTool** macht den Rest: OBS starten, Popup „Clip gespeichert“, Bibliothek, Editor mit Lautstärke pro Spur, Export und ein Recap, wie lange du was gespielt hast.

Alles bleibt auf deinem PC, ausser du schaltest die Google-Drive-Ablage ein (standardmässig aus). ClipTool selbst hat kein Konto und keine Cloud. Seine einzige Verbindung ins Internet ist die Update-Suche. Dabei wird nur auf GitHub nachgeschaut, ob es eine neue Version gibt, und die kann man in den Einstellungen auch ausschalten.

## Installieren

1. Unter [Releases](../../releases/latest) die Datei `ClipTool-win-x64.zip` herunterladen.
2. In einen Ordner entpacken, z.B. `Dokumente\ClipTool`, aber nicht in „Programme“, weil sich ClipTool beim Update selbst ersetzt. Der Ordner bleibt bei Updates derselbe, ClipTool ersetzt nur die Dateien darin.
3. `ClipTool.exe` starten. Falls Windows SmartScreen meckert: „Weitere Informationen“ → „Trotzdem ausführen“. Das kommt, weil die App nicht kostenpflichtig signiert ist.

.NET musst du nicht installieren, das ist schon im ZIP drin.

**Was du sonst noch brauchst:**

- **Windows 10 (ab Version 2004) oder Windows 11**
- **OBS Studio ab Version 28**: https://obsproject.com
- **FFmpeg** (für Vorschaubilder, Editor und Export): ClipTool fragt beim ersten Start, ob es FFmpeg installieren soll. Oder selbst in der Eingabeaufforderung: `winget install Gyan.FFmpeg`

## OBS einrichten

1. **WebSocket einschalten:** OBS → Werkzeuge → WebSocket-Servereinstellungen → „WebSocket-Server aktivieren“ anhaken. Bei „Verbindungsinfo anzeigen“ siehst du Port und Passwort. Die trägst du in ClipTool unter Einstellungen → OBS ein und drückst auf „Verbindung testen“.
2. **Desktop-Audio ausschalten:** Einstellungen → Audio → Desktop-Audio auf „Deaktiviert“, sonst ist der Ton doppelt.
3. **Ton pro App:** Unter Quellen auf + klicken und für jede App eine „Application Audio Capture (BETA)“ anlegen (Spiel, Discord, Spotify …). Fürs Spiel geht auch eine „Spielaufnahme“ mit „Audio aufnehmen“ angehakt, dann wird das Spiel automatisch erkannt.
4. **Spuren zuteilen:** Im Audiomixer auf das Zahnrad → „Erweiterte Audioeigenschaften“. Spur 1 bei allen Quellen anhaken (das ist der Gesamtmix), und dazu jede Quelle auf ihre eigene Spur legen, z.B. Spiel = 2, Discord = 3, Spotify = 4, Mikrofon = 5.
5. **Ausgabe:** Einstellungen → Ausgabe → Ausgabemodus „Erweitert“. Im Tab „Aufnahme“ die Spuren 1–5 anhaken, als Format MP4 oder Hybrid-MP4 wählen und als Encoder den deiner Grafikkarte nehmen (NVENC, AMD HW oder QuickSync, am besten H.264).
6. **Replay-Puffer:** Im Tab „Wiederholungspuffer“ aktivieren und die Länge einstellen, z.B. 60 Sekunden.
7. **Hotkey:** In OBS unter Einstellungen → Hotkeys → „Wiederholung speichern“, z.B. F8. Oder stattdessen in ClipTool unter Einstellungen → Clip und Replay-Puffer. Ist an beiden Orten dieselbe Taste eingestellt, wird der Clip trotzdem nur einmal gespeichert.
8. In ClipTool unter Einstellungen → Tonspuren die Namen der Spuren eintragen.

Danach öffnet ClipTool OBS automatisch im Hintergrund und startet den Replay-Puffer. Im Spiel F8 drücken, und schon ist der Clip gespeichert.

## Was ClipTool kann

- **Hintergrund:** Läuft im Tray (unten rechts). Das X versteckt nur das Fenster, Beenden und „Neu starten“ gehen per Rechtsklick auf das Symbol, neu starten auch mit dem Knopf neben „Einstellungen“. Optional startet es mit Windows. Beim Beenden schliesst ClipTool auch OBS (abschaltbar unter Einstellungen → OBS). Läuft noch eine Aufnahme oder ein Stream, fragt es zuerst.
- **Popup:** Wenn du einen Clip speicherst, erscheint oben links „Clip gespeichert“ mit dem Spielnamen. Das Popup ist für Aufnahmen unsichtbar, landet also nicht im nächsten Clip. Bei Spielen im exklusiven Vollbild kann Windows keine Popups zeigen, darum dort „Randlos“ einstellen.
- **Bibliothek:** Clips mit Vorschaubild, Spiel, Datum, Länge und Anzahl Spuren. Filter nach Spiel, Sammlung oder Favoriten. Rechtsklick: Bearbeiten, Umbenennen, Favorit, Sammlungen, Für Discord kopieren, In den Papierkorb.
- **Highlight-Video:** In der Bibliothek mehrere Clips auswählen und „Zusammenfügen“. Reihenfolge mit Pfeilen ändern, auf Wunsch weiche Übergänge (0.5 s). Der Ton kommt mit.
- **Editor:** Jeder offene Clip ist ein eigener Tab im Hauptfenster. Aufgebaut wie eine Schnitt-App am Handy: grosse Vorschau, Zeitleiste mit Bildern, Werkzeuge unten. „Teilen“ (Taste S) setzt einen Schnitt, dann ein Stück anklicken und löschen (Entf) oder das Tempo ändern (25 % bis 200 %, mit Ton). Rückgängig mit Strg+Z. Kürzen, Zuschneiden (9:16, 1:1, 4:5, 16:9, frei), Drehen, Text und eigenes Logo erscheinen erst, wenn man das Werkzeug anklickt. Jede Tonspur hat unter der Zeitleiste einen eigenen Stumm-Knopf, die Lautstärke (0–400 %, im Feld ohne Obergrenze) ist unter „Ton“, dort lassen sich Spuren auch für alle Clips stummschalten (oder nach Spurnummer in den Einstellungen unter „Tonspuren“). Bild für Bild vor und zurück (Tasten , und . oder Strg+Pfeil). Export als MP4, GIF, MP3 oder passend für Discord.
- **Export:** MP4 mit gemischtem Ton (zum Teilen), „Speichern …“ (als Kopie oder übers Original, das alte Original kommt in den Papierkorb; Tonspuren getrennt lassen oder zu einer mischen), nur Ton als MP3, und „Für Discord“ (wird so klein gerechnet, dass es unters Upload-Limit passt, und landet direkt in der Zwischenablage → in Discord Strg+V).
- **Screenshots:** Per Hotkey (Standard F9), OBS speichert ein Bild der aktuellen Szene.
- **Hotkeys und Knöpfe:** Clip speichern, Screenshot, Aufnahme starten/stoppen, Aufnahme pausieren und Replay-Puffer ein/aus gehen per Knopf links, im Tray-Menü oder mit einer eigenen Taste. ClipTool liest dafür die Hotkeys aus deinem OBS-Profil (nur lesen) und überlässt OBS die Tasten, die dort schon dasselbe machen.
- **Recap:** Wie lange du welches Spiel gespielt hast und wie viele Clips du gemacht hast. Gezählt wird nur die Zeit, in der ein Spiel im Vordergrund ist, nicht wie lange ClipTool offen war.
- **Profil:** Name, Profilbild und Statistik, nur lokal oder auf Wunsch über Google Drive auf allen deinen PCs.
- **Anpassen:** Eigener Menüpunkt für das Aussehen: sechs Farbschemas (auch ein helles), eigene Hintergrund- und Akzentfarbe, eigener App-Name, eigenes App-Bild und Verknüpfungen. Farben ändern sich sofort.
- **Discord-Status (Rich Presence):** In deinem Discord-Profil steht „Spielt ClipTool“ und darunter z.B. „Nimmt auf · Valorant“, „Schneidet Clips im Editor“ oder „Spielt Valorant · Replay-Puffer aktiv“. Läuft nur über die Discord-App auf deinem PC, ohne Server. Wenn kein Spiel offen ist, kann dort auch ein eigener Text stehen (z.B. „Chillt“). Alles unter Einstellungen → Screenshot und Discord.

### Platz sparen mit Google Drive

ClipTool kann neue Clips zu Google Drive hochladen und nach einer Woche vom PC löschen. In der Bibliothek bleiben sie sichtbar (mit einer Wolke) und lassen sich weiter öffnen, laden dann aber aus dem Internet.

1. [Google Drive für den PC](https://support.google.com/drive/answer/10838124) installieren, anmelden und in den Einstellungen „Dateien streamen“ wählen
2. Damit Discord nicht laggt: dort unter „Erweiterte Einstellungen“ die Upload-Rate begrenzen. Halbe Leitung = Upload in Mbit/s mal 62,5 (bei 40 Mbit/s also 2500 KB/s)
3. In ClipTool unter Einstellungen → Google Drive „Suchen“ drücken, einschalten und speichern. Die Anzahl Tage ist einstellbar

Vom PC gelöscht wird ein Clip nur, wenn Google Drive den Upload bestätigt hat und die Prüfsumme stimmt, und zwar ohne Papierkorb. Kann ClipTool das nicht erkennen, bleibt der Clip liegen. Exporte und Screenshots werden nicht hochgeladen.

**Clip per Link teilen:** Rechtsklick auf einen hochgeladenen Clip → „Link kopieren (Google Drive)“. Beim ersten Mal musst du den Ordner „Geteilt“ bei Google für „Jeder mit dem Link“ freigeben, ClipTool öffnet ihn dafür im Browser. Nur Clips, die du so teilst, kommen in diesen Ordner. „Nicht mehr teilen“ holt einen Clip wieder heraus.

### Dasselbe Profil auf mehreren PCs

ClipTool kann dein Profil über dein eigenes Google Drive auf allen PCs gleich halten. Standardmässig ist das aus.

1. Auf jedem PC [Google Drive für den PC](https://support.google.com/drive/answer/10838124) mit demselben Google-Konto anmelden
2. In ClipTool unter Einstellungen → „Mehrere PCs“ einschalten und speichern, zuerst auf dem PC mit dem richtigen Profil
3. Auf den anderen PCs dasselbe machen. ClipTool findet das Profil und fragt, welches gelten soll

- **Überall gleich:** Name, Bilder, Design, Hotkeys, Popup, Discord, Logo, Editor-Vorgaben und Spielerkennung. Es gilt immer die letzte Änderung
- **Zusammengezählt:** Spielzeit und Anzahl Clips im Recap, auch wenn ClipTool auf zwei PCs gleichzeitig läuft
- **Pro PC getrennt:** Ordner, OBS (das WebSocket-Passwort kommt nie zu Google), Tonspuren, Autostart, Verknüpfungen und die Clips selbst

Die Daten liegen in deinem Drive im Ordner `ClipTool-Profil`. Die Einstellungen von vorher hebt jeder PC als `settings-vor-abgleich.json` in `%AppData%\ClipTool` auf.

### Eigener Name und eigenes Bild in Discord

Statt „Spielt ClipTool“ kann dort auch dein eigener Name mit deinem Bild stehen:

1. https://discord.com/developers/applications öffnen und mit Discord anmelden (oder in ClipTool den Knopf „Discord-Entwicklerseite öffnen“ nehmen)
2. **New Application** klicken, als Namen eingeben, was in Discord stehen soll, Bedingungen annehmen, **Create**
3. Unter **Rich Presence → Art Assets** dein Bild hochladen und ihm genau den Namen `logo` geben, speichern (das ist das grosse Bild im Status; das „App Icon“ allein zeigt Discord dort nicht)
4. Die **Application ID** (lange Zahl) kopieren
5. In ClipTool unter Einstellungen → Screenshot und Discord ins Feld „Eigener Name und Bild in Discord“ einfügen und speichern

Die ID ist nicht geheim. Feld leer lassen = normale ClipTool-Anzeige.

## Wo die Daten liegen

- Einstellungen, Profil, Statistik und Clip-Infos: `%AppData%\ClipTool`
- Vorschaubilder und Zwischendateien: `%LocalAppData%\ClipTool\cache`
- Fehler-Log: `%AppData%\ClipTool\log.txt`

Deine Clips bleiben, wo OBS sie speichert. Exporte landen im Unterordner `Exportiert`, Screenshots in `Screenshots`.

## Selbst bauen

Du brauchst das [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (`winget install Microsoft.DotNet.SDK.8`). Danach im Projektordner einen Doppelklick auf `ClipTool bauen und starten.bat` machen, und die App landet im Ordner `App`.

Neue Versionen werden automatisch gebaut: Wenn sich auf `main` die `<Version>` in `src/ClipTool/ClipTool.csproj` ändert, erstellt GitHub Actions ein neues Release, und die Apps finden es beim nächsten Start.

## Lizenz

MIT, siehe [LICENSE](LICENSE). Mach damit, was du willst.
