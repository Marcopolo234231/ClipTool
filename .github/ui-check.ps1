$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class U {
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f,uint x,uint y,uint d,UIntPtr e);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h,int x,int y,int w,int t,bool r);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Ansi)] public struct DM {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string n; public short a,b,size,extra; public int fields; public int px,py,o,fo; public short c,d,y,t,col; [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string f; public short lp; public int bpp,w,h,fl,fr,i1,i2,i3,i4,i5,i6,i7,i8; }
  [DllImport("user32.dll", CharSet=CharSet.Ansi)] public static extern int EnumDisplaySettings(string d,int m,ref DM dm);
  [DllImport("user32.dll", CharSet=CharSet.Ansi)] public static extern int ChangeDisplaySettings(ref DM dm,int f);
  public static int Res(int w,int h){ var d=new DM(); d.size=(short)Marshal.SizeOf(typeof(DM)); EnumDisplaySettings(null,-1,ref d); d.w=w; d.h=h; d.fields=0x180000; return ChangeDisplaySettings(ref d,0); }
}
"@
[U]::SetProcessDPIAware() | Out-Null
"Res: $([U]::Res(1600,1000)) / $([U]::Res(1920,1080))"
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; "$b"
mkdir shots, C:\clips, "$env:APPDATA\ClipTool" -Force | Out-Null
$env:Path = [Environment]::GetEnvironmentVariable('Path','Machine') + ';' + $env:Path
ffmpeg -loglevel error -y -f lavfi -i testsrc2=s=1280x720:r=30:d=20 -f lavfi -i "sine=300:d=20" -f lavfi -i "sine=500:d=20" -f lavfi -i "sine=900:d=20" -map 0 -map 1 -map 2 -map 3 -pix_fmt yuv420p C:\clips\Testclip.mp4
Copy-Item C:\clips\Testclip.mp4 C:\clips\Zweiter.mp4
@{ ClipFolder='C:\clips'; StartObsOnLaunch=$false; StartReplayBufferOnLaunch=$false; FfmpegPromptShown=$true; CheckForUpdates=$false; DiscordRichPresence=$false; AutoUpdateFromSource=$false; TrackNames=@('Mix (alles)','Spiel','Discord','Spotify','Mikrofon','Spur 6') } | ConvertTo-Json | Set-Content "$env:APPDATA\ClipTool\settings.json"
$p = Start-Process out\ClipTool.exe -PassThru
Start-Sleep 9
$p.Refresh(); $h = $p.MainWindowHandle
[U]::MoveWindow($h,0,0,[Math]::Min(1300,$b.Width),[Math]::Min(850,$b.Height - 40),$true) | Out-Null
[U]::SetForegroundWindow($h) | Out-Null
$n = 0
$codec = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$q = New-Object Drawing.Imaging.EncoderParameters 1; $q.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality),([long]55)
function Shot($name) { $script:n++; Start-Sleep -Milliseconds 900
  $s=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $s.Width,$s.Height; $g=[Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0,0,0,0,$bmp.Size); $cut=$bmp.Clone((New-Object Drawing.Rectangle 0,0,([Math]::Min(1300,$s.Width)),([Math]::Min(850,$s.Height))),$bmp.PixelFormat); $ms=New-Object IO.MemoryStream; $cut.Save($ms,$codec,$q); $t=[Convert]::ToBase64String($ms.ToArray()); $k="$('{0:00}' -f $script:n)-$name"; for ($i=0;$i -lt $t.Length;$i+=8000) { Write-Host "IMG|$k|$($t.Substring($i,[Math]::Min(8000,$t.Length-$i)))" } }
