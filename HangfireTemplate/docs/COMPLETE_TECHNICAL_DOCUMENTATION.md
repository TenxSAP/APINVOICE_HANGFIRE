# `HangfireTemplate -MOBH` — Complete Technical Documentation

> **Consolidation Scope:** Consolidated exclusively from all 9 Markdown files in `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\docs\`.
> **Mermaid Status:** Diagrams were preserved from the source Markdown files and were **not render-checked** because `mmdc` (Mermaid CLI) is not installed in the environment.

---

## Table of Contents

1. [Document Overview](#1-document-overview)
2. [Project Overview](#2-project-overview)
3. [Technology Stack](#3-technology-stack)
4. [Complete System Architecture](#4-complete-system-architecture)
5. [Project Structure](#5-project-structure)
6. [Application Startup and Initialization](#6-application-startup-and-initialization)
7. [Configuration and Dependency Injection](#7-configuration-and-dependency-injection)
8. [Hangfire Architecture](#8-hangfire-architecture)
9. [Hangfire Storage and Server Configuration](#9-hangfire-storage-and-server-configuration)
10. [Job Registration and Scheduling](#10-job-registration-and-scheduling)
11. [Background Job Execution](#11-background-job-execution)
12. [Detailed Job-by-Job Documentation](#12-detailed-job-by-job-documentation)
13. [Duplicate Job Execution Analysis](#13-duplicate-job-execution-analysis)
14. [Queues, Workers, Retries and Concurrency](#14-queues-workers-retries-and-concurrency)
15. [Database Architecture](#15-database-architecture)
16. [Database Tables, Procedures and Relationships](#16-database-tables-procedures-and-relationships)
17. [API and External Integrations](#17-api-and-external-integrations)
18. [Services, Classes and Methods Reference](#18-services-classes-and-methods-reference)
19. [Logging and Error Handling](#19-logging-and-error-handling)
20. [Configuration Reference](#20-configuration-reference)
21. [Complete Execution Flowcharts](#21-complete-execution-flowcharts)
22. [Sequence Diagrams](#22-sequence-diagrams)
23. [Database ER Diagrams](#23-database-er-diagrams)
24. [Troubleshooting Guide](#24-troubleshooting-guide)
25. [Developer Maintenance Guide](#25-developer-maintenance-guide)
26. [Known Limitations and Risks](#26-known-limitations-and-risks)
27. [Source Code Reference](#27-source-code-reference)
28. [Documentation Coverage and Source File Index](#28-documentation-coverage-and-source-file-index)

---

## 1. Document Overview

*Sources: `README.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_Sync_Documentation.md`*

This document consolidates all existing technical, architectural, configuration, data-mapping, flowchart, and troubleshooting documentation for the **Taxilla Inbound AP/AR Document Sync** integration in the `HangfireTemplate -MOBH` project.

- **Purpose:** Automatically synchronize inbound Peppol UBL 2.1 electronic Invoices and Credit Notes from the Taxilla Access Point into SAP Business One as `TNX_INV_UDO` User-Defined Object records.
- **Audience:** Developers, support engineers, testers, and system administrators maintaining `TaxillaSyncManager`, Hangfire scheduling, `Web.config`, and SAP Business One Service Layer integration.

---

## 2. Project Overview

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Architecture.md`*

- **Business Functionality:** Polls Taxilla's Access Point REST API for `SUCCESS` inbound transactions within a configurable lookback window (default 30 days in `TaxillaSyncManager`, or 7 days in the `APINVOICES` wrapper), prevents duplicate ingestion via in-memory and SAP HANA checks, enforces bounded exponential-backoff retries, maps UBL 2.1 XML header and line nodes into SAP User-Defined Fields (UDFs), and posts records via SAP Business One Service Layer.
- **Supported Document Types:** UBL 2.1 `Invoice` (`U_DocType = "Invoice"`) and `CreditNote` (`U_DocType = "CreditNote"`), tagged with `U_TYPE = "AP"` or `"AR"` (configured via `TaxillaDocTypeCode`, defaulting to `"AP"`).
- **Primary Entry Point:** Hangfire recurring job `sync-all-incoming-ap-documents` (`Startup.cs:41-47`) running every 5 minutes (`*/5 * * * *`) -> `APInvoiceSyncJob.SyncAllIncomingDocuments()` (`Services\APInvoiceSyncJob.cs:31`) -> `TaxillaSyncManager.SyncAllIncomingDocuments()` (`Services\APINVOICE_SYNC.cs:418`).
- **Secondary / Wrapper Entry Point:** `APINVOICES.SyncAllIncomingDocuments()` (`Services\APINVOICE.cs:29-54`), which computes a 7-day window (`DateTime.Today.AddDays(-7)` to `DateTime.Today`) and delegates to `TaxillaSyncManager.SyncAllIncomingDocuments(startDate, endDate)`.

---

## 3. Technology Stack

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Architecture.md`, `Taxilla_WebConfig_Reference.md`*

- **Runtime & Framework:** C# / .NET Framework 4.7.2, ASP.NET MVC / OWIN (`owin:AppStartup` = `HangfireTemplate.Startup`).
- **Background Job Engine:** Hangfire with SQL Server storage (`DBEntities` connection string) and `/hangfire` dashboard.
- **Databases:**
  - **SAP HANA** (`HanaConnection` ODBC/ADO.NET connection string): Stores `@TNX_INVF` (configuration), `@TNX_INV_HDR` (UDO header), and `@TNX_INV_DTL` (UDO child lines).
  - **SQL Server** (`DBEntities` connection string): Stores Hangfire jobs, schedules, and state.
- **External Integrations:**
  - **Taxilla Peppol Access Point:** OAuth 2.0 `client_credentials` + REST GET APIs (`HttpWebRequest` / TLS 1.2).
  - **SAP Business One Service Layer:** HTTP/HTTPS REST (`POST /Login`, `POST /TNX_INV_UDO`, `POST /Logout`) using `CookieContainer` (`B1SESSION`, `ROUTEID`).
- **Local Persistence & Logging:** `App_Data\TaxillaRetryState.json`, `C:\10XLogs\{Hangfire,TaxillaSync,Errors}`, `App_Data\APInvoiceSyncLogs.txt`, `Logs\SyncLog_yyyyMMdd.txt`, and Windows Event Log (`10XCompliance` fallback).

---

## 4. Complete System Architecture

*Sources: `Taxilla_Inbound_AP_AR_Sync_Architecture.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`*

### Component Interaction

| Component | Implementation / Location | Responsibility |
|---|---|---|
| **OWIN Startup & Hangfire Server** | `Startup.Configuration` (`Startup.cs:20-81`) | Configures `TenXHangfireLogProvider`, `TenXHangfireJobFilter`, SQL Server storage (`DBEntities`), `/hangfire` dashboard, background server, and registers recurring job `sync-all-incoming-ap-documents` (`*/5 * * * *`). |
| **Hangfire Job Wrapper** | `APInvoiceSyncJob.SyncAllIncomingDocuments` (`Services\APInvoiceSyncJob.cs:31-58`) | Decorated with `[DisableConcurrentExecution(1800)]` and `[AutomaticRetry(Attempts = 0)]`; invokes `TaxillaSyncManager.SyncAllIncomingDocuments()` and appends summary/errors to `App_Data\APInvoiceSyncLogs.txt`. |
| **Manual / Legacy Service Wrapper** | `APINVOICES.SyncAllIncomingDocuments` (`Services\APINVOICE.cs:29-54`) | Optional entry point using a 7-day lookback (`DateTime.Today.AddDays(-7)` to `DateTime.Today`) that delegates to `TaxillaSyncManager.SyncAllIncomingDocuments(startDate, endDate)` and logs `APINVOICES_ENTRY` / `APINVOICES_EXIT` / `APINVOICES_ERROR`. |
| **Core Sync Orchestrator** | `TaxillaSyncManager` (`Services\APINVOICE_SYNC.cs:357-2455`) | Acquires `_syncSemaphore`, loads config, authenticates with Taxilla OAuth, paginates `instance-identifiers`, performs duplicate & retry checks, fetches status + UBL XML, maps payloads, and posts to Service Layer. |
| **Configuration Provider** | `DefaultTaxillaConfigProvider` (`Services\APINVOICE_SYNC.cs:50-346`) | Queries HANA `@TNX_INVF` (`SELECT "U_UTA","U_CPL","U_USM","U_BPI","U_ACMQRC" FROM "@TNX_INVF" ORDER BY "Code" LIMIT 1`), falls back to `Web.config` `appSettings`, validates required settings and HTTP/HTTPS URIs. |
| **Taxilla REST API** | External Peppol Access Point | Provides OAuth 2.0 `client_credentials` token endpoint, `/accesspoint/v1/instance-identifiers`, `/accesspoint/v1/transactions/INBOUND/{instanceId}`, and `/accesspoint/v1/artifacts/transaction-stream`. |
| **SAP HANA** | `HanaConnection` (`Web.config:43`) | Stores configuration table `@TNX_INVF` and inbound UDO header table `@TNX_INV_HDR` (queried for `U_InstId` / `U_TransID` duplicates) plus child table `@TNX_INV_DTL`. |
| **SAP Business One Service Layer** | `TaxillaServiceLayerUrl` (`Services\APINVOICE_SYNC.cs:989-1141`) | Authenticates via `POST /Login` (`B1SESSION`, `ROUTEID` cookies), creates UDO records via `POST /TNX_INV_UDO`, and closes sessions via `POST /Logout`. |
| **Local Retry State Store** | `App_Data\TaxillaRetryState.json` (`Services\APINVOICE_SYNC.cs:2127-2269`) | Persists per-document `AttemptCount`, `FirstAttemptUtc`, `LastAttemptUtc`, `NextRetryUtc`, `PermanentlyFailed`, and `LastError` across runs. |
| **Central Logging** | `TenXLogger` (`Services\TenXLogger.cs`) & `TenXHangfireLogging` (`Services\TenXHangfireLogging.cs`) | Writes structured 8-field pipe-delimited logs under `C:\10XLogs\{Hangfire,TaxillaSync,Errors}` and legacy logs to `App_Data\APInvoiceSyncLogs.txt` and `Logs\SyncLog_yyyyMMdd.txt`. |

### System Architecture Diagram

*Source: `Taxilla_Inbound_AP_AR_Sync_Architecture.md`*

```mermaid
flowchart TD
    subgraph AppHost["ASP.NET / OWIN Host"]
        Startup["Startup.cs<br/>OWIN + Hangfire Server"]
        HF["Hangfire Recurring Job<br/>sync-all-incoming-ap-documents<br/>Cron: */5 * * * *"]
        Job["APInvoiceSyncJob<br/>Services\\APInvoiceSyncJob.cs"]
        SyncMgr["TaxillaSyncManager<br/>Services\\APINVOICE_SYNC.cs"]
        CfgProv["DefaultTaxillaConfigProvider"]
        RetryJson["App_Data\\TaxillaRetryState.json"]
        Logs["C:\\10XLogs\\ + App_Data\\ + Logs\\"]
    end

    subgraph SQL["SQL Server"]
        HangfireDB[("DBEntities<br/>Hangfire Job Storage")]
    end

    subgraph Taxilla["Taxilla Peppol Access Point"]
        OAuth["OAuth Token Endpoint<br/>(client_credentials)"]
        ListApi["GET /accesspoint/v1/instance-identifiers"]
        StatusApi["GET /accesspoint/v1/transactions/INBOUND/{id}"]
        XmlApi["GET /accesspoint/v1/artifacts/transaction-stream"]
    end

    subgraph SAP["SAP Business One & HANA"]
        HANA[("SAP HANA<br/>@TNX_INVF, @TNX_INV_HDR, @TNX_INV_DTL")]
        SL["SAP B1 Service Layer<br/>POST /Login, POST /TNX_INV_UDO, POST /Logout"]
        UDO["TNX_INV_UDO<br/>Header: TNX_INV_HDR<br/>Child: TNX_INV_DTL"]
    end

    Startup --> HangfireDB
    Startup --> HF
    HF --> Job
    Job --> SyncMgr
    SyncMgr --> CfgProv
    CfgProv -->|"1. Primary config"| HANA
    SyncMgr -->|"OAuth token"| OAuth
    SyncMgr -->|"Paginated list"| ListApi
    SyncMgr -->|"Duplicate check (@TNX_INV_HDR)"| HANA
    SyncMgr -->|"Read/Update backoff"| RetryJson
    SyncMgr -->|"FlowTransactionId & status"| StatusApi
    SyncMgr -->|"UBL XML stream"| XmlApi
    SyncMgr -->|"Login / UDO POST / Logout"| SL
    SL --> UDO
    UDO --> HANA
    SyncMgr --> Logs
