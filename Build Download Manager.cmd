@echo off
rem Double-click after a pull: stops the App, builds the web page and the App, starts the App again. PowerShell below.
set "DM_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression ((Get-Content -LiteralPath $env:DM_SELF | Select-Object -Skip 7) -join [Environment]::NewLine)"
if errorlevel 1 pause
exit /b

$ErrorActionPreference = 'Stop'
$root = Split-Path $env:DM_SELF
$appDir = Join-Path $root 'app\DownloadManager.App'
$webDir = Join-Path $root 'web'
$exe = Join-Path $appDir 'bin\Release\net10.0\DownloadManager.App.exe'

function Step($text) { Write-Host ''; Write-Host "== $text" -ForegroundColor Cyan }
function Fail($text) { Write-Host ''; Write-Host $text -ForegroundColor Red; exit 1 }

foreach ($tool in 'npm', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { Fail "$tool isn't installed (or isn't on PATH), so nothing was built." }
}

# Port and token from the App's settings (5179 by default). The token stays in this script: it asks the App to quit.
$settings = if ($env:SettingsPath) { $env:SettingsPath } else { Join-Path $env:APPDATA 'DownloadManager\settings.json' }
$port = 5179
$token = $null
if (Test-Path -LiteralPath $settings) {
    $saved = Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
    if ($saved.Port) { $port = $saved.Port }
    $token = $saved.Token
}

# 1. Stop this folder's App: Windows can't replace the files of a running exe, so a build would keep the old App.
Step 'Stopping the App'
$running = @(Get-Process -Name 'DownloadManager.App' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) })
if ($running.Count -eq 0) { Write-Host 'It was not running.' }
$asked = $false
if ($running.Count -gt 0 -and $token) {
    # Asks it to quit, as its tray icon's Quit does (it has no window to close).
    try {
        $null = Invoke-WebRequest -UseBasicParsing -Method Post "http://127.0.0.1:$port/api/app/quit" -Headers @{ 'X-Token' = $token } -TimeoutSec 5
        $asked = $true
    } catch {}
}
foreach ($p in $running) {
    Write-Host "Stopping it (process $($p.Id)). Downloads in progress become Paused; resume them from the list."
    # A quit it was asked for stops it cleanly; otherwise (or after 10 s) it's stopped.
    if (-not ($asked -and $p.WaitForExit(10000))) {
        # Its yt-dlp/ffmpeg runs first, so they don't keep partial files open.
        Get-CimInstance Win32_Process -Filter "ParentProcessId = $($p.Id)" -ErrorAction SilentlyContinue |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        Stop-Process -Id $p.Id -Force
        $null = $p.WaitForExit(5000)
    }
}
$others = @(Get-Process -Name 'DownloadManager.App' -ErrorAction SilentlyContinue)
if ($others.Count -gt 0) {
    Fail "A Download Manager App is still running (process $($others.Id -join ', ')), maybe from another folder. Close it, then run this again."
}

# 2. The web page (the download list): packages when needed, then the build into the App's wwwroot.
Step 'Building the web page'
Push-Location $webDir
try {
    $stamp = Join-Path $webDir 'node_modules\.package-lock.json'
    if (-not (Test-Path $stamp) -or (Get-Item 'package-lock.json').LastWriteTime -gt (Get-Item $stamp).LastWriteTime) {
        npm ci
        if ($LASTEXITCODE -ne 0) { Fail 'npm ci failed (see above). Nothing was started.' }
    }
    npm run build
    if ($LASTEXITCODE -ne 0) { Fail 'The web page did not build (see above). Nothing was started.' }
} finally { Pop-Location }

# 3. The App.
Step 'Building the App'
dotnet build (Join-Path $root 'app\DownloadManager.slnx') -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { Fail 'The App did not build (see above). Nothing was started.' }

# 4. Start it again (it registers itself with Chrome as it starts) and wait for the side panel's page.
Step 'Starting the App'
$app = Start-Process $exe -ArgumentList '--StartedBy=launcher' -WorkingDirectory $appDir -PassThru
$null = $app.Handle # keeps ExitCode readable once it exits
$panel = "http://127.0.0.1:$port/panel"
$ready = $false
foreach ($i in 1..40) {
    try { if ((Invoke-WebRequest -UseBasicParsing $panel -TimeoutSec 3).StatusCode -eq 200) { $ready = $true; break } } catch {}
    if ($app.HasExited) { break }
    Start-Sleep -Milliseconds 500
}
if (-not $ready) {
    $log = Join-Path (Split-Path $settings) 'logs\app.log'
    Fail "The App was built but did not answer on $panel. Its log says why: $log"
}

Write-Host ''
Write-Host "Done: the App is running on http://127.0.0.1:$port/ (its icon is in the notification area)." -ForegroundColor Green
Write-Host 'If the Extension changed, reload it on chrome://extensions, then close and reopen the side panel.'
