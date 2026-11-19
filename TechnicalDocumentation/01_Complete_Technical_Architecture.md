# 01 - Complete Technical Architecture

## 1. System Overview & Executive Summary

The **HangfireTemplate -MOBH** solution is an enterprise-grade, multi-tenant integration and background processing system built on **Microsoft .NET Framework 4.7.2** and **ASP.NET MVC 5**. It bridges **SAP Business One (on SAP HANA)** with cloud-based electronic invoicing infrastructure (**Taxilla Cloud / Peppol**), providing automated bidirectional synchronization:

1. **AP Inbound (Taxilla &rarr; SAP Business One)**: Ingests e-invoices and credit notes received from Taxilla's inbound stream, translates UBL XML into structured SAP document representations, swaps trading partners (Taxilla vendor becomes SAP Creditor), verifies duplicates against `@TNX_INV_HDR` (`U_TYPE = 'AP'`), and posts records into SAP Business One via Service Layer User-Defined Object (`TNX_INV_UDO`).
2. **AR Outbound (SAP Business One &rarr; SAP UDO Storage)**: Polls posted sales invoices (`OINV`) and credit notes (`ORIN`) containing generated e-invoice XML (`U_XML`), validates data structures without party swapping, prevents duplicates against `@TNX_INV_HDR` (`U_TYPE = 'AR'`, `U_SAPID = '{ObjType}:{DocEntry}'`), registers the documents into `TNX_INV_UDO`, and updates processing flags directly in SAP HANA (`U_ARSYNC = 'Y'|'D'|'E'`).
3. **Multi-Tenant Sequential Orchestration**: Loops through multiple isolated SAP Business One company databases configured in `tenants.config`, ensuring strict schema isolation, separate retry backoff state, and individual logging channels.
4. **Resilient Background Scheduling**: Powered by **Hangfire 1.8.24** backed by **Microsoft SQL Server**, featuring recurring job execution every 5 minutes (`*/5 * * * *`), crash resilience, in-memory concurrency locking (`TenantCycleLock`), administrative pause/resume controls (`SyncControlService`), and comprehensive diagnostic tooling.

---

## 2. Solution Structure & Project Inventory

The solution file is `HangfireTemplate.slnx` (Visual Studio 2022 format), containing three distinct projects:

```
HangfireTemplate.slnx
├── HangfireTemplate\HangfireTemplate.csproj                 [Target: .NET Framework 4.7.2 | Web Application]
├── HangfireTemplate.Diagnostics\HangfireTemplate.Diagnostics.csproj [Target: .NET Framework 4.7.2 | Console Application]
└── HangfireTemplate.Tests\HangfireTemplate.Tests.csproj     [Target: .NET Framework 4.7.2 | Test / Harness Exe]
```

### 2.1 Project Reference Graph

```mermaid
graph TD
    classDef web fill:#e1f5fe,stroke:#0288d1,stroke-width:2px;
    classDef diag fill:#fff3e0,stroke:#f57c00,stroke-width:2px;
    classDef test fill:#e8f5e9,stroke:#388e3c,stroke-width:2px;
    classDef lib fill:#f3e5f5,stroke:#7b1fa2,stroke-width:2px;

    HangfireTemplate["HangfireTemplate (Web App / Sync Engine)"]:::web
    Diagnostics["HangfireTemplate.Diagnostics (Read-Only CLI)"]:::diag
    Tests["HangfireTemplate.Tests (53-Test Suite)"]:::test
    HanaLib["lib/Sap.Data.Hana.v4.5.dll (Local Assembly)"]:::lib
    HangfireCore["packages/Hangfire.Core.1.8.24"]:::lib
    Newtonsoft["packages/Newtonsoft.Json.13.0.3"]:::lib

    Diagnostics -->|ProjectReference| HangfireTemplate
    Tests -->|ProjectReference| HangfireTemplate
    Tests -->|ProjectReference| Diagnostics

    HangfireTemplate -->|HintPath| HanaLib
    Diagnostics -->|HintPath| HanaLib
    Tests -->|HintPath| HanaLib

    HangfireTemplate -->|NuGet| HangfireCore
    HangfireTemplate -->|NuGet| Newtonsoft
    Diagnostics -->|NuGet| Newtonsoft
    Tests -->|NuGet| HangfireCore
    Tests -->|NuGet| Newtonsoft
```

