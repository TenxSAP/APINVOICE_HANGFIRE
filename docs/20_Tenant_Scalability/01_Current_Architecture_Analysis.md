# 01. Current Architecture Analysis

## 1. Executive Summary

This document provides a comprehensive, read-only architectural analysis of the **HangfireTemplate -MOBH** solution located at:
`C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.slnx`

The application is an enterprise-grade ASP.NET MVC / OWIN background synchronization system built on **.NET Framework 4.7.2** and hosted in **IIS / IIS Express**. It synchronizes e-invoicing data between the **Taxilla Cloud Platform** and multiple **SAP Business One** company databases running on **SAP HANA**, with job orchestration and state tracking managed by **Hangfire 1.8.x** backed by **Microsoft SQL Server**.

---

## 2. Solution Structure & Project Inventory

The Visual Studio solution contains three distinct projects:

```
HangfireTemplate.slnx
├── HangfireTemplate (Main Web Application & Worker)
│   ├── Target Framework: .NET Framework 4.7.2
│   ├── Output: HangfireTemplate.dll (IIS Hosted Web App / Background Server)
│   └── Path: C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\
├── HangfireTemplate.Diagnostics (CLI Diagnostic & Dry-Run Tool)
│   ├── Target Framework: .NET Framework 4.7.2
│   ├── Output: HangfireTemplate.Diagnostics.exe (Console Utility)
│   └── Path: C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.Diagnostics\
└── HangfireTemplate.Tests (Self-Contained Regression Test Suite)
    ├── Target Framework: .NET Framework 4.7.2
    ├── Output: HangfireTemplate.Tests.exe (Console Test Runner)
    └── Path: C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.Tests\
```

---

## 3. Detailed Architecture Component Breakdown

### 3.1 Application Startup and Initialization

The application initializes via OWIN and standard ASP.NET MVC application lifecycle events.

| Operation | Primary File | Key Method / Entry Point | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **MVC Application Lifecycle** | `HangfireTemplate\Global.asax.cs` | `Application_Start()` | Lines 15–23 |
| **OWIN Startup Pipeline** | `HangfireTemplate\Startup.cs` | `Configuration(IAppBuilder app)` | Lines 29–296 |
| **Storage Latency Pre-check** | `HangfireTemplate\Startup.cs` | `Configuration(IAppBuilder app)` (Task.Run) | Lines 52–94 |
| **Dashboard Navigation Menu** | `HangfireTemplate\Startup.cs` | `NavigationMenu.Items.Add(...)` | Lines 96–121 |
| **Background Server Creation**| `HangfireTemplate\Startup.cs` | `new BackgroundJobServer(serverOptions)` | Lines 124–142 |
| **Lifecycle Registration** | `HangfireTemplate\Startup.cs` | `HangfireAppLifecycleManager.Register(bgServer)` | Line 140 |
| **Sync Control Schema Check** | `HangfireTemplate\Startup.cs` | `SyncControlService.EnsureSchema(connectionString)` | Line 144 |
| **Recurring Jobs Registration**| `HangfireTemplate\Startup.cs` | `RecurringJob.AddOrUpdate(...)` | Lines 152–224 |
| **HANA Driver/DNS Pre-flight** | `HangfireTemplate\Startup.cs` | `HanaConnectionFactory.LogStartupBitnessAndDriverChecks` | Lines 197–205 |
| **OWIN Shutdown Hook** | `HangfireTemplate\Startup.cs` | `host.OnAppDisposing` | Lines 285–296 |
| **IIS Graceful Teardown** | `HangfireTemplate\Services\HangfireAppLifecycleManager.cs` | `Stop(bool immediate)` | Lines 30–50 |

#### Startup Sequence Flowchart

```mermaid
sequenceDiagram
    autonumber
    participant IIS as IIS / IIS Express
    participant Global as Global.asax (MVC)
    participant Startup as Startup.cs (OWIN)
    participant Storage as SQL Server (Hangfire)
    participant Registry as TenantRegistry
    participant Server as BackgroundJobServer

    IIS->>Global: Application_Start()
    Global->>Global: Register Areas, Filters, Routes, Bundles
    IIS->>Startup: Configuration(app)
    Startup->>Startup: Derive DatabaseTag from DBEntities
    Startup->>Startup: Configure TenXHangfireLogProvider & Job Filters
    Startup->>Storage: UseSqlServerStorage(connectionString)
    Startup->>Storage: Task.Run(Measure Storage Latency - 3x SELECT 1)
    Startup->>Server: Initialize BackgroundJobServer (Workers: 1..20, default 4)
    Startup->>Storage: SyncControlService.EnsureSchema() & IsPaused()
    alt Sync Not Paused
        Startup->>Storage: RecurringJob.AddOrUpdate("sync-all-incoming-ap-documents")
        Startup->>Registry: LoadTenants() from tenants.config
        Startup->>Startup: HanaConnectionFactory.LogStartupBitnessAndDriverChecks()
        opt Any Tenant ArSyncEnabled == true
            Startup->>Storage: RecurringJob.AddOrUpdate("sync-all-ar-documents")
        end
    else Sync Paused
        Startup->>Storage: RecurringJob.RemoveIfExists(JobIds)
    end
    Startup->>Startup: Register host.OnAppDisposing hook
```

