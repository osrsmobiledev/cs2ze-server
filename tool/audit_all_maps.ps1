<#
.SYNOPSIS
    Deep Automated Pre-Playtest Audit:
    1. Runs a 20s bot-round sanity check on the first enabled map in maplist.jsonc (ZR infection + countdown).
    2. Live-loads all enabled maps in maplist.jsonc one by one via RCON host_workshop_map.
    3. Captures exact status map name, capitalization match, EntWatch/BossHud load, and console.log errors.
#>
param(
    [int]$BootTimeoutSeconds = 120,
    [int]$MapTimeoutSeconds = 180,
    [string]$FilterMap = ""
)

$ErrorActionPreference = "Stop"
$root         = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$cs2Exe       = Join-Path $root "game\bin\win64\cs2.exe"
$mariadbExe   = Join-Path $root "mariadb\bin\mariadbd.exe"
$mariadbAdmin = Join-Path $root "mariadb\bin\mariadb-admin.exe"
$consoleLog   = Join-Path $root "game\csgo\addons\metamod\console.log"
$serverCfg    = Join-Path $root "game\csgo\cfg\server.cfg"
$batFile      = Join-Path $root "game\bin\win64\1_start_ze.bat"
$maplistFile  = Join-Path $root "game\csgo\addons\cs2fixes\configs\maplist.jsonc"
$ewDir        = Join-Path $root "game\csgo\addons\cs2fixes\configs\entwatch\maps"
$bhDir        = Join-Path $root "game\csgo\addons\counterstrikesharp\configs\plugins\BossHud\maps"
$storeToml    = Join-Path $root "game\csgo\addons\counterstrikesharp\configs\plugins\cs2-store\config.toml"

$dbUser = "root"; $dbPass = ""; $dbPort = "3306"
if (Test-Path $storeToml) {
    $tomlRaw = Get-Content -Raw $storeToml
    if ($tomlRaw -match '(?m)^\s*User\s*=\s*"([^"]+)"') { $dbUser = $Matches[1] }
    if ($tomlRaw -match '(?m)^\s*Pass\s*=\s*"([^"]+)"') { $dbPass = $Matches[1] }
    if ($tomlRaw -match '(?m)^\s*Port\s*=\s*(\d+)') { $dbPort = $Matches[1] }
}

$rconMatch = (Get-Content $serverCfg | Select-String '^\s*rcon_password\s+"([^"]+)"')
if (-not $rconMatch) { throw "Could not find rcon_password in $serverCfg" }
$rconPass = $rconMatch.Matches[0].Groups[1].Value

$gsltMatch = (Get-Content $batFile | Select-String '\+sv_setsteamaccount\s+([A-Za-z0-9]+)')
$gsltFlag = if ($gsltMatch) { "+sv_setsteamaccount $($gsltMatch.Matches[0].Groups[1].Value) " } else { "" }

$rawMl = Get-Content -Raw $maplistFile
$cleanMl = [regex]::Replace($rawMl, '/\*[\s\S]*?\*/', '')
$cleanMl = [regex]::Replace($cleanMl, '(?m)//(?=(?:[^"]*"[^"]*")*[^"]*$)[^\r\n]*', '')
$mlObj = $cleanMl | ConvertFrom-Json

function Send-RconPacket([System.IO.Stream]$stream, [int]$id, [int]$type, [string]$body) {
    $bodyBytes = [System.Text.Encoding]::UTF8.GetBytes($body)
    $packetLen = 4 + 4 + $bodyBytes.Length + 2
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([int]$packetLen)
    $bw.Write([int]$id)
    $bw.Write([int]$type)
    $bw.Write($bodyBytes)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $buf = $ms.ToArray()
    $stream.Write($buf, 0, $buf.Length)
    $stream.Flush()
}

function Read-RconPacket([System.IO.Stream]$stream) {
    $lenBuf = New-Object byte[] 4
    $read = 0
    while ($read -lt 4) {
        $n = $stream.Read($lenBuf, $read, 4 - $read)
        if ($n -le 0) { throw "RCON connection closed" }
        $read += $n
    }
    $len = [BitConverter]::ToInt32($lenBuf, 0)
    $payload = New-Object byte[] $len
    $read = 0
    while ($read -lt $len) {
        $n = $stream.Read($payload, $read, $len - $read)
        if ($n -le 0) { throw "RCON connection closed mid-packet" }
        $read += $n
    }
    $id   = [BitConverter]::ToInt32($payload, 0)
    $type = [BitConverter]::ToInt32($payload, 4)
    $bodyLen = [Math]::Max(0, $len - 10)
    $body = [System.Text.Encoding]::UTF8.GetString($payload, 8, $bodyLen)
    return [PSCustomObject]@{ Id = $id; Type = $type; Body = $body }
}

