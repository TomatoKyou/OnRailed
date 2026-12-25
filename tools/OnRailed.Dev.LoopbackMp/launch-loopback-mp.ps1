<#
.SYNOPSIS
    Launches two or more Unrailed! windows (Host + Client) on a single PC using the
    standalone OnRailed.Dev.LoopbackMp developer mod (127.0.0.1 TCP loopback).
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/OnRailed.Dev.LoopbackMp/launch-loopback-mp.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File tools/OnRailed.Dev.LoopbackMp/launch-loopback-mp.ps1 -Clients 2 -Port 29456
#>
param(
    [string]$GameDir = "",
    [int]$Port = 29456,
    [int]$Clients = 1,
    [int]$DelaySeconds = 3
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($GameDir)) {
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\Unrailed",
        "C:\Program Files\Steam\steamapps\common\Unrailed",
        "D:\SteamLibrary\steamapps\common\Unrailed",
        "E:\SteamLibrary\steamapps\common\Unrailed"
    )
    foreach ($c in $candidates) {
        if (Test-Path (Join-Path $c "UnrailedGame.exe")) {
            $GameDir = $c
            break
        }
    }
}

if ([string]::IsNullOrWhiteSpace($GameDir) -or -not (Test-Path (Join-Path $GameDir "UnrailedGame.exe"))) {
    throw "UnrailedGame.exe not found. Specify -GameDir '<path-to-Unrailed>'."
}

$exePath = Join-Path $GameDir "UnrailedGame.exe"
$modDir = Join-Path $GameDir "mods\onrailed_dev_loopback_mp"
if (-not (Test-Path (Join-Path $modDir "OnRailed.Dev.LoopbackMp.dll"))) {
    Write-Warning "Dev mod not found at '$modDir'. Build tools/OnRailed.Dev.LoopbackMp and copy OnRailed.Dev.LoopbackMp.dll + onrailed.mod.json into mods\onrailed_dev_loopback_mp\ first!"
}

if ($Clients -lt 1 -or $Clients -gt 3) {
    throw "-Clients must be between 1 and 3."
}

function Start-LoopbackInstance([string]$Role) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exePath
    $psi.WorkingDirectory = $GameDir
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables["ONRAILED_LOOPBACK"] = $Role
    $psi.EnvironmentVariables["ONRAILED_LOOPBACK_PORT"] = "$Port"
    # Generic core multi-instance tag for log & save container isolation ("host" keeps GameState\Modded)
    $psi.EnvironmentVariables["ONRAILED_INSTANCE_TAG"] = $Role
    # Prevent SteamAPI_RestartAppIfNecessary from relaunching through Steam (which would strip env vars)
    $psi.EnvironmentVariables["SteamAppId"] = "1016920"
    $psi.EnvironmentVariables["SteamGameId"] = "1016920"
    $proc = [System.Diagnostics.Process]::Start($psi)
    Write-Host "[Loopback] Started $Role (PID=$($proc.Id), Port=$Port, Log=onrailed\logs\latest-$Role.log)"
    return $proc
}

Write-Host "=== OnRailed 1-PC Loopback Multiplayer Launcher ==="
Write-Host "GameDir  : $GameDir"
Write-Host "Endpoint : 127.0.0.1:$Port"
Write-Host "Usage    : 1) In the [LOOPBACK HOST] window, open Online -> Host/Create Game."
Write-Host "           2) In the [LOOPBACK CLIENT] window, open Online -> Join (any code or Quick Join)."
Write-Host "Logs     : $GameDir\onrailed\logs\latest-host.log"
Write-Host "           $GameDir\onrailed\logs\latest-client.log"
Write-Host ""

Start-LoopbackInstance "host" | Out-Null

for ($i = 1; $i -le $Clients; $i++) {
    Start-Sleep -Seconds $DelaySeconds
    $role = if ($i -eq 1) { "client" } else { "client$i" }
    Start-LoopbackInstance $role | Out-Null
}