---

### 3.2 Tenant Database Configuration

Tenant databases are externalized into `tenants.config`, loaded via standard .NET `ConfigurationSection`.

| Operation | Primary File | Key Method / Property | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **Section Declaration** | `HangfireTemplate\web.config` | `<section name="tenants" ... />` | Line 8 |
| **Source Redirection** | `HangfireTemplate\web.config` | `<tenants configSource="tenants.config" />` | Line 40 |
| **Section Class Model** | `HangfireTemplate\Config\TenantsSection.cs` | `TenantsSection : ConfigurationSection` | Lines 9–77 |
| **Element Class Model** | `HangfireTemplate\Config\TenantsSection.cs` | `TenantElement : ConfigurationElement` | Lines 27–77 |
| **Tenant Storage Model** | `HangfireTemplate\Config\TenantContext.cs` | `TenantContext` (immutable properties) | Lines 11–105 |
| **Tenant Configuration File** | `HangfireTemplate\tenants.config` | `<tenants><tenant ... /></tenants>` | Lines 1–85 |

#### Tenant Element Attributes Defined:
- `id`: Alphanumeric tenant identifier (e.g., `SAMPLE1`).
- `enabled`: Boolean (`true` to process, `false` to skip).
- `companyDb`: SAP Business One Company Database name (e.g., `ECCF_TESTLIVENEW`).
- `hanaConnection`: Full ODBC or Native HANA connection string.
- `serviceLayerUrl`: SAP Service Layer endpoint (e.g., `https://sapdb:50000/b1s/v1/`).
- `sapUser` / `sapPassword`: Credentials for SAP B1 Service Layer session.
- `docTypeCode`: Classification for inbound invoice header (default: `AP`).
- `arSyncEnabled`: Boolean flag for outbound A/R invoice sync (`OINV`/`ORIN`).
- `lookbackDays`: Sliding window for invoice sync (default: 30 days).
- `batchSize`: Batch limit per cycle (default: 50).
- `timeoutMinutes`: Per-tenant cooperative timeout (default: 4 minutes).
- `udoEndpoint`: Target Service Layer UDO (default: `TNX_INV_UDO`).
- `childCollection`: Detail collection property (default: `TNX_INV_DTLCollection`).
- `setProcStatus`: Boolean flag for processing status switch.

---

### 3.3 Tenant Discovery and Registration

Tenant discovery is handled on demand and during startup by `TenantRegistry`.

| Operation | Primary File | Key Method | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **Feature Switch Check** | `HangfireTemplate\Config\TenantRegistry.cs` | `IsTenantLoopEnabled` | Lines 15–24 |
| **Tenant Loading & Validation** | `HangfireTemplate\Config\TenantRegistry.cs` | `LoadTenants(...)` | Lines 26–192 |
| **Tenant ID Regex Validation** | `HangfireTemplate\Config\TenantRegistry.cs` | `Regex.IsMatch(id, "^[A-Za-z0-9]+$")`| Line 74 |
| **Duplicate Checking** | `HangfireTemplate\Config\TenantRegistry.cs` | `seenIds.Contains(tenantId)` | Lines 81–86 |
| **XML Error Throttling** | `HangfireTemplate\Config\TenantRegistry.cs` | `LogConfigParseException(...)` | Lines 212–257 |
| **Legacy Fallback Builder** | `HangfireTemplate\Config\TenantRegistry.cs` | `BuildLegacyTenant(...)` | Lines 259–302 |
| **Ambient Context Tracking** | `HangfireTemplate\Config\TenantContext.cs` | `AsyncLocal<TenantContext> _current` | Lines 30–36 |

---

### 3.4 Database Connection Management

The application connects to two distinct database platforms:

1. **SQL Server (Hangfire State & Sync Control):**
   - Managed via standard ADO.NET `SqlConnection` instances using connection string `DBEntities`.
   - `SyncControlService.cs` (lines 35–48) creates optimized short-lived connections with `Pooling=true` and `ConnectTimeout=5` for frequent health checks.
