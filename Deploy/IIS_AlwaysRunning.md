# IIS AlwaysRunning & Auto-Start Configuration Guide

This document describes how to configure Microsoft Internet Information Services (IIS) to ensure that the Hangfire invoice synchronization engine starts automatically upon system or IIS restart, without requiring an initial HTTP browser request, and runs 24/7 without idle timeouts.

---

## 1. Prerequisites: Windows Feature "Application Initialization"

The **Application Initialization** module (`IIS-ApplicationInit` / `Web-AppInit`) enables IIS to preload worker processes, start ASP.NET applications, and initialize background services (like Hangfire in `Startup.cs` / `OwinStartup`) immediately when the IIS service starts.

### Installation via PowerShell (Run as Administrator)

**On Windows Server:**
```powershell
Install-WindowsFeature -Name Web-AppInit
```

**On Windows 10/11 (Client / Development):**
```powershell
Enable-WindowsOptionalFeature -Online -FeatureName IIS-ApplicationInit
```

**Or via Server Manager GUI:**
- Open **Server Manager** -> **Add Roles and Features**.
- Navigate to **Server Roles** -> **Web Server (IIS)** -> **Web Server** -> **Application Development**.
- Check **Application Initialization** and complete the wizard.

---

## 2. Application Pool Configuration

Configure the dedicated application pool hosting Hangfire (e.g., `HangfireAppPool`):

| Setting | Required Value | Rationale |
| :--- | :--- | :--- |
| **Start Mode** (`startMode`) | `AlwaysRunning` | Starts the worker process (`w3wp.exe`) immediately when IIS starts or restarts, rather than on the first inbound HTTP request (`OnDemand`). |
| **Idle Time-out (minutes)** (`processModel.idleTimeout`) | `0` | Disables worker process shutdown after inactivity (default is 20 minutes). Ensures 24/7 execution. |
| **Regular Time Interval (minutes)** (`recycling.periodicRestart.time`) | `0` | Disables arbitrary periodic recycles (default is 1740 minutes / 29 hours). |
| **Specific Times** (`recycling.periodicRestart.schedule`) | `03:00:00` (off-peak) | Predictable, scheduled recycle during low-traffic maintenance window. |
| **Disable Overlapped Recycle** (`recycling.disallowOverlappedRotation`) | `False` | Setting to `False` allows overlapped recycle: a new worker process is created and warmed up before the old one terminates, preventing downtime. |

---

## 3. Site and Application Configuration

Enable preload on the Web Application:

| Setting | Required Value | Rationale |
| :--- | :--- | :--- |
| **Preload Enabled** (`preloadEnabled`) | `True` | Instructs IIS to simulate an internal initialization request to trigger `Application_Start` and OWIN `Startup.Configuration`, initializing Hangfire immediately upon worker start. |

In `applicationHost.config`:
```xml
<sites>
  <site name="Default Web Site" id="1">
    <application path="/" applicationPool="HangfireAppPool" preloadEnabled="true">
      <virtualDirectory path="/" physicalPath="C:\inetpub\wwwroot\HangfireSync" />
    </application>
  </site>
</sites>
```

---

## 4. Automated Configuration via PowerShell Script

A PowerShell script `Deploy\Set-IISAlwaysRunning.ps1` is provided to apply all settings automatically.

> [!IMPORTANT]
> The script defaults to **-WhatIf** mode. It will inspect your configuration and print what it **WOULD** change without modifying any settings.

### Step 4.1: Dry-Run (Preview Changes)
Open PowerShell as Administrator:
```powershell
cd "C:\path\to\solution\Deploy"
.\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -AppPath "/"
```

### Step 4.2: Apply Configuration
When ready to apply:
```powershell
.\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -AppPath "/" -WhatIf:$false
```

---

## 5. Verification Steps

To verify that auto-start and continuous execution are working:

1. **Verify AppPool and App Settings:**
   ```powershell
   Import-Module WebAdministration
   (Get-ItemProperty "IIS:\AppPools\HangfireAppPool").startMode
   # Expected: AlwaysRunning

   (Get-ItemProperty "IIS:\AppPools\HangfireAppPool").processModel.idleTimeout.TotalMinutes
   # Expected: 0

   (Get-ItemProperty "IIS:\AppPools\HangfireAppPool").recycling.disallowOverlappedRotation
   # Expected: False

   $filter = "/system.applicationHost/sites/site[@name='Default Web Site']/application[@path='/']"
   (Get-WebConfigurationProperty -PSPath "MACHINE/WEBROOT/APPHOST" -Filter $filter -Name preloadEnabled).Value
   # Expected: True
   ```

2. **Reboot or IIS Reset Test:**
   - Execute `iisreset /stop` followed by `iisreset /start`.
   - Do **NOT** open the browser.
   - Inspect Task Manager or PowerShell:
     ```powershell
     Get-Process w3wp
     ```
     You will observe `w3wp.exe` launch automatically within seconds.
   - Inspect application logs or the event viewer:
     Check for log line: `SERVICE_STARTED desiredState=running tenantsEnabled=<n> interval=10`
   - Hangfire dashboard / SQL recurring jobs table will show the recurring job active and scheduled.

3. **Graceful Operator Stop:**
   - If an operator clicks **STOP** on the web dashboard, `App_Data\service_state.json` is updated with `desiredState="stopped"`.
   - On subsequent IIS restart or application restart, the startup code detects `desiredState="stopped"` and logs:
     `SERVICE_START_SKIPPED reason=operator_stopped`
     The engine will remain idle until an operator clicks **START** on the dashboard.
