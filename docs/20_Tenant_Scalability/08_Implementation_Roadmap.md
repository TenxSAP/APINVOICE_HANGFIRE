# 08. Implementation Roadmap

## 1. Roadmap Overview

This roadmap defines the structured, phased implementation plan to scale the **HangfireTemplate -MOBH** solution from **5 to 20 tenant databases**. 

Every phase specifies the exact files involved, methods modified, testing criteria, risk factors, and rollback procedures. Implementation will only proceed after explicit user approval.

```mermaid
flowchart LR
    P1[Phase 1: Baseline & Verification] --> P2[Phase 2: Connection & Config Optimization]
    P2 --> P3[Phase 3: Worker & Concurrency Tuning]
    P3 --> P4[Phase 4: Tenant Job Sharding]
    P4 --> P5[Phase 5: Logging & Monitoring]
    P5 --> P6[Phase 6: 20-Tenant Load Testing]
    P6 --> P7[Phase 7: Production Rollout]
```

---

## 2. Phase-by-Phase Execution Plan

### Phase 1: Existing Architecture Verification & Baseline Benchmarking

- **Objective:** Establish formal pre-change performance benchmarks under the existing 5-tenant configuration.
- **Files Involved:**
  - `HangfireTemplate.Tests\Program.cs`
  - `HangfireTemplate.Diagnostics\Program.cs`
- **Methods Involved:**
  - `HangfireTemplate.Tests.Program.Main()`
  - `HangfireTemplate.Diagnostics.Commands.ArQueryCheckCommand.Execute()`
- **Required Changes:**
  - None (Read-only execution).
  - Run full test suite (`HangfireTemplate.Tests.exe`) to confirm 66/66 tests pass.
  - Run `HangfireTemplate.Diagnostics.exe ar-query-check` against all configured tenants.
  - Measure baseline sequential execution time for 5 tenants.
- **Risks:** Zero (Read-only).
- **Dependencies:** None.
- **Testing Requirements:** 100% test pass rate (66/66).
- **Rollback Strategy:** N/A.

---

### Phase 2: Tenant Connection Optimization & In-Memory Config Caching

- **Objective:** Eliminate redundant disk reads of `tenants.config` and optimize connection pool settings.
- **Files Involved:**
  - `HangfireTemplate\Config\TenantRegistry.cs`
  - `HangfireTemplate\Services\HanaConnectionFactory.cs`
- **Methods Involved:**
  - `TenantRegistry.LoadTenants(...)`
  - `HanaConnectionFactory.CreateConnection(...)`
- **Required Changes:**
  - Implement file-timestamp cached list `_cachedTenants` in `TenantRegistry`. If `tenants.config` write time has not changed, return cached contexts instantly.
  - Ensure Native HANA connection strings contain `Pooling=true;Max Pool Size=50;`.
- **Risks:** Stale tenant configuration if file change timestamp check fails.
- **Dependencies:** Phase 1 complete.
- **Testing Requirements:**
  - Unit test verifying config updates immediately reload when `tenants.config` write time changes.
  - Unit test verifying unchanged file does not trigger XML re-parsing.
- **Rollback Strategy:** Revert `TenantRegistry.cs` to `.bak` copy.

---

### Phase 3: Hangfire Worker and Concurrency Configuration

- **Objective:** Scale Hangfire background server worker threads from 4 to 6–8 and configure dedicated queues.
- **Files Involved:**
  - `HangfireTemplate\web.config`
  - `HangfireTemplate\Startup.cs`
- **Methods Involved:**
  - `Startup.Configuration(IAppBuilder app)`
- **Required Changes:**
  - Update `web.config`: `<add key="HangfireWorkerCount" value="6" />`.
  - In `Startup.cs` lines 135–142, configure `BackgroundJobServerOptions.Queues`:
    `serverOptions.Queues = new[] { "default" };` (or `new[] { "ap-sync", "ar-sync", "default" }`).
- **Risks:** Excessive worker threads could increase memory footprint if set too high.
- **Dependencies:** Phase 2 complete.
- **Testing Requirements:**
  - Verify Hangfire Dashboard (`/hangfire/servers`) reflects 6 active workers.
  - Verify memory footprint remains under 350 MB.
- **Rollback Strategy:** Revert `HangfireWorkerCount` in `web.config` back to 4.

---

### Phase 4: Tenant Job Sharding (The Core Scalability Engine)

- **Objective:** Replace the monolithic sequential tenant loop with the **Dispatcher / Per-Tenant Job Sharding Pattern**.
- **Files Involved:**
  - `HangfireTemplate\Services\APInvoiceSyncJob.cs`
  - `HangfireTemplate\Services\ARInvoiceSyncJob.cs`
  - `HangfireTemplate\Services\TenantSyncRunner.cs` (New clean runner class)
  - `HangfireTemplate\web.config`
