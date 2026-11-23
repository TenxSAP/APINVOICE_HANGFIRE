# Architectural Evolution: Single Database to 20 Tenants

## 1. Executive Summary
The Hangfire-based SAP Business One and Taxilla e-invoicing synchronization solution has evolved across three major architectural milestones:
1. **Stage 1 (Single Database / Legacy):** Designed for a single SAP HANA database configured statically in `Web.config`. Any connection failure or error stalled the entire cycle.
2. **Stage 2 (Five Databases / Early Multi-Tenant):** Introduced initial multi-database capability with a static list. However, lack of cycle timeouts, fairness rotation, and schema isolation caused tenant starvation and cross-database risks.
3. **Stage 3 (Current 20-Tenant Resilient Design):** Production-grade multi-tenant architecture supporting up to 20 tenants with dynamic hot-reload (`tenants.config`), strict 20-tenant capacity guards, cooperative deadline budgeting (540s), fairness rotation, exponential connect backoff, physical schema guard verification (`TenantGuard`), dual ADONET/ODBC driver resolution, and comprehensive dashboard controls.

---

## 2. Stage-by-Stage Evolution Analysis

### Stage 1: Single Database (Legacy Architecture)
* **Configuration:** Entirely configured in `Web.config` appSettings (`HANAConnection`, `B1ServiceLayerUrl`, `SAPUser`, `SAPPwd`, `TaxillaDocTypeCode`).
* **Startup:** `Startup.cs` directly initialized Hangfire without validating database connectivity or storage latency.
* **Connection Handling:** Hardcoded connection string; no validation of database schema at runtime.
* **Job Execution:** `APInvoiceSyncJob` executed a single synchronous pass against the configured database.
* **Error Handling:** Unhandled exceptions propagated directly to Hangfire, causing the entire job to be marked `FAILED` with immediate automatic retries.
* **Logging:** Output was sent to a single unindexed text file (`APInvoiceSyncLogs.txt`) without structured timestamps, step correlation, or credential redaction.
* **Limitations:** Unable to scale beyond one company; configuration changes required full IIS application pool recycles.

---

### Stage 2: Five Databases (Initial Multi-Database)
* **Configuration:** Introduced basic `<tenants>` section in `Web.config` or an external configuration file supporting up to 5 databases.
* **Tenant Loading:** Loaded statically at startup. Changes still required application restarts.
* **Loop Execution:** A basic sequential `foreach` loop processed databases in fixed order (Database 1 -> Database 5).
* **Failure Handling:** A timeout or connection failure on Database 1 blocked execution, delaying or starving Databases 2 through 5.
* **Logging:** Basic logging separation, but logs were still prone to lock contention and lacked execution stage tracking.
* **Limitations:**
  - Lack of cycle deadlines allowed long-running syncs to exceed the 10-minute recurring schedule.
  - Lack of rotation meant Database 5 was repeatedly starved if earlier databases experienced delays.
  - No verification that the active HANA connection matched the expected tenant schema.

---

