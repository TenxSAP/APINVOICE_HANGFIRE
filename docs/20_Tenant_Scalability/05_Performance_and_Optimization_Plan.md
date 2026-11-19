# 05. Performance and Optimization Plan

## 1. Executive Summary

This plan outlines concrete, non-breaking performance optimizations to ensure that the **HangfireTemplate -MOBH** application handles **20 tenant databases** with minimal resource overhead, sub-minute execution cycles, and resilient database connectivity.

All optimizations adhere strictly to the principle of preserving existing business logic, existing data transformations, and existing database structures.

---

## 2. Key Optimization Areas

### 2.1 Concurrency & Throughput Optimization (Job Sharding)

#### Problem in Current Code:
- A single Hangfire worker executes a sequential `foreach (tenant in tenants)` loop.
- With 20 tenants taking an average of 20 seconds each, total cycle time is **400 seconds (6.6 minutes)**, exceeding the 5-minute recurring interval.

#### Optimization Strategy:
- **Dispatcher Pattern:** The 5-minute recurring job acts as a dispatcher, enumerating enabled tenants and enqueuing individual background jobs (`ExecuteTenantApSync(tenant.Id)`).
- **Worker Concurrency Sizing:** Configure `HangfireWorkerCount = 6` (in `web.config`).
- **Mathematical Throughput Modeling:**
  $$\text{Waves of Execution} = \lceil \frac{20\text{ tenants}}{6\text{ workers}} \rceil = 4\text{ waves}$$
  $$\text{Cycle Duration} = 4\text{ waves} \times 15\text{s average} = \mathbf{60\text{ seconds}}$$
  - Speedup factor: **6.6x faster** than sequential execution.
  - Cycle headroom: **4 minutes idle time** between 5-minute cycles, preventing any risk of `RUN_LOCK_BUSY` dropped executions.

---

### 2.2 Database Connection Pool Optimization

#### 1. SQL Server Connection Pooling (`DBEntities`)
- **Current Behavior:** Uses default ADO.NET connection string settings:
  `Server=...;Database=...;MultipleActiveResultSets=True;Encrypt=True;TrustServerCertificate=True;`
- **Optimization:**
  - With 6 Hangfire workers + 1 Hangfire poller + 1 SyncControl checker, max concurrent connections to SQL Server is ~8–10.
  - Default ADO.NET connection pool (`Max Pool Size=100`, `Min Pool Size=0`, `Connection Lifetime=0`) is already ideal.
  - Retain `ConnectTimeout=5` on `SyncControlService` fast connection builder to avoid worker blocking if SQL Server is temporarily unreachable.

#### 2. SAP HANA Connection Pooling (`HanaConnection`)
- **Current Behavior:**
  - `HanaConnectionFactory.CreateConnection(connStr)` opens transient connections per operation.
  - For ODBC (`OdbcConnection`), pooling is managed by the Windows ODBC Driver Manager.
  - For Native (`Sap.Data.Hana.HanaConnection`), pooling is managed by the SAP HANA client ADO.NET driver.
- **Optimization:**
  - Ensure ODBC connection string does not disable pooling (default in Windows ODBC is pooling enabled, 60s timeout).
  - For Native connection strings, explicitly maintain `Pooling=true;Max Pool Size=50;Connection Lifetime=120;`.
  - Always close and dispose connections immediately after reading reader data via `using` statements (verified in existing codebase).

---

### 2.3 SAP Service Layer Session & HTTP Optimization

#### Current Behavior:
- Each sync cycle for each tenant executes `/b1s/v1/Login` with username and password, performs GET/POST requests, and logs out.
- With 20 tenants running every 5 minutes, this causes **20 logins per 5 minutes** (4 logins/minute).

#### Optimization:
- **Keep-Alive & Connection Lease:**
  Ensure `ServicePointManager` settings in `Startup.cs` / `APINVOICE_SYNC.cs`:
  ```csharp
  ServicePointManager.DefaultConnectionLimit = 64; // Increase from default 2
  ServicePointManager.Expect100Continue = false;
  ServicePointManager.UseNagleAlgorithm = false;
  ```
  *Note:* The existing codebase already configures `ServicePointManager.DefaultConnectionLimit = 64` in `APINVOICE_SYNC.cs` line 790.
- **Session Reuse (Optional Phase 2 Optimization):**
  If Service Layer CPU load increases, cache `B1SESSION` + `ROUTEID` cookies in a thread-safe `ConcurrentDictionary<string, (CookieContainer Cookies, DateTime ExpiryUtc)>` with a 20-minute sliding expiration. If a request returns HTTP 401 Unauthorized, evict the cached session and re-authenticate.

---

### 2.4 Tenant Configuration Caching & Dynamic Reloading

#### Current Behavior:
- `TenantRegistry.LoadTenants()` reads `tenants.config` from disk using `ConfigurationManager.GetSection("tenants")` on every cycle.
- .NET `ConfigurationManager` internally caches sections until the file changes on disk, but XML parsing and regex validation still execute on every call.

#### Optimization:
- Cache the parsed `IReadOnlyList<TenantContext>` in memory:
  ```csharp
  private static IReadOnlyList<TenantContext> _cachedTenants;
  private static DateTime _lastConfigFileModified;
  ```
- Before parsing, check `File.GetLastWriteTimeUtc("tenants.config")`. If unchanged, return `_cachedTenants` instantly (0ms execution, zero allocation).
- If the file has changed, reload, validate, and atomically swap `_cachedTenants`.

---

### 2.5 Storage Latency & Hangfire SQL Index Optimization

#### Monitoring:
- `Startup.cs` already executes a 3-roundtrip latency check on startup (`SELECT 1`), logging `STORAGE_LATENCY` and warning if `avg > 300ms`.
- `JOB_OVERHEAD` log lines in `APInvoiceSyncJob.cs` and `ARInvoiceSyncJob.cs` track:
  `pauseCheckMs={pauseCheckMs}, lockAcquireMs={lockAcquireMs}, lockReleaseMs={lockReleaseMs}, finalizationMs={finalizationMs}, totalJobMs={totalJobMs}`.

#### Recommended SQL Server Index Maintenance (Safe, No Schema Changes):
- Hangfire automatically maintains clustered and non-clustered indexes on `[Hangfire].[Job]`, `[Hangfire].[State]`, and `[Hangfire].[Set]`.
- For optimal performance over months of 20-tenant executions, verify standard Hangfire job expiration:
  - Succeeded and Deleted jobs expire automatically after 24 hours (default Hangfire setting).
  - This keeps the `[Hangfire].[Job]` table small (under 10,000 rows).

---

### 2.6 Memory & Garbage Collection Optimization

- **XML Redaction String Handling:**
  In `TenXLogger.cs`, large XML payloads (`<StandardBusinessDocument>`) are replaced with `<xml-redacted; length=...>` to prevent multi-megabyte string allocations from entering the log buffer or LOH (Large Object Heap).
- **Stream-based XML Parsing:**
  In `APINVOICE_SYNC.cs`, XML is parsed using `XDocument.Parse` within `using` scopes.
- **Garbage Collection Mode:**
  Ensure `web.config` has Server GC or standard Workstation concurrent GC:
  ```xml
  <configuration>
    <runtime>
      <gcServer enabled="true"/>
    </runtime>
  </configuration>
  ```
  Enabling Server GC in IIS allows each worker thread to allocate and collect memory on per-core GC heaps without blocking concurrent workers.
