# 03. Comprehensive Test Plan & Operational Verification

> **Document Status**: Production-Verified  
> **Source Solution**: `HangfireTemplate -MOBH\HangfireTemplate.slnx`  
> **Truth Verification**: All unit tests, diagnostic commands, preconditions, and SQL queries reflect the physical code in `HangfireTemplate.Tests\Program.cs`, `ARInvoiceSyncManager.cs`, `TenantGuard.cs`, and `DatabaseCreation.vb`.

---

## 1. Test Strategy Overview

The verification strategy consists of three concentric layers:
1. **Automated Unit & Golden Master Tests** (`HangfireTemplate.Tests`): 53 regression, safety, and invariant tests executing locally without network dependencies.
2. **Read-Only Pre-flight Diagnostics** (`HangfireTemplate.Diagnostics`): Non-mutating verification tools (`config-check`, `health`, `preflight`, `reconcile`, `logs --errors 206`, `serverrun`) to validate live schema readiness and connectivity.
3. **Staged Live Integration Tests (T01 - T22)**: End-to-end execution on real SAP HANA test tenant databases (`TEST_BIN_HAIDER_HOSPITALITY_EINV`, `TEST_MOBH_RE_EINV`).

---

## 2. Automated Unit Test Catalog (53 Tests)

Execute via command line:
```powershell
& "C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.Tests\bin\Debug\HangfireTemplate.Tests.exe"
```