- **Methods Involved:**
  - `APInvoiceSyncJob.SyncAllIncomingDocuments()` (Becomes Dispatcher)
  - `ARInvoiceSyncJob.SyncAllArDocuments()` (Becomes Dispatcher)
  - `TenantSyncRunner.ExecuteTenantApSync(string tenantId)`
  - `TenantSyncRunner.ExecuteTenantArSync(string tenantId)`
- **Required Changes:**
  - Add feature toggle in `web.config`: `<add key="TenantJobShardingEnabled" value="true" />`.
  - When `TenantJobShardingEnabled` is `true`:
    - Dispatcher iterates through enabled tenants and enqueues:
      `BackgroundJob.Enqueue<TenantSyncRunner>(r => r.ExecuteTenantApSync(tenant.Id));`
    - Dispatcher completes in < 100ms.
    - Hangfire workers pick up tenant jobs concurrently from queue (up to 6 parallel).
  - When `TenantJobShardingEnabled` is `false`:
    - Executes existing sequential `foreach` loop (100% backward compatible).
  - Inside `TenantSyncRunner`:
    - Evaluates `_tenantSyncSemaphores.GetOrAdd(tenantId)` to guarantee no two jobs run simultaneously for the *same tenant*.
    - Scopes execution via `TenXLogger.BeginTenantScope(tenant.Id, tenant.CompanyDb)`.
- **Risks:** Overlapping jobs if semaphore is omitted; mitigated by strict per-tenant semaphore.
- **Dependencies:** Phase 3 complete.
- **Testing Requirements:**
  - Verify 20 tenants process across 6 workers in parallel.
  - Verify total cycle time drops from > 400s to < 70s.
  - Verify failure in Tenant 1 does not impede Tenant 2..20.
- **Rollback Strategy:** Set `<add key="TenantJobShardingEnabled" value="false" />` in `web.config`.

---

### Phase 5: Logging and Monitoring Dashboard Enhancements

- **Objective:** Enhance dashboard visibility so administrators can view per-tenant sync logs directly in the UI.
- **Files Involved:**
  - `HangfireTemplate\Controllers\HomeController.cs`
  - `HangfireTemplate\Views\Home\Index.cshtml`
  - `HangfireTemplate\Models\APINVOICE_SYNC_MODELS.cs`
- **Methods Involved:**
  - `HomeController.Index(string tenantId)`
- **Required Changes:**
  - Update `HomeController.Index` to accept optional `tenantId` query parameter.
  - Provide a tenant dropdown selector in `Index.cshtml`.
  - Read log file from `tenant.ResolveDashboardLogFilePath()` instead of hardcoded root log path.
  - Maintain fallback to root log if no tenant is selected.
- **Risks:** UI rendering defect; zero impact on sync engine.
- **Dependencies:** Phase 4 complete.
- **Testing Requirements:**
  - Select each tenant in dropdown; verify correct `App_Data\<TenantId>\APInvoiceSyncLogs.txt` content loads.
- **Rollback Strategy:** Revert `HomeController.cs` and `Index.cshtml`.

---

### Phase 6: 5-to-20 Tenant Load Testing & Verification

- **Objective:** Execute all 11 load test scenarios documented in `06_Load_Testing_Plan.md`.
- **Files Involved:**
  - `HangfireTemplate\tenants.config`
  - `HangfireTemplate.Tests\Program.cs`
- **Execution Steps:**
  1. Configure 20 tenants in `tenants.config` (mix of active databases, mock endpoints, and test schemas).
  2. Execute baseline run (5 tenants).
  3. Scale to 10, 15, and 20 tenants.
  4. Inject failure scenarios (1 tenant offline, 5 tenants offline, poison XML).
  5. Measure CPU, RAM, SQL connections, and cycle durations.
- **Success Criteria:**
  - 20-tenant full load completes in **under 90 seconds**.
  - Healthy tenants succeed even when 5 tenants are offline.
  - Zero duplicate records in SAP HANA.
  - 100% test pass rate in unit test suite.

---

### Phase 7: Production Rollout, Telemetry, and Handover

- **Objective:** Deploy changes to production environment with continuous monitoring.
- **Steps:**
  1. Backup production IIS directory and `tenants.config`.
  2. Deploy compiled binaries (`HangfireTemplate.dll`).
  3. Enable `TenantJobShardingEnabled="true"` and `HangfireWorkerCount="6"`.
  4. Monitor `C:\10XLogs\Hangfire\` and `C:\10XLogs\TaxillaSync\` during the initial three 5-minute cycles.
  5. Confirm `CYCLE_END` logs show cycle duration < 90 seconds with zero errors.
- **Handover Checklist:**
  - Operational runbook updated.
  - Monitoring alerts configured for `STORAGE_LATENCY_WARN` and `TENANT_EXEC_FAIL`.
