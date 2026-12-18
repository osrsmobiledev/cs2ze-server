# File: tool/package_plugins.ps1
# Purpose: Build all src/ CounterStrikeSharp (.NET 10) plugins and package GitHub Release zips into dist/

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$srcDir = Join-Path $root "src"
$distDir = Join-Path $root "dist"
$licenseFile = Join-Path $root "LICENSE"

$sharedRoot = Join-Path $root "game\csgo\addons\counterstrikesharp\dotnet\shared\Microsoft.NETCore.App"
$latestNet10 = Get-ChildItem $sharedRoot -Directory -Filter "10.*" -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1
$net10 = if ($latestNet10) { $latestNet10.FullName } else { "" }
$cssApi = Join-Path $root "game\csgo\addons\counterstrikesharp\api\CounterStrikeSharp.API.dll"
$menuApi = Join-Path $root "game\csgo\addons\counterstrikesharp\shared\CS2MenuManager\CS2MenuManager.dll"

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
$cscCandidates = @(
    $env:CSC_PATH,
    "C:\Users\Admin\.gemini\antigravity\brain\03b2ef4c-f9cb-4962-b182-2f15806e6f14\scratch\csc_tool\tasks\net472\csc.exe"
) | Where-Object { $_ -and (Test-Path $_) }
$cscFallback = $cscCandidates | Select-Object -First 1
if (-not $dotnetCmd -and -not $cscFallback) {
    Write-Error "Neither 'dotnet' SDK nor csc.exe fallback (CSC_PATH) was found."
    exit 1
}

if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$bundleStage = Join-Path $distDir "_bundle_stage"
New-Item -ItemType Directory -Force -Path $bundleStage | Out-Null
if (Test-Path $licenseFile) { Copy-Item $licenseFile (Join-Path $bundleStage "LICENSE") -Force }
if (Test-Path (Join-Path $root "README.md")) { Copy-Item (Join-Path $root "README.md") (Join-Path $bundleStage "README.md") -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem

$projects = Get-ChildItem $srcDir -Recurse -Filter "*.csproj" | Sort-Object FullName
$builtZips = @()

foreach ($proj in $projects) {
    $pluginName = [System.IO.Path]::GetFileNameWithoutExtension($proj.Name)
    $pluginDir = $proj.DirectoryName
    $csFiles = Get-ChildItem $pluginDir -Filter "*.cs" | Sort-Object Name

    $version = "1.0.0"
    foreach ($cs in $csFiles) {
        $rawCs = Get-Content -Raw $cs.FullName
        if ($rawCs -match 'ModuleVersion\s*=>\s*"([^"]+)"') {
            $version = $Matches[1]
            break
        }
    }

    $stageDir = Join-Path $distDir "_stage_$pluginName"
    $dllTargetDir = Join-Path $stageDir "addons\counterstrikesharp\plugins\$pluginName"
    New-Item -ItemType Directory -Force -Path $dllTargetDir | Out-Null
    $dllOut = Join-Path $dllTargetDir "$pluginName.dll"

    Write-Host "Packaging $pluginName v$version..." -ForegroundColor Cyan

    if ($dotnetCmd) {
        $outBin = Join-Path $stageDir "_build"
        $buildOut = & dotnet build $proj.FullName -c Release -o $outBin --nologo 2>&1
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed for ${pluginName}: $($buildOut -join ' | ')" }
        if (($buildOut -join "`n") -match 'warning CS0618') { throw "Obsolete API warning (CS0618) in ${pluginName}: $($buildOut -join ' | ')" }
        Copy-Item (Join-Path $outBin "$pluginName.dll") $dllOut -Force
        Remove-Item $outBin -Recurse -Force
    } else {
        $projRaw = Get-Content -Raw $proj.FullName
        $refs = @(
            "/r:$net10\System.Private.CoreLib.dll",
            "/r:$net10\System.Runtime.dll",
            "/r:$net10\System.Collections.dll",
            "/r:$net10\System.Linq.dll",
            "/r:$net10\System.Numerics.Vectors.dll",
            "/r:$net10\System.Console.dll",
            "/r:$net10\System.Text.Json.dll",
            "/r:$net10\System.Memory.dll",
            "/r:$net10\System.Text.RegularExpressions.dll",
            "/r:$net10\System.Drawing.Primitives.dll",
            "/r:$net10\System.Net.Sockets.dll",
            "/r:$net10\System.Net.Primitives.dll",
            "/r:$net10\System.Threading.dll",
            "/r:$net10\System.IO.FileSystem.dll",
            "/r:$net10\Microsoft.Win32.Primitives.dll",
            "/r:$cssApi"
        )
        if ($projRaw -match 'CS2MenuManager' -and (Test-Path $menuApi)) { $refs += "/r:$menuApi" }
        $csPaths = @($csFiles | ForEach-Object { $_.FullName })
        $cscOut = & $cscFallback /nologo /target:library /noconfig /nostdlib /langversion:latest /nullable:enable /warnaserror:CS0618 /out:$dllOut @refs @csPaths 2>&1
        if ($LASTEXITCODE -ne 0) { throw "csc build failed for ${pluginName}: $($cscOut -join ' | ')" }
    }

    # Copy into bundle stage as well
    $bundlePluginDir = Join-Path $bundleStage "addons\counterstrikesharp\plugins\$pluginName"
    New-Item -ItemType Directory -Force -Path $bundlePluginDir | Out-Null
    Copy-Item $dllOut (Join-Path $bundlePluginDir "$pluginName.dll") -Force

    # Add README.md and LICENSE at zip root
    $pluginReadme = Join-Path $pluginDir "README.md"
    if (Test-Path $pluginReadme) { Copy-Item $pluginReadme (Join-Path $stageDir "README.md") -Force }
    if (Test-Path $licenseFile) { Copy-Item $licenseFile (Join-Path $stageDir "LICENSE") -Force }

    $zipPath = Join-Path $distDir "$pluginName-v$version.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath)
    Remove-Item $stageDir -Recurse -Force
    $builtZips += $zipPath
}

$bundleZip = Join-Path $distDir "CS2ZE-CustomPlugins-Bundle.zip"
if (Test-Path $bundleZip) { Remove-Item $bundleZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($bundleStage, $bundleZip)
Remove-Item $bundleStage -Recurse -Force
$builtZips += $bundleZip

Write-Host "`n=== Built Release Archives in dist/ ===" -ForegroundColor Green
foreach ($z in $builtZips) {
    $fi = Get-Item $z
    Write-Host "`n$($fi.Name) ($([math]::Round($fi.Length / 1KB, 1)) KB):" -ForegroundColor Yellow
    $archive = [System.IO.Compression.ZipFile]::OpenRead($z)
    try {
        foreach ($entry in $archive.Entries) {
            Write-Host "  - $($entry.FullName)" -ForegroundColor Gray
        }
    } finally {
        $archive.Dispose()
    }
}
