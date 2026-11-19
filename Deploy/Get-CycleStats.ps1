<#
.SYNOPSIS
    Parses AP and AR sync cycle summaries and job overhead lines from TenX central logs.
.DESCRIPTION
    Read-only audit script. Scans C:\10XLogs (or specified -LogFolder) within an optional date range.
    Parses 'CYCLE_END' tables and 'JOB_OVERHEAD' records.
    Computes per-tenant and per-job metrics: total runs, avg, p95, max ms, failed/skipped counts.
    Identifies and highlights cycles exceeding 80% of the allocated cycle budget.
.PARAMETER LogFolder
    Root folder containing TenX logs (e.g. C:\10XLogs).
.PARAMETER FromDate
    Optional start date filter (inclusive).
.PARAMETER ToDate
    Optional end date filter (inclusive).
.PARAMETER BudgetSeconds
    Cycle budget in seconds (defaults to 540s). 80% threshold = 432s.
.EXAMPLE
    .\Get-CycleStats.ps1 -LogFolder "C:\10XLogs" -BudgetSeconds 540
#>
[CmdletBinding()]
param(
    [string]$LogFolder = "C:\10XLogs",
    [datetime]$FromDate,
    [datetime]$ToDate,
    [int]$BudgetSeconds = 540
)

Set-StrictMode -Off
$ErrorActionPreference = "Stop"

if (-not (Test-Path $LogFolder)) {
    Write-Warning "Log folder '$LogFolder' does not exist."
    return
}

$budgetWarningMs = ($BudgetSeconds * 0.8) * 1000

Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host "             TENX HANGFIRE CYCLE & TENANT CAPACITY AUDIT TOOL                  " -ForegroundColor Cyan
Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host "Log Folder:       $LogFolder"
Write-Host "Cycle Budget:     $BudgetSeconds s (80% Warning Threshold: $([Math]::Round($budgetWarningMs / 1000, 1)) s / $budgetWarningMs ms)"
if ($PSBoundParameters.ContainsKey('FromDate')) { Write-Host "From Date:        $($FromDate.ToString('yyyy-MM-dd HH:mm:ss'))" }
if ($PSBoundParameters.ContainsKey('ToDate'))   { Write-Host "To Date:          $($ToDate.ToString('yyyy-MM-dd HH:mm:ss'))" }
Write-Host ""

$files = Get-ChildItem -Path $LogFolder -Recurse -File -Filter "*.log" | Where-Object {
    $_.FullName -match "\\Hangfire\\" -or $_.FullName -match "\\TaxillaSync\\" -or $_.FullName -match "\\Errors\\"
}

if ($files.Count -eq 0) {
    # Fallback to any log files in folder
    $files = Get-ChildItem -Path $LogFolder -Recurse -File -Filter "*.log"
}

Write-Host "Discovered $($files.Count) log files to inspect..."

# Data collectors
$jobStats = @{
    "AP_SYNC" = @{ Durations = [System.Collections.Generic.List[long]]::new(); Overruns = [System.Collections.Generic.List[object]]::new(); Failed = 0; TotalRuns = 0 }
    "AR_SYNC" = @{ Durations = [System.Collections.Generic.List[long]]::new(); Overruns = [System.Collections.Generic.List[object]]::new(); Failed = 0; TotalRuns = 0 }
}

$tenantStats = @{}