function Invoke-RconCommand([string]$ip, [int]$port, [string]$password, [string]$command) {
    $client = New-Object System.Net.Sockets.TcpClient
    $client.ReceiveTimeout = 8000
    $client.SendTimeout = 8000
    try {
        $client.Connect($ip, $port)
        $stream = $client.GetStream()
        Send-RconPacket $stream 1 3 $password
        $authResp = Read-RconPacket $stream
        if ($authResp.Type -eq 0 -and $authResp.Id -eq 1) {
            $authResp = Read-RconPacket $stream
        }
        if ($authResp.Id -eq -1) { throw "RCON authentication failed" }

        Send-RconPacket $stream 2 2 $command
        Send-RconPacket $stream 3 0 ""
        $sb = New-Object System.Text.StringBuilder
        while ($true) {
            $pkt = Read-RconPacket $stream
            if ($pkt.Id -eq 3) { break }
            if ($pkt.Id -eq 2) { [void]$sb.Append($pkt.Body) }
        }
        return $sb.ToString()
    } finally {
        $client.Close()
    }
}

$startedMariaHere = $false
$cs2Proc = $null
$results = @()

try {
    Write-Host "========================================" -ForegroundColor Cyan
    Write-Host " CS2 ZE Maplist Deep Pre-Playtest Audit " -ForegroundColor Cyan
    Write-Host "========================================" -ForegroundColor Cyan

    $existingMaria = Get-Process mariadbd -ErrorAction SilentlyContinue
    if (-not $existingMaria) {
        Write-Host "Starting local MariaDB (127.0.0.1:$dbPort)..." -ForegroundColor Yellow
        $null = Start-Process -FilePath $mariadbExe -ArgumentList "--datadir=$root\mariadb\data", "--bind-address=127.0.0.1", "--port=$dbPort" -WindowStyle Hidden -PassThru
        $startedMariaHere = $true
        Start-Sleep -Seconds 2
    }

    & powershell -ExecutionPolicy Bypass -File "$root\patch_gameinfo.ps1" | Out-Null
    if (Test-Path $consoleLog) { Remove-Item $consoleLog -Force }

    $firstMapProp = $mlObj.Maps.PSObject.Properties | Where-Object { $_.Value.enabled -eq $true } | Select-Object -First 1
    $bootMapName = $firstMapProp.Name
    $bootMapId = $firstMapProp.Value.workshop_id
    $cs2Args = "-dedicated -console -usercon -condebug -nomaster -port 27015 -maxplayers 16 +ip 0.0.0.0 +sv_lan 0 ${gsltFlag}+game_type 0 +game_mode 0 +map de_dust2 +host_workshop_map $bootMapId"
    Write-Host "Launching cs2.exe on $bootMapName ($bootMapId)..." -ForegroundColor Yellow
    $cs2Proc = Start-Process -FilePath $cs2Exe -WorkingDirectory "$root\game\bin\win64" -ArgumentList $cs2Args -WindowStyle Minimized -PassThru

    $booted = $false
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.Elapsed.TotalSeconds -lt $BootTimeoutSeconds) {
        if ($cs2Proc.HasExited) { throw "cs2.exe exited prematurely with code $($cs2Proc.ExitCode)" }
        if (Test-Path $consoleLog) {
            $txt = Get-Content -Raw $consoleLog -ErrorAction SilentlyContinue
            if ($txt -match 'Gameserver logged on to Steam' -and $txt -match "SV:\s+Spawn Server:\s+$([regex]::Escape($bootMapName))") {
                $booted = $true
                break
            }
        }
        Start-Sleep -Seconds 2
    }
    if (-not $booted) { throw "Initial boot timed out" }
    Start-Sleep -Seconds 3

    # --- Bot-Round Sanity Check ---
    Write-Host "`n[Bot-Round Sanity] Adding bot and waiting 22s for ZR infection timer..." -ForegroundColor Yellow
    $botStartLine = (Get-Content $consoleLog).Count
    $null = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "bot_add"
    Start-Sleep -Seconds 22
    $botLines = (Get-Content $consoleLog) | Select-Object -Skip $botStartLine
    $botErrs = @($botLines | Where-Object { $_ -match 'Unhandled exception|CS2Fixes.*Error|ZrCountdownAudio.*Exception|BossHud.*Exception|PracticeCmd.*Exception|cs2-HitMark.*Exception' })
    $zrTriggered = @($botLines | Where-Object { $_ -match 'ZR|Zombie|infect|Countdown' }).Count
    Write-Host "[Bot-Round Sanity] Log lines=$($botLines.Count), ZR/Countdown hits=$zrTriggered, Exceptions=$($botErrs.Count)" -ForegroundColor $(if ($botErrs.Count -eq 0) { "Green" } else { "Red" })
    $null = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "bot_kick"
    Start-Sleep -Seconds 2

    # --- Cycle all enabled maps in maplist.jsonc ---
    $idx = 0
    $totalMaps = @($mlObj.Maps.PSObject.Properties).Count
    foreach ($prop in $mlObj.Maps.PSObject.Properties) {
        $idx++
        $cfgKey = $prop.Name
        if ($FilterMap -and $cfgKey -ne $FilterMap) { continue }
        $wid = $prop.Value.workshop_id
        Write-Host "[$idx/$totalMaps] Loading $cfgKey ($wid)..." -ForegroundColor Cyan

        $allBefore = Get-Content $consoleLog -ErrorAction SilentlyContinue
        $startLine = if ($allBefore) { $allBefore.Count } else { 0 }

        $null = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "host_workshop_map $wid"

        $spawnedMap = $null
        $swMap = [System.Diagnostics.Stopwatch]::StartNew()
        while ($swMap.Elapsed.TotalSeconds -lt $MapTimeoutSeconds) {
            if ($cs2Proc.HasExited) { throw "cs2.exe crashed while loading $cfgKey ($wid)!" }
            $slice = (Get-Content $consoleLog -ErrorAction SilentlyContinue) | Select-Object -Skip $startLine
            $spawnLine = $slice | Where-Object { $_ -match 'SV:\s+Spawn Server:\s+(\S+)' } | Select-Object -Last 1
            if ($spawnLine -match 'SV:\s+Spawn Server:\s+(\S+)') {
                $spawnedMap = $Matches[1]
                break
            }
            Start-Sleep -Seconds 2
        }
        $swMap.Stop()

        if (-not $spawnedMap) {
            $results += [PSCustomObject]@{
                MapKey = $cfgKey; WorkshopId = $wid; StatusMap = "TIMEOUT"; CaseMatch = $false;
                EwFile = (Test-Path (Join-Path $ewDir "$cfgKey.jsonc")); BhFile = (Test-Path (Join-Path $bhDir "$cfgKey.jsonc"));
                LoadSec = [math]::Round($swMap.Elapsed.TotalSeconds, 1); Warnings = "Timed out after ${MapTimeoutSeconds}s"
            }
            Write-Host "  [FAIL] TIMEOUT waiting for $cfgKey ($wid)" -ForegroundColor Red
            continue
        }

        Start-Sleep -Seconds 2
        $statOut = Invoke-RconCommand "127.0.0.1" 27015 $rconPass "status"
        $statusMap = $spawnedMap
        if ($statOut -match 'loaded spawngroup\(\s*1\)\s*:\s*SV:\s*\[1:\s*([^\s|\]]+)') {
            $statusMap = $Matches[1]
        } elseif ($statOut -match 'spawngroup.*:\s*([^\s\]]+)') {
            $statusMap = $Matches[1]
        }

        $caseMatch = ($cfgKey -ceq $statusMap)
        $ewExists = Test-Path (Join-Path $ewDir "$statusMap.jsonc")
        $bhExists = Test-Path (Join-Path $bhDir "$statusMap.jsonc")

        $mapSlice = (Get-Content $consoleLog -ErrorAction SilentlyContinue) | Select-Object -Skip $startLine
        $errLines = @($mapSlice | Where-Object {
            $_ -match 'Unhandled exception|CUtlRBTree|baseline.*overflow|EntWatch.*(error|fail|parse)|BossHud.*(error|fail|parse)|Failed to load|\[ERROR\]|Missing.*\.vmdl|Missing.*\.vsndevts'
        })
        $warnSummary = if ($errLines.Count -eq 0) { "Clean" } else { "$($errLines.Count) hit(s): " + ($errLines[0].Trim()) }

        $results += [PSCustomObject]@{
            MapKey = $cfgKey; WorkshopId = $wid; StatusMap = $statusMap; CaseMatch = $caseMatch;
            EwFile = $ewExists; BhFile = $bhExists;
            LoadSec = [math]::Round($swMap.Elapsed.TotalSeconds, 1); Warnings = $warnSummary
        }
        $color = if ($caseMatch -and $errLines.Count -eq 0) { "Green" } else { "Yellow" }
        Write-Host "  status=$statusMap | caseMatch=$caseMatch | EW=$ewExists | BH=$bhExists | $([math]::Round($swMap.Elapsed.TotalSeconds,1))s | $warnSummary" -ForegroundColor $color
    }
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
    }
}

Write-Host "`n=== MAPLIST AUDIT SUMMARY ===" -ForegroundColor Cyan
$results | Format-Table -AutoSize
$results | ConvertTo-Json -Depth 3 | Set-Content (Join-Path $root "tool\last_16map_audit.json")