2. **SAP HANA (Direct Database Querying for Inbound Config & Outbound AR):**
   - `HangfireTemplate\Services\HanaConnectionFactory.cs`:
     - Line 139: `IsOdbc(connectionString)` checks for `DRIVER=` or `SERVERNODE=`.
     - Lines 80–108: `ResolveEffectiveDriver(...)` inspects registry for 32-bit vs 64-bit drivers (`HDBODBC` vs `HDBODBC32`) and auto-swaps in memory.
     - Lines 175–190: `CreateConnection(connectionString)` returns `OdbcConnection` or `Sap.Data.Hana.HanaConnection`.
     - Lines 330–350: `OpenConnection(connection, ...)` handles connection opening and fallback schema setting (`SET SCHEMA "<schema>"`).
3. **SAP Service Layer (HTTP REST Session Management):**
   - `HangfireTemplate\Services\APINVOICE_SYNC.cs` (lines 3180–3270) and `ARInvoiceSyncManager.cs` (lines 580–620):
     - Uses `HttpWebRequest` with `CookieContainer`.
     - Authenticates via `/b1s/v1/Login` passing `CompanyDB`, `UserName`, and `Password`.
     - Caches session cookies (`B1SESSION` and `ROUTEID`) for the duration of the tenant batch.

---

### 3.5 Hangfire Server Initialization & Storage

| Operation | Primary File | Implementation Detail | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **Storage Configuration** | `Startup.cs` | `GlobalConfiguration.Configuration.UseSqlServerStorage(conn)` | Lines 49–50 |
| **Worker Count Resolution**| `Startup.cs` | `Math.Max(1, Math.Min(20, parsedWorkers))` (Default: 4) | Lines 128–134 |
| **Server Options** | `Startup.cs` | `ServerName`, `WorkerCount`, `ShutdownTimeout = 15s` | Lines 135–140 |
| **Background Server** | `Startup.cs` | `new BackgroundJobServer(serverOptions)` | Line 141 |
| **Lifecycle Coordination** | `HangfireAppLifecycleManager.cs` | `HostingEnvironment.RegisterObject(this)` | Line 23 |

---

### 3.6 Job Creation, Scheduling & Background Execution

Jobs are scheduled as Recurring Jobs executed every 5 minutes (`*/5 * * * *`):

```
Hangfire Recurring Job ("sync-all-incoming-ap-documents")
  └─ APInvoiceSyncJob.SyncAllIncomingDocuments()
       ├─ Check SyncControlService.IsPaused(conn)
       ├─ Load Tenants via TenantRegistry.LoadTenants()
       ├─ Acquire TenantCycleLock ("ap-invoice-sync:" + dbTag)
       └─ Sequential Loop: foreach (TenantContext tenant in tenants)
            ├─ Skip disabled tenants
            ├─ Skip placeholder credentials ("CHANGE_ME")
            ├─ Check TenantFailureTracker.ShouldSkipTenant(tenant.Id)
            ├─ Set TenantContext.Current = tenant
            ├─ Initialize CancellationTokenSource(TimeoutMinutes)
            ├─ Execute TaxillaSyncManager.SyncAllIncomingDocuments(token)
            ├─ Update TenantFailureTracker (Success or Error Backoff)
            ├─ Write Tenant Dashboard Log
            └─ Clear TenantContext.Current = null
```

| Operation | Primary File | Key Method / Decorator | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **AP Job Schedule** | `Startup.cs` | `RecurringJob.AddOrUpdate<APInvoiceSyncJob>(...)` | Lines 152–160 |
| **AR Job Schedule** | `Startup.cs` | `RecurringJob.AddOrUpdate<ARInvoiceSyncJob>(...)` | Lines 212–224 |
| **AP Job Entry Point** | `APInvoiceSyncJob.cs` | `SyncAllIncomingDocuments()` | Lines 53–255 |
| **AR Job Entry Point** | `ARInvoiceSyncJob.cs` | `SyncAllArDocuments()` | Lines 53–255 |
| **AP Concurrency Lock**| `APInvoiceSyncJob.cs` | `[DisableConcurrentExecution(timeoutInSeconds: 1800)]` | Line 53 |
| **AR Concurrency Lock**| `ARInvoiceSyncJob.cs` | `[DisableConcurrentExecution(timeoutInSeconds: 1800)]` | Line 53 |
| **No Auto Retry** | `AP/ARInvoiceSyncJob.cs` | `[AutomaticRetry(Attempts = 0)]` | Line 54 |
| **Cycle Lock Acquisition**| `TenantCycleLock.cs` | `TryAcquire()` / `CalculateTimeoutSeconds()` | Lines 30–65 |
| **In-Process Tenant Mutex**| `APINVOICE_SYNC.cs` | `_tenantSyncSemaphores.GetOrAdd(tenantKey)` | Lines 815–825 |
| **In-Process AR Mutex** | `ARInvoiceSyncManager.cs`| `_tenantArSyncSemaphores.GetOrAdd(tenantKey)` | Lines 50–55 |