### 2.2 Namespace & Folder Hierarchy

| Project | Namespace | Directory / Files | Primary Responsibility |
| :--- | :--- | :--- | :--- |
| **`HangfireTemplate`** | `HangfireTemplate` | `Global.asax.cs`, `Startup.cs` | OWIN bootstrapper, MVC routing, IIS lifecycle integration, Hangfire server initialization. |
| | `HangfireTemplate.Controllers` | `Controllers\HomeController.cs` | Dashboard views (`/`), health monitoring (`/Home/Health`), sync pause/resume (`/Home/SyncControl`), manual job triggers. |
| | `HangfireTemplate.Config` | `Config\TenantsSection.cs`<br>`Config\TenantContext.cs`<br>`Config\TenantRegistry.cs` | Custom `<tenants>` configuration section handler, tenant metadata model, schema sanitization, legacy fallback parser. |
| | `HangfireTemplate.Services` | `Services\APInvoiceSyncJob.cs`<br>`Services\ARInvoiceSyncJob.cs` | Hangfire recurring job entry points, sequential tenant iteration, cycle timeout calculation. |
| | | `Services\APINVOICE_SYNC.cs` | Core Taxilla AP inbound synchronization manager (`TaxillaSyncManager`), UBL XML parsing, party swapping, duplicate checking. |
| | | `Services\ARInvoiceSyncManager.cs` | Outbound AR synchronization manager, SAP HANA polling, payload preparation, direct SQL flag updates. |
| | | `Services\TenantGuard.cs` | Runtime safety guard; validates `CURRENT_SCHEMA` against tenant context and verifies required CUFD metadata. |
| | | `Services\TenantCycleLock.cs` | Mutual exclusion semaphore preventing concurrent execution of identical tenant loops. |
| | | `Services\SyncControlService.cs` | Administrative sync toggle; maintains `[Hangfire].[TNX_SyncControl]` in SQL Server. |
| | | `Services\HangfireAppLifecycleManager.cs` | IIS `IRegisteredObject` implementation; handles graceful shutdown (15s) and automated warm-up keep-alive pings. |
| | | `Services\TenXLogger.cs`<br>`Services\TenXHangfireLogging.cs` | Central thread-safe structured file logger, database tag isolation, secret redaction, daily retention cleanup. |
| | `HangfireTemplate.Models` | `Models\APINVOICEMODELS.cs`<br>`Models\SyncControlViewModel.cs`<br>`Models\AppDbContext.cs`<br>`Models\Customer.cs`, `Order.cs` | View models, data transfer objects, EF6 sample context (`Customers`/`Orders` scaffolding). |
| **`HangfireTemplate.Diagnostics`** | `HangfireTemplate.Diagnostics` | `Program.cs` | CLI entry point supporting `--tenant`, `--all`, `--ap`, `--ar`, `--days`, `--max`. |
| | `HangfireTemplate.Diagnostics.Safety` | `Safety\ReadOnlyHanaConnection.cs`<br>`Safety\ReadOnlyHttpTransport.cs`<br>`Safety\NoWriteTransportDecorator.cs` | Non-destructive execution guards; intercept and reject non-SELECT SQL statements and write HTTP verbs. |
| | `HangfireTemplate.Diagnostics.Commands`| `Commands\ConfigCheckCommand.cs`<br>`Commands\HealthCommand.cs`<br>`Commands\PreflightCommand.cs`<br>`Commands\ReconcileCommand.cs`<br>`Commands\LogsCommand.cs`<br>`Commands\ServerRunCommand.cs` | Isolated diagnostic modules for configuration auditing, live health checks, dry-run simulations, and reconciliation. |
| | `HangfireTemplate.Diagnostics.Reporting`| `Reporting\DiagnosticsReportWriter.cs` | Generates structured Markdown (`.md`) and JSON (`.json`) report artifacts. |
| **`HangfireTemplate.Tests`** | `HangfireTemplate.Tests` | `Program.cs` | Self-contained console test harness executing 53 unit, integration, isolation, and regression tests. |

