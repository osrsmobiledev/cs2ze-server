# File: tool/export_audit_digest.ps1
# Purpose: Local GitIngest-style repository digest generator for C:\cs2ze\ (anti-truncation + secret redaction).

param(
    [ValidateSet("audit", "full")]
    [string]$Mode = "audit",
    [string]$OutFile = "",
    [switch]$SkipGitHistory
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($OutFile)) {
    $OutFile = Join-Path $repoRoot "dist\audit_digest.txt"
}

$outDir = Split-Path -Parent $OutFile
if (-not [string]::IsNullOrWhiteSpace($outDir) -and -not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}

# Read live secrets strictly in memory (never print or hardcode)
$liveSecrets = New-Object System.Collections.Generic.List[string]

$serverCfgPath = Join-Path $repoRoot "game\csgo\cfg\server.cfg"
if (Test-Path $serverCfgPath) {
    $rawSrv = Get-Content -Raw $serverCfgPath -ErrorAction SilentlyContinue
    if ($rawSrv -match 'rcon_password\s+"([^"]+)"' -and $Matches[1].Length -ge 4) {
        $liveSecrets.Add($Matches[1])
    }
}

$batPath = Join-Path $repoRoot "game\bin\win64\1_start_ze.bat"
if (Test-Path $batPath) {
    $rawBat = Get-Content -Raw $batPath -ErrorAction SilentlyContinue
    if ($rawBat -match '\+sv_setsteamaccount\s+([A-Za-z0-9]{16,})') {
        $liveSecrets.Add($Matches[1])
    }
}

$dbPass = ""
$storeTomlPath = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml"
if (Test-Path $storeTomlPath) {
    $rawToml = Get-Content -Raw -Encoding UTF8 $storeTomlPath -ErrorAction SilentlyContinue
    if ($rawToml -match '(?m)^\s*Pass\s*=\s*"([^"]+)"' -and $Matches[1].Length -ge 3) {
        $dbPass = $Matches[1]
    }
}

function Protect-Text {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return $Text }

    $result = $Text
    foreach ($secret in ($liveSecrets | Select-Object -Unique)) {
        if (-not [string]::IsNullOrEmpty($secret)) {
            $result = $result.Replace($secret, "<REDACTED>")
        }
    }

    # Scrub generic credential assignments & DB password in credential context only (never corrupts C:\cs2ze\)
    $result = [regex]::Replace($result, '(?im)(\bPass\s*=\s*")[^"]+(")', '$1<REDACTED>$2')
    $result = [regex]::Replace($result, '(?im)(\bPassword\s*=\s*)([^;\s"'']+)', '$1<REDACTED>')
    $result = [regex]::Replace($result, '(?i)(mariadb-?admin|mysqladmin)([^\r\n]*?\s"?-p)((?!\$)[^\s"'']+)', '$1$2<REDACTED>')
    if ($dbPass) {
        $result = [regex]::Replace($result, "(?i)(-p)$([regex]::Escape($dbPass))\b", '$1<REDACTED>')
    }

    # Scrub non-private, non-loopback, non-unspecified IPv4 addresses
    $result = [regex]::Replace($result, '\b(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})\b', {
        param($m)
        $a = [int]$m.Groups[1].Value
        $b = [int]$m.Groups[2].Value
        $c = [int]$m.Groups[3].Value
        $d = [int]$m.Groups[4].Value
        if ($a -gt 255 -or $b -gt 255 -or $c -gt 255 -or $d -gt 255) { return $m.Value }
        if ($a -eq 127 -or $a -eq 0 -or $a -eq 10) { return $m.Value }
        if ($a -eq 192 -and $b -eq 168) { return $m.Value }
        if ($a -eq 172 -and $b -ge 16 -and $b -le 31) { return $m.Value }
        return "<REDACTED>"
    })

    return $result
}

