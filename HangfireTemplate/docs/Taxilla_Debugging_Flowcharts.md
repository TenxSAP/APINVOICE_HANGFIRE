# Taxilla Inbound Sync — Debugging Flowcharts, Troubleshooting & Monitoring

> **Scope:** Operational debugging guide for `TaxillaSyncManager` (`Services\APINVOICE_SYNC.cs`), `APINVOICES` (`Services\APINVOICE.cs`), `APInvoiceSyncJob` (`Services\APInvoiceSyncJob.cs`), `Startup.cs`, `Global.asax.cs`, `TenXLogger`, and `TenXHangfireLogging`.
> **Mermaid status:** Diagrams were **not render-checked** because `mmdc` (Mermaid CLI) is not installed in this environment.

---

## 1. Debugging Flowchart — "Document not in `@TNX_INV_HDR`"

Start here when an expected Taxilla inbound Invoice or Credit Note does not appear in SAP HANA table `@TNX_INV_HDR`.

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

    CheckSlPost -- "HTTP 400 / -1116" --> Fix1116["Cause: UNCONFIRMED (SAP UDO validation,<br/>UDF length, or SP_TransactionNotification).<br/>Next: Read ResponseBody & SanitizedPayload.<br/>Fix: Section 3 below / APINVOICE_SYNC.cs:1117"]
    CheckSlPost -- "HTTP 401" --> Fix401["Cause: SL session expired or rejected.<br/>Next: Check B1SESSION / ROUTEID cookies.<br/>Fix: APINVOICE_SYNC.cs:1035-1117"]
    CheckSlPost -- "HTTP 500 / Timeout" --> Fix500["Cause: Service Layer or HANA crash/timeout.<br/>Next: Check SL logs & SL_POST_FAIL body.<br/>Fix: SAP SL / HANA / APINVOICE_SYNC.cs:1117"]
    CheckSlPost -- No --> CheckOk{"SL_POST_OK<br/>logged?"}

    CheckOk -- Yes --> FixOk["Cause: Posted to SL; check DocEntry<br/>and HANA schema/company DB.<br/>Next: Query @TNX_INV_HDR by DocEntry.<br/>Fix: APINVOICE_SYNC.cs:1131"]
    CheckOk -- No --> FixOther["Cause: Unexpected exit before SL_POST_START.<br/>Next: Check DOC_RESULT & RUN_END / Errors\\.<br/>Fix: APINVOICE_SYNC.cs:545-682"]