| Test Name | File & Line | What It Proves |
|---|---|---|
| `Invoice_1002131702_ARINV_10007059_MapsAndValidates` | `Program.cs:72` | Standard Peppol UBL 2.1 Invoice XML correctly parses, populates header and lines, and satisfies UDO constraints. |
| `Invoice_1002131702_ARINV_10001580_MapsAndValidates` | `Program.cs:73` | Alternative invoice XML with distinct currency and tax categories maps without data loss. |
| `CreditNote_1002131702_ARCRN_17_MapsAndValidates` | `Program.cs:74` | Credit Memo UBL 2.1 XML maps correctly, setting `U_DocType = 'CreditNote'`. |
| `NclobFieldsOver20kCharsNotTruncated` | `Program.cs:75` | NCLOB fields (`U_XML`, `U_Note`) exceeding 20,000 characters are preserved completely without truncation. |
| `SanitizePayloadAndSapErrorParsing` | `Program.cs:76` | Logs sanitize raw payloads (masking secrets), and Service Layer error JSON formats are parsed accurately. |
| `RetryBackoffExhaustionAndSummaryAccuracy` | `Program.cs:77` | Proves exponential backoff delays (5m, 10m, 20m, 40m) and permanent failure transition after 5 attempts. |
| `ConfigPrecedenceAndBaseUrlDerivation` | `Program.cs:78` | Validates configuration inheritance: Tenant Context -> `@TNX_INVF` -> `Web.config`. |
| `ConfigMissingValueErrorExcludesSecrets` | `Program.cs:79` | Error messages for missing configuration keys never log cleartext credentials. |
| `NoHardcodedSecretsOrEnvLiteralsInSourceFiles` | `Program.cs:80` | Scans all C# files ensuring zero hardcoded passwords or sensitive production endpoints. |
| `DetectDocumentKindAllThreeMethods` | `Program.cs:81` | Verifies detection of Invoice vs CreditNote across all 3 methods: root element, SBDH Type, and InvoiceTypeCode. |
| `ProcStatusSwitchOnAndOffForInvoiceAndCreditNote`| `Program.cs:82` | When `SetProcStatus=false`, `U_PROCSTS` is omitted; when `true`, `U_PROCSTS='N'` is populated. |
| `CentralLoggingRedactionFallbackRollingAndRetention`| `Program.cs:83`| Proves password masking, rolling at 20 MB, and purge of logs older than 30 days in `C:\10XLogs\`. |
| `FakeFullSyncRunEmitsCorrelatedSteps` | `Program.cs:84` | Asserts every document log entry carries correlated `RunId`, `DocRef`, and `TxId`. |
| `ServiceLayerLoginTrimmingAndDiagnosticsOnFailure`| `Program.cs:85`| Trims trailing slashes in Service Layer URLs and emits diagnostic details on login failure. |
| `DatabaseWiseLogSeparationAndThreadSafety` | `Program.cs:86` | Verifies multi-threaded logging across distinct databases routes to separate files without cross-contamination. |
| `ArInvoicePayloadMappingNoPartySwap` | `Program.cs:87` | Outbound AR Invoice payload mapping **strictly preserves** supplier and customer parties (no swap). |
| `ArCreditNotePayloadMappingNoPartySwap` | `Program.cs:88` | Outbound AR Credit Memo payload mapping preserves parties and sets `U_TYPE = 'AR'`. |
| `ArSyncDuplicateDetectionAndClamping` | `Program.cs:89` | Verifies field lengths in `HeaderFieldMaxLengths` (`U_TYPE`=15, `U_SAPID`=200, `U_PROCSTS`=1, `U_PROCMSG`=254). |
| `ArDocEntry17InvoiceAndCreditMemoDoNotCollide` | `Program.cs:90` | Proves Invoice 17 (`"13:17"`) and Credit Memo 17 (`"14:17"`) generate distinct keys and isolated retry files. |
| `ArDuplicateIgnoresApRowsAndNonArRows` | `Program.cs:91` | Duplicate check for AR ignores AP rows in `@TNX_INV_HDR` where `U_TYPE = 'AP'`. |
| `ApGoldenMasterRegression_InvoiceAndCreditNoteByteIdentical`| `Program.cs:92`| Asserts current AP payload output is **100% byte-identical** to original frozen pre-AR release (`HEAD`). |
| `TenantsConfigParsingAndValidation` | `Program.cs:93` | Validates XML parsing of `tenants.config`, checking required attributes and rejecting duplicate tenant IDs. |
| `LegacySingleTenantFallback` | `Program.cs:94` | When `TenantLoopEnabled = false`, engine reverts to legacy single-tenant mode seamlessly. |
| `TenantLoopContinuesAfterException` | `Program.cs:95` | A failure in Tenant 1 logs an error but does not prevent Tenant 2 from processing. |
| `PerTenantTimeoutStopsCleanly` | `Program.cs:96` | Exceeding `timeoutMinutes` triggers cancellation for that tenant without crashing the process. |
| `TenantGuardFailureAbortsTenantOnly` | `Program.cs:97` | Mismatched schema triggers `TenantGuardException`, aborting only the mismatched tenant. |
| `TenantReadinessCheckMissingFieldsSkipsTenant` | `Program.cs:98` | Missing CUFD fields marks tenant `TENANT_NOT_READY` and safely skips document processing. |
| `PerTenantLogAndRetryFilePathsNeverCollide` | `Program.cs:99` | Asserts retry files and log paths are completely distinct across all tenants. |
| `ZeroPasswordOrConnStringPwdInAnyLogOutput` | `Program.cs:100` | Re-checks log outputs ensuring all connection strings and passwords are redacted (`***REDACTED***`). |
| `TwoTenantIsolationGuaranteesZeroCrossDatabasePollution`| `Program.cs:101`| Proves two concurrent tenants operate on isolated connections, logging contexts, and retry states. |
| `SampleTenantsHanaConnectionStringBuilderCurrentSchema`| `Program.cs:102`| Validates all sample tenant connection strings match `CurrentSchema == companyDb`. |
| `DocTypeCodeSemanticsAndStartupWarning` | `Program.cs:103` | Validates that `docTypeCode` only accepts `"AP"` or `"AR"` and rejects invalid composite strings. |
| `CooperativeCancellationFinishesDocumentAndTenantAStopsBeforeTenantB`| `Program.cs:104`| Proves tenant cancellation finishes the current document before stopping and advancing to next tenant. |
| `ArFlagColumnNames` | `Program.cs:105` | Asserts exact column names `U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG` on `OINV` and `ORIN`. |
| `ArDirectUpdateSqlTargetsOnlyArSyncColumnsAndSingleDocEntry`| `Program.cs:106`| Verifies direct UPDATE query targets only sync flag columns and filters by single `DocEntry`. |
| `TenantReadinessSqlText` | `Program.cs:107` | Verifies readiness query text uses correct HANA quotes and CUFD column aliases. |
| `TenantPlaceholderCredentialsSkippedWithErrorAndDashboardNotConfigured`| `Program.cs:108`| Tenants with `"CHANGE_ME"` are skipped with clear warnings and marked not ready. |
| `HttpTimeoutsAndTlsConfiguration` | `Program.cs:109` | Validates 100s timeout, 300s read/write timeout, and TLS 1.2 enforcement. |
| `SelectOnlyWrapperRejectsNonSelectStatements` | `Program.cs:110` | Proves `ReadOnlyHanaCommand` rejects INSERT, UPDATE, DELETE, DROP, ALTER, and CALL. |
| `NoWriteTransportDecoratorRefusesDataPostAndPatch` | `Program.cs:111` | Proves `NoWriteTransportDecorator` rejects UDO post and flag patch requests. |
| `LogParserBothFormats` | `Program.cs:112` | Verifies parser handles both standard pipe format and legacy timestamped log formats. |
| `CufdPreflightComparisonFakeCufdData` | `Program.cs:113` | Validates preflight comparison detecting missing UDFs and field length mismatches against CUFD. |
| `CrossDbContaminationDetector` | `Program.cs:114` | Detects log lines where `DATABASE` tag does not match file origin. |
| `SecretsDetectorInLogs` | `Program.cs:115` | Detects unredacted Bearer tokens or connection string passwords in logs. |
| `ArFailsafeLeavesFlagUnchangedAndRecordsRetryState` | `Program.cs:2720`| On database failsafe (`error-failsafe`), AR sync **never sets 'D'**, leaves flag unchanged, and records retry. |
| `ApFailsafeSkipsDocumentAndDoesNotClearRetryState` | `Program.cs:2773`| On AP failsafe (`error-failsafe`), document is skipped but retry state is **preserved** (not cleared). |
| `Ten01_PerTenantArRetryStatePath` | `Program.cs:2817`| AR retry state resolves via `_tenant.ResolveRetryStateFilePath()`, completely isolated per tenant directory. |
| `Ten02AndTen03_ArSyncValidatesTenantGuardBeforeProcessingAndBeforeUpdate`| `Program.cs:2828`| Proves AR sync validates schema and CUFD readiness before processing and before direct HANA UPDATE. |
| `Hf01_ToggleSyncStateResumesArJobWhenArEnabled` | `Program.cs:2868`| Resuming sync from dashboard re-registers both `sync-all-incoming-ap-documents` and `sync-all-ar-documents`. |
| `Log01_DashboardLogTailCappedAtTwoMegabytes` | `Program.cs:2884`| Dashboard log reader caps files larger than 2 MB to the last 2 MB tail, emitting truncation notice. |
| `Hf02_TenantCycleLockTimeoutDerivationAndMutualExclusion`| `Program.cs:2916`| Dynamic timeout calculation derives `sum(timeout) + 5m` (clamped min 1800s) with mutual exclusion. |
| `Sql02_ClampLimitAndLimitParameter` | `Program.cs:2956`| Validates `ClampLimit` (1..1000, fallback 50) and parameterized `LIMIT ?` binding. |
| `DiagnosticsHardening_ValidateSelectOnly` | `Program.cs:2970`| Proves `ValidateSelectOnly` rejects embedded `;`, `FOR UPDATE`, `CALL/EXEC`, and non-SELECT CTEs. |

---

## 3. Pre-Requisites & Go-Live Checklist

Before activating multi-tenant or AR sync in production, execute each checklist step:

### Step 1: Run TenXFrameWork Add-On on Each Tenant DB
1. Open SAP Business One Client connected to the target company database.
2. Ensure the **TenXFrameWork** add-on connects and completes its metadata initialization stages.
3. Verify that `EnsureTaxillaSyncFields()` executed by checking `@TNX_DB`:
   ```sql
   SELECT "U_Version" FROM "@TNX_DB" WHERE "Code" = 'TAXILLA_SYNC';
   -- Expected: 'v1.0.0'
   ```

### Step 2: Verify CUFD Metadata Readiness
Execute the following verification query on each tenant DB:
```sql
SELECT "TableID", "AliasID", "TypeID", "EditSize"
FROM "CUFD"
WHERE ("TableID" = '@TNX_INV_HDR' AND "AliasID" IN ('TYPE', 'SAPID', 'PROCSTS'))
   OR ("TableID" IN ('OINV', 'ORIN') AND "AliasID" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG'))
ORDER BY "TableID", "AliasID";
```
*Expected Row Count*: Exactly **9 rows** (3 on `@TNX_INV_HDR`, 3 on `OINV`, 3 on `ORIN`).

### Step 3: Verify UDO Existence
```sql
SELECT "Code", "Name", "TableName", "LogTable"
FROM "OUDO"
WHERE "Code" = 'TNX_INV_UDO';
```
*Expected Result*: Exactly 1 row (`TableName = 'TNX_INV_HDR'`).

### Step 4: Service Layer & Network Verification
1. **DNS Resolution**: Confirm `saphana` or tenant host resolves from the Hangfire server:
   ```powershell
   Resolve-DnsName saphana
   ```
2. **Port Accessibility**: Test HANA port 30015 and Service Layer port 50000:
   ```powershell
   Test-NetConnection -ComputerName saphana -Port 30015
   Test-NetConnection -ComputerName saphana -Port 50000
   ```
3. **Service Layer Login Test**:
   ```powershell
   $body = @{ CompanyDB="TEST_BIN_HAIDER_HOSPITALITY_EINV"; UserName="manager"; Password="***" } | ConvertTo-Json
   Invoke-RestMethod -Uri "https://saphana:50000/b1s/v1/Login" -Method Post -Body $body -ContentType "application/json" -SkipCertificateCheck
   ```
   *Expected Result*: HTTP 200 OK returning `SessionId` and `Version`.

### Step 5: HANA Least-Privilege Diagnostic User
For read-only operations and the Diagnostics CLI tool, grant only:
```sql
CREATE USER HANGFIRE_DIAG PASSWORD "ComplexPass123!";
GRANT CATALOG READ TO HANGFIRE_DIAG;
GRANT SELECT ON SCHEMA "TEST_BIN_HAIDER_HOSPITALITY_EINV" TO HANGFIRE_DIAG;
GRANT SELECT ON SCHEMA "TEST_MOBH_RE_EINV" TO HANGFIRE_DIAG;
```

---

## 4. Staged Integration Test Script (T01 - T22)

### T01: Config-Check & Tenant Roster
- **Goal**: Validate `tenants.config` and `Web.config` syntax and connectivity rules without contacting SAP.
- **Action**: Run `HangfireTemplate.Diagnostics.exe config-check`.
- **Expected Result**: Reports configuration valid, lists all tenants, flags placeholder passwords as warnings.
- **Confirmation**: Console output `[CONFIG_CHECK DONE] Valid: True`.

### T02: Health Check on Single Tenant
- **Goal**: Verify live HANA, Service Layer, and CUFD metadata connectivity for one tenant.
- **Action**: Run `HangfireTemplate.Diagnostics.exe health --tenant SAMPLE1`.
- **Expected Result**: HANA connected, Service Layer connected, UDO exists, CUFD sync fields = 9/9.
- **Confirmation**: Report written to `DiagnosticsOutput\<timestamp>\health.md`.

### T03: CUFD Readiness Pass & Deliberately Missing Field Behavior
- **Goal**: Prove that `TenantGuard.CheckTenantReadiness` halts sync before processing when UDFs are missing.
- **Precondition**: Temporarily rename a test tenant's CUFD field or test against a fresh DB without add-on.
- **Action**: Run `HangfireTemplate.Diagnostics.exe serverrun --tenant TEST_INCOMPLETE`.
- **Expected Result**: Fails fast with status `NOT READY`, details missing fields; 0 documents processed.
- **Confirmation**: Grep log for `TENANT_NOT_READY`.

### T04: Preflight AP Inbound Dry-Run
- **Goal**: Test Taxilla API authentication, transaction list retrieval, and XML mapping without posting.
- **Action**: Run `HangfireTemplate.Diagnostics.exe preflight --tenant SAMPLE1 --ap --max 5`.
- **Expected Result**: Evaluates up to 5 documents; reports `WouldPost`, `WouldSkipDuplicate`, `WouldFail`. Zero DB writes.
- **Confirmation**: Console output `[AP] Evaluated=...`. Verify `@TNX_INV_HDR` row count unchanged.

### T05: Live Inbound AP Sync (First Document Post)
- **Goal**: Verify full end-to-end sync of one incoming e-invoice from Taxilla.
- **Action**: Enable tenant for AP (`docTypeCode="AP"`, `enabled="true"`). Trigger Hangfire job `sync-all-incoming-ap-documents`.
- **Expected Result**: Document processed successfully.
- **Confirmation**:
  - Log: `outcome=PROCESSED, createdCode=...`.
  - SQL: `SELECT COUNT(*) FROM "@TNX_INV_HDR" WHERE "U_InstId" = '1002131702_ARINV_10007059' AND "U_TYPE" = 'AP';` (Returns 1).
  - Child Lines: `SELECT COUNT(*) FROM "@TNX_INV_DTL" D JOIN "@TNX_INV_HDR" H ON D."DocEntry" = H."DocEntry" WHERE H."U_InstId" = '1002131702_ARINV_10007059';` (Returns >= 1).

### T06: AP Duplicate Handling on Subsequent Cycle
- **Goal**: Verify that re-running sync for the document in T05 skips without inserting duplicates.
- **Action**: Trigger Hangfire job `sync-all-incoming-ap-documents` again on next cycle.
- **Expected Result**: Document skipped due to duplicate detection.
- **Confirmation**:
  - Log: `outcome=SKIPPED_DUPLICATE, matchedKey=U_InstId:...`.
  - SQL: Ensure count in `@TNX_INV_HDR` remains exactly 1.

### T07: AP Failure, Exponential Backoff, and Reset
- **Goal**: Provoke safe failure, confirm retry state recording, verify backoff deferral, and test reset.
- **Action**:
  1. Temporarily point `UdoEndpoint` to a non-existent endpoint (e.g. `NON_EXISTENT_UDO`).
  2. Trigger AP sync.
- **Expected Result**: Post fails; `RecordRetryFailure` logs attempt 1/5 and sets 5-minute backoff.
- **Confirmation**:
  - File: Open `App_Data\<TenantId>\TaxillaSync_RetryState.json`, confirm `AttemptCount: 1`, `NextRetryUtc: +5 min`.
  - Next Immediate Run: Logs `outcome=DEFERRED (in backoff)`.
  - Reset: Delete `TaxillaSync_RetryState.json` (or remove the specific JSON key) and restore `UdoEndpoint`.

### T08: SAP Error -1000 & -1116 Handling
- **Goal**: Verify error parsing when Service Layer returns SAP errors.
- **Action**: Inspect historical error logs using `HangfireTemplate.Diagnostics.exe logs --days 30`.
- **Expected Result**: Diagnostic parser extracts SAP code `-1000` or `-1116` into structured report.
- **Confirmation**: View section `Top SAP Error Codes` in `DiagnosticsOutput\<timestamp>\logs_analysis.md`.

### T09: Preflight AR Outbound Dry-Run
- **Goal**: Dry-run scanning `OINV`/`ORIN` and validating UBL XML without modifying flags or UDO.
- **Action**: Run `HangfireTemplate.Diagnostics.exe preflight --tenant SAMPLE1 --ar --max 10`.
- **Expected Result**: Identifies pending documents, validates XML schema, simulates duplicate checks.
- **Confirmation**: Verify `OINV.U_ARSYNC` remains `'N'`.

### T10: AR Live Sync for One A/R Invoice (`OINV`)
- **Goal**: Sync one qualified A/R Invoice (`OINV`) to `@TNX_INV_HDR` (`U_TYPE='AR'`).
- **Action**: Ensure one invoice in `OINV` has `U_ARSYNC = 'N'`, `U_STATUS = 'SUCCESS'`, and `U_XML` populated. Trigger `sync-all-ar-documents`.
- **Expected Result**: Invoice posted to `@TNX_INV_HDR` with `U_TYPE='AR'`, `U_SAPID='13:{DocEntry}'`; `OINV.U_ARSYNC` updated to `'Y'`.
- **Confirmation**:
  - SQL: `SELECT "U_ARSYNC", "U_ARSYNCDT" FROM "OINV" WHERE "DocEntry" = <DocEntry>;` (Returns `'Y'`, today's date).
  - SQL: `SELECT "DocEntry" FROM "@TNX_INV_HDR" WHERE "U_TYPE" = 'AR' AND "U_SAPID" = '13:<DocEntry>';` (Returns 1 row).

### T11: AR Live Sync for One A/R Credit Memo (`ORIN`)
- **Goal**: Sync one qualified A/R Credit Memo (`ORIN`) to `@TNX_INV_HDR` (`U_TYPE='AR'`).
- **Action**: Ensure one credit memo in `ORIN` has `U_ARSYNC = 'N'`, `U_STATUS = 'SUCCESS'`, and valid `U_XML`. Trigger `sync-all-ar-documents`.
- **Expected Result**: Credit memo posted with `U_TYPE='AR'`, `U_SAPID='14:{DocEntry}'`; `ORIN.U_ARSYNC` updated to `'Y'`.
- **Confirmation**: Check `ORIN.U_ARSYNC = 'Y'` and `@TNX_INV_HDR.U_SAPID = '14:<DocEntry>'`.

### T12: Invoice DocEntry Equals Credit Memo DocEntry Case
- **Goal**: Verify that Invoice DocEntry 17 and Credit Memo DocEntry 17 never collide.
- **Action**: Covered by unit test `ArDocEntry17InvoiceAndCreditMemoDoNotCollide` (`Program.cs:90`). Live check: sync `OINV` DocEntry 17 and `ORIN` DocEntry 17.
- **Expected Result**: Both exist simultaneously in `@TNX_INV_HDR` as `"13:17"` and `"14:17"`.
- **Confirmation**: `SELECT "U_SAPID", "U_TYPE" FROM "@TNX_INV_HDR" WHERE "U_SAPID" IN ('13:17', '14:17');` (Returns exactly 2 rows).

### T13: AR Duplicate Detection (Flag 'D')
- **Goal**: Verify that an AR document already in `@TNX_INV_HDR` gets flagged `'D'` on `OINV`/`ORIN` without duplicate posting.
- **Action**: Reset `OINV.U_ARSYNC = 'N'` for an invoice that already exists in `@TNX_INV_HDR`. Trigger AR sync.
- **Expected Result**: Duplicate detected via `IsArDocumentDuplicateInternal`. Document is flagged with `U_ARSYNC = 'D'` and retry state cleared.
- **Confirmation**:
  - Log: `outcome=SKIPPED_DUPLICATE, matchedKey=U_SAPID:13:<DocEntry>`.
  - SQL: `SELECT "U_ARSYNC", "U_ARSYNCMSG" FROM "OINV" WHERE "DocEntry" = <DocEntry>;` (Returns `U_ARSYNC = 'D'`).

### T14: AR Failure Handling (Flag 'F')
- **Goal**: Verify that a malformed XML or Service Layer failure flags `OINV.U_ARSYNC = 'F'` and records retry state.
- **Action**: Set `OINV.U_XML` to invalid XML string `<bad>xml` on a test document with `U_ARSYNC = 'N'`. Trigger AR sync.
- **Expected Result**: Exception caught; `UpdateDocSyncFlag` sets `U_ARSYNC = 'F'`, `U_ARSYNCMSG = ex.Message`. Retry failure recorded.
- **Confirmation**: `SELECT "U_ARSYNC", "U_ARSYNCMSG" FROM "OINV" WHERE "DocEntry" = <DocEntry>;` (Returns `'F'`).

### T15: Duplicate-Check-Unavailable Failsafe
- **Goal**: Verify that if HANA duplicate check fails, `U_ARSYNC` is **NOT** set to `'D'` and retry state is recorded.
- **Action**: Covered by unit test `ArFailsafeLeavesFlagUnchangedAndRecordsRetryState` (`Program.cs:2720`).
- **Expected Result**: Failsafe increments `failed`, records retry state with `"duplicate check unavailable"`, and leaves `U_ARSYNC` unchanged.
- **Confirmation**: Assert `U_ARSYNC` remains unchanged on source table.

### T16: Two Tenants Isolation & TenantGuard Schema Mismatch
- **Goal**: Verify complete isolation across two tenants and verify that a mismatched `CurrentSchema` halts processing.
- **Action**:
  1. Configure Tenant 1 (`TEST_BIN_HAIDER_HOSPITALITY_EINV`) and Tenant 2 (`TEST_MOBH_RE_EINV`) in `tenants.config`.
  2. In Tenant 2, deliberately set `CurrentSchema=WRONG_SCHEMA;` while `companyDb="TEST_MOBH_RE_EINV"`.
  3. Run sync.
- **Expected Result**: Tenant 1 processes normally. Tenant 2 is aborted immediately by `TenantGuard.ValidateHanaConnection` with `TENANT_GUARD_FAIL`.
- **Confirmation**: Check logs: Tenant 1 completes; Tenant 2 logs `TENANT_GUARD_FAIL: Schema mismatch`. Zero cross-talk.

### T17: Per-Tenant Timeout & Cooperative Stop
- **Goal**: Verify that when a tenant exceeds `timeoutMinutes`, it finishes its current document and exits cleanly.
- **Action**: Covered by unit tests `PerTenantTimeoutStopsCleanly` (`Program.cs:96`) and `CooperativeCancellationFinishesDocumentAndTenantAStopsBeforeTenantB` (`Program.cs:104`).
- **Expected Result**: Loop checks cancellation token between documents, logs `TENANT_CANCELED`, and advances to next tenant.

### T18: Enable / Disable a Tenant
- **Goal**: Verify that setting `enabled="false"` in `tenants.config` skips tenant without application errors.
- **Action**: Set `enabled="false"` on `SAMPLE2` in `tenants.config`. Trigger sync.
- **Expected Result**: `SAMPLE2` is skipped immediately. Log notes `Tenant 'SAMPLE2' is disabled; skipping`.

### T19: Pause & Resume from Dashboard SyncControl
- **Goal**: Pause sync from dashboard and verify recurring jobs are removed; resume and verify both AP and AR jobs are registered.
- **Action**:
  1. Navigate to `/Home` on the web dashboard.
  2. Click **Pause Sync**.
  3. Click **Resume Sync**.
- **Expected Result**:
  - On Pause: Hangfire recurring job `sync-all-incoming-ap-documents` removed.
  - On Resume: Both `sync-all-incoming-ap-documents` and `sync-all-ar-documents` registered with `*/5 * * * *`.
- **Confirmation**: Verify in Hangfire dashboard (`/hangfire/recurring`).

### T20: Rollback to Single-Tenant Mode (`TenantLoopEnabled = false`)
- **Goal**: Verify immediate rollback switch.
- **Action**: Set `<add key="TenantLoopEnabled" value="false" />` in `Web.config`.
- **Expected Result**: Engine ignores `tenants.config` and runs exclusively against single tenant defined in `HanaConnection` and `appSettings`.
- **Confirmation**: Log emits `TenantLoopEnabled is false; using legacy single-tenant configuration`.

### T21: Application Pool Recycle Mid-Cycle
- **Goal**: Verify system behavior when IIS AppPool recycles during document processing.
- **Action**: Trigger sync batch; recycle IIS AppPool while documents are in flight.
- **Expected Result**: On next cycle, un-synced documents remain pending; already synced documents are caught by duplicate check. Zero duplicate rows in `@TNX_INV_HDR`.
- **Confirmation**: Run `HangfireTemplate.Diagnostics.exe reconcile --all`. Discrepancy counts remain 0.

### T22: Clean-Up of Test Data
- **Goal**: Safely clean test data on a TEST database without leaving residue.
- **Action**:
  1. To re-queue an AR invoice for testing:
     ```sql
     UPDATE "OINV" SET "U_ARSYNC" = 'N', "U_ARSYNCDT" = NULL, "U_ARSYNCMSG" = NULL WHERE "DocEntry" = <TestDocEntry>;
     ```
  2. To remove test UDO row on a TEST database:
     ```sql
     DELETE FROM "@TNX_INV_DTL" WHERE "DocEntry" IN (SELECT "DocEntry" FROM "@TNX_INV_HDR" WHERE "U_SAPID" = '13:<TestDocEntry>');
     DELETE FROM "@TNX_INV_HDR" WHERE "U_SAPID" = '13:<TestDocEntry>';
     ```
  3. To reset retry state: Delete corresponding entry in `App_Data\<TenantId>\TaxillaSync_RetryState.json`.

---

## 5. How to Select Qualified AR Test Documents

To pick real, safe test invoices and credit memos in a TEST company database, run:

```sql
-- Find 5 eligible A/R Invoices for testing
SELECT TOP 5 
    "DocEntry", "DocNum", "DocDate", "ObjType", "CardCode", "CardName", "DocTotal",
    IFNULL("U_STATUS1", IFNULL("U_STATUS", '')) AS "STATUS",
    IFNULL("U_ARSYNC", 'N') AS "ARSYNC",
    LENGTH("U_XML") AS "XmlLength"
FROM "OINV"
WHERE IFNULL("U_XML", '') <> ''
  AND IFNULL("U_ARSYNC", 'N') IN ('N', 'F')
  AND IFNULL("CANCELED", 'N') = 'N'
  AND (UPPER(IFNULL("U_STATUS1", '')) = 'SUCCESS' OR UPPER(IFNULL("U_STATUS", '')) = 'SUCCESS')
  AND "DocDate" >= ADD_DAYS(CURRENT_DATE, -30)
ORDER BY "DocEntry" DESC;

-- Find 5 eligible A/R Credit Memos for testing
SELECT TOP 5 
    "DocEntry", "DocNum", "DocDate", "ObjType", "CardCode", "CardName", "DocTotal",
    IFNULL("U_STATUS1", IFNULL("U_STATUS", '')) AS "STATUS",
    IFNULL("U_ARSYNC", 'N') AS "ARSYNC",
    LENGTH("U_XML") AS "XmlLength"
FROM "ORIN"
WHERE IFNULL("U_XML", '') <> ''
  AND IFNULL("U_ARSYNC", 'N') IN ('N', 'F')
  AND IFNULL("CANCELED", 'N') = 'N'
  AND (UPPER(IFNULL("U_STATUS1", '')) = 'SUCCESS' OR UPPER(IFNULL("U_STATUS", '')) = 'SUCCESS')
  AND "DocDate" >= ADD_DAYS(CURRENT_DATE, -30)
ORDER BY "DocEntry" DESC;
```

---

## 6. Test Results Sheet Template

| Case ID | Test Description | Target Tenant / DB | Executed By | Timestamp | Expected Outcome | Actual Outcome | Status (PASS/FAIL) | Evidence / Log File |
|---|---|---|---|---|---|---|---|---|
| **T01** | Config-Check & Roster | All Tenants | | | Valid=True, 0 Errors | | | Console / `config_check.json` |
| **T02** | Single Tenant Health | `TEST_BIN_HAIDER` | | | HANA=OK, SL=OK, UDO=OK, CUFD=9/9 | | | `health_TEST_BIN_HAIDER.md` |
| **T03** | Missing CUFD Readiness | Incomplete DB | | | Tenant skipped (`TENANT_NOT_READY`) | | | Log grep `TENANT_NOT_READY` |
| **T04** | Preflight AP Dry-Run | `TEST_BIN_HAIDER` | | | Evaluated 5 docs, 0 writes | | | `preflight_TEST_BIN_HAIDER.md`|
| **T05** | AP Inbound Live Sync | `TEST_BIN_HAIDER` | | | Document in `@TNX_INV_HDR` & DTL | | | `@TNX_INV_HDR` DocEntry query |
| **T06** | AP Duplicate Skip | `TEST_BIN_HAIDER` | | | `SKIPPED_DUPLICATE`, count=1 | | | Log grep `SKIPPED_DUPLICATE` |
| **T07** | AP Retry & Backoff | `TEST_BIN_HAIDER` | | | Attempt 1/5 recorded, deferred | | | `TaxillaSync_RetryState.json` |
| **T08** | SAP Error Handling | `TEST_BIN_HAIDER` | | | Error parsed, no crash | | | Diagnostics `logs` report |
| **T09** | Preflight AR Dry-Run | `TEST_BIN_HAIDER` | | | Evaluated docs, flags unchanged | | | Preflight report |
| **T10** | AR Live Invoice Sync | `TEST_BIN_HAIDER` | | | `OINV.U_ARSYNC='Y'`, UDO created | | | SQL `OINV` & `@TNX_INV_HDR` |
| **T11** | AR Live Credit Memo | `TEST_BIN_HAIDER` | | | `ORIN.U_ARSYNC='Y'`, UDO created | | | SQL `ORIN` & `@TNX_INV_HDR` |
| **T12** | DocEntry 17 Key Isolation | `TEST_BIN_HAIDER` | | | Keys `"13:17"` & `"14:17"` coexist | | | SQL `@TNX_INV_HDR` |
| **T13** | AR Duplicate Flag 'D' | `TEST_BIN_HAIDER` | | | Flag `'D'` set, 0 new UDO rows | | | SQL `OINV.U_ARSYNC = 'D'` |
| **T14** | AR Failure Flag 'F' | `TEST_BIN_HAIDER` | | | Flag `'F'` set, message recorded | | | SQL `OINV.U_ARSYNC = 'F'` |
| **T15** | DB Unavailable Failsafe | Simulated | | | Flag unchanged, retry recorded | | | Unit test / retry file |
| **T16** | Two Tenants Isolation | Multi-Tenant | | | Isolated DBs, no pollution | | | Logs & schema audit |
| **T17** | Tenant Timeout Stop | Multi-Tenant | | | Finishes doc, stops cleanly | | | Log grep `TENANT_CANCELED` |
| **T18** | Enable / Disable Tenant | `SAMPLE2` | | | Disabled tenant skipped | | | Log grep `is disabled` |
| **T19** | Dashboard Pause / Resume | Web UI | | | Jobs paused and resumed | | | Hangfire `/hangfire/recurring` |
| **T20** | Rollback Switch | Web.config | | | Runs legacy tenant mode | | | Log grep `legacy single-tenant`|
| **T21** | AppPool Recycle Mid-Run | IIS | | | Resumes safely, 0 duplicates | | | Diagnostics `reconcile` |
| **T22** | Test Data Clean-Up | `TEST_BIN_HAIDER` | | | Rows removed, state reset | | | SQL verification |

---

## 7. Production Go / No-Go Decision Gate

Do **NOT** promote to production unless ALL following criteria are met:
1. **Automated Tests**: 100% pass across all 53 unit tests (`Executed 53 tests, 53 passed, 0 failed`).
2. **Metadata Readiness**: `CUFD` sync field verification returns exactly 9 rows for every enabled tenant database.
3. **Connectivity & Latency**: `serverrun` reports `Health` roundtrip latency < 500 ms for HANA and < 1500 ms for Service Layer across all production nodes.
4. **Reconciliation Cleanliness**: Running `reconcile` on all existing databases reports **0** flagged `Y` missing in UDO, and **0** orphaned child line headers.
5. **Clean 24-Hour Trial**: System executes 24 consecutive hours on test tenants with:
   - Zero `TENANT_GUARD_FAIL` exceptions.
   - Zero unhandled crash recycles (`UnfinishedRuns = 0`).
   - Zero schedule gaps > 6 minutes (`ScheduleGaps = 0`).
   - All eligible test documents transitioning to `U_ARSYNC = 'Y'` or documented `'D'`.
