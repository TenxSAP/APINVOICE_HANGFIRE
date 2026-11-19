<#
.SYNOPSIS
    Configures IIS Application Pool, Application Preload, and Windows Features for Hangfire 24/7 background job execution.

.DESCRIPTION
    Configures the following settings to ensure the Hangfire BackgroundJobServer auto-starts on reboot and runs continuously:
    - Verifies/installs Windows Feature "Application Initialization" (IIS-ApplicationInit)
    - AppPool startMode = "AlwaysRunning" (starts pool on IIS startup without waiting for first HTTP request)
    - AppPool processModel.idleTimeout = 00:00:00 (disabled, worker process never idles out)
    - AppPool recycling.periodicRestart.time = 00:00:00 (disabled regular interval restart)
    - AppPool recycling.periodicRestart.schedule = "03:00:00" (recycles only at fixed off-peak time)
    - AppPool recycling.disallowOverlappedRotation = False ("Disable Overlapped Recycle" = False, allows seamless handover)
    - Application preloadEnabled = true (initializes application immediately when pool starts)
    - Windows Services: W3SVC and WAS verified.

    Defaults to -WhatIf mode ($true). To apply changes, run with:
        .\Set-IisAlwaysRunning.ps1 -WhatIf:$false

.PARAMETER SiteName
    Name of the IIS Web Site (Default: "Default Web Site").

.PARAMETER AppPoolName
    Name of the IIS Application Pool hosting Hangfire (Default: "HangfireAppPool").

.PARAMETER AppPath
    Virtual path of the Hangfire application (Default: "/").

.PARAMETER RecycleTime
    Daily fixed off-peak recycle time (Default: "03:00:00").

.EXAMPLE
    # Dry run (default):
    .\Set-IisAlwaysRunning.ps1

.EXAMPLE
    # Apply changes:
    .\Set-IisAlwaysRunning.ps1 -WhatIf:$false
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$SiteName = "Default Web Site",
    [string]$AppPoolName = "HangfireAppPool",
    [string]$AppPath = "/",
    [string]$RecycleTime = "03:00:00"
)

# Enforce -WhatIf by default if caller did not explicitly pass -WhatIf:$false
if (-not $PSBoundParameters.ContainsKey('WhatIf')) {
    $WhatIfPreference = $true
}

Write-Host "=================================================================" -ForegroundColor Cyan
Write-Host "  HANGFIRE IIS ALWAYS-RUNNING & AUTO-START CONFIGURATION" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan
if ($WhatIfPreference) {
    Write-Host "[MODE: WHAT-IF / PREVIEW ONLY] No changes will be applied." -ForegroundColor Yellow
    Write-Host "To apply changes, run: .\Set-IisAlwaysRunning.ps1 -WhatIf:$false`n" -ForegroundColor Yellow
} else {
    Write-Host "[MODE: APPLY] Changes will be committed to IIS configuration.`n" -ForegroundColor Green
}
Write-Host "Target Site:     $SiteName"
Write-Host "Target AppPool:  $AppPoolName"
Write-Host "Target AppPath:  $AppPath"
Write-Host "Recycle Schedule: $RecycleTime"
Write-Host ""

# 1. Check / Install Windows Feature "Application Initialization"
Write-Host "[1/6] Checking Windows Feature 'IIS-ApplicationInit'..." -ForegroundColor Cyan
try {
    $feature = Get-WindowsFeature -Name "Web-AppInit" -ErrorAction SilentlyContinue
    if ($feature -ne $null) {
        if (-not $feature.Installed) {
            Write-Host "Feature 'Web-AppInit' is NOT installed." -ForegroundColor Yellow
            if ($PSCmdlet.ShouldProcess("Server Features", "Install-WindowsFeature Web-AppInit")) {
                Install-WindowsFeature -Name Web-AppInit
                Write-Host "Installed Web-AppInit successfully." -ForegroundColor Green
            }
        } else {
            Write-Host "Feature 'Web-AppInit' is already installed." -ForegroundColor Green
        }
    } else {
        # Fallback for Windows Client (DISM / OptionalFeatures)
        $dism = dism.exe /Online /Get-FeatureInfo /FeatureName:IIS-ApplicationInit 2>&1
        if ($dism -match "State : Enabled") {
            Write-Host "Feature 'IIS-ApplicationInit' is enabled." -ForegroundColor Green
        } else {
            Write-Host "Feature 'IIS-ApplicationInit' is NOT enabled." -ForegroundColor Yellow
            if ($PSCmdlet.ShouldProcess("Windows Optional Feature", "Enable-WindowsOptionalFeature IIS-ApplicationInit")) {
                dism.exe /Online /Enable-Feature /FeatureName:IIS-ApplicationInit /All /NoRestart
                Write-Host "Enabled IIS-ApplicationInit." -ForegroundColor Green
            }
        }
    }
} catch {
    Write-Warning "Could not query feature via Get-WindowsFeature: $_"
}

