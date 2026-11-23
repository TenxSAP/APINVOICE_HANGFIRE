# 05 - Troubleshooting Guide & Operations Runbook

This document is the definitive operational reference for maintaining, diagnosing, and resolving production incidents in the **HangfireTemplate -MOBH** multi-tenant e-invoicing synchronization system.

---

## 1. Error Catalog: Causes, Confirmation & Remediation

| Error Code / Symptom | Root Cause | Confirmation Method | Remediation Procedure |
| :--- | :--- | :--- | :--- |
| **SAP Error -1000**<br>`Property 'U_TYPE' of 'TNX_INV_UDO' is invalid` | The User-Defined Field `U_TYPE` was created on table `@TNX_INV_HDR` after the UDO `TNX_INV_UDO` was registered, or the UDO was not refreshed to recognize new child columns. | Run Query `A01` and `A02` in `04_DATA_CONFIRMATION.sql`. Check Service Layer response in `Hangfire_AR_Outbound_*.txt`. | 1. In SAP B1 Client, open *Tools &rarr; Customization Tools &rarr; User-Defined Objects Registration*.<br>2. Find `TNX_INV_UDO`.<br>3. Re-save/update the UDO to force SAP B1 to rebuild metadata schemas.<br>4. Restart Service Layer service (`systemctl restart b1s` on Linux or restart B1s service in Windows). |
| **SAP Error -1116**<br>`Unauthorized / Invalid Session` | Service Layer session cookie expired, credentials changed, or Service Layer node was restarted. | Grep log for `SERVICE_LAYER_LOGIN_FAIL` or HTTP 401. | 1. Verify `sapUser` and `sapPassword` in `tenants.config` (or `TaxillaSapUser`/`TaxillaSapPassword` in `Web.config`).<br>2. Test login directly via curl/Postman to `https://<host>:50000/b1s/v1/Login`.<br>3. Check if account is locked in SAP B1. |
| **SAP Error 206**<br>`Cannot add document / Field validation error` | Target table `@TNX_INV_HDR` has a mandatory field missing or character length constraint exceeded (e.g. `U_SAPID` > 200 chars). | Run `HangfireTemplate.Diagnostics.exe logs --errors 206`. Inspect serialized JSON payload in log before error. | 1. Inspect the field values in the payload against CUFD definitions (Query `A01`).<br>2. Ensure customer/vendor codes exist in `OCRD`.<br>3. Check currency and exchange rate validity for foreign currency invoices. |
| **HTTP 400 Bad Request** | Invalid JSON structure or data type mismatch sent to Service Layer endpoint. | Grep log for `HTTP 400` or inspect `U_ARSYNCMSG` in `OINV`. | 1. Verify JSON schema against Service Layer metadata (`/b1s/v1/$metadata`).<br>2. Confirm dates are ISO-8601 formatted (`yyyy-MM-ddTHH:mm:ssZ`).<br>3. Check numeric formatting (decimals must use `.` not `,`). |
| **HTTP 500 / 502 / 504** | SAP Service Layer backend crashed, connection timeout, or B1 server resource exhaustion. | Grep log for `System.Net.Http.HttpRequestException`. | 1. Check Service Layer server resource utilization (CPU/Memory).<br>2. Review Service Layer log file `b1s.log` on the SAP server.<br>3. The retry state machine will automatically retry after backoff (5, 10, 20 mins). |
| **Taxilla Auth / Stream Failure** | Taxilla API token expired, incorrect client secret, or inbound stream connection closed prematurely. | Grep `Hangfire_AP_Inbound_*.txt` for `TAXILLA_AUTH_FAIL` or `Stream read error`. | 1. Verify Taxilla credentials (`TaxillaClientId`, `TaxillaClientSecret`) in `Web.config`.<br>2. Verify Taxilla API endpoint connectivity via curl.<br>3. Restart the AP inbound sync cycle. |
| **`TENANT_NOT_READY`** | `TenantGuard.CheckTenantReadiness()` failed because mandatory UDFs (e.g., `U_ARSYNC`) are missing in CUFD or HANA connection failed. | Grep log for `[TENANT_NOT_READY]` or check Hangfire dashboard for `InvalidOperationException`. | 1. Run Query `A01` (`04_DATA_CONFIRMATION.sql`) to see which UDFs are missing.<br>2. In SAP B1, run the TenXFrameWork add-on (`EnsureTaxillaSyncFields()`) to auto-create missing fields.<br>3. Verify database user privileges. |
| **`RUN_LOCK_BUSY`** | Another thread or job instance is currently executing for the specified tenant. | Grep log for `[RUN_LOCK_BUSY]` with tenant identifier. | 1. Normal behavior when a previous cycle takes longer than 5 minutes (Hangfire overlapping protection).<br>2. If persistent across multiple hours, check for hung worker threads or restart the IIS Application Pool hosting Hangfire. |
| **`EXHAUSTED`** | Maximum retry attempts (default: 3) exceeded for a document. Sync is abandoned for this doc. | Query `C05` in `04_DATA_CONFIRMATION.sql`. Inspect `RetryState\<TenantId>\AR_*.json`. | 1. Identify underlying root cause from `"LastError"` property.<br>2. Fix source data in SAP B1 (`OINV`/`ORIN`).<br>3. Follow **Section 4: Retry Reset Procedure** below to re-queue the document. |
| **`error-failsafe`** | HANA DB error occurred during duplicate check query in `IsArDocumentDuplicate()`. System refused to guess. | Grep log for `[DUPLICATE_CHECK_FAILSAFE]` or `error-failsafe`. | 1. Document flag `U_ARSYNC` remains unchanged (never marked `'D'`).<br>2. Retry state records `"duplicate check unavailable"`.<br>3. Check HANA database connectivity and table `@TNX_INV_HDR` lock contention. |
| **`TENANT_LIMIT_EXCEEDED`** | `tenants.config` contains more than 20 enabled tenants (`TenantRegistry.MaxTenants = 20`). | Grep `C:\10XLogs\` for `TENANT_LIMIT_EXCEEDED` or check `SyncControl.cshtml` for amber banner. | 1. Review `tenants.config` and disable non-production or redundant tenants (`enabled="false"`).<br>2. Exactly the first 20 enabled tenants will be processed; tenant 21+ are skipped. |
| **`UUID_INVALID_FORMAT`** | AP XML contains a `<cbc:UUID>` element whose text is not a valid 36-character canonical GUID. | Grep `C:\10XLogs\TaxillaSync\` for `UUID_INVALID_FORMAT`. | 1. Expected audit log for non-canonical UUIDs from certain suppliers.<br>2. System preserves the exact raw XML value up to 50 characters in `U_UUID` with zero fallback to invoice number. |
| **`UUID_MISSING`** | AP XML completely lacks a `<cbc:UUID>` element. | Grep `C:\10XLogs\TaxillaSync\` for `UUID_MISSING`. | 1. Informs operator that supplier omitted UUID.<br>2. Payload stores empty/null in `U_UUID` without guessing or falling back to invoice number. |
| **`CYCLE_DEADLINE_STOP`** | Total tenant loop elapsed time exceeded the 540-second (9-minute) cooperative cycle budget. | Grep log for `CYCLE_DEADLINE_STOP` or `CYCLE_BUDGET_EXCEEDED`. | 1. Normal cooperative safety stop to prevent overlap with the next 10-minute cron cycle.<br>2. `TenantRotationManager` automatically resumes from the interrupted tenant on the subsequent cycle. |

---

## 2. Operational Checklists

### 2.1 Daily Operations Checklist (5-Minute Morning Audit)
1. **Hangfire Dashboard Health**:
   - Navigate to `http://<server-ip>:<port>/hangfire`.
   - Check **Servers**: Ensure active server heartbeat is within the last 60 seconds.
   - Check **Recurring Jobs**: Ensure `sync-all-incoming-ap-documents` and `sync-all-ar-documents` have `Next Execution` populated and `Last Execution` was successful.
   - Check **Failed Jobs**: Count should be 0. If non-zero, inspect failed job exceptions.
