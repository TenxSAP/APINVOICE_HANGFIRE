# 06. Load Testing Plan

## 1. Objective and Testing Methodology

The objective of this load testing plan is to validate the scalability, stability, resource consumption, and failure resilience of the **HangfireTemplate -MOBH** system as it scales from **5 to 20 tenant databases**.

Testing must be executed without altering business logic, without generating duplicate documents in SAP Business One, and without leaking credentials.

---

## 2. Metrics to Measure

For every test scenario, the following quantitative metrics must be captured and recorded:

| Metric Category | Specific Parameter | Target / Acceptable Threshold | Measurement Tool |
| :--- | :--- | :--- | :--- |
| **Duration** | Total Cycle Elapsed Time | **< 120 seconds** (well within 300s window) | `TenXLogger` `CYCLE_END` / Hangfire Dashboard |
| **Duration** | Average Tenant Job Duration | **10 – 25 seconds** | Per-tenant execution summary table |
| **Duration** | Maximum Tenant Job Duration | **< 60 seconds** (excluding timeouts) | Per-tenant summary |
| **Concurrency** | Active Concurrent Workers | **4 – 6 active workers** | Hangfire Dashboard / Windows PerfMon |
| **Resources** | CPU Utilization (IIS Worker Process)| **< 35% average, < 65% peak** | Windows Task Manager / PerfMon |
| **Resources** | Memory Utilization (Private Bytes) | **< 600 MB** | PerfMon `Process(w3wp)\Private Bytes` |
| **Database** | SQL Server Connection Count | **< 20 connections** | `sp_who2` / SQL Server DMV `sys.dm_exec_connections` |
| **Database** | SAP HANA Connection Count | **< 10 concurrent connections** | SAP HANA Studio / `SYS.M_CONNECTIONS` |
| **Resilience** | Failed Jobs & Backoff Status | Exactly matching simulated offline nodes | `TenantFailureTracker` / Hangfire Dashboard |
| **Resilience** | Queue Wait Time | **< 30 seconds** for all jobs | Hangfire Dashboard Enqueued view |

---

## 3. Test Scenarios Matrix

### Scenario 1: 5 Tenants – Existing Baseline
- **Configuration:** 5 enabled tenants (`SAMPLE1` to `SAMPLE5`).
- **Load Profile:** 5 documents per tenant.
- **Goal:** Establish baseline cycle duration, memory footprint, and CPU load under existing functionality.
- **Expected Outcome:**
  - Sequential duration: ~75–100 seconds.
  - Sharded duration (Option A): ~20–30 seconds.
  - Memory: ~220 MB.
  - 100% success rate.

### Scenario 2: 10 Tenants – Medium Load
- **Configuration:** 10 enabled tenants.
- **Load Profile:** 5–10 documents per tenant.
- **Goal:** Verify linear vs parallel scaling behavior at double baseline.
- **Expected Outcome:**
  - Sequential duration: ~180–220 seconds (approaching the 300s limit).
  - Sharded duration (Option A): ~35–50 seconds.
  - Memory: ~280 MB.

### Scenario 3: 15 Tenants – Increased Load
- **Configuration:** 15 enabled tenants.
- **Load Profile:** 5–10 documents per tenant.
- **Goal:** Identify threshold where sequential processing risks breaching the 5-minute schedule window.
- **Expected Outcome:**
  - Sequential duration: ~280–350 seconds (**breaches 300s window; dropped cycles begin**).
  - Sharded duration (Option A): ~50–70 seconds (**comfortably inside window**).

### Scenario 4: 20 Tenants – Full Load (Normal Operation)
- **Configuration:** 20 enabled tenants across multiple company databases.
- **Load Profile:** 5–10 documents per tenant.
- **Goal:** Validate steady-state operation of the proposed 20-tenant architecture.
- **Expected Outcome:**
  - Sharded duration: ~60–85 seconds across 6 workers.
  - CPU: 15–25%.
  - Memory: ~350 MB.
  - Next cycle fires at exactly minute 5 with zero `RUN_LOCK_BUSY` warnings.

