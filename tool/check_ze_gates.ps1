# File: tool/check_ze_gates.ps1
# Purpose: Tier 1 automated quality-gate runner for Windows CS2 Zombie Escape server (C:\cs2ze\).
# Rules loaded from tool/ze_gate_rules.json.

param(
    [switch]$FastOnly,
    [int]$MaxStoreItems = 450
)

$ErrorActionPreference = "Stop"
$totalStopwatch = [System.Diagnostics.Stopwatch]::StartNew()
$timings = New-Object System.Collections.Generic.List[string]

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path

function Get-RelativeUnixPath {
    param(
        [string]$RootPath,
        [string]$FullPath
    )
    $cleanRoot = $RootPath.TrimEnd('\', '/')
    if ($FullPath.StartsWith($cleanRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        $rel = $FullPath.Substring($cleanRoot.Length).TrimStart('\', '/')
        return $rel.Replace('\', '/')
    }
    return $FullPath.Replace('\', '/')
}

function Write-TimingSummary {
    $totalStopwatch.Stop()
    $totalSec = [math]::Round($totalStopwatch.Elapsed.TotalSeconds, 2)
    Write-Host ("`nTiming Summary: " + ($timings -join " | ") + " | Total: ${totalSec}s") -ForegroundColor DarkGray
}

function Strip-JsoncComments {
    param([string]$RawText)
    return [regex]::Replace($RawText, '("(?>(?:\\.|[^"\\])*)"|//[^\r\n]*|/\*[\s\S]*?\*/)', {
        param($m)
        if ($m.Value.StartsWith('"')) { $m.Value } else { '' }
    })
}

function Resolve-Net10RuntimeDir {
    param([string]$RootPath)
    $sharedRoot = Join-Path $RootPath "game\csgo\addons\counterstrikesharp\dotnet\shared\Microsoft.NETCore.App"
    if (-not (Test-Path $sharedRoot)) { return $null }
    $latest = Get-ChildItem $sharedRoot -Directory -Filter "10.*" -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        Select-Object -First 1
    if ($latest) { return $latest.FullName }
    return $null
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host " Running CS2 ZE Tier 1 Quality Gates    " -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

$failedGates = @()

# ==============================================================================
# Gate 1A: Syntax & GameInfo Pre-Flight
# ==============================================================================
$sw1a = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "`n[Gate 1A] Syntax & GameInfo Pre-Flight..." -ForegroundColor Yellow
$gate1aErrors = @()

$jsonFiles = @(
    "game\csgo\addons\counterstrikesharp\configs\core.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\cs2-store.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-HitMark\cs2-HitMark.json",
    "tool\ze_gate_rules.json"
)
foreach ($rel in $jsonFiles) {
    $full = Join-Path $repoRoot $rel
    if (-not (Test-Path $full)) {
        $gate1aErrors += "Missing JSON file: $rel"
        continue
    }
    try {
        $null = Get-Content -Raw $full | ConvertFrom-Json
    } catch {
        $gate1aErrors += "Invalid JSON in ${rel}: $($_.Exception.Message)"
    }
}

$jsoncFiles = @(
    "game\csgo\addons\cs2fixes\configs\zr\weapons.jsonc",
    "game\csgo\addons\cs2fixes\configs\zr\playerclass.jsonc",
    "game\csgo\addons\cs2fixes\configs\zr\hitgroups.jsonc",
    "game\csgo\addons\StripperCS2\maps\ze_offliner\default_ents.jsonc",
    "game\csgo\addons\counterstrikesharp\configs\plugins\FortniteEmotesNDances\FortniteEmotesNDances.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\BossHud\BossHud.json",
    "game\csgo\addons\counterstrikesharp\configs\plugins\CS2MenuManager_MenuManager\CS2MenuManager_MenuManager.json"
)
$maplistPath = Join-Path $repoRoot "game\csgo\addons\cs2fixes\configs\maplist.jsonc"
if (Test-Path $maplistPath) {
    $jsoncFiles += "game\csgo\addons\cs2fixes\configs\maplist.jsonc"
}
$whitelistPath = Join-Path $repoRoot "game\csgo\addons\cs2fixes\configs\cvar_whitelist.jsonc"
if (Test-Path $whitelistPath) {
    $jsoncFiles += "game\csgo\addons\cs2fixes\configs\cvar_whitelist.jsonc"
}
foreach ($rel in $jsoncFiles) {
    $full = Join-Path $repoRoot $rel
    if (-not (Test-Path $full)) {
        $gate1aErrors += "Missing JSONC file: $rel"
        continue
    }
    try {
        $clean = Strip-JsoncComments (Get-Content -Raw $full)
        $parsed = $clean | ConvertFrom-Json
        if ($rel -eq "game\csgo\addons\cs2fixes\configs\maplist.jsonc" -and $null -ne $parsed.Maps) {
            foreach ($prop in $parsed.Maps.PSObject.Properties) {
                $wid = $prop.Value.workshop_id
                if ($null -eq $wid -or -not ($wid -is [int] -or $wid -is [long])) {
                    $gate1aErrors += "maplist.jsonc map '$($prop.Name)' has non-integer workshop_id (must be JSON integer, not quoted string)"
                }
                if ([string]::IsNullOrWhiteSpace($prop.Value.display_name)) {
                    $gate1aErrors += "maplist.jsonc map '$($prop.Name)' is missing non-empty display_name"
                }
                if ($null -eq $prop.Value.enabled -or -not ($prop.Value.enabled -is [bool])) {
                    $gate1aErrors += "maplist.jsonc map '$($prop.Name)' is missing boolean enabled field"
                }
            }
        }
    } catch {
        $gate1aErrors += "Invalid JSONC in ${rel}: $($_.Exception.Message)"
    }
}

$tomlFiles = @(
    "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml",
    "game\csgo\addons\counterstrikesharp\shared\CS2MenuManager\config.toml"
)
foreach ($rel in $tomlFiles) {
    $full = Join-Path $repoRoot $rel
    if (-not (Test-Path $full)) {
        $gate1aErrors += "Missing TOML file: $rel"
        continue
    }
    $section = ""
    foreach ($line in (Get-Content $full)) {
        $t = ($line -replace '#.*$', '').Trim()
        if ($t -eq '') { continue }
        if ($t -match '^\[.+\]$') { $section = $t; continue }
        if ($t -notmatch '^[A-Za-z0-9_]+\s*=\s*.+$') {
            $gate1aErrors += "Invalid TOML line in $rel ($section): $t"
        }
    }
}

$giPath = Join-Path $repoRoot "game\csgo\gameinfo.gi"
$bsPath = Join-Path $repoRoot "game\csgo\gameinfo_branchspecific.gi"
$giRaw = if (Test-Path $giPath) { Get-Content -Raw $giPath } else { "" }
$bsRaw = if (Test-Path $bsPath) { Get-Content -Raw $bsPath } else { "" }

if ($giRaw -notmatch 'csgo/addons/metamod') {
    $gate1aErrors += "gameinfo.gi missing 'csgo/addons/metamod' SearchPath"
}
$sdrCombined = "$giRaw`n$bsRaw"
if ($sdrCombined -notmatch 'net_p2p_listen_dedicated') {
    $gate1aErrors += "Neither gameinfo_branchspecific.gi nor gameinfo.gi contains 'net_p2p_listen_dedicated'"
}
if ($sdrCombined -notmatch 'CreateListenSocketP2P') {
    $gate1aErrors += "Neither gameinfo_branchspecific.gi nor gameinfo.gi contains 'CreateListenSocketP2P'"
}

if ($gate1aErrors.Count -gt 0) {
    Write-Host "[FAIL] Gate 1A failed:" -ForegroundColor Red
    $gate1aErrors | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    $failedGates += "Gate 1A (Syntax & GameInfo Pre-Flight)"
} else {
    Write-Host "[PASS] All JSON/JSONC/TOML configs and GameInfo SDR/Metamod entries are valid." -ForegroundColor Green
}
$sw1a.Stop()
$timings.Add("1A: $([math]::Round($sw1a.Elapsed.TotalSeconds, 2))s")

# ==============================================================================
# Gate 1B: Plugin Build & Binary Hygiene
# ==============================================================================
$sw1b = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "`n[Gate 1B] Plugin Build & Binary Hygiene..." -ForegroundColor Yellow
$gate1bErrors = @()

$pluginsDir = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\plugins"
$pluginDirs = if (Test-Path $pluginsDir) { Get-ChildItem $pluginsDir -Directory | Select-Object -ExpandProperty Name } else { @() }

if (($pluginDirs -contains "HealthBar-HitMark-GoldKingZ") -and ($pluginDirs -contains "cs2-HitMark")) {
    $gate1bErrors += "Conflicting hitmark plugins detected: HealthBar-HitMark-GoldKingZ alongside cs2-HitMark"
}
$dupEntWatch = $pluginDirs | Where-Object { $_ -match 'EntWatch' }
if ($dupEntWatch) {
    $gate1bErrors += "Duplicate CSSharp EntWatch plugin detected ($($dupEntWatch -join ', ')) alongside CS2Fixes EntWatch"
}

Write-Host "  Installed Binary Matrix vs Late-2026 Minimums:" -ForegroundColor Cyan
$csgoDir = Join-Path $repoRoot "game\csgo"
$zips = Get-ChildItem $csgoDir -Filter "*.zip" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name
$mmZip = ($zips | Where-Object { $_ -match 'mmsource' } | Select-Object -First 1)
$cssZip = ($zips | Where-Object { $_ -match 'counterstrikesharp' } | Select-Object -First 1)
$cs2fZip = ($zips | Where-Object { $_ -match 'CS2Fixes' } | Select-Object -First 1)
$mamZip = ($zips | Where-Object { $_ -match 'MultiAddonManager' } | Select-Object -First 1)
$stripperDll = Join-Path $repoRoot "game\csgo\addons\StripperCS2\bin\StripperCS2.dll"

Write-Host ("    - Metamod:Source : " + $(if ($mmZip) { $mmZip } else { "installed (build >= 1467 check manually)" }) + " [min: 1467+]") -ForegroundColor DarkGray
Write-Host ("    - CSSharp        : " + $(if ($cssZip) { $cssZip } else { "installed" }) + " [min: v1.0.381+]") -ForegroundColor DarkGray
Write-Host ("    - CS2Fixes       : " + $(if ($cs2fZip) { $cs2fZip } else { "installed" }) + " [min: v2.2.1]") -ForegroundColor DarkGray
Write-Host ("    - MultiAddonMgr  : " + $(if ($mamZip) { $mamZip } else { "installed" }) + " [min: v1.7.5]") -ForegroundColor DarkGray
Write-Host ("    - StripperCS2    : " + $(if (Test-Path $stripperDll) { "StripperCS2.dll present" } else { "MISSING" }) + " [min: v2.0.1]") -ForegroundColor DarkGray

if (-not (Test-Path $stripperDll)) {
    $gate1bErrors += "StripperCS2.dll missing at game\csgo\addons\StripperCS2\bin\StripperCS2.dll"
}

if (-not $FastOnly) {
    $csprojs = @(Get-ChildItem $repoRoot -Filter "*.csproj" -Recurse -ErrorAction SilentlyContinue)
    if ($csprojs.Count -gt 0) {
        $dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
        $cscCandidates = @(
            $env:CSC_PATH,
            "C:\Users\Admin\.gemini\antigravity\brain\03b2ef4c-f9cb-4962-b182-2f15806e6f14\scratch\csc_tool\tasks\net472\csc.exe"
        ) | Where-Object { $_ -and (Test-Path $_) }
        $cscFallback = $cscCandidates | Select-Object -First 1
        if ($dotnetCmd) {
            foreach ($proj in $csprojs) {
                Write-Host "  Building $($proj.Name) (dotnet build -c Release)..." -ForegroundColor DarkGray
                $buildOut = & dotnet build $proj.FullName -c Release --nologo -v quiet 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $gate1bErrors += "dotnet build failed for $($proj.Name): $($buildOut -join ' | ')"
                } elseif (($buildOut -join "`n") -match 'warning CS0618') {
                    $gate1bErrors += "Obsolete API warning (CS0618) in $($proj.Name): $($buildOut -join ' | ')"
                }
            }
        } elseif ($cscFallback) {
            $net10 = Resolve-Net10RuntimeDir -RootPath $repoRoot
            if (-not $net10) {
                $gate1bErrors += "Could not locate Microsoft.NETCore.App 10.* runtime directory"
            } else {
            $cssApi = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\api\CounterStrikeSharp.API.dll"
            $menuApi = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\shared\CS2MenuManager\CS2MenuManager.dll"
            foreach ($proj in $csprojs) {
                $projName = [System.IO.Path]::GetFileNameWithoutExtension($proj.Name)
                $csFiles = @(Get-ChildItem $proj.DirectoryName -Filter "*.cs" | Select-Object -ExpandProperty FullName)
                if ($csFiles.Count -eq 0) {
                    $gate1bErrors += "No .cs files found for $($proj.Name)"
                    continue
                }
                Write-Host "  Building $($proj.Name) (csc net10.0)..." -ForegroundColor DarkGray
                $tmpOut = Join-Path ([System.IO.Path]::GetTempPath()) "ze_gate_check_${projName}.dll"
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
                if ($projRaw -match 'CS2MenuManager') { $refs += "/r:$menuApi" }
                $cscOut = & $cscFallback /nologo /target:library /noconfig /nostdlib /langversion:latest /nullable:enable /warnaserror:CS0618 /out:$tmpOut @refs @csFiles 2>&1
                if ($LASTEXITCODE -ne 0) {
                    $gate1bErrors += "Build failed for $($proj.Name): $($cscOut -join ' | ')"
                }
                Remove-Item $tmpOut -ErrorAction SilentlyContinue
            }
            }
        } else {
            $gate1bErrors += "Found .csproj files but neither 'dotnet' SDK nor csc.exe fallback was found."
        }
    } else {
        Write-Host "  No local .csproj projects in C:\cs2ze\; skipping dotnet build." -ForegroundColor DarkGray
    }
} else {
    Write-Host "  Skipped dotnet build (-FastOnly)." -ForegroundColor DarkGray
}

if ($gate1bErrors.Count -gt 0) {
    Write-Host "[FAIL] Gate 1B failed:" -ForegroundColor Red
    $gate1bErrors | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    $failedGates += "Gate 1B (Plugin Build & Binary Hygiene)"
} else {
    Write-Host "[PASS] Plugin hygiene and binary checks passed." -ForegroundColor Green
}
$sw1b.Stop()
$timings.Add("1B: $([math]::Round($sw1b.Elapsed.TotalSeconds, 2))s")

# ==============================================================================
# Gate 1C: Server Boundaries, Store Integrity & Path Hygiene
# ==============================================================================
$sw1c = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "`n[Gate 1C] Server Boundaries, Store Integrity & Path Hygiene..." -ForegroundColor Yellow
$gate1cErrors = @()

$storeJsonPath = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\cs2-store.json"
if (Test-Path $storeJsonPath) {
    $storeObj = Get-Content -Raw $storeJsonPath | ConvertFrom-Json
    $script:storeTotal = 0
    $script:nonZeroItems = @()
    $script:flaggedItems = @()
    function Walk-StoreItems($node) {
        if ($null -eq $node) { return }
        if ($node -is [System.Management.Automation.PSCustomObject]) {
            $props = $node.PSObject.Properties
            if ($props['price'] -or $props['flag']) {
                $script:storeTotal++
                $p = if ($props['price']) { [string]$props['price'].Value } else { "0" }
                $f = if ($props['flag']) { [string]$props['flag'].Value } else { "" }
                $n = if ($props['name']) { [string]$props['name'].Value } else { "?" }
                if ($p -ne "0") { $script:nonZeroItems += "$n (price=$p)" }
                if ($f -ne "") { $script:flaggedItems += "$n (flag=$f)" }
            }
            foreach ($prop in $props) { Walk-StoreItems $prop.Value }
        } elseif ($node -is [System.Collections.IEnumerable] -and -not ($node -is [string])) {
            foreach ($el in $node) { Walk-StoreItems $el }
        }
    }
    Walk-StoreItems $storeObj
    if ($script:nonZeroItems.Count -gt 0) {
        $gate1cErrors += "cs2-store.json has $($script:nonZeroItems.Count) item(s) with non-zero price (e.g. $($script:nonZeroItems[0]))"
    }
    if ($script:flaggedItems.Count -gt 0) {
        $gate1cErrors += "cs2-store.json has $($script:flaggedItems.Count) item(s) with VIP/admin flag locks (e.g. $($script:flaggedItems[0]))"
    }
    if ($script:storeTotal -gt $MaxStoreItems) {
        $gate1cErrors += "cs2-store.json has $($script:storeTotal) items (> MaxStoreItems $MaxStoreItems baseline protection limit)"
    }
}

$storeTomlPath = Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml"
if (Test-Path $storeTomlPath) {
    $tomlRaw = Get-Content -Raw $storeTomlPath
    if ($tomlRaw -notmatch '(?ms)\[DefaultModels\].*?Terrorist\s*=\s*\[\s*\].*?CounterTerrorist\s*=\s*\[\s*\]') {
        $gate1cErrors += "cs2-store config.toml [DefaultModels] must have empty Terrorist = [] and CounterTerrorist = []"
    }
}

foreach ($legacyRel in @("game\csgo\cfg\cs2fixes", "game\csgo\cfg\maps")) {
    $legacyDir = Join-Path $repoRoot $legacyRel
    if (Test-Path $legacyDir) {
        $cfgs = Get-ChildItem $legacyDir -Filter "*.cfg" -Recurse -ErrorAction SilentlyContinue
        if ($cfgs.Count -gt 0) {
            $gate1cErrors += "Deprecated legacy .cfg files found in ${legacyRel}: $($cfgs.Name -join ', ')"
        }
    }
}

$myIniPath = Join-Path $repoRoot "mariadb\data\my.ini"
$batPath = Join-Path $repoRoot "game\bin\win64\1_start_ze.bat"
if (-not (Test-Path $myIniPath) -or ((Get-Content -Raw $myIniPath) -notmatch '(?m)^\s*bind-address\s*=\s*127\.0\.0\.1\b')) {
    $gate1cErrors += "mariadb\data\my.ini must contain bind-address=127.0.0.1"
}
if (-not (Test-Path $batPath) -or ((Get-Content -Raw $batPath) -notmatch '--bind-address=127\.0\.0\.1\b')) {
    $gate1cErrors += "1_start_ze.bat must pass --bind-address=127.0.0.1 to mariadbd.exe"
}

$adminSources = @()
foreach ($pat in @("*PracticeCmd*.cs", "*AmmoFix*.cs", "*ItemSpawnGlow*.cs", "*UserPrefsLocal*.cs")) {
    $adminSources += @(Get-ChildItem (Join-Path $repoRoot "src") -Filter $pat -Recurse -ErrorAction SilentlyContinue)
}
if (-not ($adminSources | Where-Object { $_.Name -like "*PracticeCmd*.cs" })) {
    $gate1cErrors += "PracticeCmd.cs source not found inside src\ to audit [RequiresPermissions] attributes"
} else {
    foreach ($src in $adminSources) {
        $relSrc = Get-RelativeUnixPath -RootPath $repoRoot -FullPath $src.FullName
        $rawSrc = Get-Content -Raw $src.FullName
        if ($src.Name -like "*PracticeCmd*.cs" -and ($rawSrc -match 'FakeConVar<bool>.*ze_practice_mode') -and ($rawSrc -match '\[ConsoleCommand\("ze_practice_mode"')) {
            $gate1cErrors += "${relSrc}: duplicate FakeConVar + [ConsoleCommand] registration on ze_practice_mode"
        }
        $lines = @(Get-Content $src.FullName)
        for ($i = 0; $i -lt $lines.Length; $i++) {
            if ($lines[$i] -match '\[ConsoleCommand\(') {
                $windowStart = [Math]::Max(0, $i - 3)
                $windowEnd = [Math]::Min($lines.Length - 1, $i + 3)
                $block = ($lines[$windowStart..$windowEnd]) -join "`n"
                if ($block -notmatch '\[RequiresPermissions\("@css/(cheats|root)"\)\]') {
                    $gate1cErrors += "${relSrc}:$($i+1) [ConsoleCommand] missing [RequiresPermissions(""@css/cheats"")] or [RequiresPermissions(""@css/root"")]"
                }
            }
        }
    }
}

if ($gate1cErrors.Count -gt 0) {
    Write-Host "[FAIL] Gate 1C failed:" -ForegroundColor Red
    $gate1cErrors | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    $failedGates += "Gate 1C (Server Boundaries, Store Integrity & Path Hygiene)"
} else {
    Write-Host "[PASS] Server boundaries, store integrity, and path hygiene passed." -ForegroundColor Green
}
$sw1c.Stop()
$timings.Add("1C: $([math]::Round($sw1c.Elapsed.TotalSeconds, 2))s")

# ==============================================================================
# Gate 1D: Mechanical Anti-Patterns & Secret-Leak Scan
# ==============================================================================
$sw1d = [System.Diagnostics.Stopwatch]::StartNew()
Write-Host "`n[Gate 1D] Mechanical Anti-Patterns & Secret-Leak Scan..." -ForegroundColor Yellow
$gate1dViolations = @()

$rulesFile = Join-Path $repoRoot "tool\ze_gate_rules.json"
$scopeFiles = @{
    "cfg"          = @(
        (Join-Path $repoRoot "game\csgo\cfg\server.cfg"),
        (Join-Path $repoRoot "game\csgo\cfg\gamemode_casual_server.cfg")
    )
    "cs2fixes_cfg" = @(
        (Join-Path $repoRoot "game\csgo\addons\cs2fixes\cfg\cs2fixes.cfg")
    )
    "mam_cfg"      = @(
        (Join-Path $repoRoot "game\csgo\cfg\multiaddonmanager\multiaddonmanager.cfg")
    )
    "db_and_bat"   = @(
        (Join-Path $repoRoot "mariadb\data\my.ini"),
        (Join-Path $repoRoot "game\bin\win64\1_start_ze.bat")
    )
    "store_toml"   = @(
        (Join-Path $repoRoot "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml")
    )
    "csharp"       = @(Get-ChildItem (Join-Path $repoRoot "src") -Filter "*.cs" -Recurse -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
    "tool_ps1"     = @(Get-ChildItem (Join-Path $repoRoot "tool") -Filter "*.ps1" -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
}

if (Test-Path $rulesFile) {
    $ruleConfig = Get-Content $rulesFile -Raw | ConvertFrom-Json
    foreach ($rule in $ruleConfig.rules) {
        $targets = $scopeFiles[[string]$rule.scope]
        if (-not $targets) { continue }
        foreach ($targetPath in $targets) {
            if (-not $targetPath -or -not (Test-Path $targetPath)) { continue }
            $relPath = Get-RelativeUnixPath -RootPath $repoRoot -FullPath $targetPath
            if ($rule.excludePathPattern -and ($relPath -match [string]$rule.excludePathPattern)) { continue }

            $fileLines = @(Get-Content $targetPath)
            for ($i = 0; $i -lt $fileLines.Length; $i++) {
                $lineNum = $i + 1
                $line = $fileLines[$i].Trim()
                if ($line.StartsWith("//") -or $line.StartsWith("#") -or $line.StartsWith("REM ", [System.StringComparison]::OrdinalIgnoreCase)) { continue }
                if ($line -match '(//|#)\s*gate-1d-ok:\s*\S+') { continue }
                if ($line -match [string]$rule.pattern) {
                    $gate1dViolations += "[$($rule.name)] ${relPath}:${lineNum} : $line"
                }
            }
        }
    }
}

# Secret-leak scan across .md, .txt, and tool/*.ps1 files
$secretsToCheck = @()
$serverCfgPath = Join-Path $repoRoot "game\csgo\cfg\server.cfg"
if (Test-Path $serverCfgPath) {
    $srvContent = Get-Content -Raw $serverCfgPath
    if ($srvContent -match 'rcon_password\s+"([^"]+)"') {
        $secretsToCheck += @{ Name = "rcon_password"; Value = $Matches[1] }
    }
}
if (Test-Path $batPath) {
    $batContent = Get-Content -Raw $batPath
    if ($batContent -match '\+sv_setsteamaccount\s+([A-Za-z0-9]{16,})') {
        $secretsToCheck += @{ Name = "GSLT (+sv_setsteamaccount)"; Value = $Matches[1] }
    }
}
$dbPassToCheck = ""
if (Test-Path $storeTomlPath) {
    $tomlContent = Get-Content -Raw $storeTomlPath
    if ($tomlContent -match '(?m)^\s*Pass\s*=\s*"([^"]+)"' -and $Matches[1].Length -ge 3) {
        $dbPassToCheck = $Matches[1]
    }
}

$scanTargets = @(Get-ChildItem $repoRoot -Include *.md, *.txt -Recurse -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\dist\\' })
$scanTargets += @(Get-ChildItem (Join-Path $repoRoot "tool") -Filter "*.ps1" -ErrorAction SilentlyContinue)
$dbCredRegex = if ($dbPassToCheck) { "(?i)(Pass\s*=\s*`"$([regex]::Escape($dbPassToCheck))`"|-p$([regex]::Escape($dbPassToCheck))\b)" } else { "" }

foreach ($doc in $scanTargets) {
    $docRaw = Get-Content -Raw $doc.FullName -ErrorAction SilentlyContinue
    if (-not $docRaw) { continue }
    $relDoc = Get-RelativeUnixPath -RootPath $repoRoot -FullPath $doc.FullName
    foreach ($sec in $secretsToCheck) {
        if ($docRaw.Contains($sec.Value)) {
            $gate1dViolations += "[Secret Leak: $($sec.Name)] $relDoc contains raw secret value"
        }
    }
    if ($dbCredRegex -and ($docRaw -match $dbCredRegex)) {
        $gate1dViolations += "[Secret Leak: MariaDB Pass] $relDoc contains plain-text DB password"
    }
}

if ($gate1dViolations.Count -gt 0) {
    Write-Host "[FAIL] Gate 1D violations found:" -ForegroundColor Red
    $gate1dViolations | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    $failedGates += "Gate 1D (Mechanical Anti-Patterns & Secret-Leak Scan)"
} else {
    Write-Host "[PASS] Zero anti-pattern or secret-leak violations found." -ForegroundColor Green
}
$sw1d.Stop()
$timings.Add("1D: $([math]::Round($sw1d.Elapsed.TotalSeconds, 2))s")

# ==============================================================================
# Final Summary
# ==============================================================================
if ($failedGates.Count -gt 0) {
    Write-Host "`n========================================" -ForegroundColor Red
    Write-Host " [FAIL] QUALITY GATES FAILED" -ForegroundColor Red
    Write-Host " Summary of failing gates:" -ForegroundColor Red
    $failedGates | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    Write-Host "========================================" -ForegroundColor Red
    Write-TimingSummary
    exit 1
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " [PASS] ALL TIER 1 QUALITY GATES PASSED" -ForegroundColor Green
Write-Host "========================================" -ForegroundColor Cyan
Write-TimingSummary
exit 0
