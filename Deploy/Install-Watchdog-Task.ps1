<#
.SYNOPSIS
    Installs a Windows Scheduled Task to execute Watchdog-Hangfire.ps1 every 5 minutes.

.DESCRIPTION
    Creates or updates the scheduled task "Hangfire-Health-Watchdog" running under NT AUTHORITY\SYSTEM.
    Configures triggers for:
    1. At system startup
    2. Repeating every 5 minutes indefinitely

.PARAMETER TaskName
    Name of the Scheduled Task (Default: "Hangfire-Health-Watchdog").

.PARAMETER ScriptPath
    Path to Watchdog-Hangfire.ps1 (Default: relative to this script).

.EXAMPLE
    .\Install-Watchdog-Task.ps1 -WhatIf
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$TaskName = "Hangfire-Health-Watchdog",
    [string]$ScriptPath = ""
)

if ([string]::IsNullOrWhiteSpace($ScriptPath)) {
    $ScriptPath = Join-Path $PSScriptRoot "Watchdog-Hangfire.ps1"
}

if (-not (Test-Path $ScriptPath)) {
    Write-Error "Watchdog script not found at path: $ScriptPath"
    return
}

$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$ScriptPath`""

# Trigger 1: At startup
$triggerStartup = New-ScheduledTaskTrigger -AtStartup

# Trigger 2: Repeating every 5 minutes indefinitely
$triggerRepeat = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)

$principal = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest

$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 3) -MultipleInstances IgnoreNew

if ($PSCmdlet.ShouldProcess("Scheduled Task '$TaskName'", "Register task running '$ScriptPath' every 5 minutes as SYSTEM")) {
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger @($triggerStartup, $triggerRepeat) -Principal $principal -Settings $settings -Force
    Write-Host "Scheduled task '$TaskName' registered successfully." -ForegroundColor Green
    Write-Host "Task will execute at system startup and every 5 minutes indefinitely."
}
