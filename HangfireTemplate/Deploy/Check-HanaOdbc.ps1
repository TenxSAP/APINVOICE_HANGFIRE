<#
.SYNOPSIS
    HANA ODBC Driver & Connection Diagnostic Tool.
.DESCRIPTION
    Checks installed ODBC drivers across 32-bit and 64-bit Windows registries,
    reports process bitness, and tests live ODBC connectivity to SAP HANA.
.PARAMETER TenantId
    Optional tenant ID from tenants.config to test live connection.
.PARAMETER ConfigPath
    Optional path to tenants.config. Defaults to searching standard solution paths.
.EXAMPLE
    # Run in 64-bit PowerShell (default on x64 Windows):
    powershell.exe -ExecutionPolicy Bypass -File .\Deploy\Check-HanaOdbc.ps1

    # Run in 32-bit PowerShell (SysWOW64):
    C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -ExecutionPolicy Bypass -File .\Deploy\Check-HanaOdbc.ps1

    # Test specific tenant connection:
    powershell.exe -ExecutionPolicy Bypass -File .\Deploy\Check-HanaOdbc.ps1 -TenantId SAMPLE1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string]$TenantId,

    [Parameter(Mandatory = $false)]
    [string]$ConfigPath
)

function Mask-ConnectionString([string]$str) {
    if ([string]::IsNullOrWhiteSpace($str)) { return "" }
    $m = [regex]::Replace($str, "(PWD|Password)\s*=\s*\{?[^;\}]+\}?", '$1=[REDACTED]', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $m = [regex]::Replace($m, "(UID|UserName|User Id)\s*=\s*\{?[^;\}]+\}?", '$1=[REDACTED]', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    return $m
}

function Get-RegistryDrivers([string]$regPath) {
    $drivers = @()
    if (Test-Path $regPath) {
        $props = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue
        if ($props) {
            foreach ($name in $props.PSObject.Properties.Name) {
                if ($name -notmatch '^PS' -and $props.$name -eq "Installed") {
                    $drivers += $name
                }
            }
        }
    }
    return $drivers
}

$currentBitness = [IntPtr]::Size * 8
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host " SAP HANA ODBC Environment Diagnostics" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "Current Process Bitness : ${currentBitness}-bit" -ForegroundColor Yellow
Write-Host "PowerShell Host Path    : $PSHOME" -ForegroundColor Gray

Write-Host "`nTo run in specific process bitness:" -ForegroundColor Gray
Write-Host "  64-bit: C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -File .\Deploy\Check-HanaOdbc.ps1" -ForegroundColor Gray
Write-Host "  32-bit: C:\Windows\SysWOW64\WindowsPowerShell\v1.0\powershell.exe -File .\Deploy\Check-HanaOdbc.ps1" -ForegroundColor Gray

# 1. 64-bit ODBC Registry
$reg64 = "HKLM:\SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers"
$drivers64 = Get-RegistryDrivers $reg64
Write-Host "`n--- 64-bit Registry Installed Drivers ($reg64) ---" -ForegroundColor Green
if ($drivers64.Count -gt 0) {
    foreach ($d in $drivers64) {
        $color = if ($d -match "HDBODBC") { "Cyan" } else { "White" }
        Write-Host "  - $d" -ForegroundColor $color
    }
} else {
    Write-Host "  (No drivers found or key does not exist)" -ForegroundColor DarkGray
}

# 2. 32-bit ODBC Registry
$reg32 = "HKLM:\SOFTWARE\WOW6432Node\ODBC\ODBCINST.INI\ODBC Drivers"
$drivers32 = Get-RegistryDrivers $reg32
Write-Host "`n--- 32-bit Registry Installed Drivers ($reg32) ---" -ForegroundColor Green
if ($drivers32.Count -gt 0) {
    foreach ($d in $drivers32) {
        $color = if ($d -match "HDBODBC") { "Cyan" } else { "White" }
        Write-Host "  - $d" -ForegroundColor $color
    }
} else {
    Write-Host "  (No drivers found or key does not exist)" -ForegroundColor DarkGray
}

# Summary of SAP HANA driver status
Write-Host "`n--- SAP HANA Drivers Status ---" -ForegroundColor Yellow
$hdb64Installed = $drivers64 -contains "HDBODBC"
$hdb32In64 = $drivers64 -contains "HDBODBC32"
$hdb32Installed = $drivers32 -contains "HDBODBC32"
$hdb64In32 = $drivers32 -contains "HDBODBC"

Write-Host "  64-bit registry has HDBODBC   : $hdb64Installed"
Write-Host "  64-bit registry has HDBODBC32 : $hdb32In64"
Write-Host "  32-bit registry has HDBODBC32 : $hdb32Installed"
Write-Host "  32-bit registry has HDBODBC   : $hdb64In32"

# 3. If TenantId supplied, test connection
if (![string]::IsNullOrWhiteSpace($TenantId)) {
    Write-Host "`n============================================================" -ForegroundColor Cyan
    Write-Host " Testing Tenant Connection: $TenantId" -ForegroundColor Cyan
    Write-Host "============================================================" -ForegroundColor Cyan

    $candidates = @(
        $ConfigPath,
        ".\tenants.config",
        ".\HangfireTemplate\tenants.config",
        "..\HangfireTemplate\tenants.config",
        "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\tenants.config"
    )

    $resolvedConfig = $null
    foreach ($c in $candidates) {
        if (![string]::IsNullOrWhiteSpace($c) -and (Test-Path $c)) {
            $resolvedConfig = (Resolve-Path $c).Path
            break
        }
    }

    if (!$resolvedConfig) {
        Write-Error "Could not locate tenants.config. Specify -ConfigPath <path>."
        return
    }

    Write-Host "Loading config from: $resolvedConfig" -ForegroundColor Gray
    [xml]$xml = Get-Content -Path $resolvedConfig -Raw

    $node = $xml.SelectSingleNode("//tenant[@id='$TenantId']")
    if (!$node) {
        Write-Error "Tenant '$TenantId' not found in $resolvedConfig."
        return
    }

    $rawConnStr = $node.GetAttribute("hanaConnection")
    if ([string]::IsNullOrWhiteSpace($rawConnStr)) {
        # Check individual attributes
        $driver = $node.GetAttribute("hanaDriver")
        $server = $node.GetAttribute("hanaServer")
        $user = $node.GetAttribute("hanaUser")
        $pwd = $node.GetAttribute("hanaPassword")
        $schema = $node.GetAttribute("companyDb")
        if (![string]::IsNullOrWhiteSpace($driver) -and ![string]::IsNullOrWhiteSpace($server)) {
            $rawConnStr = "Driver={$driver};UID=$user;PWD=$pwd;SERVERNODE=$server;CS={$schema}"
        }
    }

    if ([string]::IsNullOrWhiteSpace($rawConnStr)) {
        Write-Error "Tenant '$TenantId' has no hanaConnection configured."
        return
    }

    Write-Host "Configured Connection : $(Mask-ConnectionString $rawConnStr)" -ForegroundColor Gray

    # Driver auto-match rule
    $effectiveConnStr = $rawConnStr
    $match = [regex]::Match($rawConnStr, "Driver\s*=\s*\{?([^;\}]+)\}?", [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $configuredDriver = if ($match.Success) { $match.Groups[1].Value.Trim() } else { "" }
    $effectiveDriver = $configuredDriver

    $currentDrivers = if ($currentBitness -eq 64) { $drivers64 } else { $drivers32 }

    if (![string]::IsNullOrWhiteSpace($configuredDriver)) {
        $hasExact = $currentDrivers | Where-Object { $_ -eq $configuredDriver }
        if (!$hasExact) {
            if ($currentBitness -eq 64 -and $configuredDriver -eq "HDBODBC32") {
                if ($currentDrivers -contains "HDBODBC") {
                    $effectiveDriver = "HDBODBC"
                }
            } elseif ($currentBitness -eq 32 -and $configuredDriver -eq "HDBODBC") {
                if ($currentDrivers -contains "HDBODBC32") {
                    $effectiveDriver = "HDBODBC32"
                }
            }
        }
    }

    if ($effectiveDriver -ne $configuredDriver) {
        Write-Host "Driver Auto-Match      : '$configuredDriver' -> '$effectiveDriver' for ${currentBitness}-bit process" -ForegroundColor Yellow
        $effectiveConnStr = [regex]::Replace($rawConnStr, "Driver\s*=\s*\{?[^;\}]+\}?", "Driver={$effectiveDriver}", [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    } else {
        Write-Host "Driver Resolution      : '$configuredDriver' (No swap needed, matched directly or left unchanged)" -ForegroundColor Gray
    }

    Write-Host "Effective Connection  : $(Mask-ConnectionString $effectiveConnStr)" -ForegroundColor Gray

    Write-Host "`nAttempting ODBC connection to SAP HANA..." -ForegroundColor Yellow
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        $conn = New-Object System.Data.Odbc.OdbcConnection($effectiveConnStr)
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = "SELECT 1 FROM DUMMY"
        $val = $cmd.ExecuteScalar()
        $conn.Close()
        $sw.Stop()
        Write-Host "Connection SUCCESS! (Elapsed: $($sw.ElapsedMilliseconds) ms, Result: $val)" -ForegroundColor Green
    } catch [System.Data.Odbc.OdbcException] {
        $sw.Stop()
        Write-Host "ODBC Connection FAILED! (Elapsed: $($sw.ElapsedMilliseconds) ms)" -ForegroundColor Red
        $maskedErr = Mask-ConnectionString $_.Exception.Message
        Write-Host "Error Details: $maskedErr" -ForegroundColor Red
        if ($_.Exception.Message -match "IM002") {
            Write-Host "`n[DIAGNOSTIC NOTICE - IM002]" -ForegroundColor Yellow
            Write-Host "Error IM002 indicates the driver is not installed in the ${currentBitness}-bit ODBC registry." -ForegroundColor Yellow
            Write-Host "Verify whether the SAP HANA client bitness matches your application process bitness." -ForegroundColor Yellow
        }
    } catch {
        $sw.Stop()
        Write-Host "Connection FAILED! (Elapsed: $($sw.ElapsedMilliseconds) ms)" -ForegroundColor Red
        Write-Host "Error: $(Mask-ConnectionString $_.Exception.Message)" -ForegroundColor Red
    }
}

Write-Host "`n============================================================" -ForegroundColor Cyan
Write-Host " Diagnostics Complete" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