# 2. Check IIS Administration Module
if (-not (Get-Module -ListAvailable -Name WebAdministration)) {
    Write-Error "IIS WebAdministration PowerShell module is not installed."
    return
}
Import-Module WebAdministration -ErrorAction Stop

# 3. Verify AppPool existence
if (-not (Test-Path "IIS:\AppPools\$AppPoolName")) {
    Write-Warning "Application Pool '$AppPoolName' does not exist in IIS. Configuration will target this name once created."
}

# 4. Check for multi-application sharing
try {
    $sharedApps = Get-WebApplication | Where-Object { $_.applicationPool -eq $AppPoolName }
    if ($sharedApps.Count -gt 1) {
        Write-Warning "Multiple applications ($($sharedApps.Count)) share AppPool '$AppPoolName':"
        foreach ($app in $sharedApps) {
            Write-Warning "  - Site: $($app.ItemXPath.Split('/')[2]), Path: $($app.path)"
        }
        Write-Warning "Recommendation: Use a dedicated AppPool exclusively for the Hangfire Sync service."
    }
} catch {
    # Ignore web application query failure if IIS path is unmapped
}

# 5. Configure Application Pool Settings
Write-Host "`n[2/6] Configuring AppPool startMode = AlwaysRunning..." -ForegroundColor Cyan
if ($PSCmdlet.ShouldProcess("AppPool '$AppPoolName'", "Set startMode = 'AlwaysRunning'")) {
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name startMode -Value "AlwaysRunning"
    Write-Host "Applied: startMode = AlwaysRunning" -ForegroundColor Green
}

Write-Host "`n[3/6] Configuring AppPool idleTimeout = 0 (disabled)..." -ForegroundColor Cyan
if ($PSCmdlet.ShouldProcess("AppPool '$AppPoolName'", "Set processModel.idleTimeout = 00:00:00")) {
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
    Write-Host "Applied: processModel.idleTimeout = 00:00:00" -ForegroundColor Green
}

Write-Host "`n[4/6] Configuring AppPool recycling (fixed off-peak recycle, disallowOverlappedRotation = False)..." -ForegroundColor Cyan
if ($PSCmdlet.ShouldProcess("AppPool '$AppPoolName'", "Set recycling: periodicRestart.time=0, periodicRestart.schedule='$RecycleTime', disallowOverlappedRotation=False")) {
    # Disable arbitrary periodic interval restart
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
    
    # "Disable Overlapped Recycle" = False (disallowOverlappedRotation = false)
    Set-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.disallowOverlappedRotation -Value $false

    # Set fixed off-peak schedule
    Clear-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.schedule -ErrorAction SilentlyContinue
    New-ItemProperty "IIS:\AppPools\$AppPoolName" -Name recycling.periodicRestart.schedule -Value @{value=$RecycleTime} -ErrorAction SilentlyContinue
    Write-Host "Applied: recycling schedule at $RecycleTime, disallowOverlappedRotation = False" -ForegroundColor Green
}

# 6. Configure Application Preload
Write-Host "`n[5/6] Configuring Application preloadEnabled = true..." -ForegroundColor Cyan
if ($PSCmdlet.ShouldProcess("Application '$SiteName$AppPath'", "Set preloadEnabled = true")) {
    $filter = "/system.applicationHost/sites/site[@name='$SiteName']/application[@path='$AppPath']"
    Set-WebConfigurationProperty -PSPath "MACHINE/WEBROOT/APPHOST" -Filter $filter -Name preloadEnabled -Value $true
    Write-Host "Applied: preloadEnabled = true on $SiteName$AppPath" -ForegroundColor Green
}

# 7. Verify Windows Services
Write-Host "`n[6/6] Verifying Windows Services startup modes..." -ForegroundColor Cyan
$services = @("W3SVC", "WAS")
foreach ($svcName in $services) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($svc) {
        $startType = (Get-WmiObject -Class Win32_Service -Filter "Name='$svcName'").StartMode
        Write-Host "  Service '$svcName': StartMode=$startType, Status=$($svc.Status)"
        if ($startType -ne "Auto") {
            if ($PSCmdlet.ShouldProcess("Service '$svcName'", "Set StartupType = Automatic")) {
                Set-Service -Name $svcName -StartupType Automatic
                Write-Host "  -> Changed $svcName to Automatic" -ForegroundColor Green
            }
        }
    }
}

Write-Host "`n=================================================================" -ForegroundColor Cyan
Write-Host "  VERIFICATION COMPLETE" -ForegroundColor Cyan
Write-Host "=================================================================" -ForegroundColor Cyan
