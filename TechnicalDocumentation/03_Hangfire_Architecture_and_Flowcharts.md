# 03 - Hangfire Architecture & Execution Engine

## 1. Hangfire Architecture & Infrastructure Overview

**Hangfire 1.8.24** serves as the persistent, distributed background processing framework for the solution. It manages scheduled job execution, failure recovery, execution telemetry, and concurrency serialization across multiple tenant databases.

```
+---------------------------------------------------------------------------------------------------+
|                                      HANGFIRE EXECUTION ENGINE                                    |
|                                                                                                   |
|   +-----------------------+     +------------------------+     +------------------------------+   |
|   |   Recurring Job: AP   |     |   Recurring Job: AR    |     |  Dashboard & SyncControl UI  |   |
|   | (sync-all-incoming-ap)|     |  (sync-all-ar-documents)     |   (/hangfire, /Home/SyncCtrl)|   |
|   +-----------------------+     +------------------------+     +------------------------------+   |
|               |                              |                                |                   |
|               v                              v                                v                   |
|   +-------------------------------------------------------------------------------------------+   |
|   |                         TenXHangfireJobFilter & Logging Interceptor                       |   |
|   +-------------------------------------------------------------------------------------------+   |
|               |                                                                                   |
|               v                                                                                   |
|   +-------------------------------------------------------------------------------------------+   |
|   |                        TenantCycleLock (Mutual Exclusion Semaphore)                       |   |
|   +-------------------------------------------------------------------------------------------+   |
|               |                                                                                   |
|               v                                                                                   |
|   +-------------------------------------------------------------------------------------------+   |
|   |                    Hangfire SQL Server Storage: [Hangfire].[*] Tables                     |   |
|   +-------------------------------------------------------------------------------------------+   |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. Storage & Server Configuration

### 2.1 SQL Server Storage Architecture
- **Provider**: `Hangfire.SqlServer.SqlServerStorage` (`Startup.cs:52-54`).
- **Connection**: Driven by `ConfigurationManager.ConnectionStrings["DBEntities"]`.
- **Target Schema**: Defaults to schema `[Hangfire]` in the target SQL Server database.
- **Auto-Installation**: Hangfire automatically provisions schema objects on initial startup via `SqlServerObjectsInstaller`.
- **Heartbeat & Polling**:
  - Queue Poll Interval: 15 seconds (`Default`).
  - Server Heartbeat: 1 minute interval.
  - Server Expiration: 5 minutes timeout before marked dead in `[Hangfire].[Server]`.

### 2.2 Server Identity & Registration (`Startup.cs:73-85`)
Each instance generates a deterministic, unique server identifier:
```csharp
int pid = Process.GetCurrentProcess().Id;
string machineName = Environment.MachineName;
string serverName = $"{machineName}:{dbTag}:{pid}";

var serverOptions = new BackgroundJobServerOptions
{
    ServerName = serverName,
    ShutdownTimeout = TimeSpan.FromSeconds(15),
    WorkerCount = Math.Min(Environment.ProcessorCount * 5, 20) // Default Hangfire calculation
};