### Scenario 5: 20 Tenants Executing Simultaneously (Peak Burst)
- **Configuration:** 20 enabled tenants, all triggered concurrently via manual trigger (`TriggerAPSyncNow`) while a scheduled cycle is enqueued.
- **Goal:** Verify that per-tenant semaphores (`_tenantSyncSemaphores`) prevent duplicate execution for the same tenant while allowing other tenants to proceed.
- **Expected Outcome:**
  - Overlapping jobs for the same tenant detect active semaphore and log `RUN_LOCK_BUSY` cleanly.
  - Zero duplicate documents created in SAP HANA.

### Scenario 6: 1 Tenant Database Unavailable
- **Configuration:** 19 healthy tenants, 1 tenant configured with an unreachable IP / invalid port.
- **Goal:** Verify fault isolation and exponential backoff.
- **Expected Outcome:**
  - The 19 healthy tenants complete in ~60 seconds.
  - The failing tenant fails within its connection timeout (5s), logs `CONNECT_BACKOFF`, and enters backoff (1m, 2m, 4m..).
  - Subsequent 5-minute cycles skip the failing tenant with `TENANT_BACKOFF_SKIP` (0ms duration).

### Scenario 7: 5 Tenant Databases Unavailable
- **Configuration:** 15 healthy tenants, 5 tenants with invalid connection strings.
- **Goal:** Validate resilience when 25% of the estate is offline.
- **Expected Outcome:**
  - Cycle finishes in ~50 seconds.
  - Healthy tenants succeed without delay.
  - Overall cycle reports partial success without crashing the Hangfire server.

### Scenario 8: Hangfire Restart / AppPool Recycle Mid-Execution
- **Configuration:** 20 tenants executing; trigger `iisreset` or AppPool recycle while worker 3 is processing Tenant 7.
- **Goal:** Verify graceful shutdown and job recovery.
- **Expected Outcome:**
  - `HangfireAppLifecycleManager.Stop` requests cancellation.
  - Active document finishes cooperatively.
  - Incomplete jobs are re-queued by Hangfire upon startup.
  - Idempotency guards in `@TNX_INV_HDR` prevent duplicate posting on resume.

### Scenario 9: Multiple Poison Document Failures
- **Configuration:** Corrupted XML payload injected into 2 tenants.
- **Goal:** Ensure poison document handling records retry state in `TaxillaRetryState.json` without halting the tenant batch.
- **Expected Outcome:**
  - Poison document retry count increments (max 5).
  - Next document in the batch processes normally.
  - Exception is logged to `C:\10XLogs\Errors\`.

### Scenario 10: Long-Running Jobs (Large Payload / 500+ Lines)
- **Configuration:** 1 tenant receives an invoice with 500 line items (high parsing and UDO serialization load).
- **Goal:** Verify that a long-running tenant job does not block the worker pool.
- **Expected Outcome:**
  - Worker takes ~45 seconds on the large invoice.
  - Other 5 workers continue processing remaining tenants.
  - Cycle completes smoothly.

### Scenario 11: Repeated Rapid Job Scheduling (Stress Test)
- **Configuration:** Trigger sync every 60 seconds for 15 consecutive minutes.
- **Goal:** Verify memory stability, absence of handles/socket leaks, and connection pool behavior under continuous load.
- **Expected Outcome:**
  - Memory stabilizes around 350–400 MB (no memory leak).
  - Socket count remains flat.

---

## 4. Expected vs Measured Results Template

To maintain strict scientific integrity, expected metrics are separated from actual post-implementation measurements:

```
+----------------------------------------------------------------------------------------------------+
| SCENARIO 4: 20 TENANTS FULL LOAD                                                                   |
+------------------------------------+--------------------------+------------------------------------+
| Parameter                          | Expected Specification   | Actual Measured Result             |
+------------------------------------+--------------------------+------------------------------------+
| Total Cycle Time                   | < 90 seconds             | [To be measured upon execution]    |
| Average Tenant Duration            | 12 - 20 seconds          | [To be measured upon execution]    |
| Active Hangfire Workers            | 6 workers                | [To be measured upon execution]    |
| Peak CPU Utilization               | < 35%                    | [To be measured upon execution]    |
| Peak RAM Working Set               | < 450 MB                 | [To be measured upon execution]    |
| SQL Server Connections Active      | 6 - 10                   | [To be measured upon execution]    |
| SAP HANA Connections Active        | 4 - 6                    | [To be measured upon execution]    |
| Errors / Dropped Cycles            | 0                        | [To be measured upon execution]    |
+------------------------------------+--------------------------+------------------------------------+
```