---

## 3. Application Startup & Execution Lifecycle

The application operates as an OWIN-hosted background service within IIS/IIS Express. Initialization follows a strict sequence to guarantee that logging, database connectivity, and job scheduling are configured before processing HTTP requests.

### 3.1 Startup Flowchart

```mermaid
sequenceDiagram
    autonumber
    participant IIS as IIS / IIS Express
    participant MvcApp as Global.asax (MvcApplication)
    participant Owin as OwinStartup (Startup.cs)
    participant Logger as TenXLogger
    participant SqlDb as SQL Server (Hangfire DB)
    participant HF as Hangfire Engine
    participant Reg as TenantRegistry

    IIS->>MvcApp: Application_Start()
    MvcApp->>MvcApp: Register Areas, Filters, Routes, Bundles
    IIS->>Owin: Configuration(IAppBuilder app)
    
    rect rgb(240, 248, 255)
        Note over Owin,Logger: Phase 1: Context & Logger Initialization
        Owin->>SqlDb: Read ConnectionString "DBEntities"
        Owin->>Owin: Parse InitialCatalog -> derive DatabaseTag
        Owin->>Logger: Set DatabaseTag (e.g., "HangfireEInvoice")
        Owin->>HF: LogProvider.SetCurrentLogProvider(TenXHangfireLogProvider)
        Owin->>HF: GlobalJobFilters.Filters.Add(TenXHangfireJobFilter)
    end

    rect rgb(255, 248, 240)
        Note over Owin,SqlDb: Phase 2: Hangfire SQL Storage & Server
        Owin->>SqlDb: GlobalConfiguration.UseSqlServerStorage(connectionString)
        Owin->>SqlDb: SyncControlService.EnsureSchema() -> Create [Hangfire].[TNX_SyncControl]
        Owin->>Owin: Initialize BackgroundJobServerOptions (ServerName, 15s Shutdown)
        Owin->>HF: Start BackgroundJobServer
        Owin->>Owin: Register HangfireAppLifecycleManager (IRegisteredObject & KeepAlive)
        Owin->>IIS: app.UseHangfireDashboard("/hangfire")
    end

    rect rgb(240, 255, 240)
        Note over Owin,Reg: Phase 3: Tenant Discovery & Job Registration
        Owin->>SqlDb: SyncControlService.IsPaused(connectionString)
        alt Sync is NOT Paused
            Owin->>HF: RecurringJob.AddOrUpdate("sync-all-incoming-ap-documents", Cron: "*/5 * * * *")
            Owin->>Reg: TenantRegistry.LoadTenants()
            Reg-->>Owin: Return IReadOnlyList<TenantContext>
            Owin->>Logger: Log TENANT_ROSTER & Tenant Statuses
            alt At least one Tenant has ArSyncEnabled == true
                Owin->>HF: RecurringJob.AddOrUpdate("sync-all-ar-documents", Cron: "*/5 * * * *")
            else No AR Tenants Enabled
                Owin->>HF: RecurringJob.RemoveIfExists("sync-all-ar-documents")
            end
        else Sync is PAUSED
            Owin->>HF: RemoveIfExists(AP Job & AR Job)
            Owin->>Logger: Log SYNC PAUSED
        end
    end

    Owin->>Logger: Log STARTUP Summary (ServerName, Workers, Queues, AppVersion)
    Owin->>IIS: Hook host.OnAppDisposing CancellationToken -> Graceful Shutdown
```

### 3.2 Step-by-Step Initialization Details

