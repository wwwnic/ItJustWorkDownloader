@echo off
rem Double-click: starts the App (if it isn't running yet) and opens its page. The lines below "exit /b" are PowerShell.
set "DM_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression ((Get-Content -LiteralPath $env:DM_SELF | Select-Object -Skip 7) -join [Environment]::NewLine)"
if errorlevel 1 pause
exit /b

$appDir = Join-Path (Split-Path $env:DM_SELF) 'app\DownloadManager.App'
$exe = Join-Path $appDir 'bin\Release\net10.0\DownloadManager.App.exe'

# Port from the App's settings (5179 by default)
$settings = if ($env:SettingsPath) { $env:SettingsPath } else { Join-Path $env:APPDATA 'DownloadManager\settings.json' }
$port = 5179
if (Test-Path -LiteralPath $settings) {
    $saved = (Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).Port
    if ($saved) { $port = $saved }
}
$url = "http://127.0.0.1:$port/"

function Test-App {
    try { (Invoke-WebRequest -UseBasicParsing $url -TimeoutSec 3).Content -match 'dm-token' } catch { $false }
}

if (Test-App) {
    Write-Host 'Download Manager is already running. Opening its page...'
    Start-Process $url
    exit 0
}
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host 'The App is not built yet. Run this first, in the "app" folder:'
    Write-Host '  dotnet build DownloadManager.slnx -c Release'
    exit 1
}

Write-Host 'Starting Download Manager...'
# Its window stays minimized in the taskbar; closing that window stops the App.
$app = Start-Process $exe -WorkingDirectory $appDir -WindowStyle Minimized -PassThru
$null = $app.Handle # keeps ExitCode readable once it exits
foreach ($i in 1..40) {
    if (Test-App) { Start-Process $url; exit 0 }
    # Exit code 3: another App (e.g. started by Chrome) is already starting; keep waiting for it.
    if ($app.HasExited -and $app.ExitCode -ne 3) { break }
    Start-Sleep -Milliseconds 500
}
Write-Host "Download Manager did not start on $url"
Write-Host 'To see why, run this file in a terminal:'
Write-Host "  cd `"$appDir`"; & `"$exe`""
exit 1
