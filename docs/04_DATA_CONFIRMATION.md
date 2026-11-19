# 04 - Data Confirmation Guide & Investigation Runbook

This document is the operational companion to [04_DATA_CONFIRMATION.sql](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/04_DATA_CONFIRMATION.sql). It provides step-by-step procedures for running confirmation queries in SAP HANA Studio and SAP HANA Database Explorer, setting schema context, interpreting query results, and rapidly triaging issues using the comprehensive **"Where to Look"** reference matrix.

---

## 1. SAP HANA Execution Guidelines

All queries in `04_DATA_CONFIRMATION.sql` are strictly **read-only (`SELECT`)** statements designed to audit system state without side effects.

> [!IMPORTANT]
> **Status**: All queries in `04_DATA_CONFIRMATION.sql` are syntax-reviewed for SAP HANA 2.0 SQL dialect. In accordance with zero-risk verification protocols, they are marked as **"not executed, syntax reviewed only"**. Before executing in production, always verify your current user privileges and schema context.

### 1.1 Running Queries in SAP HANA Studio

1. Open **SAP HANA Studio** and navigate to the **Systems** panel.
2. Expand your HANA System node and connect with your audit/operator credentials.
3. Open an SQL Console (**Ctrl + Shift + O** or right-click the system &rarr; *Open SQL Console*).
4. Set the active schema context before running unqualified queries:
   ```sql
   -- Replace MOBH_PROD with the target tenant's database schema name
   SET SCHEMA "MOBH_PROD";
   ```
5. Paste the desired query block (e.g., Query `C01` or `B01`) from `04_DATA_CONFIRMATION.sql`.
6. Execute with **F8** (or press the green *Execute* button).
7. Review the result set in the **Data Output** pane.

### 1.2 Running Queries in SAP HANA Database Explorer (Cockpit / Web)

1. Open the SAP HANA Database Explorer web interface.
2. Select the target tenant database (Tenant DB) from the catalog list on the left.
3. Click the **SQL** icon to open a new SQL editor tab.
4. Set the schema context:
   ```sql
   SET SCHEMA "MOBH_PROD";
   ```
5. Alternatively, if running across multiple schemas without switching session context, prepend the schema name to each table identifier:
   ```sql
   SELECT "DocEntry", "DocNum", "U_ARSYNC" FROM "MOBH_PROD"."OINV" WHERE ...;
   ```
6. Click **Run (F9)** to inspect table results.

### 1.3 Read-Only Role Recommendation

To guarantee safety in production environments, run confirmation scripts under a dedicated audit role:
```sql
-- Recommendation: Least-privilege read-only role for e-invoice auditing
CREATE ROLE "EINV_AUDIT_ROLE";
GRANT SELECT ON SCHEMA "MOBH_PROD" TO "EINV_AUDIT_ROLE";
-- Repeat for each tenant schema defined in tenants.config
```

---

## 2. "Where to Look" Triage Reference Matrix

When diagnosing issues, finding document sync statuses, or investigating failures, use this reference table to locate evidence across the database, file system logs, retry caches, dashboard, and diagnostics CLI.

