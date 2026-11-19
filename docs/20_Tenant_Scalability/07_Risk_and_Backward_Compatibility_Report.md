# 07. Risk and Backward Compatibility Report

## 1. Executive Summary

Maintaining **100% backward compatibility** is an inviolable requirement for this solution. 

The existing 5-tenant functionality—as well as legacy single-tenant operation—must continue to operate without disruption. No business logic, no XML-to-UDO field mappings, no duplicate check rules, and no retry policies may be altered or broken.

This report catalogs all architectural invariants, evaluates every risk associated with scaling to 20 tenants, and outlines specific safeguards to guarantee seamless continuity.

---

## 2. Invariants Checklist (Functionality That Must Remain Unchanged)

| Functional Domain | Invariant Rule | Verification Method | Status |
| :--- | :--- | :--- | :--- |
| **SAP B1 UDO Mapping** | Field mappings for `@TNX_INV_HDR` and `@TNX_INV_DTLCollection` (U_UUID, U_InvNo, U_TYPE, U_DocTotal, etc.) must remain byte-identical. | Unit test: `ApGoldenMasterRegression_InvoiceAndCreditNoteByteIdentical` | **PROTECTED** |
| **Duplicate Prevention**| Pre-post checks against `U_UUID` and `U_InvNo` in `@TNX_INV_HDR` must remain active and unmodified. | Unit test: `ArSyncDuplicateDetectionAndClamping` | **PROTECTED** |
| **AR Flagging Rules** | Selection of `OINV`/`ORIN` documents (`U_XML` length > 0, `U_ARSYNC IN ('N', 'F')`) and update of `U_ARSYNC='Y'` must remain intact. | Unit test: `ArFlagColumnNames`, `ArDirectUpdateSqlTargetsOnlyArSyncColumnsAndSingleDocEntry` | **PROTECTED** |
| **Cron Scheduling** | Recurring job intervals must remain strictly 5 minutes (`*/5 * * * *`). | Verified in `Startup.cs` `CronExpression` | **PROTECTED** |
| **Sync Control (Pause)**| `/Home/SyncControl` must pause/resume all jobs; `SyncControlService.IsPaused` must be checked before execution. | Unit test: `Hf01_ToggleSyncStateResumesArJobWhenArEnabled` | **PROTECTED** |
| **Central Logging** | Central rolling log format in `C:\10XLogs\<Area>\` must maintain exact pipe-delimited schema and `[TENANT: x] [DATABASE: y]` tags. | Unit test: `CentralLoggingRedactionFallbackRollingAndRetention` | **PROTECTED** |
| **Dashboard Log Files**| `App_Data\<TenantId>\APInvoiceSyncLogs.txt` must receive per-tenant execution output. | Unit test: `PerTenantLogAndRetryFilePathsNeverCollide` | **PROTECTED** |
| **Legacy Fallback** | If `TenantLoopEnabled=false`, the system must fall back to `BuildLegacyTenant()` reading `web.config`. | Unit test: `LegacySingleTenantFallback` | **PROTECTED** |
| **Failure Backoff** | Connect/DNS failures must back off (1, 2, 4, 8, max 15m) without crashing other tenants. | Unit test: `TenantFailureTrackerRepeatedErrorsAndBackoff` | **PROTECTED** |
| **Credential Redaction**| Zero passwords or tokens may appear in logs or reports (`HanaConnectionFactory.Mask`). | Unit test: `ZeroPasswordOrConnStringPwdInAnyLogOutput` | **PROTECTED** |

---

## 3. Risk Assessment Matrix

| # | Risk Description | Probability | Impact | Mitigation Strategy |
| :---: | :--- | :---: | :---: | :--- |
| **R-01** | **Breach of 5-minute Schedule Window**<br>With 20 tenants running sequentially, total cycle time exceeds 300s, skipping subsequent cycles. | **HIGH** | **HIGH** | **Mitigated by Option A:** Sharding tenants into concurrent Hangfire background jobs (6 workers) reduces cycle time to ~60s. |
| **R-02** | **Head-of-Line Blocking**<br>One tenant hanging on network timeout (4 mins) stalls remaining 19 tenants. | **HIGH** | **HIGH** | **Mitigated by Option A:** Each tenant executes in its own Hangfire job. A timeout on Tenant 1 only consumes 1 worker thread; other 5 workers continue processing. |
| **R-03** | **Service Layer Worker Exhaustion**<br>Too many concurrent logins to SAP Service Layer causes HTTP 503 Service Unavailable. | **MEDIUM** | **HIGH** | Limit `HangfireWorkerCount` to **6 workers max**. Never launch 20 simultaneous Service Layer logins. |
| **R-04** | **SAP HANA Connection Spikes**<br>Multiple tenants querying the same SAP HANA host simultaneously exceeds connection limits. | **LOW** | **MEDIUM** | Transient connection model ensures connections are closed and returned to pool within 200–500ms of query completion. Max concurrent connections bounded to 6. |
| **R-05** | **Overlapping Runs for the Same Tenant**<br>A long-running tenant job is still processing when the next 5-minute dispatcher runs. | **MEDIUM** | **MEDIUM** | Preserved per-tenant in-process semaphores (`_tenantSyncSemaphores.GetOrAdd(tenantId)`). Overlapping runs skip cleanly with `RUN_LOCK_BUSY`. |
| **R-06** | **Cross-Tenant Context Contamination**<br>Thread switching in worker pool causes Tenant A's connection string or credentials to be used for Tenant B. | **VERY LOW** | **CRITICAL** | `TenantContext.Current` is stored in `AsyncLocal<TenantContext>`, ensuring strict isolation to the async task/thread. Explicit method parameter passing avoids reliance on static globals. |
| **R-07** | **Log Interleaving in Central Files**<br>Concurrent workers writing to `C:\10XLogs\` scramble lines. | **LOW** | **LOW** | `TenXLogger` already uses cross-process named Mutexes and thread locks (`_writeLock` in `TenXLogger.cs` line 348) ensuring line-atomic appends. |
| **R-08** | **Dashboard Index.cshtml Displaying Only Legacy Log**<br>`HomeController.Index` currently reads root `App_Data\APInvoiceSyncLogs.txt`, which is only updated in legacy mode. | **HIGH** | **LOW** | Update `HomeController.Index` to provide a tenant selector dropdown, reading `App_Data\<TenantId>\APInvoiceSyncLogs.txt` for the selected tenant. |

---

## 4. Breaking Changes Audit

- **Will existing `tenants.config` syntax break?**  
  **NO.** All existing attributes (`id`, `companyDb`, `hanaConnection`, `serviceLayerUrl`, etc.) remain 100% identical.
- **Will existing recurring job IDs break?**  
  **NO.** Job IDs `"sync-all-incoming-ap-documents"` and `"sync-all-ar-documents"` remain the primary recurring triggers.
- **Will SQL Server database schema require changes?**  
  **NO.** No tables, columns, or schemas are added or altered in SQL Server. Hangfire tables and `[Hangfire].[TNX_SyncControl]` remain unchanged.
- **Will SAP HANA database schema require changes?**  
  **NO.** Tables `@TNX_INV_HDR`, `@TNX_INV_DTL`, `OINV`, `ORIN`, and `@TNX_INVF` remain untouched.
- **Will deployment or IIS setup require changes?**  
  **NO.** The application continues to run in the same IIS Application Pool (`ASP.NET v4.0`, .NET Framework 4.7.2).

---

## 5. Rollback Strategy

In the event of any unexpected issue during production deployment of the 20-tenant enhancement:
1. **Instant Configuration Reversion:**  
   Set `<add key="HangfireWorkerCount" value="4" />` in `web.config` and disable non-essential tenants in `tenants.config` (`enabled="false"`).
2. **Feature Toggle Reversion:**  
   A dedicated feature toggle `<add key="TenantJobShardingEnabled" value="false" />` will be provided. When set to `false`, the code seamlessly falls back to the exact single-job sequential loop currently in production.
3. **Binary Rollback:**  
   Restore the pre-change DLL from the untouched backup directory `HangfireTemplate -MOBH_backup_20261115_0014`.
