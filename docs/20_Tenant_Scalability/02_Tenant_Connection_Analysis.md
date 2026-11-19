# 02. Tenant Connection Analysis

## 1. Overview & Connection Architecture

The application communicates with three independent data systems:
1. **Hangfire Storage & Sync Control:** Microsoft SQL Server (`DBEntities`).
2. **Direct SAP Database Engine:** SAP HANA (ODBC via `System.Data.Odbc` or Native via `Sap.Data.Hana`).
3. **SAP Business One Service Layer:** SAP B1 REST API (HTTPS over port 50000).

```mermaid
graph TD
    subgraph Hangfire Template Host [IIS / ASP.NET 4.7.2 AppDomain]
        HFS[Hangfire Background Server]
        SC[SyncControlService]
        APJ[APInvoiceSyncJob]
        ARJ[ARInvoiceSyncJob]
    end

    subgraph SQL Server
        DBE[(DBEntities: Hangfire & TNX_SyncControl)]
    end

    subgraph SAP HANA & Service Layer
        SL1[Service Layer Tenant 1]
        HANA1[(SAP HANA DB: ECCF_TESTLIVENEW)]
        SLN[Service Layer Tenant N]
        HANAN[(SAP HANA DB: Tenant N DB)]
    end

    HFS -->|SQL Connection Pool| DBE
    SC -->|Fast Connect Pool: 5s timeout| DBE
    APJ -->|HTTP REST Sessions / B1SESSION| SL1
    APJ -->|HTTP REST Sessions / B1SESSION| SLN
    ARJ -->|ODBC / Native ADO.NET Connection| HANA1
    ARJ -->|ODBC / Native ADO.NET Connection| HANAN
    ARJ -->|HTTP REST Sessions / B1SESSION| SL1
    ARJ -->|HTTP REST Sessions / B1SESSION| SLN
```

---

## 2. Connection Type Breakdown

### 2.1 Microsoft SQL Server (`DBEntities`)

- **Configuration Source:** `web.config` `<connectionStrings><add name="DBEntities" ... /></connectionStrings>`.
- **Driver:** .NET Framework System.Data.SqlClient (`SqlConnection`).
- **Connection Lifetime:**
  - Hangfire internal poller: Opens/closes connections from the ADO.NET connection pool every 15 seconds to check recurring jobs, enqueue jobs, and manage locks.
  - Sync Control: `SyncControlService.IsPaused(conn)` caches state in memory for **60 seconds**, minimizing SQL queries to once per minute during active processing.
- **Connection Pooling:**
  - Managed by .NET ADO.NET connection pooling (`Pooling=true`).
  - `SyncControlService.cs` (lines 35–48) overrides `ConnectTimeout=5` to prevent worker thread blocking if SQL Server is transiently unreachable.
- **Leak Analysis:**
  - Zero connection leaks identified. All instances in `Startup.cs`, `SyncControlService.cs`, and `HomeController.cs` are strictly enclosed in `using (var conn = new SqlConnection(...))` blocks.

---

### 2.2 SAP HANA Connections (`HanaConnection`)

- **Configuration Source:** `tenants.config` attribute `hanaConnection` per `<tenant>`.
- **Connection String Syntax Supported:**
  - **ODBC:** `Driver={HDBODBC32};UID=SYSTEM;PWD=[REDACTED];SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}`
  - **Native:** `Server=sapdb:30015;UserName=SYSTEM;Password=[REDACTED];CurrentSchema=ECCF_TESTLIVENEW;`
- **Driver Auto-Matching & Registry Inspection:**
  - `HanaConnectionFactory.cs` (lines 80–120) inspects registry key `HKLM\SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers`.
  - When running in a 64-bit IIS AppPool, if `HDBODBC32` is configured, it automatically swaps to `HDBODBC` in memory, avoiding `IM002` driver architecture errors.
- **Connection Usage Locations:**
  1. `TenantTaxillaConfigProvider.cs` (lines 270–330): Queries `@TNX_INVF` table at startup/sync start to retrieve Taxilla credentials.
  2. `ARInvoiceSyncManager.cs` (lines 496–512): Queries `OINV` and `ORIN` for pending AR documents.
  3. `ARInvoiceSyncManager.cs` (lines 320–360): Updates `U_ARSYNC`, `U_ARSYNCDT`, and `U_ARSYNCMSG` on source invoice.
  4. `ReconcileCommand.cs` and `ArQueryCheckCommand.cs` (Diagnostics CLI).
- **Connection Pooling:**
  - For ODBC (`OdbcConnection`), pooling is handled by the Windows ODBC Driver Manager.
  - For Native (`Sap.Data.Hana.HanaConnection`), pooling is managed by `Sap.Data.Hana.v4.5.dll` (default pool size: 100).
- **Connection Lifetime & Disposal:**
  - Connections are transient: opened immediately before query execution and closed/disposed via `using` blocks.
  - No connection is held across tenant iterations or during HTTP calls to Taxilla / Service Layer.

---

### 2.3 SAP Business One Service Layer (HTTP REST)

- **Configuration Source:** `serviceLayerUrl`, `sapUser`, `sapPassword`, `companyDb` in `tenants.config`.
- **Transport:** HTTP REST via `HttpWebRequest` with TLS 1.2 (`System.Net.ServicePointManager`).
- **Session Lifecycle:**
  - Authenticates against `/b1s/v1/Login` passing `{"CompanyDB": "...", "UserName": "...", "Password": "..."}`.
  - Receives `B1SESSION` and `ROUTEID` cookies stored in a tenant-scoped `CookieContainer`.
  - Cookies are reused across the document batch for that tenant.
  - Explicit logout (`/b1s/v1/Logout`) is executed upon cycle completion in `APINVOICE_SYNC.cs`.
