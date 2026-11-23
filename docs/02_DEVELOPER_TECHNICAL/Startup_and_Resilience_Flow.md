# Developer Technical Reference: Startup & Storage Resilience Pipeline

## 1. Pipeline Overview
The application lifecycle begins when IIS initializes the ASP.NET worker process and hands execution to the OWIN startup class (`HangfireTemplate.Startup`).

```
+---------------------------------------------------------------------------------------------------+
|                                  STARTUP PIPELINE EXECUTION                                       |
+---------------------------------------------------------------------------------------------------+
|  1. Derive DatabaseTag from connection string (Startup.cs:83-94)                                  |
|  2. Configure TenXHangfireLogProvider & TenXHangfireJobFilter (Startup.cs:97-98)                   |
|  3. Log Effective Schedules & Cycle Budget (Startup.cs:100-106)                                   |
|  4. Probe SQL Server Storage (SELECT 1, 5s timeout) (Startup.cs:109-110)                          |
|     ├── Succeeded -> InitializeHangfireServer immediately (Startup.cs:111)                        |
|     └── Failed    -> Launch StartStorageResilienceLoop in background (Startup.cs:118)             |
|  5. InitializeHangfireServer:                                                                     |
|     ├── UseSqlServerStorage with QueuePoll=15s, BatchTimeout=5m (Startup.cs:215-222)              |
|     ├── Sample Storage Latency in background (3 roundtrips) (Startup.cs:227-268)                  |
|     ├── Register Hangfire Dashboard & Live Navigation link (Startup.cs:271-286)                   |
|     ├── Start BackgroundJobServer (Workers=4, ServerName='Host:dbTag:pid') (Startup.cs:289-308)   |
|     ├── Verify SyncControl schema & read ServiceState (Startup.cs:311-314)                        |
|     ├── Register AP Recurring Job (*/10 * * * *) (Startup.cs:324-328)                             |
|     ├── Check Tenant Roster, HANA Bitness/Drivers & register AR Job (Startup.cs:340-412)          |
|     └── Start 1-Hour Heartbeat Timer (Startup.cs:480-530)                                         |
|  6. Register OWIN Host Disposal Hook (host.OnAppDisposing) (Startup.cs:122-132)                   |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. Stage-by-Stage Code Trace

### Stage 1: Database Tag & Logger Initialization
* **Location:** `Startup.cs:82-95`
* **Mechanism:** Reads `ConfigurationManager.ConnectionStrings["DBEntities"]`. Uses `SqlConnectionStringBuilder` to safely extract `InitialCatalog` (e.g., `ECCF_TESTLIVENEW`).
* **Assignment:** Sets `TenXLogger.DatabaseTag = dbTag`. If the connection string is malformed or missing, falls back to `"UNKNOWN"`.
* **Hangfire Log Routing:** Configures `LogProvider.SetCurrentLogProvider(new TenXHangfireLogProvider())` and adds `TenXHangfireJobFilter` to `GlobalJobFilters.Filters` (`Startup.cs:97-98`). All Hangfire state changes and internal server logs are routed to `C:\10XLogs\<dbTag>\Hangfire\`.

---

### Stage 2: Storage Resilience Retry Loop
* **Location:** `Startup.cs:108-119, 160-185`
* **Problem Solved:** When a physical server boots, IIS may start before Microsoft SQL Server is accepting connections. In traditional Hangfire deployments, this throws an unhandled exception and crashes the application pool.
* **Implementation:**
  ```csharp
  if (TestSqlConnection(connectionString, out Exception sqlEx))
  {
      InitializeHangfireServer(app, connectionString, dbTag);
  }
  else
  {
      string errMsg = sqlEx?.Message ?? "Connection probe failed";
      TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_WAIT",
          $"SQL Server storage not ready ({errMsg}); launching background resilience retry loop...");
      Task.Run(() => StartStorageResilienceLoop(app, connectionString, dbTag));
  }
  ```
* **Backoff Strategy (`StartStorageResilienceLoop`):**
  Uses progressive delay intervals: `5s -> 10s -> 30s -> 60s`. It probes SQL Server in the background without blocking the ASP.NET HTTP request pipeline. Once connectivity is established, it logs `STORAGE_READY` and invokes `InitializeHangfireServer(app, connectionString, dbTag)`.

---

### Stage 3: Hangfire Server Initialization
* **Location:** `Startup.cs:210-308`
* **Storage Configuration (`Startup.cs:215-222`):**
  ```csharp
  var sqlOptions = new SqlServerStorageOptions
  {
      QueuePollInterval = TimeSpan.FromSeconds(15),
      CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
      SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5)
  };
  GlobalConfiguration.Configuration.UseSqlServerStorage(connectionString, sqlOptions);
  ```
* **Storage Latency Profiler (`Startup.cs:227-268`):** Executes 3 sequential `SELECT 1` roundtrips asynchronously. Calculates min, max, and average latency. If `avg > 300.0ms`, emits `STORAGE_LATENCY_WARN` to advise the administrator that remote storage latency may degrade job scheduling performance.
* **Background Worker Server (`Startup.cs:289-308`):**
  - **Deterministic Identity:** `serverName = $"{Environment.MachineName}:{dbTag}:{Process.GetCurrentProcess().Id}"`.
  - **Worker Sizing:** Reads `HangfireWorkerCount` from `Web.config` (defaults to 4; clamped between 1 and 20).
  - **Shutdown Grace Period:** `ShutdownTimeout = TimeSpan.FromSeconds(15)`.
  - **Registration:** Registers server instance with `HangfireAppLifecycleManager.Register(bgServer)` to guarantee orderly disposal.

---

### Stage 4: Job Registration & Tenant Inspection
* **Location:** `Startup.cs:310-430`
* **SyncControl State Check:** Reads `SyncControlService.IsPaused(connectionString)` and `ServiceStateManager.GetState()`. If the service is administratively stopped, recurring jobs are omitted and `SERVICE_START_SKIPPED` is logged.
* **AP Inbound Job Registration:**
  ```csharp
  RecurringJob.AddOrUpdate<APInvoiceSyncJob>(
      RecurringJobId,
      job => job.SyncAllIncomingDocuments(),
      apSchedule
  );
  ```
* **Tenant Roster & Driver Audit (`Startup.cs:340-391`):** Calls `TenantRegistry.LoadTenants()`. Logs roster status to `APInvoiceSyncLogs.txt` and calls `HanaConnectionFactory.LogStartupBitnessAndDriverChecks(loadedTenants)` to verify ODBC drivers against process bitness.
* **AR Outbound Job Registration (`Startup.cs:402-429`):** Evaluates if any tenant has `t.Enabled && t.ArSyncEnabled`. If true, schedules `ARInvoiceSyncJob.SyncAllArDocuments` on cron `5-59/10 * * * *`. If no tenants have AR enabled, removes the recurring job.

---

### Stage 5: Periodic Heartbeat Logging
* **Location:** `Startup.cs:488-530`
* **Interval:** Fires every 1 hour (`TimeSpan.FromHours(1)`).
* **Metrics Emitted:** Process working set memory (MB), active thread pool threads, free disk percentage on log drive, and last execution results for AP and AR cycles.
