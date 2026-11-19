# Taxilla Inbound AP/AR Document Sync — Complete Technical Documentation

## 1. Document Overview

- **Purpose:** Automatically synchronize inbound Peppol UBL 2.1 electronic Invoices and Credit Notes from the Taxilla Access Point into SAP Business One as `TNX_INV_UDO` User-Defined Object records.
- **Business Functionality:** Polls Taxilla for `SUCCESS` inbound transactions within a configurable lookback window, prevents duplicate ingestion across in-memory and HANA checks, enforces bounded exponential-backoff retries, maps UBL XML header and line nodes to SAP UDFs, and posts records via SAP Business One Service Layer.
- **Supported Document Types:** UBL 2.1 `Invoice` (`U_DocType = "Invoice"`) and `CreditNote` (`U_DocType = "CreditNote"`), tagged with `U_TYPE = "AP"` or `"AR"` (`TaxillaDocTypeCode`).
- **Primary Entry Point:** Hangfire recurring job `sync-all-incoming-ap-documents` (`Startup.cs:41-47`) running every 5 minutes (`*/5 * * * *`) -> `APInvoiceSyncJob.SyncAllIncomingDocuments()` (`Services\APInvoiceSyncJob.cs:31`) -> `TaxillaSyncManager.SyncAllIncomingDocuments()` (`Services\APINVOICE_SYNC.cs:418`).
- **Secondary / Wrapper Entry Point:** `APINVOICES.SyncAllIncomingDocuments()` (`Services\APINVOICE.cs:29-54`), which computes a 7-day window (`Today - 7` to `Today`) and delegates to `TaxillaSyncManager.SyncAllIncomingDocuments(startDate, endDate)`.
- **External Systems:** Taxilla Peppol Access Point (OAuth 2.0 + REST APIs) and SAP Business One Service Layer (`/Login`, `/TNX_INV_UDO`, `/Logout`).
- **Database Systems:** SQL Server (`DBEntities` for Hangfire job storage) and SAP HANA (`HanaConnection` for `@TNX_INVF`, `@TNX_INV_HDR`, and `@TNX_INV_DTL`).
- **SAP Business One Integration Method:** HTTP/HTTPS REST calls to SAP Business One Service Layer using `B1SESSION` and `ROUTEID` cookies.

---

## 2. Architecture Overview

1. **Hangfire & .NET Host (`Startup.cs`, `APInvoiceSyncJob.cs`):** Schedules and executes the recurring sync every 5 minutes with `[DisableConcurrentExecution(1800)]` and `[AutomaticRetry(Attempts = 0)]` (Hangfire itself does not re-queue failed job runs; `TaxillaSyncManager` manages per-document bounded retries).
2. **Configuration Layer (`DefaultTaxillaConfigProvider`):** Queries SAP HANA table `@TNX_INVF` first for Taxilla OAuth/API settings (`U_UTA`, `U_CPL`, `U_USM`, `U_BPI`, `U_ACMQRC`), falls back to `Web.config` `appSettings`, and reads Service Layer settings from `Web.config`.
3. **Taxilla REST API:** Authenticates via OAuth `client_credentials`, paginates `/accesspoint/v1/instance-identifiers`, resolves `FlowTransactionId` via `/accesspoint/v1/transactions/INBOUND/{instanceId}`, and downloads raw UBL XML via `/accesspoint/v1/artifacts/transaction-stream`.
4. **SAP HANA & Service Layer (`TNX_INV_UDO`):** `@TNX_INV_HDR` is queried via ODBC (`HanaConnection`) for `U_InstId` / `U_TransID` duplicates. Eligible documents are posted via Service Layer `POST /TNX_INV_UDO` into `@TNX_INV_HDR` (header) and `@TNX_INV_DTL` (`TNX_INV_DTLCollection`).

