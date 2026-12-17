<#
.SYNOPSIS
    Windows Host Hardening Script for C:\cs2ze\ (Run once as Administrator).
.DESCRIPTION
    1. Adds Windows Defender real-time exclusions for C:\cs2ze\ and C:\cs2ze\mariadb\data\.
    2. Sets the Windows Power Plan to High Performance.
    3. Optionally registers a daily 05:00 clean restart task (CS2ZE_Nightly_Restart)
       when -EnableNightlyRestart is passed.
    4. Prints a reminder to disable Console QuickEdit Mode on 1_start_ze.bat.
#>
param(
    [switch]$EnableNightlyRestart
)

$ErrorActionPreference = "Stop"

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "[ERROR] This script must be run as Administrator." -ForegroundColor Red
    exit 1
}

Write-Host "========================================" -ForegroundColor Cyan
Write-Host " CS2 ZE Windows Host Hardening" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan

# 1. Windows Defender exclusions
Write-Host "`n[1/3] Adding Windows Defender exclusions..." -ForegroundColor Yellow
foreach ($p in @("C:\cs2ze", "C:\cs2ze\mariadb\data")) {
    Add-MpPreference -ExclusionPath $p
    Write-Host "  [OK] Excluded path: $p" -ForegroundColor Green
}

# 2. High Performance Power Plan
Write-Host "`n[2/3] Setting High Performance power plan..." -ForegroundColor Yellow
$highPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"
powercfg /setactive $highPerfGuid
if ($LASTEXITCODE -eq 0) {
    Write-Host "  [OK] Active power scheme:" -ForegroundColor Green
    powercfg /getactivescheme
} else {
    Write-Host "  [WARN] Could not switch to GUID $highPerfGuid; verify available schemes with 'powercfg /list'." -ForegroundColor DarkYellow
}

# 3. Optional 05:00 Nightly Clean Restart Task
Write-Host "`n[3/3] Nightly 05:00 restart task..." -ForegroundColor Yellow
$taskName = "CS2ZE_Nightly_Restart"
if ($EnableNightlyRestart) {
    $action = New-ScheduledTaskAction -Execute "taskkill.exe" -Argument "/IM cs2.exe /F"
    $trigger = New-ScheduledTaskTrigger -Daily -At "05:00"
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Settings $settings -RunLevel Highest -Force | Out-Null
    Write-Host "  [OK] Registered daily 05:00 task '$taskName' (triggers :restart_loop in 1_start_ze.bat)." -ForegroundColor Green
} else {
    Write-Host "  [SKIP] Pass -EnableNightlyRestart to register daily 05:00 '$taskName' task." -ForegroundColor Gray
}

Write-Host "`n========================================" -ForegroundColor Cyan
Write-Host " Manual Reminder: Disable QuickEdit Mode" -ForegroundColor Cyan
Write-Host "========================================" -ForegroundColor Cyan
Write-Host "When launching 1_start_ze.bat, right-click the console title bar -> Properties ->"
Write-Host "uncheck 'QuickEdit Mode' (and 'Insert Mode') so accidental mouse clicks inside"
Write-Host "the console window never freeze CS2 server ticks."