| Question / Symptom | HANA SQL Query (`04_DATA_CONFIRMATION.sql`) | Log File & Step Name to Grep | Retry JSON Cache | Hangfire Dashboard (`/hangfire`) | Diagnostics CLI Command |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Did A/R invoice 1234 get synced?** | Query `C01` on `OINV`: filter `"DocEntry" = 1234`<br>Query `C04` on `@TNX_INV_HDR`: filter `"U_SAPID" = '13:1234'` | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `[13:1234]` or `POST_SUCCESS` or `OINV 1234` | Directory: `RetryState\<TenantId>\`<br>File: `AR_13_1234.json`<br>(File is deleted on success) | Succeeded Jobs &rarr; Look for `ARInvoiceSyncJob.SyncAllArDocuments` execution | `HangfireTemplate.Diagnostics.exe reconcile --tenant <Id> --doc 1234 --ar` |
| **Why is A/R Credit Memo 567 skipped or not picked up?** | Query `C02` on `ORIN`: check `"U_ARSYNC"`, `"U_ARSYNCDT"`, `"U_ARSYNCMSG"`, and `IFNULL(EDocExportFormat, 0)` | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `[14:567]` or `SKIPPED` or `DUPLICATE_FOUND` | Directory: `RetryState\<TenantId>\`<br>File: `AR_14_567.json`<br>Check `"NextAttemptUtc"` and `"FailureCount"` | Scheduled / Enqueued Jobs &rarr; Inspect if recurring job is paused or delayed | `HangfireTemplate.Diagnostics.exe preflight --tenant <Id>` |
| **Is tenant `MOBH_PROD` stuck or disabled?** | Query `A01` (CUFD check) and `A02` (UDO check) to verify metadata readiness | File: `Hangfire_AR_Outbound_YYYYMMDD.txt` / `Hangfire_AP_Inbound_YYYYMMDD.txt`<br>Grep: `TENANT_NOT_READY` or `RUN_LOCK_BUSY` or `TENANT_DISABLED` | N/A (Tenant cycle lock managed via `TenantCycleLock`) | Recurring Jobs &rarr; Trigger `sync-all-ar-documents` &rarr; check if Execution time increases | `HangfireTemplate.Diagnostics.exe health --tenant MOBH_PROD` |
| **Did the duplicate check fail or match an existing document?** | Query `C04` (`@TNX_INV_HDR` AR records) or Query `B04` (`@TNX_INV_HDR` AP records) with matching key | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `DUPLICATE_CHECK_QUERY` or `DUPLICATE_FOUND` or `DUPLICATE_CHECK_FAILSAFE` | N/A | Succeeded Jobs &rarr; Check job execution log traces | `HangfireTemplate.Diagnostics.exe reconcile --tenant <Id>` |
| **Which documents are in retry backoff or exhausted?** | Query `C05`: A/R Documents in Failure State (`"U_ARSYNC" = 'E'`) | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `RETRY_RECORDED` or `RETRY_EXHAUSTED` | Directory: `RetryState\<TenantId>\`<br>Inspect all `AR_*.json` files for `"FailureCount" >= 3` | Recurring Jobs page; check job logs for `RETRY_BACKOFF_ACTIVE` | `HangfireTemplate.Diagnostics.exe logs --errors --tenant <Id>` |
| **Did Service Layer reject document X (HTTP 400/500, -1000, -1116)?** | Query `C01`/`C02`: Inspect `"U_ARSYNCMSG"` for raw Service Layer error response | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `SERVICE_LAYER_POST_FAIL` or `SERVICE_LAYER_LOGIN_FAIL` | Directory: `RetryState\<TenantId>\`<br>Inspect `AR_<ObjType>_<DocEntry>.json` property `"LastError"` | Failed Jobs &rarr; Inspect stack trace for `HttpRequestException` or HTTP response body | `HangfireTemplate.Diagnostics.exe logs --errors 206 --tenant <Id>` |
| **Was the UDO JSON payload generated correctly?** | Query `C04` &rarr; inspect created `@TNX_INV_HDR` record & `@TNX_INV_DTL` children (Query `C07`) | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `PAYLOAD_BUILT` (dumps serialized JSON string) | N/A | N/A | Run Unit Tests: `ArPayloadMappingTests` (`HangfireTemplate.Tests.exe`) |
| **Are there missing UDFs in Company DB Y?** | Query `A01`: CUFD Missing UDF Audit across `OINV`, `ORIN`, and `@TNX_INV_HDR` | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `TENANT_NOT_READY: Missing required UDFs` | N/A | Failed Jobs &rarr; Look for `InvalidOperationException: TenantGuard` | `HangfireTemplate.Diagnostics.exe config-check` |
| **Is Hangfire running the scheduled recurring jobs?** | Query `C01`: check max `"U_ARSYNCDT"` against current server time | File: `Hangfire_AP_Inbound_YYYYMMDD.txt`<br>Grep: `JOB_START` and `JOB_COMPLETED` | N/A | `/hangfire` &rarr; Recurring Jobs &rarr; Inspect `Last Execution` and `Next Execution` | `HangfireTemplate.Diagnostics.exe health` |
| **What is the detailed error message for document Z?** | Query `C01` / `C02`: read `"U_ARSYNCMSG"`<br>Query `B06`: read AP unintegrated errors | File: `Hangfire_AR_Outbound_YYYYMMDD.txt`<br>Grep: `[<ObjType>:<DocEntry>]` with 5 lines context | Directory: `RetryState\<TenantId>\`<br>File: `AR_<ObjType>_<DocEntry>.json` &rarr; `"LastError"` | Succeeded/Failed Jobs &rarr; Expand job execution history | `HangfireTemplate.Diagnostics.exe logs --days 1 --tenant <Id>` |

---

## 3. Detailed Component Locations

### 3.1 Log File Locations & Naming Conventions
Logs are generated by `TenXLogger.TenXLogger.Log()` (`HangfireTemplate\TenXLogger\TenXLogger.cs:12-45`) into folder paths resolved via `GetLogFolder()` (`HangfireTemplate\APINVOICE_SYNC.cs:238-251`):
- **Base Directory**: Determined by `LogPath` in `Web.config` (or default `App_Data\Logs` in application root).
- **AP Inbound Logs**: `<LogPath>\Hangfire_AP_Inbound_<yyyyMMdd>.txt`
- **AR Outbound Logs**: `<LogPath>\Hangfire_AR_Outbound_<yyyyMMdd>.txt`
- **Tenant Logs (Subfolder format if configured)**: `<LogPath>\<TenantId>\Hangfire_AR_Outbound_<yyyyMMdd>.txt`

#### Log Pattern Examples:
- **Tenant Loop Cycle**:
  ```text
  [2026-11-14 10:00:00.123] [MOBH_PROD] [INFO] [TENANT_LOOP_START] Processing tenant MOBH_PROD (HANA Schema: MOBH_PROD)
  ```
- **AR Sync Success**:
  ```text
  [2026-11-14 10:00:02.456] [MOBH_PROD] [INFO] [13:10452] [POST_SUCCESS] Document successfully posted to TNX_INV_UDO. DocEntry=8831
  [2026-11-14 10:00:02.480] [MOBH_PROD] [INFO] [13:10452] [FLAG_UPDATED] OINV 10452 updated with U_ARSYNC='Y'
  ```
- **AR Duplicate Skip**:
  ```text
  [2026-11-14 10:00:01.890] [MOBH_PROD] [WARN] [13:10450] [DUPLICATE_FOUND] Document already exists in @TNX_INV_HDR with U_SAPID='13:10450'. Flagging U_ARSYNC='D'.
  ```

### 3.2 Retry State File Storage
Managed by `TaxillaSyncManager` / `RetryStateEntry` (`HangfireTemplate\Services\APINVOICE_SYNC.cs:2821-2920`):
- **Root Directory**: Configured via `RetryStateDirectory` in `Web.config` (defaults to `<AppDomain.BaseDirectory>\RetryState`).
- **Tenant Pathing**: Separated into tenant subdirectories to prevent cross-tenant key pollution:
  `<RetryStateDirectory>\<TenantId>\`
- **File Naming**:
  - AR Key format: `AR_{ObjType}_{DocEntry}.json` (e.g., `AR_13_10452.json`, `AR_14_5012.json`).
  - AP Key format: `AP_{TaxillaId}.json` (or sanitized document key).
- **File Structure**:
  ```json
  {
    "Key": "AR:13:10452",
    "FailureCount": 2,
    "FirstFailureUtc": "2026-11-14T09:45:00.000Z",
    "LastFailureUtc": "2026-11-14T09:50:00.000Z",
    "NextAttemptUtc": "2026-11-14T10:00:00.000Z",
    "LastError": "Service Layer returned 502 Bad Gateway: Host unavailable"
  }
  ```

### 3.3 Hangfire Web Dashboard
- Accessible at: `http://<server-ip>:<port>/hangfire`
- Enabled via `app.UseHangfireDashboard("/hangfire", ...)` in `Startup.cs:72`.
- **Key Dashboards**:
  - **/hangfire/recurring**: View active recurring schedules:
    - `sync-all-incoming-ap-documents` (Cron: `*/5 * * * *`)
    - `sync-all-ar-documents` (Cron: `*/5 * * * *`)
  - **/hangfire/jobs/enqueued**: See queued background tasks awaiting a worker thread.
  - **/hangfire/jobs/failed**: Review jobs terminated with unhandled exceptions.
  - **/hangfire/servers**: Verify that the Hangfire Server instance (`MOBH_EINV_SYNC_SRV`) is active with heartbeat.

