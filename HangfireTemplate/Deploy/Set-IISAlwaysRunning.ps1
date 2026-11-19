<#
.SYNOPSIS
    Configures IIS Application Pool and Site for continuous 24/7 background job execution.

.DESCRIPTION
    Applies IIS settings required for Hangfire background processing:
    - startMode = AlwaysRunning (keeps the worker process alive immediately)
    - idleTimeout = 00:00:00 (disables the 20-minute shutdown on idle traffic)
    - periodicRestart.time = 00:00:00 (disables the default 29-hour periodic recycle)
    - Optional scheduled restart at 03:00 (3 AM off-hours maintenance)
    - preloadEnabled = True on the site/application

    PRINTS all values BEFORE and AFTER modification.
    Supports -WhatIf and -Confirm.
    DO NOT RUN THIS SCRIPT AUTOMATICALLY - MUST BE RUN BY SERVER ADMINISTRATOR.

.EXAMPLE
    .\Set-IISAlwaysRunning.ps1 -AppPoolName "HangfireAppPool" -SiteName "HangfireTemplate" -WhatIf
    .\Set-IISAlwaysRunning.ps1 -AppPoolName "HangfireAppPool" -SiteName "HangfireTemplate"
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)]
    [string]$AppPoolName,

    [Parameter(Mandatory = $true)]
    [string]$SiteName,

    [Parameter(Mandatory = $false)]
    [switch]$AddDaily3AmRestart = $false
)

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host " IIS AlwaysRunning & Hangfire Optimization Script" -ForegroundColor Cyan
Write-Host " Target AppPool : $AppPoolName" -ForegroundColor Cyan
Write-Host " Target Site    : $SiteName" -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# Check for Administrator elevation
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Error "This script requires Administrator elevation. Please re-run from an elevated PowerShell prompt."
    exit 1
}

# Import WebAdministration module
if (-not (Get-Module -Name WebAdministration -ListAvailable)) {
    Write-Error "WebAdministration module is not installed. Please enable IIS Management Tools / PowerShell Management."
    exit 1
}
Import-Module WebAdministration -ErrorAction Stop

# Verify AppPool existence
$appPool = Get-Item "IIS:\AppPools\$AppPoolName" -ErrorAction SilentlyContinue
if (-not $appPool) {
    Write-Error "Application Pool '$AppPoolName' was not found on this IIS server."
    exit 1
}

# Check if multiple applications share this pool
$sharedApps = Get-WebApplication | Where-Object { $_.applicationPool -eq $AppPoolName }
if ($sharedApps.Count -gt 1) {
    Write-Warning "WARNING: Application Pool '$AppPoolName' is shared by $($sharedApps.Count) applications:"
    foreach ($app in $sharedApps) {
        Write-Warning " - $($app.Path) (Site: $($app.ItemXPath))"
    }
    Write-Warning "Configuring AlwaysRunning will affect ALL applications sharing this pool."
}

Write-Host "`n--- CURRENT VALUES (BEFORE) ---" -ForegroundColor Yellow
$curStartMode = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode).Value
$curIdleTimeout = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout).Value
$curPeriodicRestart = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time).Value
Write-Host "AppPool startMode                    : $curStartMode"
Write-Host "AppPool processModel.idleTimeout     : $curIdleTimeout"
Write-Host "AppPool recycling.periodicRestart.time: $curPeriodicRestart"

$curPreload = (Get-ItemProperty "IIS:\Sites\$SiteName" -Name preloadEnabled -ErrorAction SilentlyContinue).Value
Write-Host "Site preloadEnabled                  : $curPreload"

# APPLY CHANGES
if ($PSCmdlet.ShouldProcess("IIS:\AppPools\$AppPoolName", "Set startMode=AlwaysRunning, idleTimeout=00:00:00, periodicRestart=00:00:00")) {
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode -Value "AlwaysRunning"
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)

    if ($AddDaily3AmRestart) {
        Clear-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.schedule
        New-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.schedule -Value @{value = "03:00:00"}
        Write-Host "Configured 03:00 AM daily recycling schedule." -ForegroundColor Green
    }
}

if ($PSCmdlet.ShouldProcess("IIS:\Sites\$SiteName", "Set preloadEnabled=true")) {
    Set-ItemProperty "IIS:\Sites\$SiteName" -Name preloadEnabled -Value $true
}

Write-Host "`n--- VERIFIED VALUES (AFTER) ---" -ForegroundColor Green
$newStartMode = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode).Value
$newIdleTimeout = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout).Value
$newPeriodicRestart = (Get-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time).Value
$newPreload = (Get-ItemProperty "IIS:\Sites\$SiteName" -Name preloadEnabled -ErrorAction SilentlyContinue).Value

Write-Host "AppPool startMode                    : $newStartMode"
Write-Host "AppPool processModel.idleTimeout     : $newIdleTimeout"
Write-Host "AppPool recycling.periodicRestart.time: $newPeriodicRestart"
Write-Host "Site preloadEnabled                  : $newPreload"

Write-Host "`nConfiguration complete! Hangfire background worker will now run continuously without 20-minute idle shutdowns." -ForegroundColor Cyan