function Get-RelUnix {
    param([string]$FullPath)
    $cleanRoot = $repoRoot.TrimEnd('\', '/')
    if ($FullPath.StartsWith($cleanRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $FullPath.Substring($cleanRoot.Length).TrimStart('\', '/').Replace('\', '/')
    }
    return $FullPath.Replace('\', '/')
}

# Build smart include list
$selectedEntries = New-Object System.Collections.Generic.List[object]
$addedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

function Add-IncludeFile {
    param(
        [string]$RelativePath,
        [int]$MaxLines = 0,
        [string]$TruncateNote = ""
    )
    $norm = $RelativePath.Replace('/', '\').TrimStart('\')
    $full = Join-Path $repoRoot $norm
    if (-not (Test-Path $full -PathType Leaf)) { return }
    $unix = Get-RelUnix $full
    if ($addedPaths.Contains($unix)) { return }
    $null = $addedPaths.Add($unix)
    $selectedEntries.Add([pscustomobject]@{
        UnixPath     = $unix
        FullPath     = $full
        MaxLines     = $MaxLines
        TruncateNote = $TruncateNote
    })
}

# 1. All src/ source, project, and README files
$srcDir = Join-Path $repoRoot "src"
if (Test-Path $srcDir) {
    Get-ChildItem $srcDir -Recurse -File | Where-Object {
        $_.Extension -in @(".cs", ".csproj") -or $_.Name -eq "README.md"
    } | Sort-Object FullName | ForEach-Object {
        Add-IncludeFile (Get-RelUnix $_.FullName)
    }
}

# 2. All tool/*.ps1 and tool/*.json
$toolDir = Join-Path $repoRoot "tool"
if (Test-Path $toolDir) {
    Get-ChildItem $toolDir -File | Where-Object {
        $_.Extension -in @(".ps1", ".json")
    } | Sort-Object Name | ForEach-Object {
        Add-IncludeFile (Get-RelUnix $_.FullName)
    }
}

# 3. Root docs/scripts
foreach ($rel in @("README.md", "GUARDRAILS.md", "ISSUE_LOG.md", "patch_gameinfo.ps1")) {
    Add-IncludeFile $rel
}

# 4. Templates
foreach ($rel in @(
    "docs\1_start_ze.bat.example",
    "game\csgo\cfg\server.cfg.example",
    "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml.example"
)) {
    Add-IncludeFile $rel
}

# 5. Active core configs
foreach ($rel in @(
    "game\csgo\gameinfo_branchspecific.gi",
    "game\csgo\addons\cs2fixes\cfg\cs2fixes.cfg",
    "game\csgo\addons\cs2fixes\configs\maplist.jsonc",
    "game\csgo\cfg\gamemode_casual_server.cfg",
    "game\csgo\cfg\multiaddonmanager\multiaddonmanager.cfg",
    "game\csgo\addons\counterstrikesharp\configs\core.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\BossHud\BossHud.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\CS2MenuManager_MenuManager\CS2MenuManager_MenuManager.json"
)) {
    Add-IncludeFile $rel
}

$zrDir = Join-Path $repoRoot "game\csgo\addons\cs2fixes\configs\zr"
if (Test-Path $zrDir) {
    Get-ChildItem $zrDir -Filter "*.jsonc" -File | Sort-Object Name | ForEach-Object {
        Add-IncludeFile (Get-RelUnix $_.FullName)
    }
}

# 6. Truncated preview of FortniteEmotesNDances.json (first 40 lines only)
Add-IncludeFile "game\csgo\addons\counterstrikesharp\configs\plugins\FortniteEmotesNDances\FortniteEmotesNDances.json" 40 "[... EmoteDances array omitted ...]"

# 7. Additional includes for -Mode full
if ($Mode -eq "full") {
    Add-IncludeFile "game\csgo\gameinfo.gi"
    $docsDir = Join-Path $repoRoot "docs"
    if (Test-Path $docsDir) {
        Get-ChildItem $docsDir -Filter "*.md" -File | Where-Object {
            $_.Name -ne "COLA_TEAM_MAPLIST.md"
        } | Sort-Object Name | ForEach-Object {
            Add-IncludeFile (Get-RelUnix $_.FullName)
        }
    }
}

# Compact Directory Tree summary counts
function Get-FolderCountLabel {
    param([string]$RelDir, [switch]$CountDirs)
    $full = Join-Path $repoRoot $RelDir
    if (-not (Test-Path $full)) { return "0" }
    if ($CountDirs) {
        $n = (Get-ChildItem $full -Directory -ErrorAction SilentlyContinue).Count
        return "$n dirs — omitted"
    } else {
        $n = (Get-ChildItem $full -File -ErrorAction SilentlyContinue).Count
        return "$n files — omitted"
    }
}

$gitBranch = (git -C $repoRoot rev-parse --abbrev-ref HEAD 2>$null)
$gitHead   = (git -C $repoRoot rev-parse --short HEAD 2>$null)
$gitStatus = (git -C $repoRoot status -s 2>$null) -join "`n"
$gitLog    = (git -C $repoRoot log -n 5 --stat 2>$null) -join "`n"

$sb = New-Object System.Text.StringBuilder
$null = $sb.AppendLine("================================================")
$null = $sb.AppendLine("CS2 ZE REPOSITORY AUDIT DIGEST ($Mode)")
$null = $sb.AppendLine("================================================")
$null = $sb.AppendLine("Generated : $(Get-Date -Format 'yyyy-MM-ddTHH:mm:ssK')")
$null = $sb.AppendLine("Mode      : $Mode")
$null = $sb.AppendLine("Files     : $($selectedEntries.Count)")
$null = $sb.AppendLine("Branch    : $gitBranch")
$null = $sb.AppendLine("HEAD      : $gitHead")

if (-not $SkipGitHistory) {
    $null = $sb.AppendLine("")
    $null = $sb.AppendLine("--- git status -s ---")
    $null = $sb.AppendLine($(if ($gitStatus) { $gitStatus } else { "(clean)" }))
    $null = $sb.AppendLine("")
    $null = $sb.AppendLine("--- git log -n 5 --stat ---")
    $null = $sb.AppendLine($(if ($gitLog) { Protect-Text $gitLog } else { "(no history)" }))
}

$null = $sb.AppendLine("")
$null = $sb.AppendLine("================================================")
$null = $sb.AppendLine("COMPACT DIRECTORY TREE")
$null = $sb.AppendLine("================================================")
$null = $sb.AppendLine("cs2ze/")
$null = $sb.AppendLine("  README.md, GUARDRAILS.md, ISSUE_LOG.md, patch_gameinfo.ps1")
$null = $sb.AppendLine("  src/ (custom .NET 10 CounterStrikeSharp plugins)")
foreach ($sd in (Get-ChildItem $srcDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name)) {
    $null = $sb.AppendLine("    $($sd.Name)/")
}
$null = $sb.AppendLine("  tool/")
foreach ($tf in (Get-ChildItem $toolDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @(".ps1",".json") } | Sort-Object Name)) {
    $null = $sb.AppendLine("    $($tf.Name)")
}
$null = $sb.AppendLine("  docs/")
$null = $sb.AppendLine("    1_start_ze.bat.example (+ docs/*.md)")
$null = $sb.AppendLine("  game/csgo/")
$null = $sb.AppendLine("    gameinfo_branchspecific.gi" + $(if ($Mode -eq "full") { ", gameinfo.gi" } else { "" }))
$null = $sb.AppendLine("    cfg/gamemode_casual_server.cfg, cfg/server.cfg.example, cfg/multiaddonmanager/multiaddonmanager.cfg")
$null = $sb.AppendLine("    addons/cs2fixes/cfg/cs2fixes.cfg")
$null = $sb.AppendLine("    addons/cs2fixes/cfg/maps/ ($(Get-FolderCountLabel 'game\csgo\addons\cs2fixes\cfg\maps'))")
$null = $sb.AppendLine("    addons/cs2fixes/configs/maplist.jsonc, zr/*.jsonc")
$null = $sb.AppendLine("    addons/cs2fixes/configs/entwatch/maps/ ($(Get-FolderCountLabel 'game\csgo\addons\cs2fixes\configs\entwatch\maps'))")
$null = $sb.AppendLine("    addons/StripperCS2/maps/ ($(Get-FolderCountLabel 'game\csgo\addons\StripperCS2\maps' -CountDirs))")
$null = $sb.AppendLine("    addons/counterstrikesharp/configs/core.json")
$null = $sb.AppendLine("    addons/counterstrikesharp/configs/plugins/BossHud/BossHud.json")
$null = $sb.AppendLine("    addons/counterstrikesharp/configs/plugins/BossHud/maps/ ($(Get-FolderCountLabel 'game\csgo\addons\counterstrikesharp\configs\plugins\BossHud\maps'))")
$null = $sb.AppendLine("    addons/counterstrikesharp/configs/plugins/CS2MenuManager_MenuManager/CS2MenuManager_MenuManager.json")
$null = $sb.AppendLine("    addons/counterstrikesharp/configs/plugins/FortniteEmotesNDances/FortniteEmotesNDances.json (first 40 lines preview)")
$null = $sb.AppendLine("    (Excluded: .git/, dist/, mariadb/, bin/, obj/, binaries, .vpk, .bak, console.log, live secret files, cs2-store.json, Valve default gamemode_*.cfg, gamedata/cs2fixes.jsonc)")
$null = $sb.AppendLine("")

# File Contents
$fileSizes = New-Object System.Collections.Generic.List[object]
foreach ($entry in $selectedEntries) {
    if ($entry.MaxLines -gt 0) {
        $lines = Get-Content -Encoding UTF8 $entry.FullPath -TotalCount $entry.MaxLines -ErrorAction SilentlyContinue
        $content = ($lines -join "`n") + "`n`n$($entry.TruncateNote)"
    } else {
        $content = Get-Content -Raw -Encoding UTF8 $entry.FullPath -ErrorAction SilentlyContinue
    }
    if ($null -eq $content) { $content = "" }
    $safeContent = Protect-Text $content

    $null = $sb.AppendLine("================================================")
    $null = $sb.AppendLine("FILE: $($entry.UnixPath)")
    $null = $sb.AppendLine("================================================")
    $null = $sb.AppendLine($safeContent.TrimEnd("`r", "`n"))
    $null = $sb.AppendLine("")

    $fileSizes.Add([pscustomobject]@{
        Path  = $entry.UnixPath
        Chars = $safeContent.Length
    })
}

$finalText = $sb.ToString()
[System.IO.File]::WriteAllText($OutFile, $finalText, [System.Text.UTF8Encoding]::new($false))

$outItem = Get-Item $OutFile
$sizeKb = [math]::Round($outItem.Length / 1KB, 1)
$estTokens = [math]::Ceiling($finalText.Length / 4)

Write-Host "=== Audit Digest Generated ===" -ForegroundColor Green
Write-Host "Mode             : $Mode"
Write-Host "Included Files   : $($selectedEntries.Count)"
Write-Host "Output File      : $OutFile"
Write-Host "Size             : $sizeKb KB"
Write-Host "Estimated Tokens : $estTokens"
Write-Host "`nTop 5 Largest Included Files:" -ForegroundColor Cyan
$fileSizes | Sort-Object Chars -Descending | Select-Object -First 5 | ForEach-Object {
    Write-Host ("  - {0} ({1} KB, ~{2} tokens)" -f $_.Path, [math]::Round($_.Chars / 1KB, 1), [math]::Ceiling($_.Chars / 4))
}