foreach ($f in $files) {
    try {
        $lines = [System.IO.File]::ReadAllLines($f.FullName)
    } catch {
        continue
    }

    foreach ($line in $lines) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }

        # Timestamp extraction: 2026-11-15 00:55:51.584 | ...
        $tsStr = $line.Substring(0, [Math]::Min(23, $line.Length)).Trim()
        $logTime = [DateTime]::MinValue
        if ([DateTime]::TryParse($tsStr, [ref]$logTime)) {
            if ($PSBoundParameters.ContainsKey('FromDate') -and $logTime -lt $FromDate) { continue }
            if ($PSBoundParameters.ContainsKey('ToDate') -and $logTime -gt $ToDate) { continue }
        }

        # 1. Parse CYCLE_END summary
        if ($line.Contains("CYCLE_END")) {
            $isAp = $line.Contains("AP Sync Cycle Summary")
            $isAr = $line.Contains("AR Sync Cycle Summary")
            if (-not $isAp -and -not $isAr) { continue }

            $jobKey = if ($isAp) { "AP_SYNC" } else { "AR_SYNC" }
            $mTotal = [regex]::Match($line, 'Total Elapsed:\s*(\d+)\s*ms')
            $totalCycleMs = 0L
            if ($mTotal.Success) {
                $totalCycleMs = [long]$mTotal.Groups[1].Value
                $jobStats[$jobKey].Durations.Add($totalCycleMs)
                $jobStats[$jobKey].TotalRuns++

                if ($totalCycleMs -ge $budgetWarningMs) {
                    $jobStats[$jobKey].Overruns.Add([PSCustomObject]@{
                        Timestamp = $logTime
                        Job = $jobKey
                        DurationMs = $totalCycleMs
                        PercentOfBudget = [Math]::Round(($totalCycleMs / ($BudgetSeconds * 1000)) * 100, 1)
                        File = $f.Name
                    })
                }
            }

            # Parse tenant rows inside table: Tenant ID / Company DB / Status / Duration (ms) / Message
            $matchesAll = [regex]::Matches($line, '([A-Za-z0-9_]+)\s*/\s*([A-Za-z0-9_]+)\s*/\s*([A-Za-z0-9_]+)\s*/\s*(\d+)\s*/\s*([^\\|]*)')
            foreach ($m in $matchesAll) {
                $tId = $m.Groups[1].Value.Trim()
                if ($tId -eq 'Tenant' -or $tId -eq '------------' -or [string]::IsNullOrWhiteSpace($tId)) { continue }
                $status = $m.Groups[3].Value.Trim()
                $duration = [long]$m.Groups[4].Value.Trim()
                $msg = $m.Groups[5].Value.Trim()

                if (-not $tenantStats.ContainsKey($tId)) {
                    $tenantStats[$tId] = @{
                        Durations = [System.Collections.Generic.List[long]]::new()
                        TotalRuns = 0
                        Success = 0
                        Error = 0
                        Disabled = 0
                        Skipped = 0
                        Timeout = 0
                    }
                }

                $tenantStats[$tId].Durations.Add($duration)
                $tenantStats[$tId].TotalRuns++
                switch -Regex ($status) {
                    'SUCCESS'   { $tenantStats[$tId].Success++; break }
                    'ERROR|FAILED' { $tenantStats[$tId].Error++; break }
                    'DISABLED'  { $tenantStats[$tId].Disabled++; break }
                    'SKIPPED|BACKOFF' { $tenantStats[$tId].Skipped++; break }
                    'TIMEOUT'   { $tenantStats[$tId].Timeout++; break }
                    default     { break }
                }
            }
        }
    }
}

# ----------------- OUTPUT PER-JOB METRICS -----------------
Write-Host ""
Write-Host "========================== PER-JOB EXECUTION METRICS ==========================" -ForegroundColor Green
$jobSummary = foreach ($k in $jobStats.Keys) {
    $d = $jobStats[$k].Durations | Sort-Object
    $count = $d.Count
    if ($count -eq 0) {
        [PSCustomObject]@{
            Job = $k; Cycles = 0; "Avg(ms)" = 0; "p95(ms)" = 0; "Max(ms)" = 0; OverrunWarningCount = 0
        }
    } else {
        $avg = ($d | Measure-Object -Average).Average
        $p95Idx = [Math]::Min($count - 1, [Math]::Floor($count * 0.95))
        $p95 = $d[$p95Idx]
        $max = ($d | Measure-Object -Maximum).Maximum
        [PSCustomObject]@{
            Job = $k
            Cycles = $count
            "Avg(ms)" = [Math]::Round($avg, 0)
            "p95(ms)" = $p95
            "Max(ms)" = $max
            OverrunWarningCount = $jobStats[$k].Overruns.Count
        }
    }
}
$jobSummary | Format-Table -AutoSize

# ----------------- OUTPUT OVERRUN ALERTS -----------------
$allOverruns = @($jobStats["AP_SYNC"].Overruns) + @($jobStats["AR_SYNC"].Overruns)
if ($allOverruns.Count -gt 0) {
    Write-Host "WARNING: Found $($allOverruns.Count) cycle(s) exceeding 80% of budget ($budgetWarningMs ms):" -ForegroundColor Yellow
    $allOverruns | Sort-Object DurationMs -Descending | Format-Table -AutoSize
} else {
    Write-Host "[OK] Zero cycles exceeded 80% of budget ($budgetWarningMs ms)." -ForegroundColor Green
}

# ----------------- OUTPUT PER-TENANT METRICS -----------------
Write-Host ""
Write-Host "========================= PER-TENANT EXECUTION METRICS ========================" -ForegroundColor Green
$tSummary = foreach ($t in ($tenantStats.Keys | Sort-Object)) {
    $d = $tenantStats[$t].Durations | Sort-Object
    $count = $d.Count
    if ($count -eq 0) { continue }
    $avg = ($d | Measure-Object -Average).Average
    $p95Idx = [Math]::Min($count - 1, [Math]::Floor($count * 0.95))
    $p95 = $d[$p95Idx]
    $max = ($d | Measure-Object -Maximum).Maximum
    $st = $tenantStats[$t]

    [PSCustomObject]@{
        TenantId = $t
        TotalRuns = $count
        Success = $st.Success
        Failed = $st.Error
        Skipped = $st.Skipped
        Timeout = $st.Timeout
        Disabled = $st.Disabled
        "Avg(ms)" = [Math]::Round($avg, 0)
        "p95(ms)" = $p95
        "Max(ms)" = $max
    }
}
$tSummary | Format-Table -AutoSize
Write-Host "================================================================================" -ForegroundColor Cyan
