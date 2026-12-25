<#
.SYNOPSIS
    Launches two Unrailed! windows (Host + Client) on a single PC using OnRailed's local 127.0.0.1 TCP Loopback PhotonBridge.
.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/launch-loopback-mp.ps1
    powershell -NoProfile -ExecutionPolicy Bypass -File scripts/launch-loopback-mp.ps1 -Clients 2 -Port 29456
#>
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Unrailed",
    [int]$Port = 29456,
    [int]$Clients = 1,
    [int]$DelaySeconds = 3
)

$ErrorActionPreference = "Stop"

$exePath = Join-Path $GameDir "UnrailedGame.exe"
if (-not (Test-Path $exePath)) {
    throw "UnrailedGame.exe not found at: $exePath"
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
    # Prevent SteamAPI_RestartAppIfNecessary from relaunching through Steam (which would strip env vars)
    $psi.EnvironmentVariables["SteamAppId"] = "1016920"
    $psi.EnvironmentVariables["SteamGameId"] = "1016920"
    $proc = [System.Diagnostics.Process]::Start($psi)
    Write-Host "[Loopback] Started $Role (PID=$($proc.Id), Port=$Port, Log=onrailed\logs\latest-loopback-$Role.log)"
    return $proc
}

Write-Host "=== OnRailed 1-PC Loopback Multiplayer Launcher ==="
Write-Host "Endpoint : 127.0.0.1:$Port"
Write-Host "Usage    : 1) In the [LOOPBACK HOST] window, open Online -> Host/Create Game."
Write-Host "           2) In the [LOOPBACK CLIENT] window, open Online -> Join (any code or Quick Join)."
Write-Host "Logs     : $GameDir\onrailed\logs\latest-loopback-host.log"
Write-Host "           $GameDir\onrailed\logs\latest-loopback-client.log"
Write-Host ""

Start-LoopbackInstance "host" | Out-Null

for ($i = 1; $i -le $Clients; $i++) {
    Start-Sleep -Seconds $DelaySeconds
    $role = if ($i -eq 1) { "client" } else { "client$i" }
    Start-LoopbackInstance $role | Out-Null
}