---

## 4. Query Interpretation & Result Validation

Refer to `04_DATA_CONFIRMATION.sql` for query definitions. Below is a quick interpretation guide for key outputs:

### 4.1 Metadata & Readiness Audits (A01 - A04)
- **Query A01 (CUFD Missing Fields)**: Must return **0 rows**. If any row is returned, the add-on has not registered all required UDFs in that company database. Sync will be halted by `TenantGuard`.
- **Query A02 (UDO Registration)**: Must return exactly **1 row** with `DocType = 'DOCUMENT'`.

### 4.2 A/R Outbound Audits (C01 - C07)
- **Query C01 (A/R Invoices Pending)**:
  - If `U_ARSYNC IS NULL` or `'P'`, document is awaiting processing.
  - If `U_ARSYNC = 'E'`, document failed previously and is subject to retry backoff.
  - If `U_ARSYNC = 'D'`, document was recognized as duplicate (already in `@TNX_INV_HDR`).
  - If `U_ARSYNC = 'Y'`, document successfully posted to `@TNX_INV_HDR`.
- **Query C04 (Cross-Check OINV vs @TNX_INV_HDR)**:
  - `"StatusMismatch"` must show `OK` for all rows.
  - If `"StatusMismatch"` shows `MISSING_IN_UDO`, the flag was marked `'Y'` or `'D'` but no record exists in `@TNX_INV_HDR`. This indicates manual tampering or transaction rollback failure.

### 4.3 Invariant Cross-Checks (D01 - D03)
- **Query D01 (Key Format Violations)**: Must return **0 rows**. All AR records in `@TNX_INV_HDR` must strictly follow `"13:<DocEntry>"` or `"14:<DocEntry>"`.
- **Query D02 (Cross-Tenant Contamination)**: Must return **0 rows**. Confirms no records leaked between schemas.
- **Query D03 (Party Swap Verification)**:
  - For AP (`U_TYPE = 'AP'`), supplier is Taxilla sender and customer is SAP company.
  - For AR (`U_TYPE = 'AR'`), supplier is SAP company and customer is customer from `OINV`/`ORIN`.