---

### 3.7 API Invoice Synchronization & Data Flow

#### Inbound AP Invoice Synchronization (`TaxillaSyncManager` / `APINVOICE_SYNC`):
1. **Config Resolution:** Reads `@TNX_INVF` from the tenant's SAP HANA database via `TenantTaxillaConfigProvider` (lines 40–100). Fallback to `web.config`.
2. **Taxilla Authentication:** Obtains OAuth2 Bearer token from Taxilla `/oauth/token`.
3. **Inbound Retrieval:** Invokes Taxilla Inbound API (`/inbound/getDocs`) with sliding date window (`DateTime.Today.AddDays(-lookbackDays)` to `Today`).
4. **Document Processing Loop:**
   - Evaluates UBL 2.1 XML (`StandardBusinessDocument`).
   - Checks local idempotency / retry state (`TaxillaRetryState.json`).
   - Authenticates to SAP B1 Service Layer (`/b1s/v1/Login`).
   - Checks duplicate in SAP HANA `@TNX_INV_HDR` where `U_UUID = docUuid` or `U_InvNo = docNum`.
   - Maps UBL XML to SAP B1 UDO JSON payload (`@TNX_INV_HDR` and `@TNX_INV_DTLCollection`).
   - POSTs payload to Service Layer `/b1s/v1/TNX_INV_UDO`.
   - Sends acknowledgment back to Taxilla API.

#### Outbound AR Invoice Synchronization (`ARInvoiceSyncManager`):
1. **HANA Pending Query:** Queries `OINV` (Invoices) and `ORIN` (Credit Notes) where:
   `("U_XML" IS NOT NULL AND LENGTH("U_XML") > 0) AND IFNULL("U_ARSYNC", 'N') IN ('N', 'F') AND IFNULL("CANCELED", 'N') = 'N' AND "DocDate" >= ? ORDER BY "DocEntry" ASC LIMIT ?`
2. **Document Processing Loop:**
   - Reads UBL XML from `U_XML` NCLOB field.
   - Formats payload for Service Layer UDO with `U_TYPE = 'AR'`.
   - Checks duplicate in `@TNX_INV_HDR` (or `@TNX_AR_INV_HDR`).
   - POSTs document to Service Layer `/b1s/v1/TNX_INV_UDO`.
   - Direct SQL update to source SAP document: sets `U_ARSYNC = 'Y'`, `U_ARSYNCDT = CURRENT_TIMESTAMP`, `U_ARSYNCMSG = 'SUCCESS'`.

---

### 3.8 Logging, Exception Handling, and Failure Isolation

| Feature | Primary File | Implementation Detail | Real Line Numbers |
| :--- | :--- | :--- | :--- |
| **Central Rolling Log** | `TenXLogger.cs` | `C:\10XLogs\<Area>\<dbTag>_<Area>_<yyyyMMdd>.log` | Lines 370–440 |
| **Tenant Scoping** | `TenXLogger.cs` | `BeginTenantScope(tenantId, databaseName)` | Lines 88–98 |
| **Database Scoping** | `TenXLogger.cs` | `BeginDatabaseScope(databaseName)` | Lines 100–106 |
| **Credential Redaction** | `TenXLogger.cs` | `Redact(string input)` (Bearer, Basic, PWD, U_XML) | Lines 260–280 |
| **Tenant Dashboard Log** | `TenantContext.cs` | `App_Data\<TenantId>\APInvoiceSyncLogs.txt` | Lines 85–100 |
| **Retry State Isolation**| `TenantContext.cs` | `App_Data\<TenantId>\TaxillaRetryState.json` | Lines 102–115 |
| **Connect Failure Backoff**| `TenantFailureTracker.cs`| Backoff: 1, 2, 4, 8, max 15 minutes on connect/DNS errors | Lines 68–95 |
| **Error Deduplication** | `TenantFailureTracker.cs`| Compresses identical errors to single repeat count log | Lines 97–110 |
| **Cycle Summary Table** | `APInvoiceSyncJob.cs` | `FormatSummaryTable(...)` logged at `CYCLE_END` | Lines 257–290 |