function Click($x,$y) { [U]::SetCursorPos($x,$y) | Out-Null; Start-Sleep -Milliseconds 120; [U]::mouse_event(2,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 60; [U]::mouse_event(4,0,0,0,[UIntPtr]::Zero); Start-Sleep -Milliseconds 350 }
$root = [Windows.Automation.AutomationElement]::FromHandle($h)
function Find($prop,$val) { $c = New-Object Windows.Automation.PropertyCondition $prop,$val; foreach ($e in $root.FindAll('Descendants',$c)) { if (-not $e.Current.IsOffscreen) { return $e } } }
function Card($i) { $c = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty),'0:20'; $r=$root.FindAll('Descendants',$c)[$i].Current.BoundingRectangle; Click ([int]($r.X+$r.Width/2-60)) ([int]($r.Y-40)) }
function ClickId($id,$fx=0.5) { $e = Find ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id; if (!$e) { "FEHLT: $id"; return }; $r=$e.Current.BoundingRectangle; Click ([int]($r.X+$r.Width*$fx)) ([int]($r.Y+$r.Height/2)) }
function ClickName($t) { $e = Find ([Windows.Automation.AutomationElement]::NameProperty) $t; if (!$e) { "FEHLT: $t"; return }; $r=$e.Current.BoundingRectangle; Click ([int]($r.X+$r.Width/2)) ([int]($r.Y+$r.Height/2)) }
function Bar($f) { $r=(Find ([Windows.Automation.AutomationElement]::NameProperty) 'Video').Current.BoundingRectangle; $w=(Find ([Windows.Automation.AutomationElement]::AutomationIdProperty) 'Tools').Current; $win=$root.Current.BoundingRectangle; $l=$win.X+20+150+10; $rr=$win.Right-20-10; Click ([int]($l+($rr-$l)*$f)) ([int]($r.Y+$r.Height/2)) }
Shot 'bibliothek'
Card 0; Start-Sleep 7; Shot 'editor'
ClickName 'Übersicht'; Shot 'uebersicht'
Card 1; Start-Sleep 7; Shot 'zweiter-tab'
Bar 0.3; ClickId 'SplitButton'; Bar 0.6; ClickId 'SplitButton'; Bar 0.45; Shot 'geteilt'
ClickId 'DeleteButton'; Shot 'geloescht'
ClickId 'TrimTool'; Shot 'kuerzen'
Bar 0.8; ClickId 'SpeedTool'; ClickName '50 %'; Shot 'tempo'
ClickId 'AudioTool'; Shot 'ton'
ClickId 'CropTool'; ClickName '9:16'; Shot 'zuschneiden'
ClickId 'RotateTool'; Shot 'drehen'
ClickId 'TextTool'; [System.Windows.Forms.SendKeys]::SendWait('Hallo so'); Shot 'text'
ClickId 'LogoTool'; Shot 'logo'
ClickId 'ExportButton'; Shot 'exportmenue'; [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
[System.Windows.Forms.SendKeys]::SendWait('{ESC}'); [System.Windows.Forms.SendKeys]::SendWait('^z'); Shot 'zurueck'
ClickId 'PlayButton'; Start-Sleep 3; Shot 'spielt'
[System.Windows.Forms.SendKeys]::SendWait('^w'); Shot 'tab-zu'
Get-ChildItem "$env:APPDATA\ClipTool" -Recurse -Filter *.log | Get-Content
Get-ChildItem "$env:LOCALAPPDATA\ClipTool" -Recurse -Filter *.log -ErrorAction SilentlyContinue | Get-Content
"Läuft noch: $(-not $p.HasExited)"
Stop-Process $p -Force; Start-Sleep 1
$f="$env:APPDATA\ClipTool\settings.json"; $j = Get-Content $f -Raw -Encoding UTF8 | ConvertFrom-Json; $j.Profile | Add-Member Theme 'light' -Force; $j | ConvertTo-Json -Depth 9 | Set-Content $f -Encoding UTF8
$p = Start-Process out\ClipTool.exe -PassThru; Start-Sleep 8; $p.Refresh(); $h=$p.MainWindowHandle
[U]::MoveWindow($h,0,0,1300,850,$true) | Out-Null; [U]::SetForegroundWindow($h) | Out-Null; Start-Sleep 1
$root = [Windows.Automation.AutomationElement]::FromHandle($h)
Card 0; Start-Sleep 5; ClickId 'AudioTool'; Shot 'hell-ton'; ClickId 'TrimTool'; Shot 'hell-kuerzen'
Stop-Process $p -Force
exit 0
