# Taxilla Inbound AP/AR Document Sync — Architecture Overview

## 1. System Purpose & Context

The **Taxilla Inbound AP/AR Document Sync** integrates the **Taxilla Peppol Access Point** with **SAP Business One** via **SAP Business One Service Layer** and **SAP HANA**. It periodically polls Taxilla for inbound UBL 2.1 electronic Invoices and Credit Notes, prevents duplicate ingestion, tracks bounded retries with exponential backoff, maps UBL XML into SAP User-Defined Object (`TNX_INV_UDO`) JSON payloads, and posts records into `@TNX_INV_HDR` and `@TNX_INV_DTL`.

---

## 2. Component Interaction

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

---

## 3. Architecture Diagram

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