```mermaid
flowchart TD
    Startup["Startup.cs (*/5 * * * *)"] --> Job["APInvoiceSyncJob"]
    Job --> Sync["TaxillaSyncManager"]
    Sync --> Cfg["DefaultTaxillaConfigProvider"]
    Cfg --> HANA[("SAP HANA<br/>@TNX_INVF / @TNX_INV_HDR / @TNX_INV_DTL")]
    Sync --> Tax["Taxilla API (OAuth + Instance List + Status + XML)"]
    Sync --> Retry[("App_Data\\TaxillaRetryState.json")]
    Sync --> SL["SAP B1 Service Layer (/Login, /TNX_INV_UDO, /Logout)"]
    SL --> HANA
```

> Detailed component and sequence diagrams are maintained in [Taxilla_Inbound_AP_AR_Sync_Architecture.md](Taxilla_Inbound_AP_AR_Sync_Architecture.md) and [Taxilla_Inbound_AP_AR_Sync_Flowcharts.md](Taxilla_Inbound_AP_AR_Sync_Flowcharts.md).

---

## 3. Complete End-to-End Execution Flow

| Step | Execution Description | Class | Method | File | Line Number | Log Identifier | Failure Possibility |
|---|---|---|---|---|---|---|---|
| 1 | Configure Hangfire logging, SQL storage, server, and `*/5 * * * *` job | `Startup` | `Configuration` | `Startup.cs` | `20-81` | `STARTUP` | Missing `DBEntities` or SQL Server down |
| 2 | Trigger scheduled job with concurrency lock (`1800s`) and `Attempts = 0` | `APInvoiceSyncJob` | `SyncAllIncomingDocuments` | `Services\APInvoiceSyncJob.cs` | `29-58` | `JOB_START`, `JOB_END`, `JOB_STATE` | Unhandled exception logged to `App_Data\APInvoiceSyncLogs.txt` |
| 3 | Compute `startDate`/`endDate` from `TaxillaSyncLookbackDays` (default 30) | `TaxillaSyncManager` | `SyncAllIncomingDocuments()` | `Services\APINVOICE_SYNC.cs` | `418-429` | — | Invalid setting falls back to `30` days |
| 4 | Try acquiring `_syncSemaphore.Wait(0)` | `TaxillaSyncManager` | `SyncAllIncomingDocuments(string, string)` | `Services\APINVOICE_SYNC.cs` | `436-444` | `RUN_LOCK_BUSY`, `RUN_LOCK_ACQUIRED` | Overlapping run skipped with `[WARNING]` |
| 5 | Load `@TNX_INVF` row and `Web.config` settings; validate URIs | `DefaultTaxillaConfigProvider` | `LoadConfig` / `ReadHanaTnxInvfRow` | `Services\APINVOICE_SYNC.cs` | `63-245, 301-346, 452-464` | `HANA_CONFIG_QUERY`, `CONFIG_LOAD`, `RUN_START` | Missing required keys or invalid URI throws `InvalidOperationException` |
| 6 | Acquire Taxilla OAuth bearer token | `TaxillaSyncManager` | `GetTaxillaAuthToken` | `Services\APINVOICE_SYNC.cs` | `466-475, 2379-2454` | `TAXILLA_AUTH_START`, `TAXILLA_AUTH_OK`, `TAXILLA_AUTH_FAIL` | HTTP/TLS/credential error aborts run with `[ERROR]` |
| 7 | Paginate `instance-identifiers` (`fetchSize=100`, `status=SUCCESS`) | `TaxillaSyncManager` | `SyncAllIncomingDocuments` / `CallGetApi` | `Services\APINVOICE_SYNC.cs` | `494-512, 769-806` | `LIST_PAGE`, `TAXILLA_HTTP_GET` | Empty response or HTTP error breaks loop |
| 8 | Check in-memory `HashSet` and HANA `@TNX_INV_HDR` for `transactionId` | `TaxillaSyncManager` | `IsDocumentDuplicateInternal` | `Services\APINVOICE_SYNC.cs` | `523-548, 814-869` | `DOC_BEGIN`, `DOC_DUPLICATE_CHECK`, `DOC_RESULT` | DB error failsafe returns `true` (`error-failsafe`) |
| 9 | Check retry eligibility & backoff cooldown in `TaxillaRetryState.json` | `TaxillaSyncManager` | `CheckRetryEligibility` | `Services\APINVOICE_SYNC.cs` | `551-573, 2134-2165` | `DOC_RETRY_CHECK`, `DOC_RESULT` | Document skipped as `DEFERRED` or `EXHAUSTED` |
| 10 | Fetch inbound `FlowTransactionId` and `Status` | `TaxillaSyncManager` | `GetDocumentStatus` | `Services\APINVOICE_SYNC.cs` | `576-589, 707-756` | `DOC_STATUS_FETCH`, `DOC_RETRY_RECORDED` | Missing `FlowTransactionId` records retry failure |
| 11 | Check `processedIdentifiers` and HANA `@TNX_INV_HDR` for `FlowTransactionId` | `TaxillaSyncManager` | `IsDocumentDuplicateInternal` | `Services\APINVOICE_SYNC.cs` | `591-606` | `DOC_DUPLICATE_CHECK`, `DOC_RESULT` | Skipped as `SKIPPED_DUPLICATE` |
| 12 | Download UBL XML stream for `FlowTransactionId` | `TaxillaSyncManager` | `GetDocumentXmlStream` | `Services\APINVOICE_SYNC.cs` | `609-621, 758-767` | `DOC_XML_FETCH`, `DOC_RETRY_RECORDED` | Empty XML records retry failure |
| 13 | Parse XML, detect `Invoice`/`CreditNote`, map header & child lines | `TaxillaSyncManager` | `ParseAndSaveComprehensiveDataToUDO` / `BuildUdoPayloadFromXml` | `Services\APINVOICE_SYNC.cs` | `907-987, 1340-1909` | `DOC_KIND_DETECTED`, `DOC_MAP` | XML parse/mapping exception caught & recorded as retry failure |
| 14 | Login to SAP B1 Service Layer (`POST /Login`) | `TaxillaSyncManager` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs` | `1003-1061` | `SL_LOGIN_START`, `SL_LOGIN_OK`, `SL_LOGIN_FAIL` | Bad SL URL/credentials throws exception |
| 15 | Re-verify duplicate check in `@TNX_INV_HDR` immediately before POST | `TaxillaSyncManager` | `PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs` | `1068-1077` | `SL_DUPLICATE_RECHECK` | Duplicate returns `null` -> `SKIPPED_DUPLICATE` |
| 16 | POST mapped JSON to `TNX_INV_UDO`; logout in `finally` | `TaxillaSyncManager` | `PostMappedUdoLiveAsync` / `TryLogoutServiceLayer` | `Services\APINVOICE_SYNC.cs` | `1079-1141, 2086-2103` | `SL_POST_START`, `SL_POST_OK`, `SL_POST_FAIL`, `SL_LOGOUT` | HTTP 400 / `-1116` throws & records retry failure |
| 17 | Clear retry state on success/dup, log `PAGE_END` & `RUN_END`, release semaphore | `TaxillaSyncManager` | `SyncAllIncomingDocuments` / `FormatSyncSummary` | `Services\APINVOICE_SYNC.cs` | `626-689, 2271-2282` | `DOC_RESULT`, `PAGE_END`, `RUN_END` | Semaphore always released in `finally` |

---

## 4. Configuration Reference

| Configuration Key | Source | Purpose | Default | Required | Fallback Behaviour | Failure Behaviour |
|---|---|---|---|---|---|---|
| `HanaConnection` | `Web.config` `connectionStrings` | ODBC connection to SAP HANA | None | Yes | None | `@TNX_INVF` read & duplicate checks fail |
| `DBEntities` | `Web.config` `connectionStrings` | SQL Server connection for Hangfire | None | Yes | None | Hangfire startup/storage fails |
| `TaxillaTokenUrl` / `@TNX_INVF.U_UTA` | HANA `@TNX_INVF` -> `appSettings` | Taxilla OAuth token endpoint | None | Yes | Uses `appSettings:TaxillaTokenUrl` if `@TNX_INVF.U_UTA` empty | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaClientId` / `@TNX_INVF.U_USM` | HANA `@TNX_INVF` -> `appSettings` | Taxilla OAuth client ID | None | Yes | Uses `appSettings:TaxillaClientId` if `@TNX_INVF.U_USM` empty | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaClientSecret` / `@TNX_INVF.U_BPI` | HANA `@TNX_INVF` -> `appSettings` | Taxilla OAuth client secret | None | Yes | Uses `appSettings:TaxillaClientSecret` if `@TNX_INVF.U_BPI` empty | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaPostUrl` / `@TNX_INVF.U_CPL` | HANA `@TNX_INVF` -> `appSettings` | Taxilla post URL (config slot) | Empty | No | Uses `appSettings:TaxillaPostUrl` if `@TNX_INVF.U_CPL` empty | Left empty if unset |
| `TaxillaBaseUrl` | `appSettings` | Base URL for Taxilla GET APIs | Derived from `TokenUrl` | Yes (or derivable) | `DeriveBaseUrlFromTokenUrl(tokenUrl)` | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaServiceLayerUrl` | `appSettings` | SAP B1 Service Layer base URL | None | Yes | Normalized via `NormalizeServiceLayerBaseUrl` | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaSapCompanyDb` | `appSettings` | SAP B1 Company DB for SL login | None | Yes | None | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaSapUser` | `appSettings` | SAP B1 Service Layer username | None | Yes | None | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaSapPassword` | `appSettings` | SAP B1 Service Layer password | None | Yes | None | `LoadConfig()` throws `InvalidOperationException` |
| `TaxillaUdoEndpoint` | `appSettings` | Target Service Layer UDO resource | `TNX_INV_UDO` | No | Uses `DefaultUdoEndpoint` | Uses default |
| `TaxillaUdoChildCollection` | `appSettings` | Child collection JSON property | `TNX_INV_DTLCollection` | No | Uses `DefaultUdoChildCollection` | Uses default |
| `TaxillaDocTypeCode` | `appSettings` | `U_TYPE` value (`AP` or `AR`) | `AP` | No | Logs `CONFIG_LOAD` warning & uses `AP` | Never throws; defaults to `AP` |
| `TaxillaSetProcStatus` | `appSettings` | Include `U_PROCSTS = "N"` in payload | `false` | No | Logs `CONFIG_LOAD` warning & uses `false` | Setting `true` without UDF causes SL error |
| `TaxillaSyncLookbackDays` | `appSettings` | Days to look back in parameterless sync | `30` | No | Uses `30` if invalid/non-positive | Uses `30` |
| `TaxillaMaxRetryAttempts` | `appSettings` | Max failed attempts before `EXHAUSTED` | `5` (`DefaultMaxRetryAttempts`) | No | Uses `5` | Uses `5` |
| `TaxillaRetryBaseMinutes` | `appSettings` | Base exponential backoff minutes | `5` (`DefaultRetryBaseMinutes`) | No | Uses `5` | Uses `5` |
| `TaxillaRetryMaxBackoffMinutes` | `appSettings` | Max backoff cap in minutes | `60` (`DefaultRetryMaxBackoffMinutes`) | No | Uses `60` | Uses `60` |
| `TaxillaMaxXmlLength` | `appSettings` | Max length clamp for `U_XML` (`0` = none) | `0` (`DefaultMaxXmlLength`) | No | Uses `0` (no clamp) | Uses `0` |
| `TenXLogRoot` / `TenXLogMaxFileMB` / `TenXLogRetentionDays` | `appSettings` | `TenXLogger` root, rotation MB, retention | `C:\10XLogs`, `20`, `30` | No | Uses internal defaults | Falls back if path inaccessible |

