@echo off
chcp 65001 >nul
title ClipTool bauen
cd /d "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo.
    echo Das .NET SDK fehlt. Installier es mit:
    echo     winget install Microsoft.DotNet.SDK.8
    echo Danach dieses Fenster schliessen und die Datei nochmals starten.
    echo.
    pause
    exit /b 1
)

echo ClipTool wird gebaut ...
echo.

rem Falls ClipTool noch laeuft, kann die exe nicht ersetzt werden
tasklist /FI "IMAGENAME eq ClipTool.exe" | find /I "ClipTool.exe" >nul
if not errorlevel 1 (
    echo ClipTool laeuft noch. Bitte zuerst beenden: Rechtsklick auf das Symbol unten rechts, dann Beenden.
    echo.
    pause
    exit /b 1
)

dotnet publish "src\ClipTool\ClipTool.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -o "App"
if errorlevel 1 (
    echo.
    echo ============================================================
    echo  Beim Bauen gab es Fehler. Schick den Text oben an Claude.
    echo ============================================================
    echo.
    pause
    exit /b 1
)

echo.
echo gebaut > "App\build.stamp"
echo Fertig! ClipTool liegt im Ordner "App" und startet jetzt.
start "" "App\ClipTool.exe"
timeout /t 3 >nul
