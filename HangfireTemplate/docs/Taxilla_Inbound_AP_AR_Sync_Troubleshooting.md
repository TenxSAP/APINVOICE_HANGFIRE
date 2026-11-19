# Taxilla Inbound AP/AR Document Sync — Logging, Troubleshooting & Diagnostic SQL

## 1. Logging Reference

Logs are written by `TenXLogger` (`Services\TenXLogger.cs`) under `C:\10XLogs\{Hangfire,TaxillaSync,Errors}` in an 8-field pipe-delimited format (`Timestamp | Level | Component | RunId | Step | DocId | TransId | Message`), and mirrored to `App_Data\APInvoiceSyncLogs.txt` and `Logs\SyncLog_yyyyMMdd.txt` via `WriteLogToFileAsync`.

| Log Identifier | Class.Method | When Generated | Meaning | Next Diagnostic Step |
|---|---|---|---|---|
| `STARTUP` | `Startup.Configuration` | Application / Hangfire server startup (`Startup.cs:62-68`) | Hangfire server started with worker count, recurring job, and log root | Verify cron `*/5 * * * *` registered |
| `SHUTDOWN` | `Startup.Configuration` / `MvcApplication.Application_End` | App pool recycle or shutdown (`Startup.cs:78`, `Global.asax.cs`) | Host stopping; explains sudden gaps in 5-min runs | Check IIS app pool recycle events |
| `JOB_START` | `TenXHangfireJobFilter.OnPerforming` | Hangfire begins `APInvoiceSyncJob` (`TenXHangfireLogging.cs`) | Recurring or manual job started | Match `RunId` / timestamp in `TaxillaSync\` |
| `JOB_END` | `TenXHangfireJobFilter.OnPerformed` | Hangfire finishes `APInvoiceSyncJob` (`TenXHangfireLogging.cs`) | Job execution completed (with elapsed ms / exception) | Check `JOB_STATE` if failed |
| `JOB_STATE` | `TenXHangfireJobFilter.OnStateElection` | Hangfire state change (`TenXHangfireLogging.cs`) | Records `Succeeded` / `Failed` state election | Inspect exception details if `Failed` |
| `HF_LOG` | `TenXHangfireLogProvider.Log` | Hangfire internal Info/Warn/Error/Fatal (`TenXHangfireLogging.cs:46-55`) | Internal Hangfire server/storage diagnostic message | Check SQL Server `DBEntities` health |
| `APINVOICES_ENTRY` / `EXIT` / `ERROR` | `APINVOICES.SyncAllIncomingDocuments` | Manual/wrapper invocation (`Services\APINVOICE.cs:37,45,49`) | Wrapper entry, summary, or unhandled error | Check inner `TaxillaSyncManager` run |
| `HANA_CONFIG_QUERY` | `DefaultTaxillaConfigProvider.ReadHanaTnxInvfRow` | Reading `@TNX_INVF` (`Services\APINVOICE_SYNC.cs:322,335,343`) | Reports 0 rows, 1 row, or HANA query exception | Verify `HanaConnection` and `@TNX_INVF` |
| `RUN_LOCK_BUSY` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `_syncSemaphore.Wait(0)` returns `false` (`:439`) | Concurrent run skipped to prevent duplicates | Wait for active run's `RUN_END` |
| `RUN_LOCK_ACQUIRED` | `TaxillaSyncManager.SyncAllIncomingDocuments` | `_syncSemaphore.Wait(0)` succeeds (`:444`) | Exclusive sync lock acquired | Proceed to `CONFIG_LOAD` |
| `CONFIG_LOAD` | `LoadConfig` / `SyncAllIncomingDocuments` | Config loaded or validation/fallback warning (`:169,198,456,461`) | Shows source of every config key or missing/invalid setting | Verify `@TNX_INVF` and `Web.config` |
| `RUN_START` | `TaxillaSyncManager.SyncAllIncomingDocuments` | Before Taxilla OAuth call (`:462`) | Records `RunId`, `startDate`, `endDate`, `lookbackDays`, `setProcStatus` | Trace run using `RunId` |
| `TAXILLA_AUTH_START` / `OK` / `FAIL` | `TaxillaSyncManager.GetTaxillaAuthToken` | Taxilla OAuth POST (`:470,2388,2416,2441,2449`) | OAuth request start, HTTP 200 token presence, or HTTP/network error | Check `TokenUrl`, `ClientId`, `ClientSecret` |
| `LIST_PAGE` | `TaxillaSyncManager.SyncAllIncomingDocuments` | After each `instance-identifiers` page (`:503,511`) | Logs `page`, `url`, `itemCount`, `elapsedMs` | If `itemCount=0`, verify Taxilla portal |
| `TAXILLA_HTTP_GET` | `TaxillaSyncManager.CallGetApi` | Every Taxilla GET call (`:784,793,801`) | Logs HTTP status code, response length, or `WebException` | Inspect URL and HTTP status |
| `DOC_BEGIN` | `TaxillaSyncManager.SyncAllIncomingDocuments` | Start of per-document loop (`:530`) | Logs `instanceId` and page position | Follow `DocId`/`TransId` |
| `DOC_DUPLICATE_CHECK` | `TaxillaSyncManager.IsDocumentDuplicateInternal` | HANA `@TNX_INV_HDR` lookup (`:852,863`) | `isDuplicate`, `matchedKey` (`U_InstId`/`U_TransID`), or `error-failsafe` | If `error-failsafe`, fix HANA query |
| `DOC_RETRY_CHECK` | `TaxillaSyncManager.SyncAllIncomingDocuments` | Before processing eligible doc (`:552`) | Shows `attempt`, `nextAttempt`, `inBackoff`, `permanentlyFailed` | Inspect `App_Data\TaxillaRetryState.json` |
| `DOC_STATUS_FETCH` | `TaxillaSyncManager.GetDocumentStatus` | After `INBOUND/{instanceId}` GET (`:744,751`) | Logs `flowTxId` and Taxilla `status` | Verify `inbound` entry in `transactionDetailFlow` |
| `DOC_XML_FETCH` | `TaxillaSyncManager.GetDocumentXmlStream` | After `transaction-stream` GET (`:764`) | Logs `xmlLength` and `elapsedMs` | If `xmlLength=0`, check Taxilla artifact |
| `DOC_KIND_DETECTED` | `ParseAndSaveComprehensiveDataToUDO` | After `DetectDocumentKind` (`:939`) | Logs `Invoice` vs. `CreditNote` and `detectionMethod` | Confirm UBL root/namespace |
| `DOC_MAP` | `ParseAndSaveComprehensiveDataToUDO` / `BuildCommonDocumentPayload` | After mapping or on mapping warning/error (`:944,973,983,1536`) | Logs `U_TYPE`, `U_DocType`, `U_InvType`, `U_PROCSTS`, `lines`, `clamped` | Check clamped fields or XML structure |
| `SL_LOGIN_START` / `OK` / `FAIL` | `PostMappedUdoLiveAsync` | Service Layer `POST /Login` (`:1035,1047,1057`) | Login attempt, `B1SESSION`/`ROUTEID` presence, or login error | Check SL URL, CompanyDB, credentials |
| `SL_DUPLICATE_RECHECK` | `PostMappedUdoLiveAsync` | Right before UDO POST (`:1071`) | Final duplicate safety check (`isDuplicate=true/false`) | If `true`, doc already existed in HANA |
| `SL_POST_START` / `OK` / `FAIL` | `PostMappedUdoLiveAsync` | Service Layer `POST /TNX_INV_UDO` (`:1087,1117,1131`) | Payload size, created `DocEntry/Code`, or full `SAPCode`/`ResponseBody`/`SanitizedPayload` | For `-1116` / 400, inspect `ResponseBody` |
| `SL_LOGOUT` | `PostMappedUdoLiveAsync` | `finally` block (`:1139`) | `status=ok` or `status=failed` | Non-fatal if failed |
| `DOC_RETRY_RECORDED` | `SyncAllIncomingDocuments` | When doc fails (`:584,616,644`) | Logs `attempt`, `max`, `nextRetryUtc`, `permanentlyFailed` | Fix root cause before max retries |
| `DOC_RESULT` | `SyncAllIncomingDocuments` | End of per-document attempt (`:545-646`) | Outcome: `PROCESSED`, `SKIPPED_DUPLICATE`, `DEFERRED`, `EXHAUSTED`, `FAILED` | Aggregate by `RunId` |
| `PAGE_END` | `SyncAllIncomingDocuments` | End of each page (`:656`) | Running page totals | Compare across pages |
| `RUN_END` | `SyncAllIncomingDocuments` | End of run or global catch (`:473,673,682`) | Final counts (`Processed`, `Failed`, `Skipped`, `Deferred`, `PermanentlyFailed`) | Review `Failed` / `PermanentlyFailed` |
| `LEGACY_LOG_FAIL` | `WriteLogToFileAsync` | Legacy file write error (`:2357`) | Failed writing `App_Data\APInvoiceSyncLogs.txt` or `Logs\SyncLog_*.txt` | Check NTFS permissions on `App_Data\` / `Logs\` |

---

## 2. Troubleshooting Matrix

| Symptom | Log Identifier | Possible Root Cause | Verification Query / Check | Recommended Fix |
|---|---|---|---|---|
| Job not executing | `JOB_START`, `STARTUP`, `SHUTDOWN` | IIS app pool stopped or Hangfire server down | Check `C:\10XLogs\Hangfire\` for `JOB_START` every 5 min | Start IIS app pool; verify `Startup.cs` recurring job |
| Job overlapping or skipped | `RUN_LOCK_BUSY` | Previous run still active in `_syncSemaphore` | Grep `RUN_LOCK_BUSY` and preceding `RUN_START` | Wait for active run to emit `RUN_END` |
| Configuration failure | `CONFIG_LOAD`, `HANA_CONFIG_QUERY` | Missing `Web.config` key or `@TNX_INVF` unreachable | Grep `CONFIG_LOAD` & `HANA_CONFIG_QUERY` | Fix `HanaConnection`, `@TNX_INVF`, or `appSettings` |
| Authentication failure | `TAXILLA_AUTH_FAIL` | Bad `TokenUrl`, `ClientId`, `ClientSecret`, or TLS error | Inspect HTTP status & body in `TAXILLA_AUTH_FAIL` | Update `@TNX_INVF` or `Web.config` Taxilla credentials |
| API 4xx / 5xx | `TAXILLA_HTTP_GET` | Expired token, invalid `BaseUrl`, or Taxilla API error | Grep `TAXILLA_HTTP_GET` for URL & HTTP status | Verify `BaseUrl` and Taxilla endpoint availability |
| Empty XML | `DOC_XML_FETCH` | Taxilla returned empty stream for `FlowTransactionId` | Check `xmlLength=0` in `DOC_XML_FETCH` | Verify artifact exists in Taxilla portal |
| XML parsing error | `DOC_MAP` | Malformed XML or unexpected structure | Inspect `DOC_MAP` exception stack trace | Download XML stream and validate UBL 2.1 syntax |
| Invoice/CreditNote detection error | `DOC_KIND_DETECTED` | Unexpected root element/namespace/SBDH type | Check `detectedBy=` in `DOC_KIND_DETECTED` | Verify UBL root (`Invoice` / `CreditNote`) and namespace |
| Missing mapped fields | `DOC_MAP` | Absent optional XML nodes or clamped UDFs | Check `clamped=[...]` and `lines=` in `DOC_MAP` | Verify source XML contains expected `cbc:` / `cac:` tags |
| Duplicate document | `DOC_DUPLICATE_CHECK`, `SL_DUPLICATE_RECHECK` | `U_InstId` or `U_TransID` already exists in `@TNX_INV_HDR` | Run HANA diagnostic query on `@TNX_INV_HDR` | Expected behavior; no action unless DB check errored |
| Deferred document | `DOC_RETRY_CHECK`, `DOC_RESULT` | Prior failure still in exponential backoff window | Check `nextRetryUtc` in `DOC_RETRY_CHECK` | Wait for `NextRetryUtc` or resolve underlying failure |
| Exhausted retry | `DOC_RETRY_CHECK`, `DOC_RESULT` | Reached `TaxillaMaxRetryAttempts` (default 5) | Inspect `LastError` in `App_Data\TaxillaRetryState.json` | Fix root cause, then remove entry from `TaxillaRetryState.json` |
| Service Layer login failure | `SL_LOGIN_FAIL` | Wrong SL URL, `CompanyDB`, `UserName`, `Password`, or SL down | Check `HTTP=` and `response=` in `SL_LOGIN_FAIL` | Correct `TaxillaServiceLayerUrl` / SAP credentials |
| HTTP 400 / SAP error `-1116` | `SL_POST_FAIL` | UDO/UDF constraint, `U_PROCSTS` missing, or SP validation | Read `ResponseBody` & `SanitizedPayload` in `SL_POST_FAIL` | Inspect `OUDO`/`UDO1`, `CUFD`/`UFD1`, and SP in HANA |
| UDO schema mismatch | `SL_POST_FAIL` | `TaxillaSetProcStatus=true` without `U_PROCSTS`, or UDF length mismatch | Compare `SanitizedPayload` keys vs. `CUFD` | Set `TaxillaSetProcStatus=false` or align UDFs in SAP |
| Transaction Notification rejection | `SL_POST_FAIL` | `SBO_SP_TRANSACTIONNOTIFICATION` blocked insert | Read `SBO_SP_TRANSACTIONNOTIFICATION` in HANA Studio | Update stored procedure or fix rejected payload field |
| Database query failure | `HANA_CONFIG_QUERY`, `DOC_DUPLICATE_CHECK` | `HanaConnection` down or invalid credentials | Check `error-failsafe` in `DOC_DUPLICATE_CHECK` | Restore HANA connectivity and `HanaConnection` |
| Logout failure | `SL_LOGOUT` | `POST /Logout` failed after UDO attempt | Grep `SL_LOGOUT` (`status=failed`) | Non-fatal; check Service Layer session timeout |
| Incorrect run summary | `RUN_END`, `DOC_RESULT` | Expecting failed docs in `Processed`/`Skipped` | Compare `Processed`, `Failed`, `Skipped`, `Deferred`, `PermanentlyFailed` | Failed docs increment `Failed`, not `Processed` |

---

## 3. Diagnostic SQL (SAP HANA)

### Actual Queries Used by Source Code

1. **Configuration lookup (`DefaultTaxillaConfigProvider.ReadHanaTnxInvfRow`, `Services\APINVOICE_SYNC.cs:310`):**
```sql
SELECT "U_UTA","U_CPL","U_USM","U_BPI","U_ACMQRC" FROM "@TNX_INVF" ORDER BY "Code" LIMIT 1
```

2. **Duplicate check (`TaxillaSyncManager.IsDocumentDuplicateInternal`, `Services\APINVOICE_SYNC.cs:833-836`):**
```sql
SELECT "U_InstId", "U_TransID" FROM "@TNX_INV_HDR"
WHERE UPPER(TRIM("U_InstId")) = UPPER(?)
   OR UPPER(TRIM("U_TransID")) = UPPER(?)
LIMIT 1
```

### Documentation Examples (Read-Only Diagnostic Queries — Not Copied from Source)

> **Note:** The following queries are **documentation examples** for read-only troubleshooting in HANA Studio; they are not executed by `APINVOICE_SYNC.cs`.

```sql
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
