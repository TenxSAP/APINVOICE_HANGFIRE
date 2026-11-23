# Operations Manual: Dashboard & SyncControl Portal

## 1. Overview
The solution provides two dedicated web interfaces hosted directly under the ASP.NET MVC pipeline:
1. **System Health & Log Viewer (`/Home/Index`):** Real-time visibility into server metrics (memory, thread pool, disk space) and live rolling log tails.
2. **Sync Control Portal (`/Home/SyncControl`):** Central command console governing 20-tenant readiness, global service state, execution pause/resume, and per-tenant isolation switches.
3. **Hangfire Dashboard (`/hangfire`):** Deep monitoring of background queues, job state transitions, execution history, and active workers.

---

## 2. Sync Control Portal (`/Home/SyncControl`)

### 2.1 Alert Banners
* **Amber Banner (Tenant Limit Exceeded):** Appears when configured enabled tenants exceed 20. Informs the operator that only the first 20 enabled tenants are running.
* **Red Banner (Configuration Syntax Error):** Appears if `tenants.config` has XML corruption or unclosed tags. Confirms that the system is safely operating on the **last known good configuration** while alerting the administrator to fix the file.

### 2.2 Global Service State & Stop/Start Flow
At the top of the portal, operators can view and toggle the primary execution state:
* **Service State File (`App_Data\service_state.json`):**
  Persisted atomically to disk to maintain operator intent across IIS application pool recycles and server reboots:
  ```json
  {
    "desiredState": "running",
    "updatedUtc": "2026-11-20T10:30:00Z",
    "updatedBy": "Administrator",
    "note": "Production execution active"
  }
  ```
* **Stop Service Action (`StopService`):**
  1. Writes `"desiredState": "stopped"` to `service_state.json`.
  2. Sets in-memory `ServiceStateManager` flag.
  3. If a sync cycle is currently in progress, `APInvoiceSyncJob` detects the stop flag before starting the next tenant and completes gracefully (`SERVICE_STOPPED_COMPLETED`).
  4. Removes recurring schedules from Hangfire to prevent new job triggers.
* **Start Service Action (`StartService`):**
  1. Writes `"desiredState": "running"` to `service_state.json`.
  2. Re-registers the recurring jobs in Hangfire with their configured schedules (`*/10 * * * *` and `5-59/10 * * * *`).

---

### 2.3 Global Pause / Resume Switch
* **Governed by SQL Server (`[dbo].[SYNC_CONTROL]`):**
  The global pause switch suppresses execution without unregistering the recurring job schedules. When paused:
  - Jobs trigger on schedule but immediately exit with status `JOB_PAUSED` (0 ms processing overhead).
  - The live navigation menu displays `AP Sync: PAUSED` in red.
* **Resuming Sync:** Clicking **Resume Global Sync** re-enables immediate document processing on the next cycle.

---

### 2.4 Per-Tenant Status & Control Grid
The table lists all 20 tenants with comprehensive runtime indicators:

| Column | Description |
| :--- | :--- |
| **Tenant ID** | The unique identifier (e.g. `SAMPLE1`, `MOBH02`). |
| **Company DB** | The physical SAP HANA database target schema. |
| **Config Enabled** | `Enabled` (Green) or `Disabled` (Gray). |
| **Readiness** | `READY` (Green), `NOT READY` with reason code (Red), or `DISABLED`. |
| **AR Sync** | Indicates whether outbound sales invoice synchronization is active (`Yes` / `No`). |
| **Sync State** | `ACTIVE` (Green) or `PAUSED` (Red). Controlled via the inline action button. |
| **Last Run Time** | Timestamp of the most recent execution pass for this tenant. |
| **Last Status** | `SUCCESS` (Green), `ERROR` (Red), `TIMEOUT` / `BACKOFF` (Amber), `SKIPPED`. |
| **Duration** | Total milliseconds elapsed during the tenant's last synchronization pass. |
| **Action Button** | One-click **Pause** or **Resume** button to isolate an individual tenant without affecting others. |

---

## 3. Main Dashboard & Log Tail Viewer (`/Home/Index`)

### 3.1 Server Infrastructure Indicators
* **Memory Working Set:** Displays current memory consumption of the `w3wp.exe` worker process (in MB).
* **Active Threads:** Monitors active thread count against thread pool capacity.
* **Log Drive Free Space:** Percentage of available free space on the drive hosting `C:\10XLogs`.

### 3.2 Live Log Viewer & 2MB Safety Clamp
* Reads the tail of `App_Data\APInvoiceSyncLogs.txt` to surface recent synchronization events.
* **2MB Safety Clamping:** `HomeController.cs:65-75` enforces a hard 2MB read limit on the log file stream. If the log file exceeds 2MB, only the most recent 2MB is loaded into memory, guaranteeing that viewing logs never causes Out-Of-Memory (OOM) exceptions.
* **Clear Logs Action:** Operators can clear `App_Data\APInvoiceSyncLogs.txt` with a single click via `ClearAPSyncLogs`. Central logs in `C:\10XLogs` remain completely intact.
