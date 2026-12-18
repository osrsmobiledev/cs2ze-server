# File: tool/smoke_test_server.ps1
# Purpose: Automated live-boot audit for C:\cs2ze\ (MariaDB + patch_gameinfo + cs2.exe + local RCON + console.log)

param(
    [switch]$TestMapChange,
    [int]$BootTimeoutSeconds = 120
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$cs2Exe = "$root\game\bin\win64\cs2.exe"
$csgoDir = "$root\game\csgo"
$consoleLog = "$csgoDir\addons\metamod\console.log"
$serverCfg = "$csgoDir\cfg\server.cfg"
$batFile = "$root\game\bin\win64\1_start_ze.bat"
$mariadbExe = "$root\mariadb\bin\mariadbd.exe"
$mariadbAdmin = "$root\mariadb\bin\mariadb-admin.exe"
$storeToml = "$csgoDir\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml"

# Read secrets strictly in memory (never print)
$dbUser = "root"
$dbPass = ""
$dbPort = "3306"
if (Test-Path $storeToml) {
    $tomlRaw = Get-Content -Raw $storeToml
    if ($tomlRaw -match '(?m)^\s*User\s*=\s*"([^"]+)"') { $dbUser = $Matches[1] }
    if ($tomlRaw -match '(?m)^\s*Pass\s*=\s*"([^"]+)"') { $dbPass = $Matches[1] }
    if ($tomlRaw -match '(?m)^\s*Port\s*=\s*(\d+)') { $dbPort = $Matches[1] }
}

# Read secrets strictly in memory (never print)
$rconPass = ""
if (Test-Path $serverCfg) {
    $srvRaw = Get-Content -Raw $serverCfg
    if ($srvRaw -match 'rcon_password\s+"([^"]+)"') { $rconPass = $Matches[1] }
}
$gslt = ""
if (Test-Path $batFile) {
    $batRaw = Get-Content -Raw $batFile
    if ($batRaw -match '\+sv_setsteamaccount\s+([A-Za-z0-9]{16,})') { $gslt = $Matches[1] }
}
if (-not $rconPass) {
    Write-Error "Missing rcon_password in server.cfg."
    exit 1
}
$gsltFlag = if ($gslt) { "+sv_setsteamaccount $gslt " } else { "" }

function Protect-Text {
    param([string]$Text)
    if (-not $Text) { return "" }
    $out = $Text
    if ($rconPass) { $out = $out.Replace($rconPass, "<RCON_REDACTED>") }
    if ($gslt) { $out = $out.Replace($gslt, "<GSLT_REDACTED>") }
    $out = [regex]::Replace($out, '\b(?!127\.0\.0\.1\b|0\.0\.0\.0\b|192\.168\.\d+\.\d+\b|10\.\d+\.\d+\.\d+\b)(?:\d{1,3}\.){3}\d{1,3}\b', '<IP_REDACTED>')
    return $out
}

function New-RconPacket {
    param([int]$Id, [int]$Type, [string]$Body)
    $bodyBytes = [System.Text.Encoding]::UTF8.GetBytes($Body)
    $size = 4 + 4 + $bodyBytes.Length + 2
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([int]$size)
    $bw.Write([int]$Id)
    $bw.Write([int]$Type)
    $bw.Write($bodyBytes)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    return $ms.ToArray()
}

function Read-RconPacket {
    param([System.IO.BinaryReader]$Br)
    $size = $Br.ReadInt32()
    $id = $Br.ReadInt32()
    $type = $Br.ReadInt32()
    $bodyLen = $size - 10
    $bodyBytes = if ($bodyLen -gt 0) { $Br.ReadBytes($bodyLen) } else { @() }
    $null = $Br.ReadBytes(2)
    $body = if ($bodyBytes.Length -gt 0) { [System.Text.Encoding]::UTF8.GetString($bodyBytes) } else { "" }
    return [PSCustomObject]@{ Id = $id; Type = $type; Body = $body }
}

function Invoke-RconCommand {
    param([string]$HostAddr, [int]$Port, [string]$Password, [string]$Command)
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.ReceiveTimeout = 3000
        $client.SendTimeout = 3000
        $client.Connect($HostAddr, $Port)
        $stream = $client.GetStream()
        $br = New-Object System.IO.BinaryReader($stream)

        # Auth
        $authPkt = New-RconPacket -Id 1 -Type 3 -Body $Password
        $stream.Write($authPkt, 0, $authPkt.Length)
        $stream.Flush()

        $authed = $false
        for ($i = 0; $i -lt 3; $i++) {
            $resp = Read-RconPacket -Br $br
            if ($resp.Type -eq 2) {
                if ($resp.Id -eq -1) { throw "RCON authentication failed" }
                $authed = $true
                break
            }
        }
        if (-not $authed) { throw "RCON auth response not received" }

        # Execute command
        $cmdPkt = New-RconPacket -Id 2 -Type 2 -Body $Command
        $stream.Write($cmdPkt, 0, $cmdPkt.Length)
        $stream.Flush()

        Start-Sleep -Milliseconds 350
        $sb = New-Object System.Text.StringBuilder
        $client.ReceiveTimeout = 600
        while ($true) {
            try {
                if (-not $stream.DataAvailable -and $sb.Length -gt 0) {
                    Start-Sleep -Milliseconds 150
                    if (-not $stream.DataAvailable) { break }
                }
                $pkt = Read-RconPacket -Br $br
                if ($pkt.Body) { [void]$sb.Append($pkt.Body) }
            } catch {
                break
            }
        }
        return $sb.ToString()
    } finally {
        $client.Close()
    }
}

