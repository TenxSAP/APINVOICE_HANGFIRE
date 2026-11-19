# IIS Continuous Execution Configuration Guide for Hangfire

This document describes how to configure IIS manually to guarantee that the Hangfire recurring job runs continuously every 5 minutes without being suspended by IIS idle shutdowns (20-minute timeout) or unexpected recycles.

---

## 1. Prerequisites
- **IIS Role Services:** Verify that **Application Initialization** is installed in Windows Features:
  - `Server Manager` -> `Add Roles and Features` -> `Web Server (IIS)` -> `Web Server` -> `Application Development` -> Check `Application Initialization`.

---

## 2. Step-by-Step Manual Configuration in IIS Manager (`inetmgr`)

### Step 1: Configure the Application Pool
1. Open **Internet Information Services (IIS) Manager** (`Win + R` -> `inetmgr`).
2. In the left Connections tree, click **Application Pools**.
3. Right-click the Application Pool used by your Hangfire application -> Select **Advanced Settings...**.
4. Under the **General** section:
   - Set **Start Mode** = `AlwaysRunning` *(Default is `OnDemand`)*.
5. Under the **Process Model** section:
   - Set **Idle Time-out (minutes)** = `0` *(Default is `20`; setting `0` disables idle shutdown)*.
6. Under the **Recycling** section:
   - Set **Regular Time Interval (minutes)** = `0` *(Default is `1740`; setting `0` prevents random midday recycles)*.
   - *(Optional Best Practice)* In **Specific Times**, add `03:00:00` for controlled off-hours recycling.
7. Click **OK** to save changes.

### Step 2: Configure Preload on the Web Site / Application
1. In IIS Manager, expand **Sites** -> Expand the website hosting your Hangfire app (e.g. `Default Web Site`).
2. Click on the Hangfire application / site.
3. In the right-hand **Actions** panel, click **Advanced Settings...**.
4. Set **Preload Enabled** = `True` *(Default is `False`)*.
5. Click **OK**.

---

## 3. Alternative: Automated PowerShell Script
Instead of manual configuration in IIS Manager, you can run the provided deployment script with Administrator privileges:

```powershell
# Run what-if preview first:
.\Deploy\Set-IISAlwaysRunning.ps1 -AppPoolName "HangfireAppPool" -SiteName "HangfireTemplate" -WhatIf

# Apply changes with optional daily 3 AM recycling:
.\Deploy\Set-IISAlwaysRunning.ps1 -AppPoolName "HangfireAppPool" -SiteName "HangfireTemplate" -AddDaily3AmRestart
```

---

## 4. Verification
1. Open PowerShell and invoke the warm-up health check endpoint:
   ```powershell
   Invoke-RestMethod -Uri "http://localhost/Home/Health"
   ```
   **Expected Response:** `OK | db=HangfireEInvoice | servers=1 | timeUtc=...`
2. Open Hangfire Dashboard:
   `http://localhost/hangfire` -> Click **Servers**. Ensure your server displays with:
   - Format: `<MachineName>:<DatabaseTag>:<ProcessId>` (e.g. `SERVER1:HangfireEInvoice:1234`)
   - Active heartbeat updating every ~15 seconds.
3. Check `C:\10XLogs\Hangfire\<DatabaseTag>_Hangfire_<YYYYMMDD>.log`:
   Look for `STARTUP | Hangfire server started | serverName=... | dbTag=...`.