- **Rate Limits & Worker Capacity in Service Layer:**
  - SAP Service Layer runs on Apache/Nginx routing to node-based or C++ dispatcher threads (configured via `b1s.conf`).
  - Default SAP Service Layer concurrency is typically 16 to 32 worker threads per Service Layer node.
  - In a sequential loop, only 1 request is in-flight at any time.

---

## 3. Potential Bottlenecks & Failure Modes Under 20 Tenants

| Risk Area | Current 5-Tenant Behavior | Projected 20-Tenant Impact | Severity | Mitigation Strategy |
| :--- | :--- | :--- | :--- | :--- |
| **Sequential Connection Latency** | 5 connections opened and closed sequentially. Total HANA handshake time: ~1.5s. | 20 connections opened and closed sequentially. Total HANA handshake time: 6–10s. | Low | Retain transient connections; ensure pooling is enabled. |
| **HANA Server Connection Spikes** | At most 1 HANA connection active at any millisecond. | If parallelized naively, 20 concurrent HANA connections. If multiple tenants share 1 HANA node, pool contention could occur. | Medium | Throttle worker concurrency to 4–6 parallel workers max. |
| **Service Layer Port & Session Exhaustion** | 1 session active at a time; 5 logins every 5 minutes. | 20 logins every 5 minutes. If parallelized without control, Service Layer thread saturation could cause HTTP 503 / 504. | High | Implement Service Layer session reuse and limit concurrent tenant logins. |
| **DNS Resolution Delays** | 5 tenants, ~1–2 unique hosts. DNS resolution < 100ms. | 20 tenants may span 5–10 distinct HANA/Service Layer hosts. Synchronous DNS checks would cause startup delays. | High | Startup DNS checks are already non-blocking (`Task.Run` in `HanaConnectionFactory`). Keep non-blocking. |
| **SQL Server Connection Pool Contention** | 4 Hangfire workers + SyncControl = 5 concurrent connections (pool limit: 100). | 20 tenants with 6–8 workers = 10–12 concurrent connections. Well within default pool limit of 100. | Low | Keep default SQL Server connection pool settings. |

---

## 4. Tenant Isolation and Cross-Contamination Analysis

### 4.1 Ambient Context Verification (`AsyncLocal<TenantContext>`)

- `TenantContext.Current` is backed by `System.Threading.AsyncLocal<TenantContext>` (`TenantContext.cs` line 30).
- When a worker thread executes a tenant, it sets `TenantContext.Current = tenant;` in a `try` block and resets `TenantContext.Current = null;` in `finally` (`APInvoiceSyncJob.cs` lines 145–225).
- Because `AsyncLocal<T>` flows with async method calls and remains isolated to the current execution context, concurrent threads cannot overwrite or corrupt another thread's `TenantContext.Current`.

### 4.2 Logging Isolation (`TenXLogger.BeginTenantScope`)

- `TenXLogger` uses `AsyncLocal<string> _databaseContext` and `AsyncLocal<string> _tenantContext` (`TenXLogger.cs` lines 24–25).
- Scopes are managed via `IDisposable` patterns:
  ```csharp
  using (TenXLogger.BeginTenantScope(tenant.Id, tenant.CompanyDb))
  {
      // All log lines formatted on this async context automatically include:
      // [TENANT: SAMPLE1] [DATABASE: ECCF_TESTLIVENEW]
  }
  ```
- This guarantees that even when multiple tenant jobs execute concurrently across different threads, log lines will never cross-contaminate tenant IDs or database names.

### 4.3 File System Isolation

- **Dashboard Logs:** Evaluated via `tenant.ResolveDashboardLogFilePath()`, resolving to:
  `C:\...\HangfireTemplate\App_Data\<TenantId>\APInvoiceSyncLogs.txt`
  Each tenant has its own isolated subfolder. File appends use `FileShare.ReadWrite` with mutex protection.
- **Retry State Files:** Evaluated via `tenant.ResolveRetryStateFilePath()`, resolving to:
  `C:\...\HangfireTemplate\App_Data\<TenantId>\TaxillaRetryState.json`
  Completely isolated per tenant ID. State from Tenant A can never collide with Tenant B.
- **In-Process Semaphores:**
  `_tenantSyncSemaphores` and `_tenantArSyncSemaphores` are keyed by `tenantKey` (`ConcurrentDictionary<string, SemaphoreSlim>`).
  An active sync for Tenant 1 locks ONLY Tenant 1's semaphore, allowing Tenant 2..20 to execute freely.

---

## 5. Recommendations for 20-Tenant Scale

1. **Keep Transient HANA Connections:** Do not attempt to hold persistent HANA connections across cycles. Opening connections on-demand with ODBC/Native connection pooling is proven, safe, and avoids stale socket disconnects.
2. **Implement Service Layer Session Caching (Optional Enhancement):** If Service Layer login overhead becomes noticeable under 20 tenants, cache `B1SESSION` and `ROUTEID` cookies with a 20-minute sliding expiration per tenant.
3. **Ensure Strict Thread Throttling:** When parallelizing tenant execution, limit maximum concurrent active tenants to **4 to 6 concurrent workers** to protect both SAP HANA and Service Layer from thread exhaustion.