$cs2Proc = $null
$startedMariaHere = $false
$checks = New-Object System.Collections.Generic.List[object]

function Add-Check {
    param([string]$Name, [bool]$Passed, [string]$Detail = "")
    $checks.Add([PSCustomObject]@{ Name = $Name; Passed = $Passed; Detail = (Protect-Text $Detail) })
    if ($Passed) {
        Write-Host "[PASS] $Name" -ForegroundColor Green -NoNewline
        if ($Detail) { Write-Host (" - " + (Protect-Text $Detail)) -ForegroundColor DarkGray } else { Write-Host "" }
    } else {
        Write-Host "[FAIL] $Name" -ForegroundColor Red -NoNewline
        if ($Detail) { Write-Host (" - " + (Protect-Text $Detail)) -ForegroundColor Red } else { Write-Host "" }
    }
}

try {
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host " CS2 ZE Live-Boot Smoke Test & Audit    " -ForegroundColor Cyan
    Write-Host "========================================" -ForegroundColor Cyan

    # 1. Start MariaDB if needed
    $existingMaria = Get-Process mariadbd -ErrorAction SilentlyContinue
    if (-not $existingMaria) {
        Write-Host "Starting local MariaDB (127.0.0.1:$dbPort)..." -ForegroundColor Yellow
        $null = Start-Process -FilePath $mariadbExe -ArgumentList "--datadir=$root\mariadb\data", "--bind-address=127.0.0.1", "--port=$dbPort" -WindowStyle Hidden -PassThru
        $startedMariaHere = $true
        Start-Sleep -Seconds 2
    }

    # 2. Run patch_gameinfo.ps1
    Write-Host "Running patch_gameinfo.ps1..." -ForegroundColor Yellow
    & powershell -ExecutionPolicy Bypass -File "$root\patch_gameinfo.ps1"

    # 3. Clear old console.log and launch cs2.exe
    if (Test-Path $consoleLog) { Remove-Item $consoleLog -Force }
    $cs2Args = "-dedicated -console -usercon -condebug -nomaster -port 27015 -maxplayers 16 +ip 0.0.0.0 +sv_lan 0 ${gsltFlag}+game_type 0 +game_mode 0 +map de_dust2 +host_workshop_collection 3857774206"
    Write-Host "Launching cs2.exe (waiting up to ${BootTimeoutSeconds}s for workshop collection 3857774206)..." -ForegroundColor Yellow
    $cs2Proc = Start-Process -FilePath $cs2Exe -WorkingDirectory "$root\game\bin\win64" -ArgumentList $cs2Args -WindowStyle Minimized -PassThru

    # 4. Poll console.log until target map spawns and network socket is open
    $booted = $false
    $bootMap = ""
    $swBoot = [System.Diagnostics.Stopwatch]::StartNew()
    while ($swBoot.Elapsed.TotalSeconds -lt $BootTimeoutSeconds) {
        if ($cs2Proc.HasExited) { throw "cs2.exe exited prematurely with code $($cs2Proc.ExitCode)" }
        if (Test-Path $consoleLog) {
            $logText = Get-Content -Raw $consoleLog -ErrorAction SilentlyContinue
            if ($logText -match 'Gameserver logged on to Steam' -and $logText -match 'SV:\s+Spawn Server:\s+(ze_\S+)') {
                $bootMap = $Matches[1]
                $booted = $true
                break
            }
        }
        Start-Sleep -Seconds 2
    }
    $swBoot.Stop()
    Add-Check "Server Boot ($bootMap)" $booted "Booted in $([math]::Round($swBoot.Elapsed.TotalSeconds,1))s"
    if (-not $booted) { throw "Server did not finish booting workshop map within ${BootTimeoutSeconds}s" }

    Start-Sleep -Seconds 3

    # 5. Query live server via local RCON
    $metaOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "meta list"
    $cssOut  = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "css_plugins list"
    $p2pOut   = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "net_p2p_listen_dedicated"
    $cheatOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "sv_cheats"
    $lanOut   = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "sv_lan"
    $banOut   = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "cs2f_fix_game_bans"
    $pmOut    = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "ze_practice_mode"
    $statOut  = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "status"

    # Evaluate Metamod
    $mmMissing = @()
    foreach ($m in @("CS2Fixes", "MultiAddonManager", "CounterStrikeSharp", "StripperCS2")) {
        if ($metaOut -notmatch $m) { $mmMissing += $m }
    }
    $mmFailed = ($metaOut -match '\bFAILED\b|\bERROR\b')
    Add-Check "Metamod Plugins Loaded (4/4)" (($mmMissing.Count -eq 0) -and (-not $mmFailed)) $(if ($mmMissing.Count -gt 0) { "Missing: $($mmMissing -join ', ')" } else { "All 4 loaded" })

    # Evaluate CSSharp plugins
    $expectedCss = @("Store", "CS2MenuManager", "CS2 HitMark", "BossHud", "ZE Boss HitMark Bridge", "ZR 10-to-1 Countdown Audio", "Fortnite Emotes", "HealthshotCmd", "PracticeCmd", "ZE Universal AmmoFix (Clip1)", "ZE Unpicked Item Spawn Glow", "CS2Fixes Local User Preferences API")
    $cssMissing = @()
    foreach ($p in $expectedCss) {
        if ($cssOut -notmatch [regex]::Escape($p)) { $cssMissing += $p }
    }
    if ($cssMissing.Count -gt 0) { Write-Host "[DEBUG css_plugins list]`n$cssOut" -ForegroundColor DarkGray }
    Add-Check "CounterStrikeSharp Plugins Loaded (12/12)" ($cssMissing.Count -eq 0) $(if ($cssMissing.Count -gt 0) { "Missing: $($cssMissing -join ', ')" } else { "All 12 loaded" })

    # Evaluate ConVars
    Add-Check "net_p2p_listen_dedicated = 1" ($p2pOut -match '=\s*(true|1)\b') ($p2pOut.Trim())
    Add-Check "sv_cheats = 0" ($cheatOut -match '=\s*(false|0)\b') ($cheatOut.Trim())
    Add-Check "sv_lan = 0" ($lanOut -match '=\s*(false|0)\b') ($lanOut.Trim())
    Add-Check "cs2f_fix_game_bans = 1" ($banOut -match '=\s*(true|1)\b') ($banOut.Trim())
    Add-Check "ze_practice_mode = 0/false" ($pmOut -match '=\s*(false|0)\b') ($pmOut.Trim())

    # Evaluate status
    $hasMap = ($bootMap -ne "") -and ($statOut -match [regex]::Escape($bootMap))
    $hasSteamId = $statOut -match '\[[GA]:1:[^\]]+\]'
    $steamIdStr = if ($hasSteamId) { $Matches[0] } else { "none" }
    Add-Check "Status Map & SteamID3" ($hasMap -and $hasSteamId) "map=$bootMap, steamid3=$steamIdStr"

    # Optional map change test
    if ($TestMapChange) {
        Write-Host "Testing live map change to ze_santassination_p (3307061089)..." -ForegroundColor Yellow
        $mapCmdOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "host_workshop_map 3307061089"
        if ($mapCmdOut) { Write-Host "[host_workshop_map] $($mapCmdOut.Trim())" -ForegroundColor DarkGray }
        $switched = $false
        $fallbackSent = $false
        $swMap = [System.Diagnostics.Stopwatch]::StartNew()
        while ($swMap.Elapsed.TotalSeconds -lt $BootTimeoutSeconds) {
            if ($cs2Proc.HasExited) { throw "cs2.exe crashed during map change!" }
            $logText = Get-Content -Raw $consoleLog -ErrorAction SilentlyContinue
            if ($logText -match 'SV:\s+Spawn Server:\s+ze_santassination_p') {
                $switched = $true
                break
            }
            if (-not $fallbackSent -and $swMap.Elapsed.TotalSeconds -ge 12) {
                $fallbackSent = $true
                $clOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "changelevel ze_santassination_p"
                if ($clOut) { Write-Host "[changelevel fallback] $($clOut.Trim())" -ForegroundColor DarkGray }
            }
            Start-Sleep -Seconds 2
        }
        $swMap.Stop()
        Start-Sleep -Seconds 2
        $stat2 = if ($switched) { Invoke-RconCommand "127.0.0.1" 27015 $rconPass "status" } else { "" }
        Add-Check "Live Map Change (ze_santassination_p)" ($switched -and ($stat2 -match 'ze_santassination_p')) "Loaded in $([math]::Round($swMap.Elapsed.TotalSeconds,1))s"

        if ($switched) {
            $mapPlacedOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "mp_weapons_allow_map_placed"
            $partOut      = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "cs2f_block_particle_msgs"
            $ewEnOut      = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "entwatch_enable"
            $ewHudOut     = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "entwatch_hud"
            $ewGlowOut      = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "entwatch_glow"
            $ewGlowTeamOut  = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "entwatch_glow_team"
            $infAmmoOut     = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "cs2f_infinite_reserve_ammo"
            $hudOutRoundOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "cs2f_disable_hud_outside_round"
            $mzMinOut       = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "zr_infect_spawn_mz_min_count"
            $clinchOut      = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "mp_match_can_clinch"
            $prefsApiOut    = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "cs2f_user_prefs_api"
            $findEwOut      = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "find entwatch"

            Add-Check "mp_weapons_allow_map_placed = 1" ($mapPlacedOut -match '=\s*(true|1)\b') ($mapPlacedOut.Trim())
            Add-Check "cs2f_block_particle_msgs = 0" ($partOut -match '=\s*(false|0)\b') ($partOut.Trim())
            Add-Check "entwatch_enable = 1" ($ewEnOut -match '=\s*(true|1)\b') ($ewEnOut.Trim())
            Add-Check "entwatch_hud = 1" ($ewHudOut -match '=\s*(true|1)\b') ($ewHudOut.Trim())
            Add-Check "entwatch_glow = 9999" ($ewGlowOut -match '=\s*9999\b') ($ewGlowOut.Trim())
            Add-Check "entwatch_glow_team = 0" ($ewGlowTeamOut -match '=\s*(false|0)\b') ($ewGlowTeamOut.Trim())
            Add-Check "cs2f_infinite_reserve_ammo = 1" ($infAmmoOut -match '=\s*(true|1)\b') ($infAmmoOut.Trim())
            Add-Check "cs2f_disable_hud_outside_round = 1" ($hudOutRoundOut -match '=\s*(true|1)\b') ($hudOutRoundOut.Trim())
            Add-Check "zr_infect_spawn_mz_min_count = 1" ($mzMinOut -match '=\s*1\b') ($mzMinOut.Trim())
            Add-Check "mp_match_can_clinch = 0" ($clinchOut -match '=\s*(false|0)\b') ($clinchOut.Trim())
            Add-Check "cs2f_user_prefs_api = 127.0.0.1:8787/prefs/" ($prefsApiOut -match '127\.0\.0\.1:8787/prefs/') ($prefsApiOut.Trim())

            $logAfter = Get-Content -Raw $consoleLog -ErrorAction SilentlyContinue
            $ewParseErr = ($logAfter -match '(?i)EntWatch.*(error|fail|parse)')
            Add-Check "ze_santassination_p EntWatch Config Load" (-not $ewParseErr) $(if ($ewParseErr) { "EntWatch parse/load error in console.log" } else { "Zero EntWatch load errors" })
            $prefsListening = $false
            $prefsDetail = "127.0.0.1:8787 not reachable"
            try {
                $resp = Invoke-WebRequest -UseBasicParsing -Uri "http://127.0.0.1:8787/prefs/0" -TimeoutSec 3 -ErrorAction Stop
                $postResp = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:8787/prefs/0" -ContentType "application/json" -Body "{}" -TimeoutSec 3 -ErrorAction Stop
                $postObj = $postResp.Content | ConvertFrom-Json
                $nonStringKeys = @()
                if ($postObj -and $postObj.PSObject.Properties) {
                    foreach ($prop in $postObj.PSObject.Properties) {
                        if ($prop.Value -isnot [string]) { $nonStringKeys += "$($prop.Name)=$(if ($null -eq $prop.Value) { 'null' } else { $prop.Value.GetType().Name })" }
                    }
                }
                $prefsListening = ($resp.StatusCode -eq 200) -and ($postResp.StatusCode -eq 200) -and ($nonStringKeys.Count -eq 0)
                if ($nonStringKeys.Count -gt 0) {
                    $prefsDetail = "POST returned non-string JSON values: $($nonStringKeys -join ', ')"
                } else {
                    $prefsDetail = "GET=$($resp.StatusCode), POST=$($postResp.StatusCode) (strict string->string JSON) on 127.0.0.1:8787/prefs/0"
                }
            } catch {
                $prefsDetail = $_.Exception.Message
            }
            Add-Check "UserPrefsLocal HTTP Listener Active" $prefsListening $prefsDetail

            Write-Host "`n--- Active EntWatch ConVars (find entwatch) ---" -ForegroundColor Cyan
            Write-Host ($findEwOut.Trim()) -ForegroundColor Gray
            Write-Host "-----------------------------------------------`n" -ForegroundColor Cyan

            $findVoteOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "find cs2f_vote"
            $findRtvOut  = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "find rtv"
            Write-Host "`n--- Active Vote/RTV ConVars (find cs2f_vote / find rtv) ---" -ForegroundColor Cyan
            Write-Host ($findVoteOut.Trim()) -ForegroundColor Gray
            Write-Host ($findRtvOut.Trim()) -ForegroundColor Gray
            Write-Host "-------------------------------------------------------------`n" -ForegroundColor Cyan
        }
    }

    # Scan console.log for fatal errors / DB errors
    $logLines = Get-Content $consoleLog -ErrorAction SilentlyContinue
    $fatalLines = @($logLines | Where-Object { $_ -match 'Unhandled exception|Failed to load plugin|MySqlException|Access denied for user|Assertion Failed|EF_IN_STAGING_LIST|WriteEnterPVS' })
    Add-Check "Zero Unhandled Plugin/DB Errors in console.log" ($fatalLines.Count -eq 0) $(if ($fatalLines.Count -gt 0) { $fatalLines[0] } else { "Clean" })
}
finally {
    Write-Host "`nCleaning up test processes..." -ForegroundColor Yellow
    if ($cs2Proc -and -not $cs2Proc.HasExited) {
        try { $null = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "quit" } catch {}
        Start-Sleep -Seconds 3
        if (-not $cs2Proc.HasExited) { Stop-Process -Id $cs2Proc.Id -Force -ErrorAction SilentlyContinue }
    }
    if ($startedMariaHere) {
        if ($dbPass) { & $mariadbAdmin -h 127.0.0.1 -P $dbPort -u $dbUser "-p$dbPass" shutdown 2>$null }
        else { & $mariadbAdmin -h 127.0.0.1 -P $dbPort -u $dbUser shutdown 2>$null }
        Start-Sleep -Seconds 1
        Get-Process mariadbd -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }
}

$failed = @($checks | Where-Object { -not $_.Passed })
Write-Host "`n========================================" -ForegroundColor Cyan
if ($failed.Count -gt 0) {
    Write-Host " [FAIL] LIVE SMOKE TEST FAILED ($($failed.Count) checks)" -ForegroundColor Red
    exit 1
} else {
    Write-Host " [PASS] ALL LIVE SMOKE TEST CHECKS PASSED" -ForegroundColor Green
    exit 0
}