---

## 5. Database Reference

- **`@TNX_INVF` (SAP HANA Configuration Table):** Queried once per `LoadConfig()` via `SELECT "U_UTA","U_CPL","U_USM","U_BPI","U_ACMQRC" FROM "@TNX_INVF" ORDER BY "Code" LIMIT 1` (`Services\APINVOICE_SYNC.cs:310`). Provides `TokenUrl`, `PostUrl`, `ClientId`, `ClientSecret`, and `AcmQrc`.
- **`@TNX_INV_HDR` (SAP HANA UDO Header Table):** Target header table for UDO `TNX_INV_UDO`. Queried by `IsDocumentDuplicateInternal` (`Services\APINVOICE_SYNC.cs:833-836`) on `"U_InstId"` and `"U_TransID"` (`UPPER(TRIM(...)) = UPPER(?)`).
- **`@TNX_INV_DTL` (SAP HANA UDO Child Table):** Target child table populated via `TNX_INV_DTLCollection` in the `POST /TNX_INV_UDO` payload.
- **Retry Persistence Note:** Retry state (`AttemptCount`, `FirstAttemptUtc`, `LastAttemptUtc`, `NextRetryUtc`, `PermanentlyFailed`, `LastError`) is **not** stored in HANA or SQL Server; it is persisted locally in `App_Data\TaxillaRetryState.json` (`Services\APINVOICE_SYNC.cs:2127-2269`).