2. **Log File Inspection**:
   - Check `<LogPath>\Hangfire_AR_Outbound_<today>.txt` for errors:
     ```powershell
     Select-String -Path "C:\Logs\Hangfire_AR_Outbound_*.txt" -Pattern "\[ERROR\]", "\[FATAL\]" | Select-Object -Last 20
     ```
3. **Exhausted Retries Audit**:
   - Run Query `C05` from `04_DATA_CONFIRMATION.sql` in SAP HANA Studio.
   - Ensure count of `U_ARSYNC = 'E'` is 0.

### 2.2 Weekly Operations Checklist
1. **Log Disk Space Management**:
   - Archive or prune log files older than 30 days in `<LogPath>`.
2. **Retry Directory Cleanliness**:
   - Check `RetryState\` directory across all tenants. Resolved documents have their JSON files removed automatically. Investigate any lingering JSON files older than 7 days.
3. **Database Reconciliation Cross-Check**:
   - Run Query `C04` (OINV vs @TNX_INV_HDR cross-check).
   - Ensure 0 records show `MISSING_IN_UDO`.

---

## 3. Security & Password Rotation Runbook

Tenant credentials (HANA connection strings, Service Layer passwords, Taxilla secrets) are stored in `tenants.config`.

### 3.1 Encrypting Configuration Files (`aspnet_regiis`)
To protect database passwords and API secrets on Windows IIS hosts, use DPAPI configuration encryption:

1. Open an administrative PowerShell / Command Prompt.
2. Navigate to the .NET Framework directory:
   ```cmd
   cd C:\Windows\Microsoft.NET\Framework64\v4.0.30319
   ```
3. Run `aspnet_regiis` to encrypt the `<tenants>` section:
   ```cmd
   aspnet_regiis.exe -pef "tenants" "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH" -prov "DataProtectionConfigurationProvider"
   ```
4. Verify the `tenants.config` file now contains `<EncryptedData>` tags.

### 3.2 Decrypting Configuration Files for Maintenance
```cmd
aspnet_regiis.exe -pdf "tenants" "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
```

### 3.3 Tenant Password Rotation Procedure
When a HANA DB user password or SAP Service Layer user password changes:
1. Temporarily pause Hangfire recurring jobs via the Dashboard (`/hangfire/recurring` &rarr; *Select All &rarr; Trigger / Delete / Pause*).
2. Decrypt `tenants.config` (Section 3.2).
3. Update `hanaConnection` and/or `sapPassword` for the affected tenant in `tenants.config`.
4. Test connectivity using the Diagnostics tool:
   ```cmd
   HangfireTemplate.Diagnostics.exe preflight --tenant <TenantId>
   ```
5. Re-encrypt `tenants.config` (Section 3.1).
6. Resume Hangfire recurring jobs.

---

## 4. Document Reprocessing & Retry Reset Procedures

If an A/R document encountered an operational error (e.g. Service Layer was down or data was corrected), follow this two-step procedure to force reprocessing.

### 4.1 Step 1: Clear File-Based Retry State
Locate and delete the retry state JSON file for the target document:
```powershell
# Example for Invoice 10452 in tenant MOBH_PROD
Remove-Item "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\RetryState\MOBH_PROD\AR_13_10452.json" -Force
```

### 4.2 Step 2: Reset Source Document Flag in SAP HANA
Execute the following reset statement in SAP HANA Studio (syntax reviewed):

```sql
-- Reset A/R Invoice (ObjType 13) for re-sync
UPDATE "MOBH_PROD"."OINV"
SET 
    "U_ARSYNC" = 'P',
    "U_ARSYNCDT" = NULL,
    "U_ARSYNCMSG" = 'Reset for retry by operator'
