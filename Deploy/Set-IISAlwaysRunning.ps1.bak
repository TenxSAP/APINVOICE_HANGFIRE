<#
.SYNOPSIS
    Configures IIS Application Pool, Application Preload, and Windows Services for Hangfire 24/7 background job execution.

.DESCRIPTION
    Configures the following settings to ensure the Hangfire BackgroundJobServer does not idle out or stop:
    - AppPool startMode = AlwaysRunning (starts pool on IIS startup without waiting for first HTTP request)
    - AppPool idleTimeout = 0 (prevents IIS from shutting down worker process after inactivity)
    - AppPool periodicRestart = 0 (disables arbitrary periodic restarts; use planned maintenance instead)
    - AppPool recycling.disallowOverlappedRotation = true (prevents concurrent worker processes during recycle)
    - Application preloadEnabled = true (initializes application immediately when pool starts)
    - Windows Services: W3SVC, WAS, and SQL Server set to Automatic start.
    Includes multi-application pool sharing detection and service dependency documentation.

.PARAMETER SiteName
    Name of the IIS Web Site (Default: "Default Web Site").

.PARAMETER AppPoolName
    Name of the IIS Application Pool hosting Hangfire (Default: "HangfireAppPool").

.PARAMETER AppPath
    Virtual path of the Hangfire application (Default: "/").

.EXAMPLE
    .\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -AppPath "/" -WhatIf
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$SiteName = "Default Web Site",
    [string]$AppPoolName = "HangfireAppPool",
    [string]$AppPath = "/"
)

Import-Module WebAdministration -ErrorAction Stop

Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host "  HANGFIRE IIS ALWAYS-RUNNING & AUTO-START CONFIGURATION" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host "Site:     $SiteName"
Write-Host "AppPool:  $AppPoolName"
Write-Host "AppPath:  $AppPath"
Write-Host ""

# 1. Verify AppPool existence
if (-not (Test-Path "IIS:\AppPools\$AppPoolName")) {
    Write-Error "Application Pool '$AppPoolName' does not exist."
    return
}

# 2. Check for multi-application sharing warning
$sharedApps = Get-WebApplication | Where-Object { $_.applicationPool -eq $AppPoolName }
if ($sharedApps.Count -gt 1) {
    Write-Warning "=========================================================================="
    Write-Warning "WARNING: Multiple applications ($($sharedApps.Count)) share AppPool '$AppPoolName':"
    foreach ($app in $sharedApps) {
        Write-Warning "  - Site: $($app.ItemXPath.Split('/')[2]), Path: $($app.path)"
    }
    Write-Warning "Setting startMode=AlwaysRunning and idleTimeout=0 will affect ALL these apps."
    Write-Warning "Recommendation: Use a dedicated Application Pool exclusively for Hangfire."
    Write-Warning "=========================================================================="
}

# 3. Configure Application Pool Settings
if ($PSCmdlet.ShouldProcess("AppPool '$AppPoolName'", "Set startMode=AlwaysRunning, idleTimeout=0, periodicRestart=0, disallowOverlappedRotation=true")) {
    Write-Host "[1/5] Setting AppPool startMode = AlwaysRunning..." -ForegroundColor Yellow
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode -Value "AlwaysRunning"

    Write-Host "[2/5] Setting AppPool processModel.idleTimeout = 00:00:00 (disabled)..." -ForegroundColor Yellow
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)

    Write-Host "[3/5] Setting AppPool recycling.periodicRestart.time = 00:00:00 (disabled)..." -ForegroundColor Yellow
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)

    Write-Host "[4/5] Setting AppPool recycling.disallowOverlappedRotation = true..." -ForegroundColor Yellow
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.disallowOverlappedRotation -Value $true
}

# 4. Configure Application Preload
if ($PSCmdlet.ShouldProcess("Application '$SiteName$AppPath'", "Set preloadEnabled=true")) {
    Write-Host "[5/5] Setting Application preloadEnabled = true..." -ForegroundColor Yellow
    $filter = "/system.applicationHost/sites/site[@name='$SiteName']/application[@path='$AppPath']"
    Set-WebConfigurationProperty -PSPath "MACHINE/WEBROOT/APPHOST" -Filter $filter -Name preloadEnabled -Value $true
}

# 5. Service Auto-Start Validation
Write-Host ""
Write-Host "Verifying Windows Service Startup Types (Auto-Start after Server Reboot):" -ForegroundColor Cyan
$services = @("W3SVC", "WAS")
$sqlServices = Get-Service | Where-Object { $_.Name -like "MSSQL*" -or $_.Name -eq "SQLSERVERAGENT" }
if ($sqlServices) {
    $services += ($sqlServices | Select-Object -ExpandProperty Name)
}

foreach ($svcName in $services) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc) {
        $startType = (Get-WmiObject -Class Win32_Service -Filter "Name='$svcName'").StartMode
        Write-Host "  Service '$svcName' ($($svc.DisplayName)): StartMode=$startType, Status=$($svc.Status)"
        if ($startType -ne "Auto") {
            if ($PSCmdlet.ShouldProcess("Service '$svcName'", "Set StartupType = Automatic")) {
                Set-Service -Name $svcName -StartupType Automatic
                Write-Host "    -> Changed StartupType to Automatic" -ForegroundColor Green
            }
        }
    }
}

Write-Host ""
Write-Host "Dependency Architecture Note:" -ForegroundColor Yellow
Write-Host "  Hangfire requires SQL Server storage to register and execute background jobs."
Write-Host "  When the Windows Server restarts, SQL Server must be operational before Hangfire initializes."
Write-Host "  Startup resilience retry loop handles delays if SQL Server starts slower than IIS/WAS."
Write-Host ""
Write-Host "Configuration completed successfully. Verify in IIS Manager or execute REBOOT TEST." -ForegroundColor Green