---

## 6. Operational Documentation

1. **How the recurring job starts:** `Startup.Configuration` registers `sync-all-incoming-ap-documents` with cron `*/5 * * * *` and logs `STARTUP` in `C:\10XLogs\Hangfire\`.
2. **How to verify Hangfire execution:** Check `/hangfire` dashboard or grep `JOB_START` / `JOB_END` in `C:\10XLogs\Hangfire\`.
3. **How to identify a running or locked sync:** Presence of `RUN_LOCK_ACQUIRED` without a matching `RUN_END` for that `RunId`, or `RUN_LOCK_BUSY` entries in `C:\10XLogs\TaxillaSync\`.
4. **How to identify failed documents:** Grep `DOC_RESULT` for `outcome=FAILED`, `SL_POST_FAIL`, or `DOC_RETRY_RECORDED` in `C:\10XLogs\TaxillaSync\`.
5. **How to understand retry behaviour:** Failed documents increment `AttemptCount` in `App_Data\TaxillaRetryState.json` with delay `Min(60, 5 * 2^(AttemptCount - 1))` minutes until `AttemptCount >= 5` (`PermanentlyFailed = true`).
6. **How to investigate duplicate documents:** Grep `DOC_DUPLICATE_CHECK` (`isDuplicate=True, matchedKey=U_InstId|U_TransID`) and query `@TNX_INV_HDR` by `U_InstId` / `U_TransID`.
7. **How to verify Service Layer posting:** Grep `SL_POST_OK` for `DocEntryOrCode=` in `C:\10XLogs\TaxillaSync\`.
8. **How to identify configuration problems:** Grep `CONFIG_LOAD` and `HANA_CONFIG_QUERY` for errors or unexpected fallback sources.
9. **How to read the final execution summary (`FormatSyncSummary`):**
   - **Processed (`totalProcessed` / `Posted successfully`):** `ParseAndSaveComprehensiveDataToUDO` returned `true` after `SL_POST_OK`.
   - **Skipped (Duplicates) (`totalSkipped`):** Matched an existing `@TNX_INV_HDR` record in `IsDocumentDuplicateInternal` or `SL_DUPLICATE_RECHECK`.
   - **Deferred (Backoff) (`totalDeferred`):** Skipped because `NextRetryUtc > UtcNow` in `TaxillaRetryState.json`.
   - **Failed (`totalFailed`):** Threw an exception or returned missing `FlowTransactionId` / empty XML during this run.
   - **Permanently Failed (`totalExhausted`):** Skipped because `PermanentlyFailed == true` or `AttemptCount >= maxRetryAttempts`.
10. **Recommended operational checks:** Monitor `C:\10XLogs\Errors\` daily, alert on `TAXILLA_AUTH_FAIL`, `SL_LOGIN_FAIL`, `SL_POST_FAIL`, and `outcome=EXHAUSTED`, and review `App_Data\TaxillaRetryState.json` whenever `Permanently Failed > 0`.

---

## Related Documentation

- [Documentation Index](README.md)
- [Architecture Overview](Taxilla_Inbound_AP_AR_Sync_Architecture.md)
- [Detailed Flowcharts & Diagrams](Taxilla_Inbound_AP_AR_Sync_Flowcharts.md)
- [Data Mapping & Payloads](Taxilla_Inbound_AP_AR_Sync_Data_Mapping.md)
- [Logging, Troubleshooting & Diagnostic SQL](Taxilla_Inbound_AP_AR_Sync_Troubleshooting.md)
