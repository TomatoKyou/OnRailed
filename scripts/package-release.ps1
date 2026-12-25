<#
.SYNOPSIS
    Builds, tests, and packages OnRailed release artifacts (installer zips, mod zips, NuGet SDK, SHA256SUMS).
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1
    powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1 -Version 0.1.0 -SkipTests
#>
[CmdletBinding()]
param(
    [string]$Version = "0.1.0",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipBuild,
    [switch]$SkipTests,
    [string[]]$BundledMods = @("time_rewind_wagon"),
    [string]$SymbolBindingPath = "C:\Program Files (x86)\Steam\steamapps\common\Unrailed\onrailed\bindings\13338815.json"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$distRoot = Join-Path $repoRoot "dist"
$nugetDir = Join-Path $distRoot "nuget"
$modsOutDir = Join-Path $distRoot "mods"

$modRegistry = @{
    "time_rewind_wagon" = @{
        ProjectDir = "mods\OnRailed.Mods.TimeRewindWagon"
        FolderName = "time_rewind_wagon"
        PackLabel  = "TimeRewindWagon"
    }
}

$coreFileNames = @(
    "OnRailed.Bootstrap.dll",
    "OnRailed.Bootstrap.pdb",
    "OnRailed.Api.dll",
    "OnRailed.Api.pdb",
    "OnRailed.Api.xml",
    "OnRailed.Runtime.dll",
    "OnRailed.Runtime.pdb",
    "OnRailed.GameBridge.dll",
    "OnRailed.GameBridge.pdb",
    "0Harmony.dll",
    "Mono.Cecil.dll",
    "Mono.Cecil.Mdb.dll",
    "Mono.Cecil.Pdb.dll",
    "Mono.Cecil.Rocks.dll",
    "MonoMod.RuntimeDetour.dll",
    "MonoMod.Utils.dll"
)

function Write-Step([string]$msg) {
    Write-Host "`n==> $msg" -ForegroundColor Cyan
}

function Reset-Directory([string]$path) {
    if (Test-Path -LiteralPath $path) {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
    New-Item -ItemType Directory -Path $path -Force | Out-Null
}

function Copy-TreeClean([string]$src, [string]$dst) {
    New-Item -ItemType Directory -Path $dst -Force | Out-Null
    Get-ChildItem -LiteralPath $src -Force | ForEach-Object {
        $target = Join-Path $dst $_.Name
        if ($_.PSIsContainer) {
            Copy-TreeClean $_.FullName $target
        } else {
            Copy-Item -LiteralPath $_.FullName -Destination $target -Force
        }
    }
}

function New-CleanZip([string]$sourceDir, [string]$zipPath) {
    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }
    $parent = Split-Path -Parent $zipPath
    if (-not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $sourceDir,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false
    )
}

Push-Location $repoRoot
try {
    # 1. Build entire solution
    if (-not $SkipBuild) {
        Write-Step "Building OnRailed.sln ($Configuration)"
        & dotnet build OnRailed.sln -c $Configuration
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed with exit code $LASTEXITCODE"
        }
    }

    # 2. Run automated test suites
    if (-not $SkipTests) {
        $runtimeTestsExe = Join-Path $repoRoot "tests\OnRailed.Runtime.Tests\bin\$Configuration\net452\OnRailed.Runtime.Tests.exe"
        $netSimTestsExe  = Join-Path $repoRoot "tests\OnRailed.NetSim.Tests\bin\$Configuration\net452\OnRailed.NetSim.Tests.exe"

        Write-Step "Running OnRailed.Runtime.Tests"
        & $runtimeTestsExe
        if ($LASTEXITCODE -ne 0) {
            throw "OnRailed.Runtime.Tests failed with exit code $LASTEXITCODE"
        }

        Write-Step "Running OnRailed.NetSim.Tests"
        & $netSimTestsExe
        if ($LASTEXITCODE -ne 0) {
            throw "OnRailed.NetSim.Tests failed with exit code $LASTEXITCODE"
        }
    }

    # 3. Reset dist/
    Write-Step "Preparing dist/ directory"
    Reset-Directory $distRoot
    New-Item -ItemType Directory -Path $nugetDir -Force | Out-Null
    New-Item -ItemType Directory -Path $modsOutDir -Force | Out-Null

    # 4. Pack OnRailed.Api NuGet SDK package & OnRailed.Templates dotnet-new package
    Write-Step "Packing OnRailed.Api.$Version.nupkg"
    & dotnet pack "src\OnRailed.Api\OnRailed.Api.csproj" -c $Configuration --no-build "-p:PackageVersion=$Version" -o $nugetDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet pack (OnRailed.Api) failed with exit code $LASTEXITCODE"
    }

    $templatesProj = Join-Path $repoRoot "templates\OnRailed.Templates\OnRailed.Templates.csproj"
    if (Test-Path -LiteralPath $templatesProj) {
        Write-Step "Packing OnRailed.Templates.$Version.nupkg"
        & dotnet pack $templatesProj -c $Configuration "-p:PackageVersion=$Version" -o $nugetDir
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet pack (OnRailed.Templates) failed with exit code $LASTEXITCODE"
        }
    }

    # 5. Stage framework-only installer package
    Write-Step "Staging OnRailed-v$Version-win-x64.zip"
    $stageCore = Join-Path $distRoot "stage-core"
    $stageCorePayload = Join-Path $stageCore "payload"
    $stageCoreDllDir  = Join-Path $stageCorePayload "onrailed\core"
    $stageCoreCfgDir  = Join-Path $stageCorePayload "onrailed\config"
    $stageCoreBindDir = Join-Path $stageCorePayload "onrailed\bindings"
    Reset-Directory $stageCore
    New-Item -ItemType Directory -Path $stageCoreDllDir -Force | Out-Null
    New-Item -ItemType Directory -Path $stageCoreCfgDir -Force | Out-Null

    $installerExe = Join-Path $repoRoot "tools\OnRailed.Installer\bin\$Configuration\net452\OnRailed.Installer.exe"
    if (-not (Test-Path -LiteralPath $installerExe)) {
        throw "Missing installer executable: $installerExe"
    }
    Copy-Item -LiteralPath $installerExe -Destination (Join-Path $stageCore "OnRailed.Installer.exe") -Force

    $bootstrapOutDir = Join-Path $repoRoot "src\OnRailed.Bootstrap\bin\$Configuration\net452"
    foreach ($fileName in $coreFileNames) {
        $src = Join-Path $bootstrapOutDir $fileName
        if (-not (Test-Path -LiteralPath $src)) {
            throw "Missing required core build artifact: $src"
        }
        Copy-Item -LiteralPath $src -Destination (Join-Path $stageCoreDllDir $fileName) -Force
    }

    $defaultCoreConfig = @"
{
  "minLogLevel": "Info",
  "maxArchivedLogs": 10,
  "strictModLoading": false,
  "forceSaveIsolation": false
}
"@
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText((Join-Path $stageCoreCfgDir "onrailed.core.json"), ($defaultCoreConfig.TrimEnd() + "`r`n"), $utf8NoBom)

    if (-not [string]::IsNullOrWhiteSpace($SymbolBindingPath) -and (Test-Path -LiteralPath $SymbolBindingPath)) {
        New-Item -ItemType Directory -Path $stageCoreBindDir -Force | Out-Null
        $bindingFileName = Split-Path -Leaf $SymbolBindingPath
        Copy-Item -LiteralPath $SymbolBindingPath -Destination (Join-Path $stageCoreBindDir $bindingFileName) -Force
        Write-Host "  Included pre-verified symbol cache: $bindingFileName"
    }

    $coreZipPath = Join-Path $distRoot "OnRailed-v$Version-win-x64.zip"
    New-CleanZip $stageCore $coreZipPath

    # 6. Stage standalone mod ZIPs + bundled multiplayer pack
    $stageMpPack = Join-Path $distRoot "stage-mp-pack"
    Reset-Directory $stageMpPack
    Copy-TreeClean $stageCore $stageMpPack

    $bundledLabels = @()
    foreach ($modKey in $BundledMods) {
        if (-not $modRegistry.ContainsKey($modKey)) {
            throw "Unknown bundled mod id: '$modKey'. Add it to `$modRegistry in scripts/package-release.ps1."
        }
        $meta = $modRegistry[$modKey]
        $modBinDir = Join-Path $repoRoot (Join-Path $meta.ProjectDir "bin\$Configuration\net452")
        $manifestPath = Join-Path $modBinDir "onrailed.mod.json"
        if (-not (Test-Path -LiteralPath $manifestPath)) {
            throw "Missing built mod output (onrailed.mod.json not found): $modBinDir"
        }

        Write-Step "Packaging mod: $($meta.FolderName)"
        $stageSingleMod = Join-Path $distRoot "stage-mod-$($meta.FolderName)"
        $stageSingleModInner = Join-Path $stageSingleMod $meta.FolderName
        Reset-Directory $stageSingleMod
        Copy-TreeClean $modBinDir $stageSingleModInner

        $modZipPath = Join-Path $modsOutDir "$($meta.FolderName)-v$Version.zip"
        New-CleanZip $stageSingleMod $modZipPath
        Remove-Item -LiteralPath $stageSingleMod -Recurse -Force

        # Also stage inside MP pack payload/mods/<folder>/
        $mpModDst = Join-Path $stageMpPack "payload\mods\$($meta.FolderName)"
        Copy-TreeClean $modBinDir $mpModDst
        $bundledLabels += $meta.PackLabel
    }

    if ($bundledLabels.Count -gt 0) {
        $labelJoined = ($bundledLabels -join "-")
        $mpZipPath = Join-Path $distRoot "OnRailed-v$Version-$labelJoined-MP-Pack.zip"
        Write-Step "Creating Multiplayer Test Pack: $(Split-Path -Leaf $mpZipPath)"
        New-CleanZip $stageMpPack $mpZipPath
    }

    # 7. Clean temporary staging directories
    Remove-Item -LiteralPath $stageCore -Recurse -Force
    Remove-Item -LiteralPath $stageMpPack -Recurse -Force

    # 8. Generate SHA256SUMS.txt
    Write-Step "Generating SHA256SUMS.txt"
    $artifacts = Get-ChildItem -LiteralPath $distRoot -Recurse -File |
        Where-Object { $_.Extension -in @(".zip", ".nupkg") } |
        Sort-Object FullName

    $checksumLines = New-Object System.Collections.Generic.List[string]
    foreach ($art in $artifacts) {
        $hash = (Get-FileHash -LiteralPath $art.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        $rel = $art.FullName.Substring($distRoot.Length).TrimStart('\', '/').Replace('\', '/')
        $checksumLines.Add("$hash  $rel")
    }
    $checksumPath = Join-Path $distRoot "SHA256SUMS.txt"
    [System.IO.File]::WriteAllText($checksumPath, (($checksumLines -join "`r`n") + "`r`n"), $utf8NoBom)

    # 9. Summary output
    Write-Step "Release Packaging Complete"
    foreach ($art in $artifacts) {
        $rel = $art.FullName.Substring($distRoot.Length).TrimStart('\', '/').Replace('\', '/')
        $kb = [Math]::Round($art.Length / 1024.0, 1)
        Write-Host ("  {0,-58} {1,9:N1} KB" -f $rel, $kb) -ForegroundColor Green
    }
    Write-Host "  Checksums: dist/SHA256SUMS.txt" -ForegroundColor Gray
}
finally {
    Pop-Location
}
