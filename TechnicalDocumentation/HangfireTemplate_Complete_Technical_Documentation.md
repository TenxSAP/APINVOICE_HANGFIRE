# HangfireTemplate – Complete Technical Documentation & Architecture Reference Manual

**Solution Path**: `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.slnx`  
**Target Framework**: Microsoft .NET Framework 4.7.2  
**Target Environments**: Microsoft IIS 10+, Microsoft SQL Server 2016+, SAP HANA Database 2.0+, SAP Business One Service Layer  
**Document Version**: 2.4.0 (Production Architecture Edition)  

---

## Table of Contents
1. [Executive Summary & High-Level Architecture](#1-executive-summary--high-level-architecture)
2. [Project Structure & Component Inventory](#2-project-structure--component-inventory)
3. [Application Startup & Execution Lifecycle](#3-application-startup--execution-lifecycle)
4. [Database Connection Architecture & Multi-Database Routing](#4-database-connection-architecture--multi-database-routing)
5. [Hangfire Background Processing & Concurrency Architecture](#5-hangfire-background-processing--concurrency-architecture)
6. [E-Invoice Synchronization Engines (AP Inbound & AR Outbound)](#6-e-invoice-synchronization-engines-ap-inbound--ar-outbound)
7. [Database Schema & Entity Relationships](#7-database-schema--entity-relationships)
8. [Deployment, IIS Hosting & Environment Configuration](#8-deployment-iis-hosting--environment-configuration)
9. [Technical Risks, Code Smells & Architectural Recommendations](#9-technical-risks-code-smells--architectural-recommendations)

---

## 1. Executive Summary & High-Level Architecture

**HangfireTemplate -MOBH** is an enterprise-grade multi-tenant background integration engine engineered to synchronize electronic tax invoices (e-invoices) between external tax service providers (such as Taxilla) and SAP Business One systems running on SAP HANA databases.

### Key Architectural Capabilities
- **Multi-Tenant SAP B1 Integration**: Dynamically loops through an arbitrary number of SAP Business One company databases configured in `tenants.config`, independently isolating connections, sessions, error handling, and retry states.
- **Bi-Directional Invoice Synchronization**:
  - **Inbound AP (Accounts Payable)**: Ingests vendor invoices from Taxilla, parses tax payloads, swaps buyer/seller tax party structures, validates against duplicate entries, and provisions SAP User-Defined Objects (UDO) `@TNX_INV_HDR` and `@TNX_INV_DTL` via the SAP Business One Service Layer.
  - **Outbound AR (Accounts Receivable)**: Scans SAP HANA marketing tables (`OINV` and `ORIN`) for approved electronic documents, transforms B1 XML payloads (`U_XML`), validates against duplicates scoped to `U_TYPE = 'AR'`, posts documents to the e-invoicing UDO, and flags source records via direct HANA SQL.
- **Fail-Safe Operational Continuity**:
  - Implements an `error-failsafe` protocol that suppresses false-positive sync updates whenever connectivity to database tables fails during duplicate detection.
  - Features an exponential backoff state machine preventing infinite retries on invalid or unrecoverable documents.
  - Maintains an OWIN startup resilience pattern ensuring the web application and health check probes boot successfully even when SQL Server or SAP HANA endpoints are temporarily offline.

```mermaid
flowchart TD
    subgraph External["External Tax Authority & Cloud Portals"]
        Taxilla["Taxilla E-Invoicing Cloud API"]
    end

    subgraph Host["IIS Web Server / Worker Process (w3wp.exe)"]
        Startup["OWIN Startup & Lifecycle Manager"]
        HangfireServer["Hangfire Background Server (Worker Pool: 5)"]
        SyncControl["SyncControl Service (Pause / Resume)"]
        Logger["TenXLogger (PII & Secret Redaction)"]
        
        APJob["APInvoiceSyncJob (Inbound)"]
        ARJob["ARInvoiceSyncJob (Outbound)"]
        Lock["TenantCycleLock (In-Memory Concurrency)"]
    end

    subgraph SQL["Storage Layer (SQL Server)"]
        HangfireDB[("[Hangfire] Schema & Jobs State")]
        SyncTable[("[Hangfire].[TNX_SyncControl]")]
    end

    subgraph SAP["SAP Business One Infrastructure (Multi-Tenant HANA)"]
        SL1["Service Layer (Tenant 1)"]
        SLN["Service Layer (Tenant N)"]
        Hana1[("HANA DB: Tenant 1<br/>OINV, ORIN, @TNX_INV_*")]
        HanaN[("HANA DB: Tenant N<br/>OINV, ORIN, @TNX_INV_*")]
    end

    Taxilla <-->|REST / JSON| APJob
    APJob --> SL1
    APJob --> SLN
    SL1 --> Hana1
    SLN --> HanaN

    ARJob -->|HANA ADO.NET SQL| Hana1
    ARJob -->|HANA ADO.NET SQL| HanaN
    ARJob --> SL1
    ARJob --> SLN

    HangfireServer --> APJob
    HangfireServer --> ARJob
    HangfireServer <--> HangfireDB
    SyncControl <--> SyncTable
    APJob -.-> Lock
    ARJob -.-> Lock
```

---

## 2. Project Structure & Component Inventory

The Visual Studio solution contains three distinct projects and a native driver dependency:

| Project / Component | Output Type | Primary Role & Responsibilities |
| :--- | :--- | :--- |
| **`HangfireTemplate`** | ASP.NET MVC 5 Web Application | Hosts OWIN pipeline, Hangfire background processing engine, dashboard endpoints, sync controllers, and SAP HANA/Service Layer integration managers. |
| **`HangfireTemplate.Tests`** | MSTest Unit Test Project | Test suite containing 53 passing automated tests covering tenant parsing, duplicate detection, exponential backoff, retry serialization, and OWIN resilience. |
| **`HangfireTemplate.Diagnostics`**| Console Executable (CLI) | Read-only diagnostic and verification tool for verifying SQL tables, SAP HANA schemas, Service Layer endpoints, and live tenant configurations without modifying data. |
| **`lib\Sap.Data.Hana.v4.5.dll`** | External Reference (64-bit) | SAP HANA ADO.NET client library providing direct parameterized SQL connectivity to HANA instances. |

### Component Inventory Matrix

```
HangfireTemplate\
├── App_Start\
│   ├── BundleConfig.cs          # ASP.NET script & style bundles
│   ├── FilterConfig.cs          # Global MVC action filters
│   └── RouteConfig.cs           # MVC route definitions
├── Config\
│   ├── TenantContext.cs         # Active tenant scope holder (CompanyDb, ServiceLayer, HANA)
│   ├── TenantElement.cs         # XML element mapping for <tenant> nodes in tenants.config
│   ├── TenantRegistry.cs        # Tenant loader, validator, and fallback legacy resolver
│   └── TenantsSection.cs        # System.Configuration.ConfigurationSection handler
├── Controllers\
│   ├── HomeController.cs        # Health check (/Home/Health) & Dashboard logs
│   ├── SyncControlController.cs # Master pause/resume REST API (/Home/SyncControl)
│   └── TenantValidationController.cs # On-demand tenant validation probe
├── Jobs\
│   ├── APInvoiceSyncJob.cs      # Master background runner for Inbound AP sync
│   ├── ARInvoiceSyncJob.cs      # Master background runner for Outbound AR sync
│   └── OrderLoggingJob.cs      # Residual EF6 sample job (Orphaned)
├── Models\
│   ├── APINVOICE_SYNC.cs        # Inbound AP engine (TaxillaSyncManager) & Service Layer UDO client
│   ├── AppDbContext.cs          # Residual EF6 DbContext (Customers / Orders)
│   ├── ErrorViewModel.cs        # MVC error representation
│   ├── GenericList.cs           # UDO payload serializable container
│   ├── InvoiceHdrDtl.cs         # UDO Header & Detail DTOs (@TNX_INV_HDR / @TNX_INV_DTL)
│   └── TenantValidationReport.cs# JSON model for tenant readiness reporting
├── Services\
│   ├── ARInvoiceSyncManager.cs  # Outbound AR engine (OINV/ORIN reader, UDO poster, flag updater)
│   ├── HangfireAppLifecycleManager.cs # Self-ping keep-alive manager preventing IIS idle sleep
│   ├── HangfireStorageInitializer.cs  # Auto-provisions [Hangfire].[TNX_SyncControl] in SQL
│   ├── LoggingDashboardService.cs     # Reads and formats recent TenXLogger entries for UI
│   ├── SyncControlService.cs    # Reads and updates master pause state in SQL Server
│   ├── TenantCycleLock.cs       # Semaphore-based concurrency limiter per tenant loop
│   ├── TenantGuard.cs           # Pre-flight readiness validator for tenants
│   ├── TenXHangfireJobFilter.cs # Hangfire job lifecycle telemetry filter
│   └── TenXLogger.cs            # Thread-safe rolling logger with automated secret redaction
├── Startup.cs                   # OWIN startup: initializes Hangfire, dashboard, and recurring jobs
├── Web.config                   # Infrastructure, Hangfire, SQL, and logging config
└── tenants.config               # Tenant catalog, HANA credentials, Service Layer endpoints
```

---

## 3. Application Startup & Execution Lifecycle

The application initializes via the OWIN startup standard (`Microsoft.Owin.Host.SystemWeb`).

```mermaid
sequenceDiagram
    autonumber
    participant IIS as IIS Application Pool (w3wp.exe)
    participant OWIN as Startup.Configuration(IAppBuilder)
    participant Storage as HangfireStorageInitializer
    participant SQL as SQL Server (Hangfire DB)
    participant Engine as Hangfire.BackgroundJobServer
    participant Recurring as RecurringJobManager
    participant KeepAlive as HangfireAppLifecycleManager

    IIS->>OWIN: Boot Application
    OWIN->>Storage: InitializeStorage(connectionString)
    Storage->>SQL: Ensure [Hangfire].[TNX_SyncControl] exists
    SQL-->>Storage: Verified / Created
    
    OWIN->>Engine: GlobalConfiguration.UseSqlServerStorage(...)
    OWIN->>Engine: Start BackgroundJobServer(WorkerCount: 5)
    
    OWIN->>Recurring: AddOrUpdate("sync-all-incoming-ap-documents", Cron)
    OWIN->>Recurring: AddOrUpdate("sync-all-ar-documents", Cron)
    
    OWIN->>KeepAlive: StartKeepAliveTimer(Interval: 4 min)
    KeepAlive-->>IIS: Periodic GET /Home/Health (Prevents idle shutdown)
    OWIN-->>IIS: Startup Complete (HTTP 200 Ready)
```

### Startup Resilience Logic
In `Startup.cs`, synchronous calls to `RecurringJob.AddOrUpdate` are wrapped in guarded `try/catch` blocks. If the target SQL Server is momentarily unreachable during an IIS warm-up, the OWIN pipeline **does not throw a fatal 500 error**. Instead, it logs the exception via `TenXLogger`, spins up background retry workers, and allows the web application to expose `/Home/Health`, returning a graceful degraded health report.

---

## 4. Database Connection Architecture & Multi-Database Routing

The system maintains three distinct database interfaces:

```mermaid
graph LR
    subgraph App["HangfireTemplate Application"]
        HF_Job["Hangfire Background Engine"]
        AP_Mgr["TaxillaSyncManager (AP)"]
        AR_Mgr["ARInvoiceSyncManager (AR)"]
    end

    subgraph SQL["Microsoft SQL Server"]
        DB_HF[("HangfireSyncDB<br/>Schema: [Hangfire]<br/>Table: [TNX_SyncControl]")]
    end

    subgraph HANA["SAP HANA Multitenant Databases"]
        HANA_1[("Tenant 1: HANA DB<br/>OINV, ORIN, @TNX_INV_HDR")]
        HANA_N[("Tenant N: HANA DB<br/>OINV, ORIN, @TNX_INV_HDR")]
    end

    subgraph SL["SAP B1 Service Layer (HTTPS)"]
        SL_1["Service Layer Node 1<br/>Port 50000"]
        SL_N["Service Layer Node N<br/>Port 50000"]
    end

    HF_Job -->|ADO.NET SqlClient| DB_HF
    AP_Mgr -->|HTTPS JSON REST| SL_1
    AP_Mgr -->|HTTPS JSON REST| SL_N
    AR_Mgr -->|Direct ADO.NET Sap.Data.Hana| HANA_1
    AR_Mgr -->|Direct ADO.NET Sap.Data.Hana| HANA_N
    AR_Mgr -->|HTTPS JSON REST| SL_1
    AR_Mgr -->|HTTPS JSON REST| SL_N
```

### Connection Matrix & Protocol Specifications

1. **SQL Server (System Data)**:
   - **Provider**: `System.Data.SqlClient`
   - **Connection Key**: `DBEntities` in `Web.config`
   - **Usage**: Manages all Hangfire internal state tables (schema `[Hangfire]`) and the master pause/resume control table `[Hangfire].[TNX_SyncControl]`.
2. **SAP HANA (Operational Querying & Flagging)**:
   - **Provider**: `Sap.Data.Hana` (`Sap.Data.Hana.v4.5.dll`)
   - **Connection Format**: `Server={Host}:{Port};UserName={User};Password={Password};CurrentSchema={Schema};`
   - **Port Standard**: `30015` (or `3{InstanceNumber}15`).
   - **Usage**: High-performance querying of `OINV` (Invoices), `ORIN` (Credit Memos), and `@TNX_INV_HDR` (Duplicate verification), as well as direct updating of `U_ARSYNC` status flags.
3. **SAP B1 Service Layer (UDO Ingestion)**:
   - **Protocol**: HTTPS / REST
   - **Port Standard**: `50000` (path `/b1s/v1/`)
   - **Usage**: Authentication (`POST /b1s/v1/Login`) and creation of user-defined e-invoicing objects (`POST /b1s/v1/TNX_INV_UDO`).

---

## 5. Hangfire Background Processing & Concurrency Architecture

The background worker architecture guarantees that multiple tenant databases are synchronized in a safe, serial, non-overlapping loop.

### Job Inventory & Execution Schedules

| Job Identifier | Method Binding | Default Cron | Isolation Lock Key | Concurrency Rule |
| :--- | :--- | :--- | :--- | :--- |
| `sync-all-incoming-ap-documents` | `APInvoiceSyncJob.ProcessAllTenants()` | `*/2 * * * *` | `ap-invoice-sync:{dbTag}` | Single execution instance |
| `sync-all-ar-documents` | `ARInvoiceSyncJob.ProcessAllTenants()` | `*/2 * * * *` | `ar-invoice-sync:{dbTag}` | Single execution instance |

### Tenant Loop Concurrency (`TenantCycleLock`)
To prevent recurring job triggers from stacking up if a tenant cycle takes longer than the 2-minute Cron interval, `TenantCycleLock` uses an in-memory `SemaphoreSlim`:
- **Lock Calculation**: Dynamically computed as:
  $$\text{Timeout} = \max\left(1800, \sum (\text{Tenant.TimeoutMinutes} \times 60) + 300\right)\text{ seconds}$$
- **Non-Reentrant**: If an execution cycle is already running, subsequent scheduled triggers exit immediately without blocking worker threads.

```mermaid
flowchart TD
    Start["Hangfire Worker Triggers Job"] --> PauseCheck{"Is Master Sync Paused?<br/>(TNX_SyncControl)"}
    PauseCheck -- Yes --> Skip["Log Pause Notice & Exit"]
    PauseCheck -- No --> LockAcquire{"Acquire TenantCycleLock<br/>(SemaphoreSlim)"}
    LockAcquire -- Already Locked --> ExitBusy["Exit (Job already in progress)"]
    LockAcquire -- Acquired --> LoadTenants["Load Enabled Tenants from tenants.config"]
    
    LoadTenants --> Loop["For Each Tenant"]
    Loop --> GuardCheck{"TenantGuard.EnsureReady()"}
    GuardCheck -- Unhealthy --> LogErr["Log Error & Skip Tenant"]
    GuardCheck -- Healthy --> RunSync["Execute Sync (AP or AR)"]
    
    RunSync --> CancelCheck{"Cancellation Requested?"}
    CancelCheck -- Yes --> Break["Graceful Break Loop"]
    CancelCheck -- No --> Delay["Delay (loopDelaySeconds)"]
    
    Delay --> MoreTenants{"More Tenants?"}
    MoreTenants -- Yes --> Loop
    MoreTenants -- No --> Release["Release TenantCycleLock"]
    LogErr --> MoreTenants
    Break --> Release
    Release --> Done["Finish Hangfire Execution"]
```

---

## 6. E-Invoice Synchronization Engines (AP Inbound & AR Outbound)

### Comparison of Sync Engines

| Dimension | AP Inbound (`APINVOICE_SYNC.cs`) | AR Outbound (`ARInvoiceSyncManager.cs`) |
| :--- | :--- | :--- |
| **Data Source** | Taxilla Cloud REST API | SAP HANA `OINV` & `ORIN` Tables |
| **Data Target** | SAP B1 UDO (`TNX_INV_UDO`) | SAP B1 UDO (`TNX_INV_UDO`) |
| **Document Types** | Vendor Invoices, Vendor Credit Notes | AR Invoices (`13`), AR Credit Memos (`14`) |
| **Taxilla Party Swap** | **APPLIED**: Swaps Buyer/Seller in payload | **NOT APPLIED**: Native B1 party roles retained |
| **Primary Key** | `U_TransID` = Taxilla Transaction ID | `U_SAPID` = `"{ObjType}:{DocEntry}"` |
| **Duplicate Query** | Queries `U_TransID` or `U_InstId` | Scoped to `U_TYPE = 'AR'` and `U_SAPID = ?` |
| **Source Update** | None (Acknowledged to Taxilla API) | Direct SQL UPDATE on `OINV`/`ORIN` (`U_ARSYNC`) |
| **Retry Key** | Taxilla Transaction ID | `"AR:{ObjType}:{DocEntry}"` |

### Outbound AR Synchronization Lifecycle

```mermaid
sequenceDiagram
    autonumber
    participant AR as ARInvoiceSyncJob
    participant Mgr as ARInvoiceSyncManager
    participant HANA as SAP HANA Database
    participant SL as SAP B1 Service Layer
    participant State as Retry State Storage

    AR->>Mgr: ProcessTenant(tenant, cancelToken)
    Mgr->>HANA: SELECT DocEntry, ObjType, U_XML FROM OINV/ORIN WHERE U_ARSYNC IN ('N','E')
    HANA-->>Mgr: Return Qualifying Invoices

    loop For Each Invoice Document
        Mgr->>State: CheckRetryEligibility("AR:{ObjType}:{DocEntry}")
        alt In Exponential Backoff Wait
            Mgr->>Mgr: Skip Document for Current Cycle
        else Eligible for Processing
            Mgr->>HANA: IsArDocumentDuplicate(sapKey, instId, transId)
            alt Duplicate Detected (True)
                Mgr->>HANA: UPDATE OINV SET U_ARSYNC = 'D', U_ARSYNCMSG = 'Duplicate'
                Mgr->>State: ClearRetryState("AR:{ObjType}:{DocEntry}")
            else Duplicate Check Failed (error-failsafe)
                Mgr->>State: RecordRetryFailure(backoff: true, msg: "Failsafe")
                Note over Mgr: DO NOT UPDATE OINV (Preserve 'N' / 'E')
            else Not Duplicate (False)
                Mgr->>SL: POST /b1s/v1/TNX_INV_UDO (Payload with U_TYPE='AR')
                alt SL Success (HTTP 201)
                    Mgr->>HANA: UPDATE OINV SET U_ARSYNC = 'Y', U_ARSYNCMSG = 'Synced'
                    Mgr->>State: ClearRetryState("AR:{ObjType}:{DocEntry}")
                else SL Failure (HTTP 4xx/5xx)
                    Mgr->>HANA: UPDATE OINV SET U_ARSYNC = 'E', U_ARSYNCMSG = Error
                    Mgr->>State: RecordRetryFailure("AR:{ObjType}:{DocEntry}")
                end
            end
        end
    end
```

### Duplicate Detection & Fail-Safe Mechanics
The duplicate detection routine in `ARInvoiceSyncManager` executes:
```sql
SELECT TOP 1 "DocEntry", "U_SAPID", "U_InstId", "U_TransID" 
FROM "@TNX_INV_HDR" 
WHERE "U_TYPE" = 'AR' 
  AND ("U_SAPID" = ? OR "U_InstId" = ? OR "U_TransID" = ?)
```
- **Fail-Safe Rule**: If an ADO.NET exception occurs while executing this query (e.g., table locks or brief network dropouts), the method returns:
  $$\text{Result} = (\text{isDuplicate} = \mathbf{true}, \text{ matchedKey} = \mathbf{"error-failsafe"})$$
- **Protection**: The calling engine will **never** mark the source invoice as duplicate (`U_ARSYNC = 'D'`). It leaves the document in its current state (`N` or `E`), triggers retry backoff, and halts execution on that document.

---

## 7. Database Schema & Entity Relationships

```mermaid
erDiagram
    %% SQL Server Hangfire Schema
    TNX_SyncControl {
        int Id PK
        bit IsPaused
        datetime PausedDate
        nvarchar PausedBy
        nvarchar PauseReason
    }

    %% SAP HANA Standard Tables
    OINV ||--o{ INV1 : "Contains Lines"
    ORIN ||--o{ RIN1 : "Contains Lines"
    
    OINV {
        int DocEntry PK
        int DocNum
        nvarchar CardCode
        nvarchar U_ARSYNC
        datetime U_ARSYNCDT
        nvarchar U_ARSYNCMSG
        nclob U_XML
    }

    ORIN {
        int DocEntry PK
        int DocNum
        nvarchar CardCode
        nvarchar U_ARSYNC
        datetime U_ARSYNCDT
        nvarchar U_ARSYNCMSG
        nclob U_XML
    }

    %% SAP HANA E-Invoice UDO Tables
    TNX_INV_HDR ||--o{ TNX_INV_DTL : "1 to N Lines"

    TNX_INV_HDR {
        int DocEntry PK
        nvarchar U_SAPID
        nvarchar U_InstId
        nvarchar U_TransID
        nvarchar U_TYPE
        nvarchar U_SUPP_TIN
        nvarchar U_CUST_TIN
        decimal U_TOTAL_AMT
    }

    TNX_INV_DTL {
        int DocEntry FK
        int LineId PK
        nvarchar U_ITEM_CODE
        decimal U_QTY
        decimal U_UNIT_PRICE
        decimal U_TAX_AMT
    }
```

### Table Roles & Responsibilities

1. **`[Hangfire].[TNX_SyncControl]`** (SQL Server):
   - Stores the master pause/resume switch toggled via `/Home/SyncControl`.
   - Auto-created by `HangfireStorageInitializer.cs` during OWIN boot.
2. **`OINV` & `ORIN`** (SAP HANA):
   - Standard SAP Business One sales invoices and credit memos.
   - User-defined fields (`U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG`, `U_XML`) added by TenXFrameWork add-on.
3. **`@TNX_INV_HDR` & `@TNX_INV_DTL`** (SAP HANA):
   - User-Defined Object (UDO) tables storing canonicalized tax invoice representations.
   - Field `U_TYPE` partitions records: `'AP'` for vendor inbound; `'AR'` for customer outbound.

---

## 8. Deployment, IIS Hosting & Environment Configuration

### Mandatory IIS Settings
1. **Application Pool**:
   - .NET CLR Version: `v4.0.30319`
   - Managed Pipeline Mode: `Integrated`
   - **Start Mode**: `AlwaysRunning`
   - **Idle Time-out**: `0` (Disabled)
2. **Application Initialization**:
   - Enable feature `IIS-ApplicationInitialization` in Windows Server Roles.
   - Configure `<applicationInitialization>` in `Web.config`:
     ```xml
     <applicationInitialization>
       <add initializationPage="/Home/Health" />
     </applicationInitialization>
     ```
3. **Keep-Alive Worker**:
   - `HangfireAppLifecycleManager` initiates a background timer firing every 4 minutes against `/Home/Health`, guaranteeing active process memory.

### Operational Verification Endpoints
- **Health Check**: `GET /Home/Health`  
  Returns JSON status indicating SQL connectivity and active worker counts.
- **Sync Master Control**: `GET /Home/SyncControl` or `POST /Home/SyncControl/Toggle`  
  Allows instant administrative pause of all sync loops.
- **Hangfire UI**: `GET /hangfire`  
  Provides real-time visualization of job history, processing queues, and retry attempts.

---

## 9. Technical Risks, Code Smells & Architectural Recommendations

### Top Technical Risks & Remediation

| Issue | Severity | Root Cause | Recommended Architecture Remediation |
| :--- | :--- | :--- | :--- |
| **In-Memory Lock in Web Farm** | **HIGH** | `TenantCycleLock` uses in-process `SemaphoreSlim`. | Replace with SQL Server application locks (`sp_getapplock`) or Hangfire's `AcquireDistributedLock`. |
| **Direct SQL Update on `OINV`/`ORIN`** | **MEDIUM-HIGH** | ADO.NET SQL `UPDATE` updates `U_ARSYNC` directly. | Migrate document flag updates to SAP B1 Service Layer `PATCH /b1s/v1/Invoices({DocEntry})`. |
| **Ephemeral File-Based Retry State** | **MEDIUM** | `HangfireRetryState.json` resides on local disk. | Move retry state tracking into SQL Server table `[Hangfire].[TNX_RetryState]`. |
| **Synchronous Thread Sleeping** | **MEDIUM** | `Thread.Sleep` blocks CLR worker threads in tenant loop. | Refactor job methods to `async Task` with non-blocking `await Task.Delay`. |
| **Residual EF6 Scaffolding** | **LOW** | `AppDbContext`, `Customer`, `Order`, `OrderLoggingJob`. | Delete dead sample code to eliminate confusing database dependencies. |
| **Unused Web.config Connection** | **LOW** | Legacy `HanaConnection` string present in `Web.config`. | Remove unused connection string or document as single-tenant fallback only. |

---
*Documentation compiled and verified against codebase: 2026-11-14.*