1. **DatabaseTag Resolution (`Startup.cs:34-45`)**:
   - Reads `ConfigurationManager.ConnectionStrings["DBEntities"]`.
   - Uses `SqlConnectionStringBuilder` to parse `InitialCatalog`.
   - Stores the sanitized name in `TenXLogger.DatabaseTag`. If unparseable or absent, defaults to `"UNKNOWN"`.
2. **Hangfire Logging Pipeline (`Startup.cs:48-49`)**:
   - Registers `TenXHangfireLogProvider` to capture Hangfire internal diagnostics into `C:\10XLogs\Hangfire\`.
   - Registers `TenXHangfireJobFilter` globally to track `OnPerforming`, `OnPerformed`, and `OnStateElection` (capturing execution durations and argument redactions).
3. **Storage & Dashboard Configuration (`Startup.cs:52-71`)**:
   - Invokes `GlobalConfiguration.Configuration.UseSqlServerStorage(connectionString)`.
   - Dynamically adds a custom navigation menu item to the Hangfire dashboard linking to `/Home/SyncControl`.
   - Maps the dashboard endpoint to `/hangfire`.
4. **Background Server & Lifecycle Management (`Startup.cs:74-85`)**:
   - Constructs deterministic server ID: `{MachineName}:{DatabaseTag}:{ProcessId}`.
   - Instantiates `BackgroundJobServer` with `ShutdownTimeout = 15s`.
   - Registers instance with `HangfireAppLifecycleManager` (implementing `System.Web.Hosting.IRegisteredObject`), ensuring that when IIS initiates application pool recycling, `_server.SendStop()` and `_server.Dispose()` execute cleanly.
   - Arms a 4-minute fallback keep-alive timer (`_healthKeepAliveTimer`) that issues local HTTP GET requests to `/Home/Health` to prevent IIS idle worker timeout.
5. **Schema Setup & Recurring Job Registration (`Startup.cs:88-176`)**:
   - Invokes `SyncControlService.EnsureSchema(connectionString)` to create the schema `[Hangfire]` and table `[Hangfire].[TNX_SyncControl]` if missing.
   - Checks `SyncControlService.IsPaused()`. If unpaused:
     - Registers `APInvoiceSyncJob.SyncAllIncomingDocuments()` under ID `"sync-all-incoming-ap-documents"` with cron `*/5 * * * *`.
     - Loads tenants via `TenantRegistry.LoadTenants()`. If any tenant has `ArSyncEnabled == true`, registers `ARInvoiceSyncJob.SyncAllArDocuments()` under ID `"sync-all-ar-documents"` with cron `*/5 * * * *`.

---

## 4. Component Responsibility & Architecture Matrix

```mermaid
classMap
    class APInvoiceSyncJob {
        +SyncAllIncomingDocuments()
    }
    class ARInvoiceSyncJob {
        +SyncAllArDocuments()
    }
    class TaxillaSyncManager {
        +SyncAllIncomingDocuments(token)
        +BuildArUdoPayloadFromXml(xml, isOutbound)
        +IsDocumentDuplicateInternal(transId)
        +IsArDocumentDuplicate(sapId, instId, transId)
    }
    class ARInvoiceSyncManager {
        +SyncAllArDocuments(token)
        -DirectHanaUpdateSyncFlag(doc, status, msg)
    }
    class TenantGuard {
        +ValidateHanaConnection(tenant, conn)
        +ValidateServiceLayerSession(tenant, sessionDb)
        +CheckTenantReadiness(tenant, conn, checkAr)
    }
    class TenantCycleLock {
        +CalculateTimeoutSeconds(tenants)
        +TryAcquire()
        +Dispose()
    }
    class TenXLogger {
        +Info(area, tenant, doc, runId, step, msg)
        +Error(area, tenant, doc, runId, step, msg, ex)
        +Redact(text)
    }