```

---

## 5. Project Structure

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Debugging_Flowcharts.md`, `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_Sync_Documentation.md`*

Files and folders documented in the source Markdown files:

```text
HangfireTemplate/
├── Startup.cs                                  # OWIN startup, Hangfire config, recurring job registration, shutdown hook
├── Global.asax.cs                              # Application_End shutdown logging
├── Web.config                                  # appSettings and connectionStrings (HanaConnection, DBEntities)
├── Web.Debug.config / Web.Release.config       # Present; no Taxilla transforms documented
├── Services/
│   ├── APInvoiceSyncJob.cs                     # Hangfire job entry point (APInvoiceSyncJob)
│   ├── APINVOICE.cs                            # Wrapper service (APINVOICES)
│   ├── APINVOICE_SYNC.cs                       # Core TaxillaSyncManager, DefaultTaxillaConfigProvider, mappers, SL client
│   ├── TenXLogger.cs                           # Central 8-field pipe-delimited logger & redaction
│   └── TenXHangfireLogging.cs                  # TenXHangfireLogProvider & TenXHangfireJobFilter
├── App_Data/
│   ├── APInvoiceSyncLogs.txt                   # Web dashboard sync log
│   └── TaxillaRetryState.json                  # Persisted retry/backoff state per instanceIdentifier
├── Logs/
│   ├── SyncLog_yyyyMMdd.txt                    # Daily archive logs (e.g. SyncLog_20260825.txt, 20261005, 20261106)
│   └── 10XLogs/                                # Fallback log location if C:\10XLogs is unwritable
└── HangfireTemplate.Tests/
    └── Program.cs                              # Test suite (modeled Credit Note test XML)
```

---

## 6. Application Startup and Initialization

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Debugging_Flowcharts.md`, `Taxilla_WebConfig_Reference.md`*

1. **OWIN Entry (`Startup.cs:20-81`):** `Startup.Configuration` runs via `owin:AppStartup = HangfireTemplate.Startup`.
2. **Logging Registration:** Registers `TenXHangfireLogProvider` and `TenXHangfireJobFilter` globally in Hangfire.
3. **Storage & Server Initialization:** Reads `ConfigurationManager.ConnectionStrings["DBEntities"]` (`Startup.cs:27`), configures Hangfire SQL Server storage, maps `/hangfire` dashboard, and starts `BackgroundJobServer`.
4. **Job Scheduling:** Calls `RecurringJob.AddOrUpdate` for `"sync-all-incoming-ap-documents"` on `"*/5 * * * *"`.
5. **Startup & Shutdown Telemetry:** Logs `STARTUP` (worker count, queues, recurring job, log root, retention days, assembly version, build UTC) and registers `host.OnAppDisposing` + `MvcApplication.Application_End` (`Global.asax.cs`) to log `SHUTDOWN`.

---

## 7. Configuration and Dependency Injection

*Sources: `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`*

### Dependency Injection / Constructor Wiring

- No external IoC container (e.g., Autofac/Unity) is documented in the source Markdown files.
- Constructor-based testability/seam injection is documented for:
  - `DefaultTaxillaConfigProvider(Func<TnxInvfRow> rowReader = null, Func<string, string> appSettingReader = null)` (`Services\APINVOICE_SYNC.cs:55-61`).
  - `TaxillaSyncManager(ITaxillaConfigProvider configProvider, ITaxillaSyncTransport transport = null)` (`Services\APINVOICE_SYNC.cs:378-382`).
  - `APInvoiceSyncJob(IAPInvoiceService apInvoiceService)` (`Services\APInvoiceSyncJob.cs`).

### Configuration Precedence

*Source: `Taxilla_WebConfig_Reference.md`*

```mermaid
flowchart TD
    Start["Start LoadConfig()"] --> Query["Query @TNX_INVF first row:<br/>U_UTA, U_CPL, U_USM, U_BPI, U_ACMQRC"]
    Query --> RowFound{"Row found &<br/>field non-empty?"}
    RowFound -- "Yes" --> Trim["Use trimmed @TNX_INVF value"]
    RowFound -- "No / HANA error" --> Fallback["Check Web.config appSettings<br/>(TaxillaTokenUrl, TaxillaClientId, TaxillaClientSecret, TaxillaPostUrl)"]
    Fallback --> HasFallback{"Fallback<br/>non-empty?"}
    HasFallback -- "Yes" --> UseFallback["Use trimmed appSettings value"]
    HasFallback -- "No (required field)" --> ThrowErr["Throw InvalidOperationException<br/>naming missing setting (no secret value)"]

    Trim --> BaseCheck{"appSettings<br/>TaxillaBaseUrl set?"}
    UseFallback --> BaseCheck
    BaseCheck -- "Yes" --> ExplicitBase["Use TaxillaBaseUrl (trimmed)"]
    BaseCheck -- "No" --> DeriveBase["Derive scheme+host from TokenUrl"]
    DeriveBase --> Validate["Validate TokenUrl, BaseUrl, ServiceLayerUrl<br/>and required SAP settings"]
    ExplicitBase --> Validate
```

**Legend:** `@TNX_INVF` values always win for `TokenUrl` (`U_UTA`), `ClientId` (`U_USM`), `ClientSecret` (`U_BPI`), and `PostUrl` (`U_CPL`). `U_ACMQRC` is read and unused. `BaseUrl` uses `TaxillaBaseUrl` if present, otherwise `scheme://host[:port]` derived from `TokenUrl`. Service Layer settings (`TaxillaServiceLayerUrl`, `TaxillaSapCompanyDb`, `TaxillaSapUser`, `TaxillaSapPassword`) are not in `@TNX_INVF` and come only from `Web.config`.

---

## 8. Hangfire Architecture

*Sources: `Taxilla_Inbound_AP_AR_Sync_Architecture.md`, `Taxilla_Debugging_Flowcharts.md`, `Startup.cs` refs*

- Hangfire runs embedded inside the ASP.NET / OWIN host (`Startup.cs`).
- Internal Hangfire logs (`LogLevel >= Info`) are routed through `TenXHangfireLogProvider` (`Services\TenXHangfireLogging.cs`) under step `HF_LOG` to `C:\10XLogs\Hangfire\`.
- Job execution lifecycle events (`OnPerforming`, `OnPerformed`, `OnStateElection`) are captured by `TenXHangfireJobFilter` (`Services\TenXHangfireLogging.cs`) under steps `JOB_START`, `JOB_END`, and `JOB_STATE`.

---

## 9. Hangfire Storage and Server Configuration

*Sources: `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`*

- **Storage:** SQL Server via `ConfigurationManager.ConnectionStrings["DBEntities"]` (`Startup.cs:27`). If `DBEntities` is missing or unreachable, application startup crashes when Hangfire initializes SQL storage.
- **Dashboard:** Exposed at `/hangfire`.
- **Server Options:** Uses `new BackgroundJobServerOptions()` (default worker count and `"default"` queue).

---

## 10. Job Registration and Scheduling

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_Sync_Documentation.md`*

- **Recurring Job ID:** `"sync-all-incoming-ap-documents"`
- **Cron Expression:** `"*/5 * * * *"` (every 5 minutes)
- **Target Method:** `APInvoiceSyncJob.SyncAllIncomingDocuments()` (`Services\APInvoiceSyncJob.cs:31`)

---

## 11. Background Job Execution

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_Sync_Documentation.md`*

1. Hangfire invokes `APInvoiceSyncJob.SyncAllIncomingDocuments()`.
2. `APInvoiceSyncJob` delegates to `TaxillaSyncManager.SyncAllIncomingDocuments()` (`Services\APINVOICE_SYNC.cs:418`), which computes `startDate` (`DateTime.Today.AddDays(-lookbackDays)`) and `endDate` (`DateTime.Today`) using `TaxillaSyncLookbackDays` (default `30`).
3. The returned summary string (or `[HANGFIRE ERROR]` message on exception) is appended to `App_Data\APInvoiceSyncLogs.txt`.

---

## 12. Detailed Job-by-Job Documentation

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_Sync_Documentation.md`*

Only **one** Hangfire job is documented in the source Markdown files:

- **Job ID:** `sync-all-incoming-ap-documents`
- **Class / Method:** `APInvoiceSyncJob.SyncAllIncomingDocuments()` -> `TaxillaSyncManager.SyncAllIncomingDocuments()`
- **Schedule:** `*/5 * * * *`
- **Lookback Window:** `TaxillaSyncLookbackDays` (default `30` days; note that the manual wrapper `APINVOICES.SyncAllIncomingDocuments()` in `Services\APINVOICE.cs:29-54` uses a hardcoded `7`-day lookback).
- **Execution Table:** See [Section 27 (Source Code Reference)](#27-source-code-reference) and [Section 21 (Complete Execution Flowcharts)](#21-complete-execution-flowcharts).

---

## 13. Duplicate Job Execution Analysis

*Sources: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md`, `Taxilla_Inbound_Sync_Documentation.md`, `Taxilla_Debugging_Flowcharts.md`*

The system enforces **both** concurrency protection and multi-stage document deduplication:

1. **Hangfire Overlap Protection:** `[DisableConcurrentExecution(timeoutInSeconds: 1800)]` on both `APInvoiceSyncJob.SyncAllIncomingDocuments` and `TaxillaSyncManager.SyncAllIncomingDocuments`.
2. **In-Process Semaphore Lock:** `_syncSemaphore.Wait(0)` (`Services\APINVOICE_SYNC.cs:436-444`). If already held, logs `RUN_LOCK_BUSY` and immediately returns `[WARNING]`. Released in `finally` (`:688`).
3. **In-Memory Batch Deduplication:** `processedIdentifiers` (`HashSet<string>(StringComparer.OrdinalIgnoreCase)`) prevents processing the same `instanceIdentifier` or `FlowTransactionId` twice in one run.
4. **HANA Pre-Check on `instanceIdentifier`:** `IsDocumentDuplicateInternal(transactionId)` queries `@TNX_INV_HDR` (`UPPER(TRIM("U_InstId")) = UPPER(?) OR UPPER(TRIM("U_TransID")) = UPPER(?)`).
5. **HANA Pre-Check on `FlowTransactionId`:** `IsDocumentDuplicateInternal(statusResult.FlowTransactionId)` checks `@TNX_INV_HDR` again after `GetDocumentStatus`.
6. **Final Pre-POST Recheck:** `SL_DUPLICATE_RECHECK` inside `PostMappedUdoLiveAsync` (`Services\APINVOICE_SYNC.cs:1068-1077`) re-verifies both `instId` and `transactionId` right before `POST /TNX_INV_UDO`.
7. **Failsafe Behaviour:** If the HANA duplicate query throws an exception (`:859-868`), `IsDocumentDuplicateInternal` logs `DOC_DUPLICATE_CHECK` with `failsafe=true`, sets `matchedKey="error-failsafe"`, and returns `true` to prevent duplicate creation.

---

## 14. Queues, Workers, Retries and Concurrency

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md`, `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_Sync_Documentation.md`*

- **Queues & Workers:** Uses default `BackgroundJobServerOptions` (default queue `"default"`, logged in `STARTUP`).
- **Hangfire Retry Policy:** `[AutomaticRetry(Attempts = 0)]` on `APInvoiceSyncJob.SyncAllIncomingDocuments` — Hangfire does not automatically re-queue failed job runs.
- **Per-Document Bounded Retry & Exponential Backoff:** Managed by `TaxillaSyncManager` using `App_Data\TaxillaRetryState.json` (thread-safe via `_retryStateLock`):
  - `TaxillaMaxRetryAttempts` (default `5`)
  - `TaxillaRetryBaseMinutes` (default `5`)
  - `TaxillaRetryMaxBackoffMinutes` (default `60`)
  - Formula: `delayMinutes = Math.Min(maxBackoffMinutes, baseMinutes * Math.Pow(2, AttemptCount - 1))` -> `5m, 10m, 20m, 40m` for attempts 1–4; on attempt `>= 5`, `PermanentlyFailed = true` and `NextRetryUtc = DateTime.MaxValue`.
  - Cleared via `ClearRetryState` when a document succeeds (`SL_POST_OK`) or is detected as a duplicate.

---

## 15. Database Architecture

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Architecture.md`, `Taxilla_WebConfig_Reference.md`*

- **SQL Server (`DBEntities`):** Used exclusively by Hangfire for background job storage, recurring job schedules, and execution history.
- **SAP HANA (`HanaConnection`):**
  - `@TNX_INVF`: Configuration table read via `Sap.Data.Hana` (`HanaConnection` / `HanaCommand`).
  - `@TNX_INV_HDR`: UDO header table for `TNX_INV_UDO`, queried directly for duplicate detection and written via SAP Business One Service Layer.
  - `@TNX_INV_DTL`: UDO child table written via `TNX_INV_DTLCollection` in Service Layer `POST /TNX_INV_UDO`.
- **Local JSON File (`App_Data\TaxillaRetryState.json`):** Stores retry/backoff state outside both databases (`AttemptCount`, `FirstAttemptUtc`, `LastAttemptUtc`, `NextRetryUtc`, `PermanentlyFailed`, `LastError`).

---

## 16. Database Tables, Procedures and Relationships

*Sources: `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md`, `Taxilla_Inbound_Sync_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md`, `Taxilla_Debugging_Flowcharts.md`*

### 16.1 Actual SQL Queries in Source Code

1. **Configuration Lookup (`DefaultTaxillaConfigProvider.ReadHanaTnxInvfRow`, `Services\APINVOICE_SYNC.cs:310`):**
```sql
SELECT "U_UTA","U_CPL","U_USM","U_BPI","U_ACMQRC" FROM "@TNX_INVF" ORDER BY "Code" LIMIT 1
```

2. **Duplicate Check (`TaxillaSyncManager.IsDocumentDuplicateInternal`, `Services\APINVOICE_SYNC.cs:833-836`):**
```sql
SELECT "U_InstId", "U_TransID" FROM "@TNX_INV_HDR"
WHERE UPPER(TRIM("U_InstId")) = UPPER(?)
   OR UPPER(TRIM("U_TransID")) = UPPER(?)
LIMIT 1
```

### 16.2 Read-Only Diagnostic SQL Examples (Not Executed by Source)

*Source: `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md`, `Taxilla_Inbound_Sync_Documentation.md`*

```sql
-- List A/P Invoices vs Credit Memos from Taxilla inbound
SELECT * FROM "@TNX_INV_HDR" WHERE "U_TYPE" = 'AP' AND "U_DocType" = 'Invoice';
SELECT * FROM "@TNX_INV_HDR" WHERE "U_TYPE" = 'AP' AND "U_DocType" = 'CreditNote';

-- Check inbound header records by U_InstId or U_TransID
SELECT "DocEntry", "U_InstId", "U_TransID", "U_TYPE", "U_DocType", "U_InvNo", "U_STATUS", "U_DOCSTATUS"
FROM "@TNX_INV_HDR"
WHERE "U_InstId" = '1002131702_ARINV_10001580'
   OR "U_TransID" = '6327d096-78da-4165-b3b7-399feacbf8b9';

-- Check child detail rows for a specific DocEntry
SELECT "DocEntry", "LineId", "U_LineID", "U_ItemCode", "U_Quantity", "U_LineTotal", "U_LineTax"
FROM "@TNX_INV_DTL"
WHERE "DocEntry" = 29;
```

### 16.3 Legacy Data & SAP Metadata Notes

*Source: `Taxilla_Inbound_Sync_Documentation.md`*

- **Legacy `@TNX_INV_HDR` rows:** 120 older `@TNX_INV_HDR` rows have blank `U_TYPE` (110 Invoice, 10 CreditNote) and no `U_PROCSTS`, so add-on queries should use `IFNULL("U_TYPE", '')` / `IFNULL("U_PROCSTS", 'N')`.
- **SAP `UFD1` Display Labels:** In SAP `UFD1`, the display descriptions for `AR` and `AP` are swapped (`AR` displays `"A/P Invoice"`, `AP` displays `"A/R Invoice"`). The stored code (`"AP"`) is what matters.
- **NCLOB Columns:** `@TNX_INV_HDR` columns `U_XML`, `U_Note`, `U_PymtTerms`, `U_STATUS`, `U_DOCSTATUS`, and `U_XMLSTATUS` are `NCLOB` (unlimited); `U_ExemptTxt` on `@TNX_INV_DTL` is also `NCLOB`.
- **Stored Procedures (`SBO_SP_TRANSACTIONNOTIFICATION` / `SBO_SP_POSTTRANSACTIONNOTICE`):** Not stored in the repository; must be inspected directly in HANA Studio during `-1116` troubleshooting.

---

## 17. API and External Integrations

*Sources: `Taxilla_Inbound_Sync_Documentation.md`, `Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md`*

### 17.1 HTTP Call Sequence (No Secrets)

| Order | Target | Method | URL Pattern | Auth / Headers / Cookies |
|---|---|---|---|---|
| 1 | Taxilla OAuth2 | `POST` | `<TokenUrl>` (exact `@TNX_INVF.U_UTA` or `TaxillaTokenUrl`) | `Authorization: Basic <base64(clientId:secret)>`, `Content-Type: application/x-www-form-urlencoded`, body `grant_type=client_credentials` |
| 2 | Taxilla List | `GET` | `<BaseUrl>/accesspoint/v1/instance-identifiers?startDate=...&endDate=...&fetchSize=100&pagingState=1&status=SUCCESS` | `Authorization: Bearer <token>`, `Accept: application/json` |
| 3 | Taxilla Status | `GET` | `<BaseUrl>/accesspoint/v1/transactions/INBOUND/<instanceId>` | `Authorization: Bearer <token>` |
| 4 | Taxilla XML | `GET` | `<BaseUrl>/accesspoint/v1/artifacts/transaction-stream?transactionId=<flowTxId>` | `Authorization: Bearer <token>` |
| 5 | Service Layer Login | `POST` | `<ServiceLayerUrl>Login` | JSON body `{CompanyDB, UserName, Password}`; captures `B1SESSION` & `ROUTEID` into `CookieContainer` (HTTP/1.1) |
| 6 | Service Layer UDO | `POST` | `<ServiceLayerUrl><UdoEndpoint>` (default `TNX_INV_UDO`) | `CookieContainer` (`B1SESSION`, `ROUTEID`), JSON payload with `TNX_INV_DTLCollection` |
| 7 | Service Layer Logout | `POST` | `<ServiceLayerUrl>Logout` | `CookieContainer` (`B1SESSION`, `ROUTEID`), `Content-Length: 0` (always in `finally`) |

### 17.2 UBL XML to UDO Field Mapping (`@TNX_INV_HDR` & `@TNX_INV_DTL`)

> **IMPORTANT — Party Mapping Direction (`Taxilla_Inbound_Sync_Documentation.md`):** The existing code maps XML `cac:AccountingCustomerParty` to `U_Sup*` UDFs and XML `cac:AccountingSupplierParty` to `U_Cst*` UDFs (`Services/APINVOICE_SYNC.cs:1585-1627` / `:1563-1608`). Confirm this inversion is intended before changing it.

#### SBDH & Header Fields (`@TNX_INV_HDR`)

| Source XML Element / Source | XML Namespace | Source Value | Target UDO Field | SAP UDF Type / Size | Transformation / Scope |
|---|---|---|---|---|---|
| Config `TaxillaDocTypeCode` | N/A | `AP` or `AR` | `U_TYPE` | Alpha (`NVARCHAR(15)`) | Uppercase, fallback `AP`, clamped (Shared) |
| `DetectDocumentKind()` | N/A | `Invoice` / `CreditNote` | `U_DocType` | Alpha (`NVARCHAR(50)`) | `"CreditNote"` or `"Invoice"` (Shared) |
| `Sender/Identifier` & `@Authority` | `sbdhNs` | Sender ID & scheme | `U_SenderId`, `U_SenderSch` | Alpha (`100`, `50`) | Clamped via `HeaderFieldMaxLengths` (Shared) |
| `Receiver/Identifier` | `sbdhNs` | Receiver ID | `U_RecvId` | Alpha (`100`) | Clamped (Shared) |
| `DocumentIdentification` (`Standard`, `TypeVersion`, `InstanceIdentifier`, `CreationDateAndTime`) | `sbdhNs` | SBDH metadata | `U_StdType`, `U_TypeVers`, `U_InstId`, `U_CrtDate` | Alpha (`100`, `20`, `100`, `50`) | Clamped; `U_InstId` used for duplicate check (Shared) |
| `cbc:CustomizationID`, `cbc:ProfileID`, `cbc:ProfileExecutionID` | `cbcNs` | Peppol profile IDs | `U_CustID`, `U_ProfID`, `U_ProfExec` | Alpha (`150`, `100`, `50`) | Clamped (Shared) |
| `cbc:ID`, `cbc:UUID` | `cbcNs` | Doc number & UUID | `U_InvNo`, `U_UUID` | Alpha (`100`, `50`) | Clamped; `U_InvNo` used in `DocumentReference` (Shared) |
| `cbc:IssueDate`, `cbc:IssueTime`, `cbc:DueDate`, `cbc:TaxPointDate` | `cbcNs` | Dates & issue time | `U_InvDate`, `U_InvTime`, `U_DueDate`, `U_TaxDate` | Date (`D`), Alpha (`20`), Date (`D`), Date (`D`) | `TrySetDateField` (`yyyy-MM-dd`, omitted if invalid) / clamped string (Shared) |
| `cbc:InvoiceTypeCode` | `cbcNs` | Invoice type (e.g. `380`) | `U_InvType` | Alpha (`20`) | **Invoice-only** |
| `cbc:CreditNoteTypeCode` | `cbcNs` | CreditNote type (e.g. `381`) | `U_InvType` | Alpha (`20`) | **CreditNote-only** |
| `cbc:Note` | `cbcNs` | Document note | `U_Note` | Memo (`NCLOB`, unlimited) | Unclamped (Shared) |
| `cbc:DocumentCurrencyCode`, `cbc:TaxCurrencyCode`, `cbc:AccountingCost`, `cbc:BuyerReference` | `cbcNs` | Currency & refs | `U_CurrCode`, `U_TaxCurr`, `U_AcctCost`, `U_BuyerRef` | Alpha (`10`, `10`, `100`, `100`) | Clamped (Shared) |
| `cac:InvoicePeriod` (`StartDate`, `EndDate`, `Description`) | `cacNs` / `cbcNs` | Billing period | `U_PerStart`, `U_PerEnd`, `U_PerDesc` | Date (`D`), Date (`D`), Alpha (`100`) | `TrySetDateField` / clamped (Shared) |
| `cac:OrderReference` (`ID`, `SalesOrderID`), `Despatch/Receipt/Statement/Project/Originator/ContractDocumentReference/cbc:ID` | `cacNs` / `cbcNs` | Document references | `U_POref`, `U_SOref`, `U_DespatchRf`, `U_ReceiptRf`, `U_StateRf`, `U_ProjRf`, `U_OrigRf`, `U_ContRf` | Alpha (`100` each) | Clamped (Shared) |
| `cac:AccountingCustomerParty/cac:Party/*` | `cacNs` / `cbcNs` | Customer party details | `U_SupEndpt`, `U_SupEndSch`, `U_SupId`, `U_SupTradNm`, `U_SupStrt`, `U_SupStrt2`, `U_SupCity`, `U_SupPost`, `U_SupSub`, `U_SupCtry`, `U_SupVAT`, `U_SupTaxSch`, `U_SupName`, `U_SupCmpId`, `U_SupCntNm`, `U_SupCntPh`, `U_SupCntEm` | Alpha (`10..254`) | Extracted from `xmlCustomerPartyNode` (Shared) |
| `cac:AccountingSupplierParty/cac:Party/*` | `cacNs` / `cbcNs` | Supplier party details | `U_CstEndpt`, `U_CstEndSch`, `U_CstId`, `U_CstTradNm`, `U_CstStrt`, `U_CstStrt2`, `U_CstCity`, `U_CstPost`, `U_CstSub`, `U_CstCtry`, `U_CstVAT`, `U_CstTaxSch`, `U_CstName`, `U_CstCmpId`, `U_CstCntNm`, `U_CstCntPh`, `U_CstCntEm` | Alpha (`10..254`) | Extracted from `xmlSupplierPartyNode` (Shared) |
| `cac:PayeeParty/*` | `cacNs` / `cbcNs` | Payee ID, Name, Legal CompanyID | `U_PayeeId`, `U_PayeeName`, `U_PayeeCmpId` | Alpha (`100`, `254`, `50`) | Clamped (Shared) |
| `cac:Delivery/*` | `cacNs` / `cbcNs` | Delivery date, location, address | `U_ActDelDate`, `U_DelLocId`, `U_DelStrt`, `U_DelCity`, `U_DelCtry` | Date (`D`), Alpha (`100`, `150`, `100`, `10`) | `TrySetDateField` / clamped (Shared) |
| `cac:PaymentMeans/*`, `cac:PayeeFinancialAccount/*`, `cac:FinancialInstitutionBranch/cbc:ID` | `cacNs` / `cbcNs` | Payment means, IBAN, BIC | `U_PymtMeansId`, `U_PymtCode`, `U_PymtText`, `U_RemitId`, `U_IBAN`, `U_AccName`, `U_BICBranch` | Alpha (`20..254`) | Clamped (Shared) |
| `cac:PaymentTerms/cbc:Note` | `cacNs` / `cbcNs` | Payment terms | `U_PymtTerms` | Memo (`NCLOB`, unlimited) | Unclamped (Shared) |
| `cac:TaxExchangeRate/*`, `cac:TaxTotal/cbc:TaxAmount`, `cac:LegalMonetaryTotal/*` | `cacNs` / `cbcNs` | Exchange rate, tax & totals | `U_SrcCurr`, `U_TgtCurr`, `U_CalcRate`, `U_TaxTotal`, `U_LineExt`, `U_TaxExcl`, `U_TaxIncl`, `U_AllowTot`, `U_ChrgTot`, `U_Prepaid`, `U_Rounding`, `U_DocTotal` | Alpha (`10`), Float (`DECIMAL(21)`) | Defaults `AED`/`AED`, `calcRate=1.0` if equal & 0; `ParseInvariantDouble` (Shared) |
| `FlowTransactionId`, `docStatus`, `"SUCCESS"`, `xmlContent` | Runtime | Tx ID, status, XML | `U_TransID`, `U_STATUS`, `U_DOCSTATUS`, `U_XML` | Alpha (`100`), Memo (`NCLOB` x3) | `U_XML` clamped only if `TaxillaMaxXmlLength > 0` (Shared) |
| `cac:BuyerCustomerParty/.../cbc:ID`, `cac:AccountingSupplierParty/.../cbc:ID` | `cacNs` / `cbcNs` | Beneficiary & Principal IDs | `U_Beneficiay`, `U_Principal` | Alpha (`50`, `50`) | Clamped (Shared) |
| Config `TaxillaSetProcStatus` | N/A | `true` / `false` | `U_PROCSTS` | Alpha (`"N"`) | Sent only when `true`; omitted when `false` |

#### Child Line Fields (`TNX_INV_DTLCollection` / `@TNX_INV_DTL`)

| Source XML Element | XML Namespace | Target UDO Field | SAP UDF Type / Size | Scope |
|---|---|---|---|---|
| `cac:InvoiceLine` / `cac:CreditNoteLine` | `cacNs` | `TNX_INV_DTLCollection` | Child UDO Collection | Invoice prefers `InvoiceLine`; CreditNote prefers `CreditNoteLine` (with fallback) |
| `cbc:ID`, `cbc:Note`, `cbc:LineExtensionAmount`, `cbc:AccountingCost`, `ItemPriceExtension/TaxTotal/TaxAmount`, `InvoicePeriod` | `cbcNs` / `cacNs` | `U_LineID`, `U_LineNote`, `U_LineTotal`, `U_LineTax`, `U_LineAcct`, `U_LinePerSt`, `U_LinePerEn` | Alpha (`50`, `254`), Float (`U_LineTotal`), Decimal (`U_LineTax`), Alpha (`100`), Date (`D` x2) | Shared on line |
| `cbc:InvoicedQuantity` (`@unitCode`) | `cbcNs` | `U_Quantity`, `U_UnitCode` | Float (`DECIMAL(21)`), Alpha (`20`) | **Invoice-only** |
| `cbc:CreditedQuantity` (`@unitCode`) | `cbcNs` | `U_Quantity`, `U_UnitCode` | Float (`DECIMAL(21)`), Alpha (`20`) | **CreditNote-only** |
| `cac:Item/*`, `cac:ClassifiedTaxCategory/*`, `cac:Price/*` | `cacNs` / `cbcNs` | `U_ItemDesc`, `U_ItemName`, `U_BuyItemC`, `U_ItemCode`, `U_StdItemC`, `U_SrvAcctC`, `U_OriginCt`, `U_NatCode`, `U_ItemClass`, `U_TaxCode`, `U_TaxPct`, `U_ExemptCd`, `U_ExemptTxt`, `U_Price`, `U_BaseQty`, `U_DiscAmt`, `U_GrossPr` | Alpha (`10..254`), `U_ExemptTxt` (`NCLOB`), Float (`DECIMAL(21)`) | Shared on line |

### 17.3 Sanitized Sample Payloads & Worked Examples

#### Sample Invoice UDO JSON (Illustrative)
```json
{
  "U_TYPE": "AP",
  "U_DocType": "Invoice",
  "U_InvType": "380",
  "U_SenderId": "0235:1003079504",
  "U_SenderSch": "iso6523-actorid-upis",
  "U_RecvId": "0235:1002131702",
  "U_StdType": "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2",
  "U_TypeVers": "2.1",
  "U_InstId": "1002131702_ARINV_10001580",
  "U_InvNo": "10001580",
  "U_InvDate": "2026-11-05",
  "U_CurrCode": "AED",
  "U_LineExt": 100.0,
  "U_TaxTotal": 5.0,
  "U_DocTotal": 105.0,
  "U_TransID": "6327d096-78da-4165-b3b7-399feacbf8b9",
  "U_STATUS": "SUCCESS",
  "U_DOCSTATUS": "SUCCESS",
  "U_XML": "<StandardBusinessDocument>...</StandardBusinessDocument>",
  "TNX_INV_DTLCollection": [
    {
      "U_LineID": "1",
      "U_Quantity": 1.0,
      "U_UnitCode": "EA",
      "U_LineTotal": 100.0,
      "U_LineTax": 5.0,
      "U_ItemName": "Sample Service",
      "U_TaxCode": "S",
      "U_TaxPct": 5.0,
      "U_Price": 100.0
    }
  ]
}
```

#### Sample CreditNote UDO JSON (Illustrative)
```json
{
  "U_TYPE": "AP",
  "U_DocType": "CreditNote",
  "U_InvType": "381",
  "U_SenderId": "0235:1003079504",
  "U_SenderSch": "iso6523-actorid-upis",
  "U_RecvId": "0235:1002131702",
  "U_StdType": "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2",
  "U_TypeVers": "2.1",
  "U_InstId": "1002131702_ARCRN_17",
  "U_InvNo": "17",
  "U_InvDate": "2026-11-11",
  "U_CurrCode": "AED",
  "U_LineExt": 50.0,
  "U_TaxTotal": 2.5,
  "U_DocTotal": 52.5,
  "U_TransID": "53e3eb07-88e8-48db-becf-7341d0504802",
  "U_STATUS": "SUCCESS",
  "U_DOCSTATUS": "SUCCESS",
  "U_XML": "<StandardBusinessDocument>...</StandardBusinessDocument>",
  "TNX_INV_DTLCollection": [
    {
      "U_LineID": "1",
      "U_Quantity": 1.0,
      "U_UnitCode": "EA",
      "U_LineTotal": 50.0,
      "U_LineTax": 2.5,
      "U_ItemName": "Sample Credit Adjustment",
      "U_TaxCode": "S",
      "U_TaxPct": 5.0,
      "U_Price": 50.0
    }
  ]
}
```

#### Worked Examples (`Taxilla_Inbound_Sync_Documentation.md`)

| Field | `1002131702_ARINV_10007059` | `1002131702_ARINV_10001580` | `1002131702_ARCRN_17` (modeled) |
|---|---|---|---|
| `U_TYPE` | `"AP"` | `"AP"` | `"AP"` |
| `U_DocType` | `"Invoice"` | `"Invoice"` | `"CreditNote"` |
| `U_InvType` | `"380"` (`cbc:InvoiceTypeCode`) | `"380"` (`cbc:InvoiceTypeCode`) | `"381"` (`cbc:CreditNoteTypeCode`) |
| Line / Qty element | `cac:InvoiceLine` / `cbc:InvoicedQuantity` | `cac:InvoiceLine` / `cbc:InvoicedQuantity` | `cac:CreditNoteLine` / `cbc:CreditedQuantity` |
| `U_DocTotal` | `126.0` | `7875.0` | `105.0` |

*(Note: No real Credit Note XML sample exists in the repo for `1002131702_ARCRN_17`; the Credit Note test XML in `HangfireTemplate.Tests\Program.cs` is modeled on the two invoice samples.)*

---

## 18. Services, Classes and Methods Reference

*Sources: `Taxilla_Inbound_AP_AR_Sync_Architecture.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Debugging_Flowcharts.md`*

- `Startup` (`Startup.cs`): `Configuration(IAppBuilder)`
- `MvcApplication` (`Global.asax.cs`): `Application_End()`
- `APInvoiceSyncJob` (`Services\APInvoiceSyncJob.cs`): `SyncAllIncomingDocuments()`
- `APINVOICES` (`Services\APINVOICE.cs`): `SyncAllIncomingDocuments()`
- `DefaultTaxillaConfigProvider` (`Services\APINVOICE_SYNC.cs`): `LoadConfig()`, `ReadHanaTnxInvfRow()`, `DeriveBaseUrlFromTokenUrl()`, `ValidateAbsoluteHttpUri()`, `ResolveWithFallback()`
- `TaxillaSyncManager` (`Services\APINVOICE_SYNC.cs`): `SyncAllIncomingDocuments()`, `SyncAllIncomingDocuments(string, string)`, `GetTaxillaAuthToken()`, `CallGetApi()`, `GetDocumentStatus()`, `GetDocumentXmlStream()`, `IsDocumentDuplicate()`, `IsDocumentDuplicateInternal()`, `ParseAndSaveComprehensiveDataToUDO()`, `BuildUdoPayloadFromXml()`, `DetectDocumentKind()`, `BuildInvoicePayload()`, `BuildCreditNotePayload()`, `ParseSbdhMetadata()`, `BuildCommonDocumentPayload()`, `PostMappedUdoLiveAsync()`, `CaptureServiceLayerCookies()`, `TryParseSapError()`, `SanitizePayloadForLog()`, `TryLogoutServiceLayer()`, `CheckRetryEligibility()`, `RecordRetryFailure()`, `ClearRetryState()`, `FormatSyncSummary()`, `WriteLogToFileAsync()`, `UpdateTransactionStatusInDbAsync()` (placeholder)
- `TenXLogger` (`Services\TenXLogger.cs`): `Step()`, `Info()`, `Warn()`, `Error()`, `Fatal()`, `Write()`, `Redact()`, `GetConfiguredLogRoot()`, `GetMaxFileBytes()`, `GetRetentionDays()`
- `TenXHangfireLogProvider` & `TenXHangfireJobFilter` (`Services\TenXHangfireLogging.cs`): `Log()`, `OnPerforming()`, `OnPerformed()`, `OnStateElection()`

---

## 19. Logging and Error Handling

*Sources: `Taxilla_Debugging_Flowcharts.md`, `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md`, `Taxilla_WebConfig_Reference.md`*

### 19.1 `C:\10XLogs` Folder Layout & 8-Field Format

```text
C:\10XLogs\
├── Hangfire\       # Hangfire provider & job filter logs (HF_LOG, JOB_START, JOB_END, JOB_STATE)
├── TaxillaSync\    # TaxillaSyncManager & APINVOICES execution logs
└── Errors\         # Error-level entries & fallback logs
```

Line format:
```text
Timestamp | Level | Component | RunId | Step | DocId | TransId | Message
```
If `C:\10XLogs` is unwritable, `TenXLogger` falls back to `<BaseDirectory>\Logs\10XLogs\` and logs to Windows Event Log (`LOG_FALLBACK`). Daily files roll at `TenXLogMaxFileMB` (default `20` MB) into `_001`, `_002`, etc., and purge after `TenXLogRetentionDays` (default `30` days).

### 19.2 Complete Log Step Inventory

| Log Identifier | Class.Method | File:Line | Meaning / When Generated |
|---|---|---|---|
| `STARTUP` | `Startup.Configuration` | `Startup.cs:62-68` | Hangfire server started |
| `SHUTDOWN` | `Startup.Configuration` / `MvcApplication.Application_End` | `Startup.cs:78`, `Global.asax.cs` | App pool recycle / shutdown |
| `HF_LOG` | `TenXHangfireLogProvider.Log` | `Services\TenXHangfireLogging.cs:46-55` | Hangfire internal logs |
| `JOB_START` / `JOB_END` / `JOB_STATE` | `TenXHangfireJobFilter` | `Services\TenXHangfireLogging.cs` | Hangfire job lifecycle |
| `APINVOICES_ENTRY` / `EXIT` / `ERROR` | `APINVOICES.SyncAllIncomingDocuments` | `Services\APINVOICE.cs:37,45,49` | Wrapper entry, exit, error |
| `HANA_CONFIG_QUERY` | `DefaultTaxillaConfigProvider.ReadHanaTnxInvfRow` | `Services\APINVOICE_SYNC.cs:322,335,343` | `@TNX_INVF` query result/error |
| `RUN_LOCK_BUSY` / `RUN_LOCK_ACQUIRED` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:439,444` | Semaphore lock status |
| `CONFIG_LOAD` | `LoadConfig` / `SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:169,198,456,461` | Config sources & warnings |
| `RUN_START` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:462` | Run parameters & config summary |
| `TAXILLA_AUTH_START` / `OK` / `FAIL` | `TaxillaSyncManager.GetTaxillaAuthToken` | `Services\APINVOICE_SYNC.cs:470,2388,2416,2441,2449` | OAuth token call |
| `LIST_PAGE` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:503,511` | Page count & timing |
| `TAXILLA_HTTP_GET` | `TaxillaSyncManager.CallGetApi` | `Services\APINVOICE_SYNC.cs:784,793,801` | Taxilla GET status/errors |
| `DOC_BEGIN` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:530` | Per-document start |
| `DOC_DUPLICATE_CHECK` | `TaxillaSyncManager.IsDocumentDuplicateInternal` | `Services\APINVOICE_SYNC.cs:852,863` | Duplicate check / failsafe |
| `DOC_RETRY_CHECK` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:552` | Attempt & backoff state |
| `DOC_STATUS_FETCH` | `TaxillaSyncManager.GetDocumentStatus` | `Services\APINVOICE_SYNC.cs:744,751` | `FlowTransactionId` & status |
| `DOC_XML_FETCH` | `TaxillaSyncManager.GetDocumentXmlStream` | `Services\APINVOICE_SYNC.cs:764` | XML length & timing |
| `DOC_KIND_DETECTED` | `ParseAndSaveComprehensiveDataToUDO` | `Services\APINVOICE_SYNC.cs:939` | `Invoice` vs `CreditNote` |
| `DOC_MAP` | `ParseAndSaveComprehensiveDataToUDO` / `BuildCommonDocumentPayload` | `Services\APINVOICE_SYNC.cs:944,973,983,1536` | Mapping summary & clamps |
| `SL_LOGIN_START` / `OK` / `FAIL` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1035,1047,1057` | Service Layer login |
| `SL_DUPLICATE_RECHECK` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1071` | Pre-POST duplicate check |
| `SL_POST_START` / `OK` / `FAIL` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1087,1117,1131` | Service Layer UDO POST |
| `SL_LOGOUT` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1139` | Service Layer logout |
| `DOC_RETRY_RECORDED` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:584,616,644` | Recorded retry attempt |
| `DOC_RESULT` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:545-646` | `PROCESSED` / `SKIPPED_DUPLICATE` / `DEFERRED` / `EXHAUSTED` / `FAILED` |
| `PAGE_END` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:656` | Running page totals |
| `RUN_END` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:473,673,682` | Final run summary |
| `LEGACY_LOG_FAIL` | `TaxillaSyncManager.WriteLogToFileAsync` | `Services\APINVOICE_SYNC.cs:2357` | Legacy log write error |
| `LOG_FALLBACK` | `TenXLogger.Write` | `Services\TenXLogger.cs` | Log path fallback |

### 19.3 Useful PowerShell Log Commands

```powershell
# 1. Tail the latest TaxillaSync log live:
Get-ChildItem "C:\10XLogs\TaxillaSync\*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | Get-Content -Wait -Tail 50

# 2. Trace a single sync run by RunId:
Select-String -Path "C:\10XLogs\TaxillaSync\*.log" -Pattern "<RunId>"

# 3. Find all Service Layer POST failures (SL_POST_FAIL):
Select-String -Path "C:\10XLogs\TaxillaSync\*.log" -Pattern "SL_POST_FAIL"
```

---

## 20. Configuration Reference

*Sources: `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`*

### 20.1 Complete `appSettings` & `connectionStrings` Matrix

| Key | Source / Precedence | Default | Required? | Controls / Failure Behaviour |
|---|---|---|---|---|
| `HanaConnection` | `Web.config` `connectionStrings` | None | **Yes** | HANA ODBC connection; if wrong, `@TNX_INVF` read fails and duplicate check failsafe skips all docs |
| `DBEntities` | `Web.config` `connectionStrings` | None | **Yes** | SQL Server connection for Hangfire; if wrong, app startup crashes |
| `TaxillaTokenUrl` | `@TNX_INVF.U_UTA` -> `Web.config` | None | **Yes** (if `@TNX_INVF` empty) | OAuth2 token URL; missing/invalid throws `InvalidOperationException` |
| `TaxillaClientId` | `@TNX_INVF.U_USM` -> `Web.config` | None | **Yes** (if `@TNX_INVF` empty) | OAuth2 client ID; missing throws `InvalidOperationException` |
| `TaxillaClientSecret` | `@TNX_INVF.U_BPI` -> `Web.config` | None | **Yes** (if `@TNX_INVF` empty) | OAuth2 client secret (SECRET); missing throws `InvalidOperationException` |
| `TaxillaPostUrl` | `@TNX_INVF.U_CPL` -> `Web.config` | Empty | No | Outbound post URL slot (unused for inbound) |
| `TaxillaBaseUrl` | `Web.config` -> Derived from `TokenUrl` | Derived | No (derived) | Base URL for Taxilla GET APIs; invalid throws `InvalidOperationException` |
| `TaxillaServiceLayerUrl` | `Web.config` only | None | **Yes** | Service Layer URL (normalized with trailing `/`); missing/invalid throws |
| `TaxillaSapCompanyDb` | `Web.config` only | None | **Yes** | SAP company schema; missing throws `CONFIG_LOAD` error |
| `TaxillaSapUser` | `Web.config` only | None | **Yes** | SAP Service Layer username; missing throws `CONFIG_LOAD` error |
| `TaxillaSapPassword` | `Web.config` only | None | **Yes** | SAP Service Layer password (SECRET); missing throws `CONFIG_LOAD` error |
| `TaxillaUdoEndpoint` | `Web.config` -> default | `TNX_INV_UDO` | No | Service Layer UDO resource name |
| `TaxillaUdoChildCollection` | `Web.config` -> default | `TNX_INV_DTLCollection` | No | JSON child array property name |
| `TaxillaDocTypeCode` | `Web.config` -> default | `AP` | No | `U_TYPE` (`AR` or `AP`); invalid logs warning & falls back to `AP` |
| `TaxillaSetProcStatus` | `Web.config` -> default | `false` | No | Sends `"U_PROCSTS": "N"` when `true`; if `true` without UDF in SAP, SL rejects POST |
| `TaxillaSyncLookbackDays` | `Web.config` -> default | `30` | No | Days back from `DateTime.Today` (`<= 0` falls back to `30`) |
| `TaxillaMaxRetryAttempts` | `Web.config` -> default | `5` | No | Max attempts before `PermanentlyFailed` |
| `TaxillaRetryBaseMinutes` | `Web.config` -> default | `5` | No | Base backoff minutes |
| `TaxillaRetryMaxBackoffMinutes` | `Web.config` -> default | `60` | No | Max backoff cap in minutes |
| `TaxillaMaxXmlLength` | `Web.config` -> default | `0` | No | `0` = unlimited `NCLOB`; positive value clamps `U_XML` |
| `TenXLogRoot` | `Web.config` -> default | `C:\10XLogs` | No | Root directory for structured logs |
| `TenXLogMaxFileMB` | `Web.config` -> default | `20` | No | Max log file size before rolling |
| `TenXLogRetentionDays` | `Web.config` -> default | `30` | No | Daily retention sweep age in days |

### 20.2 Securing Secrets & Ready-to-Copy `Web.config` Block

Encrypt `appSettings` and `connectionStrings` on IIS via elevated Developer Command Prompt:
```cmd
%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -pef "appSettings" "C:\inetpub\wwwroot\YourAppFolder"
%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -pef "connectionStrings" "C:\inetpub\wwwroot\YourAppFolder"
```

```xml
<appSettings>
  <add key="owin:AppStartup" value="HangfireTemplate.Startup" />
  <add key="owin:AutomaticAppStartup" value="true" />
  <add key="TaxillaSyncLookbackDays" value="30" />
  <add key="TaxillaTokenUrl" value="" />
  <add key="TaxillaBaseUrl" value="" />
  <add key="TaxillaClientId" value="" />
  <add key="TaxillaClientSecret" value="" />
  <add key="TaxillaPostUrl" value="" />
  <add key="TaxillaServiceLayerUrl" value="https://sap-host:50000/b1s/v1/" />
  <add key="TaxillaSapCompanyDb" value="" />
  <add key="TaxillaSapUser" value="" />
  <add key="TaxillaSapPassword" value="" />
  <add key="TaxillaUdoEndpoint" value="TNX_INV_UDO" />
  <add key="TaxillaUdoChildCollection" value="TNX_INV_DTLCollection" />
  <add key="TaxillaDocTypeCode" value="AP" />
  <add key="TaxillaSetProcStatus" value="false" />
  <add key="TaxillaMaxXmlLength" value="0" />
  <add key="TaxillaMaxRetryAttempts" value="5" />
  <add key="TaxillaRetryBaseMinutes" value="5" />
  <add key="TaxillaRetryMaxBackoffMinutes" value="60" />
  <add key="TenXLogRoot" value="C:\10XLogs" />
  <add key="TenXLogMaxFileMB" value="20" />
  <add key="TenXLogRetentionDays" value="30" />
</appSettings>
```

### 20.3 Test vs. Production & `TaxillaSetProcStatus` Go-Live Checklist

| Setting | Test / UAT | Production |
|---|---|---|
| `TaxillaTokenUrl` / `@TNX_INVF.U_UTA` | UAT Taxilla token URL | Production Taxilla token URL |
| `TaxillaBaseUrl` | UAT host (or blank to derive) | Production host (or blank to derive) |
| `TaxillaClientId` / `TaxillaClientSecret` | UAT tenant credentials | Production tenant credentials |
| `TaxillaServiceLayerUrl` | Test Service Layer URL | Production Service Layer URL |
| `TaxillaSapCompanyDb` | Test company schema | Live production schema |
| `TaxillaSapUser` / `TaxillaSapPassword` | Test B1 service user | Dedicated production B1 service user |
| `HanaConnection` / `DBEntities` | Test HANA & SQL instances | Production HANA & SQL instances |

**`TaxillaSetProcStatus` Go-Live Order:**
1. Confirm `@TNX_INV_HDR` in the target SAP company DB has UDFs `U_PROCSTS`, `U_PROCDATE`, and `U_PROCMSG` registered in `CUFD`.
2. Keep `TaxillaSetProcStatus` as `false` until verified (otherwise every Service Layer `POST` fails with unknown-property / HTTP 400 `-1116`).
3. Set `TaxillaSetProcStatus` to `true` once UDFs exist so new inserts set `"U_PROCSTS": "N"`.

---

## 21. Complete Execution Flowcharts

*Sources: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md`, `Taxilla_Debugging_Flowcharts.md`, `Taxilla_Inbound_Sync_Documentation.md`*

### 21.1 Overall Integration Flow

*Source: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` (Section A)*

```mermaid
flowchart TD
    Startup["Startup.Configuration (Startup.cs:20)"] --> RegJob["RecurringJob.AddOrUpdate('sync-all-incoming-ap-documents', '*/5 * * * *')"]
    RegJob --> JobExec["APInvoiceSyncJob.SyncAllIncomingDocuments()"]
    JobExec --> SyncParam["TaxillaSyncManager.SyncAllIncomingDocuments()"]
    SyncParam --> Sem{"_syncSemaphore.Wait(0)"}
    Sem -- False --> Busy["Log RUN_LOCK_BUSY"] --> RetWarn(["Return [WARNING]"])
    Sem -- True --> CfgLoad["RUN_LOCK_ACQUIRED -> LoadConfig()"]

    CfgLoad -- Exception --> CfgFail["Log CONFIG_LOAD Error -> RUN_END"] --> SemRel["finally: _syncSemaphore.Release()"]
    CfgLoad -- OK --> RunStart["Log CONFIG_LOAD & RUN_START"] --> Auth["GetTaxillaAuthToken()"]

    Auth -- Empty --> AuthFail["Log TAXILLA_AUTH_FAIL -> RUN_END"] --> SemRel
    Auth -- Token --> FetchPage["LIST_PAGE (fetchSize=100)"]

    FetchPage --> EmptyPage{"items == null or Count == 0?"}
    EmptyPage -- Yes --> Summary["FormatSyncSummary -> Log RUN_END"] --> SemRel
    EmptyPage -- No --> DocLoop{"Next item in items?"}

    DocLoop -- No --> PageEnd["Log PAGE_END"] --> More{"items.Count < 100?"}
    More -- Yes --> Summary
    More -- No --> NextPage["pagingState++"] --> FetchPage

    DocLoop -- Yes --> DupMem1{"In processedIdentifiers?"}
    DupMem1 -- Yes --> DocLoop
    DupMem1 -- No --> DupDb1{"IsDocumentDuplicate(transactionId)"}

    DupDb1 -- True --> Skip1["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    DupDb1 -- False --> RetryChk["CheckRetryEligibility()"]

    RetryChk -- Exhausted --> ExOut["totalExhausted++, DOC_RESULT: EXHAUSTED"] --> DocLoop
    RetryChk -- InBackoff --> DefOut["totalDeferred++, DOC_RESULT: DEFERRED"] --> DocLoop
    RetryChk -- Eligible --> Status["GetDocumentStatus()"]

    Status -- "FlowTransactionId empty" --> Fail1["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    Status -- OK --> Dup2{"In processedIdentifiers or<br/>IsDocumentDuplicate(FlowTransactionId)"}

    Dup2 -- True --> Skip2["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    Dup2 -- False --> Xml["GetDocumentXmlStream()"]

    Xml -- Empty --> Fail2["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    Xml -- OK --> Map["ParseAndSaveComprehensiveDataToUDO()<br/>DOC_KIND_DETECTED & DOC_MAP"]

    Map --> SlLogin["Service Layer Login -> SL_DUPLICATE_RECHECK -> POST UDO -> Logout"]
    SlLogin -- Exception --> CatchDoc["RecordRetryFailure, totalFailed++<br/>DOC_RESULT: FAILED"] --> DocLoop
    SlLogin -- "saved == false" --> Skip3["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"] --> DocLoop
    SlLogin -- "saved == true" --> ProcOk["ClearRetryState, totalProcessed++<br/>DOC_RESULT: PROCESSED"] --> DocLoop
```

### 21.2 Taxilla Authentication and API Flow

*Source: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` (Section C)*

```mermaid
flowchart TD
    AuthStart["GetTaxillaAuthToken(config, runId)<br/>Log TAXILLA_AUTH_START"] --> PostToken["POST TokenUrl<br/>Basic Auth (ClientId:ClientSecret)<br/>grant_type=client_credentials"]
    PostToken -- "WebException / Exception" --> LogAuthFail["Log TAXILLA_AUTH_FAIL<br/>Return empty string"] --> AbortRun(["SyncAllIncomingDocuments returns [ERROR]"])
    PostToken -- "200 OK" --> ParseTok["Parse access_token<br/>Log TAXILLA_AUTH_OK"]

    ParseTok --> ListApi["CallGetApi: GET {BaseUrl}/accesspoint/v1/instance-identifiers<br/>Bearer token"]
    ListApi -- "HTTP error / empty" --> StopPages["Log TAXILLA_HTTP_GET Error<br/>Break pagination loop"]
    ListApi -- "200 OK" --> ParseList["Parse response array (LIST_PAGE)"]

    ParseList --> StatusApi["GetDocumentStatus: GET {BaseUrl}/accesspoint/v1/transactions/INBOUND/{instanceId}"]
    StatusApi -- "HTTP error / no inbound flow" --> FailStatus["FlowTransactionId empty -> RecordRetryFailure"]
    StatusApi -- "Inbound flow found" --> XmlApi["GetDocumentXmlStream:<br/>GET {BaseUrl}/accesspoint/v1/artifacts/transaction-stream?transactionId={FlowTxId}"]
    XmlApi -- "HTTP error / empty" --> FailXml["xmlData empty -> RecordRetryFailure"]
    XmlApi -- "XML returned" --> ToMapper["Pass XML to BuildUdoPayloadFromXml()"]
```

### 21.3 Document Processing & Type Decision Flows

*Source: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` (Section D & Document Type Decision Diagram)*

```mermaid
flowchart TD
    InXml["BuildUdoPayloadFromXml(xmlContent, transactionId, ...)"] --> ParseXml["XDocument.Parse(xmlContent)"]
    ParseXml --> Detect["DetectDocumentKind(xdoc)"]

    Detect -- CreditNote --> CNRoot["Locate CreditNote element &<br/>cbc:CreditNoteTypeCode"]
    CNRoot --> CNLines["Extract cac:CreditNoteLine<br/>(fallback to cac:InvoiceLine if empty)"]
    CNLines --> CNQty["Quantity selector:<br/>cbc:CreditedQuantity ?? cbc:InvoicedQuantity"]

    Detect -- Invoice --> InvRoot["Locate Invoice element &<br/>cbc:InvoiceTypeCode"]
    InvRoot --> InvLines["Extract cac:InvoiceLine<br/>(fallback to cac:CreditNoteLine if empty)"]
    InvLines --> InvQty["Quantity selector:<br/>cbc:InvoicedQuantity ?? cbc:CreditedQuantity"]

    CNQty --> Common["BuildCommonDocumentPayload()"]
    InvQty --> Common

    Common --> HeaderMap["Map SBDH, Document IDs/Dates,<br/>AccountingCustomerParty -> Sup*,<br/>AccountingSupplierParty -> Cst*,<br/>Delivery, PaymentMeans, MonetaryTotals, U_XML"]
    HeaderMap --> LineMap["Loop lines -> map U_LineID, U_Quantity,<br/>U_UnitCode, U_LineTotal, U_LineTax, Item & Price fields"]
    LineMap --> OutPayload(["Return MappedUdoPayload"])
```

```mermaid
flowchart TD
    Root["XDocument Root & SBDH Header"] --> NameChk{"Root or child element localName<br/>== CreditNote or Invoice?"}
    NameChk -- CreditNote --> OutCN["CreditNote (detectionMethod: element localName)"]
    NameChk -- Invoice --> OutInv["Invoice (detectionMethod: element localName)"]
    NameChk -- Neither --> NsChk{"Namespace == CreditNote-2<br/>or Invoice-2?"}
    NsChk -- CreditNote-2 --> OutCN
    NsChk -- Invoice-2 --> OutInv
    NsChk -- Neither --> SbdhChk{"SBDH Type/Standard contains<br/>'CreditNote' or 'Invoice'?"}
    SbdhChk -- CreditNote --> OutCN
    SbdhChk -- "Invoice / Default" --> OutInv
```

### 21.4 Duplicate Prevention, Retry/Backoff, Service Layer & Pagination Flows

*Source: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` (Sections E, F, G & Pagination Diagram)*

```mermaid
flowchart TD
    Item["Discovered transactionId (instanceIdentifier)"] --> Mem1{"processedIdentifiers.Contains(transactionId)?"}
    Mem1 -- Yes --> SkipBatch1["Skip in current batch"]
    Mem1 -- No --> AddMem1["Add transactionId to processedIdentifiers"] --> Db1{"HANA @TNX_INV_HDR<br/>U_InstId or U_TransID == transactionId?"}

    Db1 -- "Query Exception" --> FailSafe1["Failsafe returns true (matchedKey='error-failsafe')"] --> SkipDup1["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    Db1 -- Found --> SkipDup1
    Db1 -- Not Found --> FetchStatus["GetDocumentStatus -> FlowTransactionId"]

    FetchStatus --> Mem2{"processedIdentifiers.Contains(FlowTransactionId)?"}
    Mem2 -- Yes --> SkipBatch2["Skip in current batch"]
    Mem2 -- No --> AddMem2["Add FlowTransactionId to processedIdentifiers"] --> Db2{"HANA @TNX_INV_HDR<br/>U_InstId or U_TransID == FlowTransactionId?"}

    Db2 -- Found / Error --> SkipDup2["ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    Db2 -- Not Found --> BeforePost["Inside PostMappedUdoLiveAsync:<br/>SL_DUPLICATE_RECHECK(instId || transactionId)"]

    BeforePost -- Duplicate --> RetNull["Return null -> ClearRetryState, totalSkipped++<br/>DOC_RESULT: SKIPPED_DUPLICATE"]
    BeforePost -- Clear --> DoPost["Proceed with POST /TNX_INV_UDO"]
```

```mermaid
flowchart TD
    Check["CheckRetryEligibility(TaxillaRetryState.json, transactionId, utcNow, maxRetryAttempts)"] --> HasEntry{"Entry exists?"}
    HasEntry -- No --> Eligible(["NextAttemptNumber = 1 -> Process Document"])
    HasEntry -- Yes --> Perm{"PermanentlyFailed ||<br/>AttemptCount >= maxRetryAttempts?"}

    Perm -- Yes --> Exhaust["totalExhausted++<br/>DOC_RESULT: EXHAUSTED"]
    Perm -- No --> Backoff{"NextRetryUtc > utcNow?"}
    Backoff -- Yes --> Defer["totalDeferred++<br/>DOC_RESULT: DEFERRED"]
    Backoff -- No --> EligibleRetry(["NextAttemptNumber = AttemptCount + 1 -> Process Document"])

    Eligible --> Outcome{"Processing Outcome?"}
    EligibleRetry --> Outcome

    Outcome -- "Saved or Duplicate" --> Clear["ClearRetryState()"]
    Outcome -- "Failed (Missing FlowTx, Empty XML, or Exception)" --> Record["RecordRetryFailure():<br/>AttemptCount += 1"]
    Record --> ReachMax{"AttemptCount >= maxRetryAttempts?"}
    ReachMax -- Yes --> MarkPerm["PermanentlyFailed = true<br/>NextRetryUtc = DateTime.MaxValue"]
    ReachMax -- No --> CalcExp["delay = Min(maxBackoffMinutes, baseMinutes * 2^(AttemptCount-1))<br/>NextRetryUtc = utcNow + delay"]
```

```mermaid
stateDiagram-v2
    [*] --> Discovered: Listed in instance-identifiers
    Discovered --> DuplicateSkipped: Found in HashSet or @TNX_INV_HDR
    Discovered --> Processing: Eligible (no entry or NextRetryUtc <= utcNow)
    Discovered --> Deferred: AttemptCount < MaxRetries & NextRetryUtc > utcNow
    Discovered --> Exhausted: PermanentlyFailed or AttemptCount >= MaxRetries

    Processing --> PostedSuccessfully: SL_POST_OK (ClearRetryState)
    Processing --> DuplicateSkipped: SL_DUPLICATE_RECHECK hit (ClearRetryState)
    Processing --> Failed: Missing FlowTx / Empty XML / Exception

    Failed --> Deferred: AttemptCount < MaxRetries (NextRetryUtc = utcNow + backoff)
    Failed --> Exhausted: AttemptCount >= MaxRetries (PermanentlyFailed = true)

    Deferred --> Retrying: Next run when utcNow >= NextRetryUtc
    Retrying --> Processing: Execute attempt

    PostedSuccessfully --> [*]
    DuplicateSkipped --> [*]
    Exhausted --> [*]
```

```mermaid
flowchart TD
    StartPost["PostMappedUdoLiveAsync()"] --> Login["POST {ServiceLayerUrl}Login<br/>(SL_LOGIN_START)"]
    Login -- WebException --> LoginFail["Log SL_LOGIN_FAIL -> throw Exception"]
    Login -- 200 OK --> Cookies["Capture B1SESSION & ROUTEID cookies<br/>Log SL_LOGIN_OK"]

    Cookies --> Recheck["SL_DUPLICATE_RECHECK in @TNX_INV_HDR"]
    Recheck -- Duplicate --> RetNull["Return null (skip POST)"] --> Logout["finally: TryLogoutServiceLayer (SL_LOGOUT)"]
    Recheck -- Clear --> PostUdo["POST {ServiceLayerUrl}{UdoEndpoint}<br/>(SL_POST_START)"]

    PostUdo -- WebException --> ParseSap["TryParseSapError(errRespBody) -> SAPCode, SAPMessage<br/>SanitizePayloadForLog"] --> PostFail["Log SL_POST_FAIL -> throw Exception"] --> Logout
    PostUdo -- "200/201 OK" --> ParseCode["Extract DocEntry ?? Code ?? DocNum"] --> PostOk["Log SL_POST_OK<br/>UpdateTransactionStatusInDbAsync"] --> Logout
```

```mermaid
flowchart TD
    Init["pagingState = 1, fetchSize = 100, hasMorePages = true"] --> Loop{"hasMorePages == true?"}
    Loop -- No --> Done(["Exit Pagination -> FormatSyncSummary"])
    Loop -- Yes --> Call["GET /accesspoint/v1/instance-identifiers?<br/>startDate=...&endDate=...&fetchSize=100&pagingState={pagingState}&status=SUCCESS"]
    Call --> Empty{"Response empty or<br/>items == null or items.Count == 0?"}
    Empty -- Yes --> Break(["break -> Exit Pagination"])
    Empty -- No --> Process["Process each item in items -> Log PAGE_END"]
    Process --> CountChk{"items.Count < 100?"}
    CountChk -- Yes --> SetFalse["hasMorePages = false"] --> Loop
    CountChk -- No --> Inc["pagingState += 1"] --> Loop
```

---

## 22. Sequence Diagrams

*Sources: `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md`, `Taxilla_Inbound_Sync_Documentation.md`*

```mermaid
sequenceDiagram
    autonumber
    participant HF as Hangfire Server
    participant Job as APInvoiceSyncJob
    participant Wrap as APINVOICES
    participant Sync as TaxillaSyncManager
    participant Cfg as DefaultTaxillaConfigProvider
    participant HANA as SAP HANA
    participant TaxAuth as Taxilla OAuth API
    participant TaxDoc as Taxilla Document API
    participant Map as XML Mapper
    participant SL as SAP B1 Service Layer
    participant UDO as TNX_INV_UDO

    HF->>Job: Trigger recurring job (*/5 * * * *)
    Job->>Sync: SyncAllIncomingDocuments()
    Note over Wrap,Sync: Manual callers may invoke APINVOICES.SyncAllIncomingDocuments()
    Sync->>Cfg: LoadConfig()
    Cfg->>HANA: SELECT U_UTA,U_CPL,U_USM,U_BPI,U_ACMQRC FROM @TNX_INVF
    HANA-->>Cfg: Config row (or fallback to Web.config)
    Cfg-->>Sync: TaxillaConfig

    Sync->>TaxAuth: POST TokenUrl (client_credentials)
    TaxAuth-->>Sync: access_token

    loop Paginated list (fetchSize=100)
        Sync->>TaxDoc: GET /accesspoint/v1/instance-identifiers
        TaxDoc-->>Sync: JSON instanceIdentifiers
        Sync->>HANA: SELECT U_InstId, U_TransID FROM @TNX_INV_HDR
        HANA-->>Sync: Duplicate check result
        Sync->>TaxDoc: GET /accesspoint/v1/transactions/INBOUND/{instanceId}
        TaxDoc-->>Sync: FlowTransactionId + Status
        Sync->>TaxDoc: GET /accesspoint/v1/artifacts/transaction-stream
        TaxDoc-->>Sync: UBL XML stream
        Sync->>Map: BuildUdoPayloadFromXml()
        Map-->>Sync: MappedUdoPayload
        Sync->>SL: POST /Login
        SL-->>Sync: B1SESSION + ROUTEID
        Sync->>HANA: SL_DUPLICATE_RECHECK (@TNX_INV_HDR)
        Sync->>SL: POST /TNX_INV_UDO
        SL->>UDO: Insert @TNX_INV_HDR + @TNX_INV_DTL
        UDO-->>SL: DocEntry / Code (or SAP Error)
        SL-->>Sync: HTTP 201 or 400/500
        Sync->>SL: POST /Logout
    end
```

---

## 23. Database ER Diagrams

*Not documented in the source Markdown files.* No `erDiagram` exists in any of the 9 source `.md` files (only table-level references to `@TNX_INVF`, `@TNX_INV_HDR`, and `@TNX_INV_DTL` under UDO `TNX_INV_UDO`).

---

## 24. Troubleshooting Guide

*Sources: `Taxilla_Debugging_Flowcharts.md`, `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md`*

### 24.1 Diagnostic Flowchart — "Document not in `@TNX_INV_HDR`"

*Source: `Taxilla_Debugging_Flowcharts.md`*

```mermaid
flowchart TD
    Start["Document not in @TNX_INV_HDR"] --> CheckRun{"Is RUN_START in<br/>C:\\10XLogs\\TaxillaSync?"}
    CheckRun -- No --> CheckHangfire{"Check Hangfire\\ and Errors\\<br/>for JOB_START / STARTUP /<br/>RUN_LOCK_BUSY"}
    CheckHangfire -- "RUN_LOCK_BUSY" --> FixLock["Cause: Previous run still holds lock.<br/>Next: Wait or inspect stuck job.<br/>Fix: APINVOICE_SYNC.cs:439"]
    CheckHangfire -- "No JOB_START" --> FixSchedule["Cause: App pool stopped or Hangfire<br/>cron */5 * * * * not running.<br/>Next: Check IIS / Startup.cs.<br/>Fix: Startup.cs / Global.asax.cs"]
    CheckHangfire -- "CONFIG_LOAD fail" --> FixConfig["Cause: Missing Web.config or<br/>@TNX_INVF row.<br/>Next: Check CONFIG_LOAD & HANA_CONFIG_QUERY.<br/>Fix: APINVOICE_SYNC.cs:169,198,322"]

    CheckRun -- Yes --> CheckAuth{"TAXILLA_AUTH_FAIL<br/>logged?"}
    CheckAuth -- Yes --> FixAuth["Cause: Invalid Taxilla BaseUrl,<br/>ClientId, ClientSecret, or network.<br/>Next: Inspect TAXILLA_AUTH_FAIL message.<br/>Fix: Web.config / @TNX_INVF / APINVOICE_SYNC.cs:2388-2449"]
    CheckAuth -- No --> CheckList{"LIST_PAGE count == 0?"}

    CheckList -- Yes --> FixList["Cause: Taxilla returned 0 items<br/>(wrong date/status/direction or empty).<br/>Next: Check LIST_PAGE query & count.<br/>Fix: APINVOICE_SYNC.cs:503,511"]
    CheckList -- No --> CheckDocBegin{"DOC_BEGIN logged for<br/>this transactionId?"}

    CheckDocBegin -- No --> FixPagination["Cause: Document not in fetched pages<br/>or run aborted early.<br/>Next: Check LIST_PAGE / PAGE_END / RUN_END.<br/>Fix: APINVOICE_SYNC.cs:503-530,656"]
    CheckDocBegin -- Yes --> CheckDup{"DOC_DUPLICATE_CHECK<br/>skipped?"}

    CheckDup -- Yes --> FixDup["Cause: U_TransId already exists in<br/>@TNX_INV_HDR.<br/>Next: Query @TNX_INV_HDR by U_TransId.<br/>Fix: APINVOICE_SYNC.cs:852,863"]
    CheckDup -- No --> CheckRetry{"DOC_RETRY_CHECK<br/>skipped (backoff)?"}

    CheckRetry -- Yes --> FixRetry["Cause: Previous failure still in<br/>exponential backoff cooldown.<br/>Next: Check DOC_RETRY_CHECK & retry state.<br/>Fix: APINVOICE_SYNC.cs:552,584"]
    CheckRetry -- No --> CheckStatus{"DOC_STATUS_FETCH<br/>failed or skipped?"}

    CheckStatus -- Yes --> FixStatus["Cause: Taxilla status endpoint error<br/>or non-target status.<br/>Next: Check TAXILLA_HTTP_GET & DOC_STATUS_FETCH.<br/>Fix: APINVOICE_SYNC.cs:744,751,784-801"]
    CheckStatus -- No --> CheckXml{"DOC_XML_FETCH<br/>failed?"}

    CheckXml -- Yes --> FixXml["Cause: Taxilla XML download failed<br/>or empty stream.<br/>Next: Check TAXILLA_HTTP_GET & DOC_XML_FETCH.<br/>Fix: APINVOICE_SYNC.cs:764,784-801"]
    CheckXml -- No --> CheckKind{"DOC_KIND_DETECTED /<br/>DOC_MAP failed?"}

    CheckKind -- Yes --> FixMap["Cause: Unsupported UBL root/namespace<br/>or XML parse/mapping exception.<br/>Next: Check DOC_KIND_DETECTED & DOC_MAP.<br/>Fix: APINVOICE_SYNC.cs:939-983,1536"]
    CheckKind -- No --> CheckSlLogin{"SL_LOGIN_FAIL<br/>logged?"}

    CheckSlLogin -- Yes --> FixSlLogin["Cause: Bad Service Layer URL, CompanyDB,<br/>UserName, Password, or SL down.<br/>Next: Check SL_LOGIN_FAIL & Web.config.<br/>Fix: APINVOICE_SYNC.cs:1035-1057"]
    CheckSlLogin -- No --> CheckSlPost{"SL_POST_FAIL<br/>logged?"}

    CheckSlPost -- "HTTP 400 / -1116" --> Fix1116["Cause: UNCONFIRMED (SAP UDO validation,<br/>UDF length, or SP_TransactionNotification).<br/>Next: Read ResponseBody & SanitizedPayload.<br/>Fix: Section 24.3 below / APINVOICE_SYNC.cs:1117"]
    CheckSlPost -- "HTTP 401" --> Fix401["Cause: SL session expired or rejected.<br/>Next: Check B1SESSION / ROUTEID cookies.<br/>Fix: APINVOICE_SYNC.cs:1035-1117"]
    CheckSlPost -- "HTTP 500 / Timeout" --> Fix500["Cause: Service Layer or HANA crash/timeout.<br/>Next: Check SL logs & SL_POST_FAIL body.<br/>Fix: SAP SL / HANA / APINVOICE_SYNC.cs:1117"]
    CheckSlPost -- No --> CheckOk{"SL_POST_OK<br/>logged?"}

    CheckOk -- Yes --> FixOk["Cause: Posted to SL; check DocEntry<br/>and HANA schema/company DB.<br/>Next: Query @TNX_INV_HDR by DocEntry.<br/>Fix: APINVOICE_SYNC.cs:1131"]
    CheckOk -- No --> FixOther["Cause: Unexpected exit before SL_POST_START.<br/>Next: Check DOC_RESULT & RUN_END / Errors\\.<br/>Fix: APINVOICE_SYNC.cs:545-682"]
```

### 24.2 Troubleshooting Matrix

| Symptom | Log Step to Grep | Possible Root Cause | How to Confirm | Recommended Fix |
|---|---|---|---|---|
| Sync never runs / stops firing | `JOB_START`, `STARTUP`, `SHUTDOWN` | IIS app pool stopped or Hangfire server down | Check `C:\10XLogs\Hangfire\` every 5 min | Start IIS app pool; verify `Startup.cs` recurring job |
| Overlapping / skipped run | `RUN_LOCK_BUSY` | Previous run still holds `_syncSemaphore` | Grep `RUN_LOCK_BUSY` & prior `RUN_LOCK_ACQUIRED` | Wait for active run to emit `RUN_END` |
| Configuration failure | `CONFIG_LOAD`, `HANA_CONFIG_QUERY` | Missing `Web.config` key or `@TNX_INVF` unreachable | Grep `CONFIG_LOAD` & `HANA_CONFIG_QUERY` | Fix `HanaConnection`, `@TNX_INVF`, or `appSettings` |
| Authentication failure | `TAXILLA_AUTH_FAIL` | Bad `TokenUrl`, `ClientId`, `ClientSecret`, or TLS | Inspect HTTP status & body in `TAXILLA_AUTH_FAIL` | Update `@TNX_INVF` or `Web.config` Taxilla credentials |
| Zero docs fetched | `LIST_PAGE` | No new docs or date/status filter mismatch | Check `itemCount=0` in `LIST_PAGE` | Verify Taxilla portal inbound status/window |
| API 4xx / 5xx | `TAXILLA_HTTP_GET` | Expired token, invalid `BaseUrl`, or API error | Grep `TAXILLA_HTTP_GET` for URL & HTTP status | Verify `BaseUrl` and Taxilla endpoint |
| Empty XML | `DOC_XML_FETCH` | Empty stream for `FlowTransactionId` | Check `xmlLength=0` in `DOC_XML_FETCH` | Verify artifact in Taxilla portal |
| XML parsing / mapping error | `DOC_KIND_DETECTED`, `DOC_MAP` | Malformed XML or unexpected root/namespace | Inspect `DOC_MAP` & `detectedBy=` | Validate XML against UBL 2.1 Invoice/CreditNote |
| Duplicate document | `DOC_DUPLICATE_CHECK`, `SL_DUPLICATE_RECHECK` | `U_InstId` / `U_TransID` already in `@TNX_INV_HDR` | Query `@TNX_INV_HDR` by `U_InstId` / `U_TransID` | Expected behavior unless `error-failsafe` |
| Deferred / Exhausted retry | `DOC_RETRY_CHECK`, `DOC_RETRY_RECORDED` | In backoff window or reached max retries (`5`) | Inspect `App_Data\TaxillaRetryState.json` | Fix root cause; wait or clear entry |
| Service Layer login failure | `SL_LOGIN_FAIL` | Wrong SL URL, `CompanyDB`, credentials, or SL down | Check `HTTP=` and `response=` in `SL_LOGIN_FAIL` | Correct SL `appSettings` / check SL service |
| HTTP 400 / SAP `-1116` | `SL_POST_FAIL` | **UNCONFIRMED** from repo (UDO/UDF/SP validation) | Read `ResponseBody` & `SanitizedPayload` | Follow Section 24.3 checklist |
| Logout failure | `SL_LOGOUT` | `POST /Logout` failed after UDO attempt | Grep `SL_LOGOUT` (`status=failed`) | Non-fatal; check SL session timeout |
| `Processed: 0, Skipped: 0` on failures | `DOC_RESULT`, `RUN_END` | All attempted docs failed before completion | Compare `Failed`/`Deferred`/`PermanentlyFailed` | Inspect `SL_POST_FAIL` / `DOC_MAP` for `RunId` |

### 24.3 HTTP 400 / SAP Error `-1116` Read-Only Investigation Checklist

*Source: `Taxilla_Debugging_Flowcharts.md`*

> **Status: UNCONFIRMED** — No `2026-11-11` runtime logs exist in the repository (`Logs\` only has `SyncLog_20260825.txt`, `SyncLog_20261005.txt`, `SyncLog_20261106.txt`), and live SAP HANA metadata / stored procedures cannot be determined from the repo.

1. Read `SL_POST_FAIL` `ResponseBody` and `SanitizedPayload` from `C:\10XLogs\TaxillaSync\` for failing `DocId` / `TransId` (`1002131702_ARINV_10007059`, `1002131702_ARCRN_17`, `1002131702_ARINV_10001580`).
2. Inspect UDO registration (`OUDO` and `UDO1`) in HANA for `TNX_INV_UDO`, `@TNX_INV_HDR`, and `@TNX_INV_DTL`.
3. Inspect UDF definitions (`CUFD` and `UFD1`) in HANA for `TableID IN ('@TNX_INV_HDR', '@TNX_INV_DTL')`.
4. Inspect `SBO_SP_TRANSACTIONNOTIFICATION` and `SBO_SP_POSTTRANSACTIONNOTICE` in HANA for `@error = -1116`.
5. Verify Service Layer user Full Authorization on UDO `TNX_INV_UDO` and `@TNX_INV_*` tables.
6. Bisect with Postman against a non-production/test DB if still unclear.

---

## 25. Developer Maintenance Guide

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_WebConfig_Reference.md`, `Taxilla_Inbound_Sync_Documentation.md`*

- **Operational Runbook:** Monitor `C:\10XLogs\Errors\` daily, alert on `TAXILLA_AUTH_FAIL`, `SL_LOGIN_FAIL`, `SL_POST_FAIL`, and `outcome=EXHAUSTED`, and review `App_Data\TaxillaRetryState.json` when `Permanently Failed > 0`.
- **Summary Counter Definitions (`FormatSyncSummary`):**
  - `Processed` (`totalProcessed`): `ParseAndSaveComprehensiveDataToUDO` returned `true` after `SL_POST_OK`.
  - `Skipped (Duplicates)` (`totalSkipped`): Matched `@TNX_INV_HDR` in `IsDocumentDuplicateInternal` or `SL_DUPLICATE_RECHECK`.
  - `Deferred (Backoff)` (`totalDeferred`): Skipped because `NextRetryUtc > UtcNow`.
  - `Failed` (`totalFailed`): Threw an exception or had missing `FlowTransactionId` / empty XML in the current run.
  - `Permanently Failed` (`totalExhausted`): Skipped because `PermanentlyFailed == true` or `AttemptCount >= maxRetryAttempts`.
- **Adding Environment Transforms:** `Web.Debug.config` and `Web.Release.config` currently have no Taxilla transforms.
- **Rotating & Encrypting Secrets:** Encrypt `appSettings` and `connectionStrings` via `aspnet_regiis -pef`.

---

## 26. Known Limitations, Risks & Source Discrepancies

*Sources: All 9 Markdown files*

1. **Unconfirmed SAP `-1116` Root Cause:** Live `ResponseBody` and HANA metadata (`OUDO`, `CUFD`, `SBO_SP_TRANSACTIONNOTIFICATION`) are not in the repo (`Taxilla_Debugging_Flowcharts.md`).
2. **Placeholder Method (`UpdateTransactionStatusInDbAsync`):** Currently a no-op (`await Task.CompletedTask;`) at `Services\APINVOICE_SYNC.cs:2364-2368` (`Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` / `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md`).
3. **Plaintext Secrets in `Web.config`:** `HanaConnection` (`Web.config:43` / `:22` in earlier ref) and `DBEntities` (`Web.config:50` / `:29` in earlier ref) contain plaintext credentials; values are omitted and rotation is recommended.
4. **Party Mapping Inversion:** `AccountingCustomerParty` maps to `U_Sup*` and `AccountingSupplierParty` maps to `U_Cst*` (`Taxilla_Inbound_Sync_Documentation.md`).
5. **Modeled Credit Note Test Data:** No real Credit Note XML sample exists in the repo for `1002131702_ARCRN_17` (`Taxilla_Inbound_Sync_Documentation.md`).
6. **Legacy `@TNX_INV_HDR` & `UFD1` Swapped Labels:** 120 legacy rows have blank `U_TYPE` / no `U_PROCSTS`; SAP `UFD1` descriptions for `AR` and `AP` are swapped (`Taxilla_Inbound_Sync_Documentation.md`).
7. **Lookback Window Discrepancy:** `TaxillaSyncManager.SyncAllIncomingDocuments()` uses `TaxillaSyncLookbackDays` (default `30` days), whereas `APINVOICES.SyncAllIncomingDocuments()` (`Services\APINVOICE.cs:33`) uses a hardcoded `7`-day lookback.
8. **Minor Line-Number Discrepancies Across Source Docs:** `Taxilla_Inbound_Sync_Documentation.md` (earlier snapshot) cites slightly different line numbers in `APINVOICE_SYNC.cs` (e.g. `496`, `1296-1356`, `1563-1608`) than `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md` (`494-512`, `1340-1909`, `1585-1627`); both are preserved here for traceability.

---

## 27. Source Code Reference

*Sources: `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md`, `Taxilla_Debugging_Flowcharts.md`*

| Step | Execution Description | Class.Method | File:Line | Log Identifier |
|---|---|---|---|---|
| 1 | Hangfire setup & `*/5 * * * *` job registration | `Startup.Configuration` | `Startup.cs:20-81` | `STARTUP`, `SHUTDOWN` |
| 2 | Hangfire job wrapper (`Attempts=0`, `1800s` lock) | `APInvoiceSyncJob.SyncAllIncomingDocuments` | `Services\APInvoiceSyncJob.cs:29-58` | `JOB_START`, `JOB_END`, `JOB_STATE` |
| 3 | Manual 7-day wrapper | `APINVOICES.SyncAllIncomingDocuments` | `Services\APINVOICE.cs:29-54` | `APINVOICES_ENTRY`, `EXIT`, `ERROR` |
| 4 | Semaphore lock & run orchestration | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:418-690` | `RUN_LOCK_BUSY`, `RUN_LOCK_ACQUIRED`, `RUN_START`, `LIST_PAGE`, `PAGE_END`, `RUN_END` |
| 5 | `@TNX_INVF` & `Web.config` config loading | `DefaultTaxillaConfigProvider.LoadConfig` / `ReadHanaTnxInvfRow` | `Services\APINVOICE_SYNC.cs:63-346` | `HANA_CONFIG_QUERY`, `CONFIG_LOAD` |
| 6 | Taxilla OAuth & GET calls | `GetTaxillaAuthToken`, `GetDocumentStatus`, `GetDocumentXmlStream`, `CallGetApi` | `Services\APINVOICE_SYNC.cs:707-806, 2379-2454` | `TAXILLA_AUTH_*`, `DOC_STATUS_FETCH`, `DOC_XML_FETCH`, `TAXILLA_HTTP_GET` |
| 7 | Duplicate detection | `IsDocumentDuplicateInternal` | `Services\APINVOICE_SYNC.cs:814-869` | `DOC_DUPLICATE_CHECK` |
| 8 | XML detection & UDO mapping | `ParseAndSaveComprehensiveDataToUDO`, `DetectDocumentKind`, `BuildCommonDocumentPayload` | `Services\APINVOICE_SYNC.cs:907-987, 1340-1909` | `DOC_KIND_DETECTED`, `DOC_MAP` |
| 9 | Service Layer Login / POST / Logout | `PostMappedUdoLiveAsync`, `TryLogoutServiceLayer` | `Services\APINVOICE_SYNC.cs:989-1141, 2086-2103` | `SL_LOGIN_*`, `SL_DUPLICATE_RECHECK`, `SL_POST_*`, `SL_LOGOUT` |
| 10 | Bounded retry & backoff persistence | `CheckRetryEligibility`, `RecordRetryFailure`, `ClearRetryState` | `Services\APINVOICE_SYNC.cs:2127-2269` | `DOC_RETRY_CHECK`, `DOC_RETRY_RECORDED` |

---

## 28. Documentation Coverage and Source File Index

### 28.1 Diagram Index

| # | Diagram Title / Type | Section | Source Markdown File |
|---|---|---|---|
| 1 | System Architecture Diagram (`flowchart TD`) | Section 4 | `Taxilla_Inbound_AP_AR_Sync_Architecture.md` |
| 2 | Configuration Precedence (`flowchart TD`) | Section 7 | `Taxilla_WebConfig_Reference.md` |
| 3 | Overall Integration Flow (`flowchart TD`) | Section 21.1 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 4 | Taxilla Authentication & API Flow (`flowchart TD`) | Section 21.2 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 5 | Document Processing Flow (`flowchart TD`) | Section 21.3 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 6 | Document Type Decision Diagram (`flowchart TD`) | Section 21.3 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 7 | Duplicate Prevention Flow (`flowchart TD`) | Section 21.4 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 8 | Retry and Backoff Flow (`flowchart TD`) | Section 21.4 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 9 | Retry State Diagram (`stateDiagram-v2`) | Section 21.4 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 10 | SAP Service Layer Posting Flow (`flowchart TD`) | Section 21.4 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 11 | Pagination Diagram (`flowchart TD`) | Section 21.4 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 12 | End-to-End Sequence Diagram (`sequenceDiagram`) | Section 22 | `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` |
| 13 | Debugging Flowchart — "Document not in `@TNX_INV_HDR`" (`flowchart TD`) | Section 24.1 | `Taxilla_Debugging_Flowcharts.md` |

*(Note: Simpler/overview duplicates in `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md` and `Taxilla_Inbound_Sync_Documentation.md` were merged into the fuller diagrams above without losing any decision branches.)*

### 28.2 Source Coverage Table

| Source Markdown File | Content Included | Final Document Section(s) | Status |
|---|---|---|---|
| `README.md` | Documentation index & scope | Sections 1, 28 | Included |
| `Taxilla_Inbound_AP_AR_Sync_Technical_Documentation.md` | Overview, execution table, config, DB, operational runbook | Sections 1–6, 8–12, 14–16, 18, 20, 25–27 | Included |
| `Taxilla_Inbound_AP_AR_Sync_Architecture.md` | Component table & system architecture diagram | Sections 2–4, 15, 18 | Included |
| `Taxilla_Inbound_AP_AR_Sync_Flowcharts.md` | Flowcharts A–H, Sequence, State, DocType, Pagination diagrams | Sections 13, 14, 21, 22 | Included |
| `Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md` | Detection rules, SBDH/Header & Child tables, Invoice & CreditNote JSON payloads | Sections 16, 17 | Included |
| `Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md` | Logging reference, 19-row troubleshooting matrix, HANA SQL | Sections 16, 19, 24 | Included |
| `Taxilla_Inbound_Sync_Documentation.md` | HTTP sequence, `Sup*`/`Cst*` inversion note, worked examples, legacy & `UFD1` notes | Sections 16, 17, 26 | Included |
| `Taxilla_WebConfig_Reference.md` | `appSettings`/`connectionStrings` reference, precedence diagram, `aspnet_regiis`, Test vs Prod, `TaxillaSetProcStatus` checklist | Sections 7, 9, 20 | Included |
| `Taxilla_Debugging_Flowcharts.md` | Debugging flowchart, 12-row troubleshooting table, `-1116` checklist, `C:\10XLogs` layout, step inventory, PowerShell commands | Sections 5, 6, 19, 24, 27 | Included |
