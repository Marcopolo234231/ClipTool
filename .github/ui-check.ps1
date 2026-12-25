$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]
$drive = 'C:\t\Meine Ablage'
New-Item -ItemType Directory -Force "$drive\Clips", C:\t\a\data, C:\t\b\data | Out-Null
$today = Get-Date -Format yyyy-MM-dd
function Utf8($path, $text) { [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $false)) }
function Setup($pc, $sync, $name, $theme, $avatar, $hotkey, $secs) {
  $s = @{ StartObsOnLaunch=$false; StartReplayBufferOnLaunch=$false; CheckForUpdates=$false; AutoUpdateFromSource=$false; FfmpegPromptShown=$true
    CloudFolder="$drive\Clips"; ProfileSyncEnabled=$sync; WebSocketPassword="geheim-$pc"; ClipHotkey=$hotkey
    Profile=@{ Name=$name; Theme=$theme; AvatarFile=$avatar; CreatedAt='2026-12-01T10:00:00' } }
  Utf8 "C:\t\$pc\data\settings.json" ($s | ConvertTo-Json -Depth 5)
  Utf8 "C:\t\$pc\data\stats.json" (@{ $today=@{ AppSeconds=$secs; BufferSeconds=0; Games=@{ 'Counter-Strike 2'=@{ PlaySeconds=$secs; ClipReadySeconds=0; Clips=2; Exe='cs2.exe' } } } } | ConvertTo-Json -Depth 6)
}
$bmp = New-Object Drawing.Bitmap 256,256; $g=[Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::OrangeRed); $bmp.Save('C:\t\a\data\avatar_20261225.png'); $g.Dispose()
Setup a $true 'Marc' 'forest' 'avatar_20261225.png' 'F8' 7200
Setup b $false 'Laptop' 'default' '' '' 3600
function Start-Pc($pc) { $env:CLIPTOOL_TEST_ROOT="C:\t\$pc"; $script:p = Start-Process C:\app\ClipTool.exe -PassThru; Start-Sleep 9 }
function All($cond) { $r=@(); foreach($w in $A::RootElement.FindAll('Children',(New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty,$p.Id)))) { $r += @($w.FindAll('Subtree',$cond)) }; $r }
function Named($n) { All (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty,$n)) }
function ById($n) { All (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty,$n)) | select -First 1 }
function Nav($n) { $w=[System.Windows.Automation.TreeWalker]::RawViewWalker
  foreach($e in (Named $n)) { $x=$e; while($x) { $pat=$null; if($x.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pat)) { $pat.Select(); Start-Sleep 2; return }; $x=$w.GetParent($x) } }
  throw "Nav $n nicht gefunden" }
function Click($n) { $b = Named $n | where { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button -and -not $_.Current.IsOffscreen } | select -Last 1
  if(!$b) { throw "Knopf $n fehlt" }; $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Shot($n) { $r=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $b=New-Object Drawing.Bitmap $r.Width,$r.Height; $g=[Drawing.Graphics]::FromImage($b); $g.CopyFromScreen(0,0,0,0,$b.Size)
  $ms=New-Object IO.MemoryStream; $b.Save($ms,[Drawing.Imaging.ImageFormat]::Jpeg); $t=[Convert]::ToBase64String($ms.ToArray()); Write-Host "IMG-BEGIN $n"; for($i=0;$i -lt $t.Length;$i+=4000){ Write-Host ('IMG ' + $t.Substring($i,[Math]::Min(4000,$t.Length-$i))) }; Write-Host 'IMG-END' }
function Text($id) { (ById $id).Current.Name }
try {
  Start-Pc a
  Nav 'Einstellungen'; Write-Host "A Status: $(Text 'ProfileSyncInfo')"
  Stop-Process $p -Force; Start-Sleep 2
  Get-ChildItem -Recurse "$drive\ClipTool-Profil" | % { Write-Host "DRIVE $($_.FullName) $($_.Length)" }

  Start-Pc b
  Nav 'Einstellungen'
  $c = ById 'ProfileSyncCheck'
  $c.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() 2>$null
  $c.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
  Click 'Speichern'; Start-Sleep 3
  Shot 'dialog'
  Click 'Ja'; Start-Sleep 8
  Write-Host "B Status: $(Text 'ProfileSyncInfo')"
  Write-Host "B Clip-Taste: $((ById 'ClipHotkeyBox').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value)"
  Shot 'einstellungen'
  # Speichern ohne Änderung darf das Übernommene nicht zurückdrehen
  Click 'Speichern'; Start-Sleep 5
  Nav 'Profil'; Write-Host "B Spielzeit: $(Text 'TotalPlay'), Clips: $(Text 'TotalClips')"
  Shot 'profil'
  $s = Get-Content C:\t\b\data\settings.json -Raw -Encoding UTF8 | ConvertFrom-Json
  Write-Host "B settings: Name=$($s.Profile.Name) Theme=$($s.Profile.Theme) Avatar=$($s.Profile.AvatarFile) Taste=$($s.ClipHotkey) Passwort=$($s.WebSocketPassword) Sync=$($s.ProfileSyncEnabled)"
  Write-Host "Backup: $(Test-Path C:\t\b\data\settings-vor-abgleich.json)"
  Stop-Process $p -Force; Start-Sleep 2

  Start-Pc a
  Nav 'Profil'; Write-Host "A Spielzeit: $(Text 'TotalPlay')"
  Stop-Process $p -Force
  Write-Host "Passwort im Drive: $([bool](Select-String -Path "$drive\ClipTool-Profil\*.json" -Pattern 'geheim' -Quiet))"
} catch { Write-Host "FEHLER $_ $($_.ScriptStackTrace)"; try { Shot 'fehler' } catch {}; $script:bad=1 }
foreach($x in 'a','b'){ Write-Host "--- log $x"; Get-Content "C:\t\$x\data\log.txt" -Encoding UTF8 -ErrorAction SilentlyContinue }
exit [int]$bad