### Stage 3: Current 20-Tenant Design (Production Resilient Engine)
The current solution re-architects the synchronization engine for enterprise resilience:
* **Dynamic Configuration (`tenants.config`):** Isolated from `Web.config` with `restartOnExternalChanges="false"`. Monitored via `File.GetLastWriteTimeUtc`, enabling hot-reloading on the next 10-minute cycle without application pool recycling (`TenantRegistry.cs:326-344`).
* **Strict Capacity Enforcement:** `MaxTenants = 20` hardcoded guard (`TenantRegistry.cs:14`). If more than 20 enabled tenants are configured, an amber alert banner is raised on the dashboard, and only the first 20 enabled tenants are processed (`TenantRegistry.cs:524-538`).
* **Resilient Fallback:** If `tenants.config` suffers XML syntax corruption, the engine logs `TENANTS_LOAD`, presents a danger alert banner on the dashboard, and continues running on the **last known good configuration** (`TenantRegistry.cs:357-366`).
* **Cooperative Cycle Deadline (540s):** Capped at 9 minutes (`CycleBudgetSeconds = 540`). Before starting each tenant, elapsed cycle time is evaluated. If the budget is exhausted, remaining tenants are marked `NOT REACHED` and the cycle terminates gracefully (`APInvoiceSyncJob.cs:169-189`).
* **Fairness Rotation (`TenantRotationManager.cs`):** Tracks the completion index of each cycle. If Cycle 1 stops at Tenant 12 due to deadline exhaustion, Cycle 2 automatically starts at Tenant 13, eliminating tenant starvation.
* **Exponential Connect Backoff (`TenantFailureTracker.cs`):** Network, DNS, or driver failures place the failing tenant into exponential backoff (1m, 2m, 4m, 8m, 15m). Backed-off tenants are skipped in 0ms, protecting healthy tenants.
* **Physical Schema Guard (`TenantGuard.cs`):** Before executing any queries or Service Layer calls, `TenantGuard.ValidateHanaConnection` executes `SELECT CURRENT_SCHEMA FROM DUMMY` and throws `TenantGuardException` if the active schema does not match `tenant.CompanyDb` (`TenantGuard.cs:28-60`).
* **Dual-Mode Driver Auto-Matching (`HanaConnectionFactory.cs`):** Queries registry for installed ODBC drivers and auto-matches 32-bit `HDBODBC32` and 64-bit `HDBODBC` based on the host IIS worker process bitness (`HanaConnectionFactory.cs:66-96`).
* **Startup Storage Resilience:** Probes SQL Server storage (`SELECT 1`, 5s timeout). If SQL Server is starting up or unreachable, launches a background resilience loop (5s, 10s, 30s, 60s) without crashing IIS (`Startup.cs:109-119, 161-185`).
* **Operator Service Controls:** Dedicated `SyncControl.cshtml` portal with One-Click Stop/Start (`App_Data/service_state.json`), global pause, per-tenant pause, and real-time readiness status.

---

## 3. Comprehensive Architecture Comparison Matrix

| Architectural Feature | Stage 1 (Single Database) | Stage 2 (5 Databases) | Stage 3 (Current 20-Tenant Design) | Source Verification |
| :--- | :--- | :--- | :--- | :--- |
| **Tenant Storage** | `Web.config` appSettings | `Web.config` or static file | `tenants.config` with `restartOnExternalChanges="false"` | `TenantRegistry.cs:323` |
| **Tenant Capacity Limit** | 1 Database | 5 Databases (unbounded) | **20 Tenants Maximum** (`MaxTenants = 20`) | `TenantRegistry.cs:14` |
| **Hot Reload Without Restart** | No (Recycle required) | No (Recycle required) | **Yes** (Monitors file write time) | `TenantRegistry.cs:326-344` |
| **Syntax Error Handling** | App crashes on boot | Sync crashes on boot | **Falls back to last known good configuration** | `TenantRegistry.cs:357-366` |
| **Tenant Execution Order** | Single run | Static order (1 -> 5) | **Dynamic fairness rotation** (`TenantRotationManager`) | `APInvoiceSyncJob.cs:107` |
| **Cycle Budget / Deadline** | None (could hang) | None (starvation risk) | **540 seconds (9 minutes) cooperative budget** | `APInvoiceSyncJob.cs:83, 169` |
| **Per-Tenant Timeout Cap** | Global HTTP timeout | Global HTTP timeout | `min(tenantTimeoutSec, remainingBudgetSec)` | `APInvoiceSyncJob.cs:260` |
| **Connect Failure Isolation** | Cycle failed immediately | Loop stalled on timeout | **Exponential backoff (1m, 2m, 4m, 8m, 15m)** | `TenantFailureTracker.cs:85-101` |
| **Cross-DB Contamination Guard** | None | None | `TenantGuard` (`SELECT CURRENT_SCHEMA FROM DUMMY`) | `TenantGuard.cs:28-60` |
| **ODBC Bitness Auto-Matching** | Hardcoded driver | Manual edits required | **Registry auto-match (`HDBODBC32` <-> `HDBODBC`)** | `HanaConnectionFactory.cs:66-96` |
| **Storage Boot Resilience** | Boot failure if SQL down | Boot failure if SQL down | **Background probe & backoff retry loop** | `Startup.cs:109-119, 161-185` |
| **Concurrency Lock** | None | Basic in-memory lock | `TenantCycleLock` (`[DisableConcurrentExecution(0)]`) | `APInvoiceSyncJob.cs:52, 88` |
| **Logging Separation** | Single text file | Single text file | **Segregated by Database Tag and Subsystem Area** | `TenXLogger.cs:16-52` |
| **Administrative UI** | None | Basic pause switch | **Full SyncControl Dashboard with One-Click Stop/Start** | `SyncControl.cshtml:1-261` |