var bgServer = new BackgroundJobServer(serverOptions);
HangfireAppLifecycleManager.Register(bgServer);
```

### 2.3 Queues & Queue Prioritization
- **Configured Queues**: `default` (single queue model).
- **Worker Threads**: Default is calculated by Hangfire (typically `20` worker threads).
- **Queue Design**: Because tenant iteration is sequential inside a recurring job, all jobs run on the `default` queue. This guarantees that workers are never starved and resources are allocated deterministically.

---

## 3. Job Types & Lifecycle Management

### 3.1 Recurring Jobs Catalog

| Recurring Job ID | Target Method | Cron Expression | Interval | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| **`sync-all-incoming-ap-documents`** | `APInvoiceSyncJob.SyncAllIncomingDocuments()` | `*/5 * * * *` | Every 5 minutes | Polls Taxilla Cloud for inbound e-invoices across all enabled tenants and creates `@TNX_INV_HDR` records. |
| **`sync-all-ar-documents`** | `ARInvoiceSyncJob.SyncAllArDocuments()` | `*/5 * * * *` | Every 5 minutes | Polls SAP HANA `OINV`/`ORIN` for pending sales e-invoices across AR-enabled tenants and updates sync flags. |

### 3.2 Fire-and-Forget & On-Demand Jobs
- **Manual Trigger Endpoint**: `POST /Home/TriggerAPSyncNow` (`HomeController.cs:150-170`).
- **Implementation**: Invokes `RecurringJob.TriggerJob(Startup.RecurringJobId)`, which immediately enqueues the recurring job into the `default` queue for instant execution without waiting for the 5-minute cron trigger.

---

## 4. Concurrency Protection & Overlap Prevention

Because synchronization cycles iterate through multiple tenants and may process large batches, a job run might exceed the 5-minute schedule interval. Two complementary protection layers prevent job overlapping:

### 4.1 Layer 1: Hangfire Zero Automatic Retries (`[AutomaticRetry(Attempts = 0)]`)
Both `APInvoiceSyncJob.SyncAllIncomingDocuments()` and `ARInvoiceSyncJob.SyncAllArDocuments()` are decorated with:
```csharp
[AutomaticRetry(Attempts = 0)]
```
If an unhandled exception escapes the tenant loop, Hangfire will **NOT** automatically re-enqueue the job. This prevents rapid retry storms and cascading database locking. The failure is logged and the job simply waits for its next scheduled cron execution.

### 4.2 Layer 2: In-Memory `TenantCycleLock` (`Services\TenantCycleLock.cs:13-65`)
To protect against overlapping cron triggers (e.g. Run 1 taking 7 minutes while Run 2 triggers at minute 5):
1. **Dynamic Timeout Derivation**:
   ```csharp
   int cycleTimeoutSec = TenantCycleLock.CalculateTimeoutSeconds(tenants);
   // Formula: Sum(tenant.TimeoutMinutes) + 5 minutes buffer, clamped to MINIMUM 1800s (30m)
   ```
2. **Mutual Exclusion Semaphore**:
   `TenantCycleLock` wraps a static `ConcurrentDictionary<string, SemaphoreSlim>` keyed by `ap-invoice-sync:{dbTag}` and `ar-invoice-sync:{dbTag}`.
3. **Non-Blocking TryAcquire**:
   ```csharp
   using (var cycleLock = new TenantCycleLock("ap-invoice-sync:" + dbTag, cycleTimeoutSec))
   {
       if (!cycleLock.TryAcquire())
       {
           TenXLogger.Warn("Hangfire", "-", "-", "-", "RUN_LOCK_BUSY",
               $"SKIPPED - Previous AP sync cycle is still running. Lock timeout is {cycleTimeoutSec}s.");
           return;
       }
       // Execute tenant loop...
   }
   ```
   If a previous cycle is currently active, the new run logs `RUN_LOCK_BUSY` and exits cleanly within milliseconds without queueing or blocking worker threads.

---

## 5. Job Filters & Telemetry Pipeline

### 5.1 Global Job Filter (`TenXHangfireJobFilter`)
Registered globally in `Startup.cs:49`, implementing `IServerFilter` and `IElectStateFilter`:

```mermaid
sequenceDiagram
    autonumber
    participant Worker as Hangfire Worker Thread
    participant Filter as TenXHangfireJobFilter
    participant Job as APInvoiceSyncJob / ARInvoiceSyncJob
    participant Logger as TenXLogger

    Worker->>Filter: OnPerforming(PerformingContext)
    Filter->>Filter: Start Stopwatch, Extract Job ID & Arguments
    Filter->>Logger: Log JOB_START [Performing jobId, method, recurringJobId, args]
    Worker->>Job: Execute Method
    alt Method Succeeds
        Job-->>Worker: Return
        Worker->>Filter: OnPerformed(PerformedContext)
        Filter->>Logger: Log JOB_END [Job completed, elapsedMs]
    else Unhandled Exception
        Job-->>Worker: Throw Exception
        Worker->>Filter: OnPerformed(PerformedContext)
        Filter->>Logger: Log JOB_END [Job failed, elapsedMs, Exception]
        Worker->>Filter: OnStateElection(ElectStateContext)
        Filter->>Logger: Log JOB_STATE [State=Failed, reason, Exception]
    end
