# C:\cs2ze\patch_gameinfo.ps1 — Idempotent Metamod + SDR P2P pre-flight patcher
$ErrorActionPreference = "Stop"

$gi = "C:\cs2ze\game\csgo\gameinfo.gi"
$bs = "C:\cs2ze\game\csgo\gameinfo_branchspecific.gi"

# 1. Ensure Metamod SearchPath and strip any duplicate SDR entries from gameinfo.gi
$giText = Get-Content -Path $gi -Raw
$giChanged = $false

if ($giText -notmatch 'csgo/addons/metamod') {
    $giText = $giText -replace '(Game_LowViolence\s+csgo_lv[^\r\n]*)', "`$1`r`n`t`t`tGame`tcsgo/addons/metamod"
    $giChanged = $true
    Write-Host "[Patcher] Re-injected Metamod into gameinfo.gi"
}

$cleanedGi = [regex]::Replace($giText, '(?m)^\s*"net_p2p_listen_dedicated"\s+"[^"]*"\s*\r?\n', '')
$cleanedGi = [regex]::Replace($cleanedGi, '(?m)^\s*"CreateListenSocketP2P"\s+"[^"]*"\s*\r?\n', '')
if ($cleanedGi -ne $giText) {
    $giText = $cleanedGi
    $giChanged = $true
    Write-Host "[Patcher] Moved SDR entries out of gameinfo.gi to avoid duplicates"
}

if ($giChanged) {
    Set-Content -Path $gi -Value $giText -NoNewline
}

# 2. Ensure SDR P2P + baseline stringtable buffer exist in gameinfo_branchspecific.gi
$bsText = Get-Content -Path $bs -Raw
$bsChanged = $false

if ($bsText -notmatch '"net_p2p_listen_dedicated"') {
    $bsText = $bsText -replace '(ConVars\s*\{)', "`$1`r`n`t`t`"net_p2p_listen_dedicated`"`t`"1`""
    $bsChanged = $true
    Write-Host "[Patcher] Added net_p2p_listen_dedicated to gameinfo_branchspecific.gi"
}

if ($bsText -notmatch '"sv_temp_baseline_string_table_buffer_size"') {
    $bsText = $bsText -replace '(ConVars\s*\{)', "`$1`r`n`t`t`"sv_temp_baseline_string_table_buffer_size`"`t`"1048576`""
    $bsChanged = $true
    Write-Host "[Patcher] Added sv_temp_baseline_string_table_buffer_size to gameinfo_branchspecific.gi"
}

if ($bsText -notmatch '"CreateListenSocketP2P"') {
    if ($bsText -match 'NetworkSystem\s*\{') {
        $bsText = $bsText -replace '(NetworkSystem\s*\{)', "`$1`r`n`t`t`"CreateListenSocketP2P`"`t`"2`""
    } else {
        $bsText = $bsText -replace '(\}\s*)$', "`r`n`tNetworkSystem`r`n`t{`r`n`t`t`"CreateListenSocketP2P`"`t`"2`"`r`n`t}`r`n`$1"
    }
    $bsChanged = $true
    Write-Host "[Patcher] Added CreateListenSocketP2P to gameinfo_branchspecific.gi"
}

if ($bsChanged) {
    Set-Content -Path $bs -Value $bsText -NoNewline
}

if (-not $giChanged -and -not $bsChanged) {
    Write-Host "[Patcher] gameinfo.gi and gameinfo_branchspecific.gi already up to date."
}