```

---

## 2. Troubleshooting Table

| # | Symptom | Log step to grep | Likely cause | How to confirm | Action |
|---|---|---|---|---|---|
| 1 | Sync never runs or stops firing | `JOB_START`, `STARTUP`, `SHUTDOWN`, `RUN_START` | Hangfire server not started, IIS app pool recycled/stopped, or `[DisableConcurrentExecution(1800)]` (`APInvoiceSyncJob.cs`) | Check `C:\10XLogs\Hangfire\` for `JOB_START` every 5 min (`Startup.cs`: `*/5 * * * *`) | Inspect `Errors\` and `Hangfire\` logs; verify IIS app pool is running and `Startup.cs` registered `sync-all-incoming-ap-documents` |
| 2 | Run immediately exits with busy lock | `RUN_LOCK_BUSY` | An earlier `TaxillaSyncManager.SyncAllIncomingDocuments` run is still in progress | Grep `RUN_LOCK_BUSY` (`APINVOICE_SYNC.cs:439`) and compare with prior `RUN_LOCK_ACQUIRED` (`APINVOICE_SYNC.cs:444`) | Wait for the active run to emit `RUN_END`, or inspect why the active run is stalled (e.g., slow HTTP call) |
| 3 | Configuration load failure on startup/run | `CONFIG_LOAD`, `HANA_CONFIG_QUERY` | Missing/invalid `Web.config` settings or unreachable/empty `@TNX_INVF` row | Grep `CONFIG_LOAD` (`APINVOICE_SYNC.cs:169,198,456,461`) and `HANA_CONFIG_QUERY` (`APINVOICE_SYNC.cs:322,335,343`) | Verify `HanaConnection` in `Web.config`, `@TNX_INVF` columns (`U_UTA`, `U_CPL`, `U_USM`, `U_BPI`, `U_ACMQRC`), and `appSettings` overrides |
| 4 | Taxilla OAuth token failure | `TAXILLA_AUTH_FAIL` | Wrong Taxilla auth URL, expired/invalid `ClientId` or `ClientSecret`, TLS/proxy error | Grep `TAXILLA_AUTH_START` (`:2388`) and `TAXILLA_AUTH_FAIL` (`:470,2441,2449`) | Check `@TNX_INVF` / `Web.config` Taxilla credentials and test OAuth endpoint connectivity |
| 5 | Zero documents fetched from Taxilla | `LIST_PAGE` | No new documents in Taxilla, or query filter/page parameters exclude them | Grep `LIST_PAGE` (`APINVOICE_SYNC.cs:503,511`) and inspect returned item count | Verify Taxilla portal has inbound documents in the expected status/window |
| 6 | Document skipped as duplicate | `DOC_DUPLICATE_CHECK`, `DOC_RESULT` | `U_TransId` already exists in `@TNX_INV_HDR` | Grep `DOC_DUPLICATE_CHECK` (`APINVOICE_SYNC.cs:852,863`) and `SL_DUPLICATE_RECHECK` (`:1071`) | Query `@TNX_INV_HDR` by `U_TransId`; if expected, no action needed |
| 7 | Document skipped due to retry backoff | `DOC_RETRY_CHECK`, `DOC_RETRY_RECORDED` | Document failed in an earlier run and is still inside its backoff window | Grep `DOC_RETRY_CHECK` (`APINVOICE_SYNC.cs:552`) and `DOC_RETRY_RECORDED` (`:584,616,644`) | Fix the underlying failure cause; wait for backoff expiry or clear/reset retry tracking per ops policy |
| 8 | Taxilla status or XML download fails | `DOC_STATUS_FETCH`, `DOC_XML_FETCH`, `TAXILLA_HTTP_GET` | Taxilla API returned non-2xx, timeout, or empty XML stream | Grep `DOC_STATUS_FETCH` (`:744,751`), `DOC_XML_FETCH` (`:764`), `TAXILLA_HTTP_GET` (`:784,793,801`) | Inspect HTTP status/response in `TAXILLA_HTTP_GET`; retry or check Taxilla transaction status |
| 9 | XML parsing or UBL mapping error | `DOC_KIND_DETECTED`, `DOC_MAP` | Unexpected UBL root/namespace, malformed XML, or missing required XML nodes | Grep `DOC_KIND_DETECTED` (`:939`) and `DOC_MAP` (`:944,973,983,1536`) | Inspect the failing XML from Taxilla against `DetectDocumentKind` and `BuildInvoicePayload`/`BuildCreditNotePayload` |
| 10 | Service Layer login failure | `SL_LOGIN_FAIL` | Invalid `ServiceLayerUrl`, `CompanyDB`, `UserName`, `Password`, or SL service down | Grep `SL_LOGIN_START` (`:1035`) and `SL_LOGIN_FAIL` (`:1057`) | Verify SL `appSettings`, SL service health, and credentials |
| 11 | Service Layer POST fails with HTTP 400 / `-1116` | `SL_POST_FAIL` | **UNCONFIRMED** from repo alone (e.g., UDO validation, UDF constraint, `SBO_SP_TRANSACTIONNOTIFICATION`) | Grep `SL_POST_FAIL` (`APINVOICE_SYNC.cs:1117`) and read `ResponseBody` + `SanitizedPayload` | Follow the read-only investigation checklist in **Section 3** |
| 12 | Summary reports `Processed: 0, Skipped: 0` while docs failed | `DOC_RESULT`, `RUN_END`, `APINVOICES_EXIT` | All attempted documents failed before completion (check failed/retry counts in `RUN_END`) | Grep `DOC_RESULT` (`:545-646`) and `RUN_END` (`:473,673,682`) | Check `SL_POST_FAIL` / `DOC_MAP` / `DOC_RETRY_RECORDED` for the `RunId` to see why every doc failed |

---

## 3. HTTP 400 / SAP Error `-1116` Read-Only Investigation Checklist

> [!CAUTION]
> **Root cause status: UNCONFIRMED.**
> No `2026-11-11` runtime logs exist in the repository (`Logs\` only contains `SyncLog_20260825.txt`, `SyncLog_20261005.txt`, `SyncLog_20261106.txt`), and live SAP HANA metadata / stored procedures are **NOT DETERMINABLE FROM REPO**. Do **not** guess the cause until `SL_POST_FAIL` `ResponseBody` is read.

Execute these **read-only** checks in order on the server / HANA Studio / Postman:

1. **Read `SL_POST_FAIL` `ResponseBody` and `SanitizedPayload` from `C:\10XLogs\TaxillaSync\`**
   - Grep `SL_POST_FAIL` (`Services\APINVOICE_SYNC.cs:1117`) for the failing `DocId` / `TransId` (`1002131702_ARINV_10007059`, `1002131702_ARCRN_17`, `1002131702_ARINV_10001580`).
   - Record the exact SAP error JSON (`code`, `message.value`) and inspect `SanitizedPayload` for field lengths, null/empty values, or unexpected characters.
2. **Inspect UDO Registration (`OUDO` and `UDO1`) in HANA (read-only `SELECT`)**
   - Verify UDO `"TNX_INV_UDO"` exists in `OUDO`, its header table (`@TNX_INV_HDR`), child table (`@TNX_INV_DTL`) in `UDO1`, `CanCreate`, `ManageSeries`, and `LogTable` settings.
3. **Inspect UDF Definitions (`CUFD` and `UFD1`) in HANA (read-only `SELECT`)**
   - Compare every field in `SanitizedPayload` against `CUFD` (`TableID IN ('@TNX_INV_HDR', '@TNX_INV_DTL')`) for `TypeID`, `EditSize`, `NotNull`, and valid values in `UFD1` (for example `U_TYPE`, `U_DocType`, `U_STATUS`, `U_DOCSTATUS`, `U_XMLSTATUS`, or numeric/date fields).
4. **Inspect `SBO_SP_TRANSACTIONNOTIFICATION` and `SBO_SP_POSTTRANSACTIONNOTICE` in HANA (read-only)**
   - Check whether custom SQL validation on `@TNX_INV_HDR` / `@TNX_INV_DTL` / `TNX_INV_UDO` sets `@error = -1116` or rejects specific `U_*` values.
5. **Verify Service Layer User UDO Authorization**
   - Confirm the SAP B1 user configured for Service Layer login has Full Authorization on UDO `TNX_INV_UDO` and its `@TNX_INV_*` user tables.
6. **Bisect with Postman against Service Layer (only if still unclear)**
   - Replay the captured `SanitizedPayload` (into a non-production/test company DB) and strip optional `U_*` fields or `TNX_INV_DTLCollection` rows in halves to isolate the exact offending field or line.

---

## 4. Monitoring & `C:\10XLogs` Reference

### 4.1 Folder Layout

`TenXLogger` writes structured logs under `C:\10XLogs\` (exact path configuration in `Services\TenXLogger.cs`):

```text
C:\10XLogs\
├── Hangfire\       # Hangfire provider & job filter logs (HF_LOG, JOB_START, JOB_END, JOB_STATE)
├── TaxillaSync\    # TaxillaSyncManager & APINVOICES execution logs
└── Errors\         # Error-level entries & fallback logs
```

### 4.2 8-Field Pipe-Delimited Log Line Format

Each log line uses an 8-field pipe-delimited structure:

```text
Timestamp | Level | Component | RunId | Step | DocId | TransId | Message
```

*(Exact serialization and escaping rules live in `Services\TenXLogger.cs`.)*

### 4.3 Complete Step Inventory (`Method` & `File:Line`)

#### `Services\APINVOICE_SYNC.cs`

| Step | Method | File:Line |
|---|---|---|
| `HANA_CONFIG_QUERY` | `DefaultTaxillaConfigProvider.ReadHanaTnxInvfRow` | `Services\APINVOICE_SYNC.cs:322, 335, 343` |
| `RUN_LOCK_BUSY` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:439` |
| `RUN_LOCK_ACQUIRED` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:444` |
| `CONFIG_LOAD` | `DefaultTaxillaConfigProvider.LoadConfig` / `SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:169, 198, 456, 461` |
| `RUN_START` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:462` |
| `TAXILLA_AUTH_START` | `TaxillaSyncManager.GetTaxillaAuthToken` | `Services\APINVOICE_SYNC.cs:2388` |
| `TAXILLA_AUTH_OK` | `TaxillaSyncManager.GetTaxillaAuthToken` | `Services\APINVOICE_SYNC.cs:2416` |
| `TAXILLA_AUTH_FAIL` | `SyncAllIncomingDocuments` / `GetTaxillaAuthToken` | `Services\APINVOICE_SYNC.cs:470, 2441, 2449` |
| `LIST_PAGE` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:503, 511` |
| `DOC_BEGIN` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:530` |
| `DOC_DUPLICATE_CHECK` | `TaxillaSyncManager.IsDocumentDuplicateInternal` | `Services\APINVOICE_SYNC.cs:852, 863` |
| `DOC_RETRY_CHECK` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:552` |
| `DOC_STATUS_FETCH` | `TaxillaSyncManager.GetDocumentStatus` | `Services\APINVOICE_SYNC.cs:744, 751` |
| `DOC_XML_FETCH` | `TaxillaSyncManager.GetDocumentXmlStream` | `Services\APINVOICE_SYNC.cs:764` |
| `TAXILLA_HTTP_GET` | `TaxillaSyncManager.CallGetApi` | `Services\APINVOICE_SYNC.cs:784, 793, 801` |
| `DOC_KIND_DETECTED` | `TaxillaSyncManager.ParseAndSaveComprehensiveDataToUDO` | `Services\APINVOICE_SYNC.cs:939` |
| `DOC_MAP` | `ParseAndSaveComprehensiveDataToUDO` / `BuildCommonDocumentPayload` | `Services\APINVOICE_SYNC.cs:944, 973, 983, 1536` |
| `SL_LOGIN_START` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1035` |
| `SL_LOGIN_OK` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1047` |
| `SL_LOGIN_FAIL` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1057` |
| `SL_DUPLICATE_RECHECK` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1071` |
| `SL_POST_START` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1087` |
| `SL_POST_FAIL` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1117` |
| `SL_POST_OK` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1131` |
| `SL_LOGOUT` | `TaxillaSyncManager.PostMappedUdoLiveAsync` | `Services\APINVOICE_SYNC.cs:1139` |
| `DOC_RETRY_RECORDED` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:584, 616, 644` |
| `DOC_RESULT` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:545, 560, 569, 586, 603, 618, 630, 636, 646` |
| `PAGE_END` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:656` |
| `RUN_END` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `Services\APINVOICE_SYNC.cs:473, 673, 682` |
| `LEGACY_LOG_FAIL` | `TaxillaSyncManager.WriteLogToFileAsync` | `Services\APINVOICE_SYNC.cs:2357` |

#### Hangfire, Service Entry & Logger Files

| Step | Method / Class | File |
|---|---|---|
| `HF_LOG` | `TenXHangfireLogProvider` | `Services\TenXHangfireLogging.cs` |
| `JOB_START` | `TenXHangfireJobFilter.OnPerforming` | `Services\TenXHangfireLogging.cs` |
| `JOB_END` | `TenXHangfireJobFilter.OnPerformed` | `Services\TenXHangfireLogging.cs` |
| `JOB_STATE` | `TenXHangfireJobFilter.OnStateElection` | `Services\TenXHangfireLogging.cs` |
| `STARTUP` | `Startup.Configuration` | `Startup.cs` |
| `SHUTDOWN` | `Startup.Configuration` (`host.OnAppDisposing`) / `MvcApplication.Application_End` | `Startup.cs`, `Global.asax.cs` |
| `APINVOICES_ENTRY` | `APINVOICES.SyncAllIncomingDocuments` | `Services\APINVOICE.cs` |
| `APINVOICES_EXIT` | `APINVOICES.SyncAllIncomingDocuments` | `Services\APINVOICE.cs` |
| `APINVOICES_ERROR` | `APINVOICES.SyncAllIncomingDocuments` | `Services\APINVOICE.cs` |
| `LOG_FALLBACK` | `TenXLogger.Write` | `Services\TenXLogger.cs` |

### 4.4 Useful PowerShell Log Commands

**1. Tail the latest `TaxillaSync` log live:**

```powershell
Get-ChildItem "C:\10XLogs\TaxillaSync\*.log" | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | Get-Content -Wait -Tail 50
```

**2. Trace a single sync run by `RunId`:**

```powershell
Select-String -Path "C:\10XLogs\TaxillaSync\*.log" -Pattern "<RunId>"
```

**3. Find all Service Layer POST failures (`SL_POST_FAIL`):**

```powershell
Select-String -Path "C:\10XLogs\TaxillaSync\*.log" -Pattern "SL_POST_FAIL"
```