```

### 5.2 Argument Redaction
`TenXHangfireJobFilter.FormatArguments()` automatically routes all method arguments through `TenXLogger.Redact()` prior to logging. Any connection strings, credentials, or session tokens passed as job arguments are sanitized before writing to disk.

---

## 6. Dashboard Security & Administrative Controls

### 6.1 Dashboard Endpoint (`/hangfire`)
- Enabled via `app.UseHangfireDashboard("/hangfire")` in `Startup.cs:71`.
- **Default Authorization**: By default, Hangfire enforces `LocalRequestsOnlyAuthorizationFilter`, permitting access only from `localhost` / `127.0.0.1` unless an explicit `IDashboardAuthorizationFilter` is registered.

### 6.2 Administrative Sync Control (`/Home/SyncControl`)
A dedicated administrative dashboard allows operators to pause or resume background sync across the entire system without stopping the IIS application pool:
- **Pause Action**: Calls `SyncControlService.SetState(connStr, pause: true)`. Removes `sync-all-incoming-ap-documents` and `sync-all-ar-documents` from Hangfire's recurring job catalog.
- **Resume Action**: Calls `SyncControlService.SetState(connStr, pause: false)`. Re-registers both jobs under cron `*/5 * * * *`.
- **Pre-execution Check**: Both sync jobs evaluate `SyncControlService.IsPaused()` at the top of their execution. If paused, they exit immediately with `JOB_PAUSED`.

---

## 7. Execution Flowcharts

### 7.1 Hangfire Server Initialization Flowchart

```mermaid
flowchart TD
    Start([OWIN Startup]) --> ReadConn[Read DBEntities Connection String]
    ReadConn --> ParseTag[Extract InitialCatalog -> Set TenXLogger.DatabaseTag]
    ParseTag --> RegLog[Set LogProvider -> TenXHangfireLogProvider]
    RegLog --> RegFilter[Add Global Job Filter -> TenXHangfireJobFilter]
    RegFilter --> InitStorage[UseSqlServerStorage: Schema Auto-Install]
    InitStorage --> EnsureSyncCtrl[SyncControlService.EnsureSchema -> [Hangfire].[TNX_SyncControl]]
    EnsureSyncCtrl --> ConfigServer[Configure BackgroundJobServerOptions]
    ConfigServer --> StartServer[Instantiate BackgroundJobServer]
    StartServer --> RegLifecycle[Register HangfireAppLifecycleManager: 15s Shutdown + KeepAlive]
    RegLifecycle --> MapDash[Map Dashboard Endpoint: /hangfire]
    MapDash --> CheckPaused{Is Sync Paused in DB?}
    CheckPaused -- Yes --> LogPaused[Log SYNC PAUSED -> Skip Job Registration]
    CheckPaused -- No --> RegAP[RecurringJob.AddOrUpdate: sync-all-incoming-ap-documents]
    RegAP --> LoadTenants[TenantRegistry.LoadTenants]
    LoadTenants --> CheckAR{Any Tenant has ArSyncEnabled == true?}
    CheckAR -- Yes --> RegAR[RecurringJob.AddOrUpdate: sync-all-ar-documents]
    CheckAR -- No --> RemoveAR[RecurringJob.RemoveIfExists: sync-all-ar-documents]
    RegAR --> End([Initialization Complete])
    RemoveAR --> End
    LogPaused --> End
```

### 7.2 Recurring Job Tenant Loop Flowchart

```mermaid
flowchart TD
    Trigger([Cron Trigger: */5 * * * *]) --> CheckPause{Is Sync Paused?}
    CheckPause -- Yes --> ExitPaused([Exit: JOB_PAUSED])
    CheckPause -- No --> LoadTenants[Load Tenants from TenantRegistry]
    LoadTenants --> CalcTimeout[Calculate Cycle Timeout: Sum Minutes + 5m, Min 1800s]
    CalcTimeout --> TryLock{TenantCycleLock.TryAcquire}
    TryLock -- False --> ExitBusy([Exit: RUN_LOCK_BUSY])
    TryLock -- True --> LoopStart[Iterate TenantContext sequentially]

    LoopStart --> CheckEnabled{Tenant Enabled?}
    CheckEnabled -- No --> SkipDisabled[Record Summary: DISABLED] --> NextTenant
    CheckEnabled -- Yes --> CheckCreds{Has Placeholder 'CHANGE_ME'?}
    CheckCreds -- Yes --> SkipUnconf[Log Error: NOT CONFIGURED] --> NextTenant
    CheckCreds -- No --> SetScope[Set TenXLogger Tenant & Database Scope]

    SetScope --> ArmCTS[Arm CancellationTokenSource: Tenant Timeout]
    ArmCTS --> CheckReadiness{TenantGuard.CheckTenantReadiness}
    CheckReadiness -- No --> SkipNotReady[Log Warning: TENANT_NOT_READY] --> NextTenant
    CheckReadiness -- Yes --> ExecSync[Execute Document Sync: AP or AR]

    ExecSync --> CheckCancel{Cancellation Requested?}
    CheckCancel -- Yes --> LogTimeout[Log Warning: TENANT_TIMEOUT]
    CheckCancel -- No --> RecordResult[Record Execution Summary: SUCCESS / ERROR]

    LogTimeout --> NextTenant{More Tenants?}
    RecordResult --> NextTenant
    SkipDisabled --> NextTenant
    SkipUnconf --> NextTenant
    SkipNotReady --> NextTenant

    NextTenant -- Yes --> LoopStart
    NextTenant -- No --> WriteDashLog[Append Status Lines to App_Data/APInvoiceSyncLogs.txt]
    WriteDashLog --> ReleaseLock[Dispose TenantCycleLock Semaphore]
    ReleaseLock --> EndJob([Job Run Completed])
```