WHERE "DocEntry" = 10452;

-- Reset A/R Credit Memo (ObjType 14) for re-sync
UPDATE "MOBH_PROD"."ORIN"
SET 
    "U_ARSYNC" = 'P',
    "U_ARSYNCDT" = NULL,
    "U_ARSYNCMSG" = 'Reset for retry by operator'
WHERE "DocEntry" = 5012;
```

On the next 5-minute Hangfire cycle, `ARInvoiceSyncJob` will pick up the document as pending (`'P'`).

---

## 5. Recommended SAP HANA Indexes (Performance Optimization)

> [!TIP]
> The following DDL statements are **recommended performance optimizations** for high-volume environments (10,000+ invoices/month). They optimize the duplicate check query and pending document polling.

```sql
-- 1. Index on @TNX_INV_HDR for fast duplicate check queries (IsArDocumentDuplicate)
-- Filtered duplicate check uses U_TYPE, U_SAPID, U_InstId, U_TransID
CREATE INDEX "IDX_TNX_INV_HDR_AR_DUP" 
ON "@TNX_INV_HDR" ("U_TYPE", "U_SAPID", "U_InstId", "U_TransID");

-- 2. Index on OINV for outbound polling filter
CREATE INDEX "IDX_OINV_ARSYNC_POLL" 
ON "OINV" ("U_ARSYNC", "EDocExportFormat", "DocEntry");

-- 3. Index on ORIN for outbound polling filter
CREATE INDEX "IDX_ORIN_ARSYNC_POLL" 
ON "ORIN" ("U_ARSYNC", "EDocExportFormat", "DocEntry");
```

---

## 6. Known Risks, Architectural Boundaries & Limitations

1. **Direct HANA Connection for Flag Updates**:
   - `ARInvoiceSyncManager` writes `U_ARSYNC`, `U_ARSYNCDT`, and `U_ARSYNCMSG` directly to `OINV`/`ORIN` via ADO.NET (`Sap.Data.Hana.HanaConnection`) rather than Service Layer.
   - *Risk*: Requires that the HANA user configured in `HanaConnection` has `UPDATE` privileges on `OINV` and `ORIN`.
2. **Service Layer Metadata Cache Delay**:
   - Adding a new UDF to SAP B1 does not immediately reflect in Service Layer if Service Layer is caching metadata.
   - *Mitigation*: Restart the SAP Service Layer daemon or call the Service Layer clear cache endpoint after metadata schema changes.
3. **Cooperative Cancellation Boundary**:
   - Cancellation tokens are evaluated **between documents**. If an individual document's HTTP request to Service Layer is blocked by a network dead-socket, the cancellation will take effect once the socket timeout (default: 100 seconds) expires.
4. **Tenant Concurrency Serialization**:
   - `TenantGuard` serializes execution **per tenant**. However, multiple different tenants can execute concurrently if Hangfire is configured with worker threads > 1.

---

## 7. Modular Operations Guides & HTML Portal Reference

For exhaustive 20-tenant operator procedures, step catalogues, and interactive troubleshooting guides:
- **Operator Runbook & SOP**: [01_OPERATOR_GUIDE/Tenant_Management_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Tenant_Management_Guide.md)
- **Configuration Dictionary**: [01_OPERATOR_GUIDE/Configuration_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Configuration_Guide.md)
- **Dashboard & Pause Controls**: [01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md)
- **Logging & PowerShell Scripts**: [02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md)
- **Interactive Offline Portal**: [HTML_PORTAL/troubleshooting.html](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/troubleshooting.html)