```

| Component Class | Source File & Line | Lifetime / Scope | Core Responsibility |
| :--- | :--- | :--- | :--- |
| **`Startup`** | `Startup.cs:25` | Static / OWIN Singleton | Boots OWIN pipeline, binds Hangfire storage, initializes server, registers recurring jobs. |
| **`MvcApplication`** | `Global.asax.cs:13` | IIS Application | Handles MVC bundle/route/filter registration and logs application shutdown events. |
| **`HomeController`** | `Controllers\HomeController.cs:13` | Transient (Per Request) | Serves dashboard views, processes manual job triggers, exposes `/Home/Health` endpoint. |
| **`SyncControlService`** | `Services\SyncControlService.cs:17` | Static | Controls global pause/resume state stored in `[Hangfire].[TNX_SyncControl]`. |
| **`HangfireAppLifecycleManager`** | `Services\HangfireAppLifecycleManager.cs:10` | Singleton (`IRegisteredObject`) | Manages graceful worker shutdown during IIS recycle; issues periodic keep-alive pings. |
| **`TenantRegistry`** | `Config\TenantRegistry.cs:10` | Static | Parses `<tenants>` section from `tenants.config`, applies validation, handles legacy fallback. |
| **`TenantGuard`** | `Services\TenantGuard.cs:26` | Static | Verifies schema alignment (`CURRENT_SCHEMA == CompanyDb`) and CUFD UDF metadata presence. |
| **`TenantCycleLock`** | `Services\TenantCycleLock.cs:13` | Instance (`IDisposable`) | Prevents concurrent executions of the same recurring sync cycle using semaphore locks. |
| **`APInvoiceSyncJob`** | `Services\APInvoiceSyncJob.cs:22` | Transient (Job Worker) | Hangfire entry point for AP inbound synchronization; loops enabled tenants sequentially. |
| **`ARInvoiceSyncJob`** | `Services\ARInvoiceSyncJob.cs:21` | Transient (Job Worker) | Hangfire entry point for AR outbound synchronization; loops AR-enabled tenants sequentially. |
| **`TaxillaSyncManager`** | `Services\APINVOICE_SYNC.cs:559` | Transient (Per Tenant) | Handles Taxilla API communication, UBL XML processing, party swapping, and UDO posting. |
| **`ARInvoiceSyncManager`** | `Services\ARInvoiceSyncManager.cs:21` | Transient (Per Tenant) | Polls pending `OINV`/`ORIN` documents from SAP HANA and writes back sync status flags. |
| **`TenXLogger`** | `Services\TenXLogger.cs:14` | Static | Thread-safe, multi-process logging engine with automated file rolling and secret redaction. |

---

## 5. Architectural Patterns & Design Decisions

### 5.1 Factory Pattern for Multi-Tenant Service Resolution
Instead of relying on a heavyweight IoC container, `APInvoiceSyncJob` and `ARInvoiceSyncJob` utilize configurable factory delegates:
- `Func<IReadOnlyList<TenantContext>> _tenantsProvider`
- `Func<TenantContext, IAPInvoiceService> _serviceFactory` (AP)
- `Func<TenantContext, ARInvoiceSyncManager> _serviceFactory` (AR)

This enables clean production defaults (`TenantRegistry.LoadTenants`, `new TaxillaSyncManager(tenant)`) while allowing 100% mocked isolation in unit and integration tests.

### 5.2 Strict Sequential Processing (No Cross-Tenant Race Conditions)
Multi-tenant operations execute sequentially rather than in parallel threads within a single job execution. This deliberate design decision guarantees:
1. SAP HANA connection limits on application servers are strictly respected.
2. SAP Service Layer session limits are never saturated.
3. Thread-local logging contexts (`AsyncLocal<string>`) cannot cross-contaminate tenant logs.
4. If Tenant A encounters a network timeout or fatal error, Tenant B still executes independently.

### 5.3 Non-Destructive Direct HANA Flag Updates
While document insertion is delegated to the SAP Service Layer (`TNX_INV_UDO`) to ensure business validation, outbound flag updates (`U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG` on `OINV`/`ORIN`) are executed via direct parameterized SQL `UPDATE` using `Sap.Data.Hana.HanaConnection`. This avoids Service Layer object-locking exceptions on closed or paid marketing documents.
