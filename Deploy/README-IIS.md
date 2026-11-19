# IIS Always-Running, Startup Recovery & Watchdog Guide

## Overview
This application hosts a high-throughput multi-tenant Hangfire Background Job Server processing AP (inbound) and AR (outbound) invoice synchronizations across up to 20 SAP HANA tenant databases simultaneously.

By default, IIS shuts down idle worker processes after 20 minutes of no incoming HTTP traffic (`idleTimeout = 20`), which kills background processing until another HTTP request arrives. Furthermore, on server reboot, IIS does not spin up worker processes until an external HTTP request hits the site.

This document describes the 4-layer architecture ensuring 24/7 continuous operation without human intervention or external pings.

---

## 4-Layer Continuous Operation Architecture

1. **IIS Always-Running & Preload**:
   - `startMode = "AlwaysRunning"`: IIS launches the worker process (`w3wp.exe`) immediately when WAS/W3SVC starts, without waiting for HTTP traffic.
   - `idleTimeout = 0`: Disables the 20-minute inactivity shutdown.
   - `periodicRestart.time = 0`: Disables arbitrary daily recycling during production hours.
   - `recycling.disallowOverlappedRotation = true`: Ensures clean shutdown before new worker initializes.
   - `preloadEnabled = true`: Instructs IIS Application Initialization module to invoke the application warmup entrypoint.

2. **Application Warmup & Lifecycle Management**:
   - `<applicationInitialization><add initializationPage="/Home/Health" /></applicationInitialization>` in `Web.config`.
   - `HangfireProcessPreloadClient` implements `IProcessHostPreloadClient` to initialize OWIN `Startup` and start Hangfire server before requests arrive.
   - `HangfireAppLifecycleManager` registers with ASP.NET HostingEnvironment `IRegisteredObject` for graceful worker shutdown (15-second drain window).

3. **Storage Resilience Retry Loop**:
   - On server reboot, IIS may start faster than the SQL Server service hosting the Hangfire database.
   - In `Startup.cs`, if the initial SQL connection probe fails, the application does NOT crash. It logs `STORAGE_WAIT` and runs a background retry loop (5s, 10s, 30s, 60s backoff).
   - Once SQL Server becomes reachable, it logs `STORAGE_READY`, initializes storage, and registers recurring jobs.

4. **External Health Watchdog & Self-Healing**:
   - `Watchdog-Hangfire.ps1` runs every 5 minutes via Windows Scheduled Task under `NT AUTHORITY\SYSTEM`.
   - Queries `GET /Home/Heartbeat`. If HTTP 503 is returned (e.g., last AP cycle completed > 2.5x schedule interval ago), it recycles the AppPool to recover.
   - Throttled to maximum 3 recycles per hour to prevent thrashing.

---

## Configuration Instructions

### Method A: Automated PowerShell (Recommended)

Open PowerShell as Administrator:

```powershell
# 1. Preview changes
.\Deploy\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -AppPath "/" -WhatIf

# 2. Apply IIS and Service configurations
.\Deploy\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -AppPath "/"

# 3. Install scheduled watchdog task (runs every 5m as SYSTEM)
.\Deploy\Install-Watchdog-Task.ps1 -WhatIf
.\Deploy\Install-Watchdog-Task.ps1
```

### Method B: Manual IIS Manager GUI Configuration

1. **Open IIS Manager** (`inetmgr`).
2. **Configure Application Pool**:
   - Select **Application Pools**, right-click `HangfireAppPool` -> **Advanced Settings**.
   - Set **Start Mode** = `AlwaysRunning`.
   - Set **Idle Time-out (minutes)** = `0`.
   - Under **Recycling**, set **Regular Time Interval (minutes)** = `0`.
   - Set **Disable Overlapped Recycle** = `True`.
   - Click **OK**.
3. **Configure Application Preload**:
   - Expand **Sites** -> **Default Web Site** -> select the Hangfire application.
   - In the Actions pane on the right, click **Manage Application** -> **Advanced Settings**.
   - Set **Preload Enabled** = `True`.
   - Click **OK**.
4. **Configure Service Startup**:
   - Open **Services** (`services.msc`).
   - Ensure **World Wide Web Publishing Service** (`W3SVC`) is set to **Automatic**.
   - Ensure **Windows Process Activation Service** (`WAS`) is set to **Automatic**.
   - Ensure **SQL Server (MSSQLSERVER)** is set to **Automatic**.

---

## Rapid-Fail Protection

IIS includes Rapid-Fail Protection (`rapidFailProtection = true`, `rapidFailProtectionInterval = 5`, `rapidFailProtectionMaxCrashes = 5`):
- If the worker process crashes 5 times within 5 minutes, IIS halts the Application Pool to protect the server.
- The storage resilience retry loop in `Startup.cs` guarantees that database connection delays do **not** trigger unhandled process crashes, avoiding false-positive rapid-fail shutdowns.
- The external watchdog (`Watchdog-Hangfire.ps1`) throttles recycles to max 3 per hour, remaining comfortably under the rapid-fail threshold.

---

## REBOOT TEST Procedure

To verify that the application recovers autonomously after an unannounced server restart:

1. **Pre-Reboot State**:
   - Verify Hangfire is running: visit `http://localhost/Home/Health` and confirm `OK`.
   - Check `C:\10XLogs\Hangfire\`: note current cycle timestamp.
2. **Restart Windows Server**:
   - In PowerShell: `Restart-Server` (or reboot via Windows Start menu).
   - **CRITICAL**: Do **NOT** open a browser, do **NOT** send curl/wget requests, and do **NOT** log in via RDP.
3. **Verification (Post-Reboot)**:
   - Wait 12 minutes (allowing OS boot, SQL Server startup, and 1 full 10-minute cycle).
   - Log in and inspect `C:\10XLogs\Hangfire\`:
     - Look for `STARTUP` log line: confirms `w3wp.exe` launched automatically via AlwaysRunning.
     - If SQL Server started slowly, look for `STORAGE_WAIT` followed by `STORAGE_READY`.
     - Look for `CYCLE_START` and `CYCLE_END` logs indicating that `sync-all-incoming-ap-documents` executed on schedule.
   - Run diagnostics script:
     ```powershell
     .\Deploy\Get-CycleStats.ps1 -FromDate (Get-Date).ToString("yyyy-MM-dd") -BudgetSeconds 540
     ```
   - If cycles completed autonomously, the reboot test has passed 100%.
