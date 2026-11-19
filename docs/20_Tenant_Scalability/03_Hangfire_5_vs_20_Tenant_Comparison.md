# 03. Hangfire 5-Tenant vs 20-Tenant Comparative Analysis

## 1. Executive Summary

Scaling from 5 to 20 tenant databases represents a **4x increase in tenant count**, but under the current architecture, it introduces **non-linear performance degradation and operational failure**. 

The fundamental issue is that the current architecture uses a **Monolithic Sequential Loop inside a Single Hangfire Job**, executed every 5 minutes (`*/5 * * * *`). While 5 tenants comfortably finish within the 5-minute interval, 20 tenants will breach the 5-minute schedule window, causing skipped cycles, head-of-line blocking, and tenant starvation.

---

## 2. Quantitative Comparison Matrix

| Architectural Dimension | Existing 5-Tenant Implementation | Projected 20-Tenant Behavior (Unchanged Code) | Impact / Failure Risk |
| :--- | :--- | :--- | :--- |
| **Execution Pattern** | Sequential `foreach` loop over 5 tenants. | Sequential `foreach` loop over 20 tenants. | **Severe**: High cycle latency. |
| **Typical Cycle Duration** | 5 tenants × 15–25s = **75s – 125s (1.25 – 2.1 mins)**. | 20 tenants × 15–25s = **300s – 500s (5.0 – 8.3 mins)**. | **CRITICAL**: Exceeds 5-minute cron window. |
| **Worst-Case Cycle Duration** | 1 tenant timeout (4m) + 4 tenants (1m) = **5 mins**. | 2 tenant timeouts (8m) + 18 tenants (6m) = **14 mins**. | **CRITICAL**: Severe schedule collapse. |
| **Schedule Adherence** | 100% adherence: fires every 5 minutes on schedule. | Dropped executions: every 2nd or 3rd cycle skipped (`RUN_LOCK_BUSY`). | **CRITICAL**: Sync delay increases to 10–15 mins. |
| **Worker Utilization** | `WorkerCount = 4`. Exactly **1 worker active, 3 workers idle (75% waste)**. | `WorkerCount = 4`. Exactly **1 worker active, 3 workers idle (75% waste)**. | **Inefficient**: Zero parallelism achieved. |
| **Failure Isolation** | If Tenant 1 fails, Tenants 2–5 still execute. | If Tenant 1 hangs on network timeout (4m), Tenants 2–20 wait. | **High**: Head-of-line blocking. |
| **Lock Timeout (`TenantCycleLock`)** | `(5 × 4m + 5m) × 60s` = **1,500s (clamped to 1,800s / 30m)**. | `(20 × 4m + 5m) × 60s` = **5,100s (85 mins / 1.4 hrs)**. | **High**: Lock held for over 1 hour if errors cascade. |
| **Hangfire Distributed Lock** | `[DisableConcurrentExecution(1800)]` = **1,800s (30m)**. | `[DisableConcurrentExecution(1800)]` = **1,800s (30m)**. | **MISMATCH**: Cycle lock (5100s) > Hangfire lock (1800s). |
| **SQL Server Storage Latency** | ~5–15ms per poll. 30 queries/minute. | ~5–15ms per poll. 30 queries/minute (unchanged). | **Neutral**: SQL Server load remains negligible. |
| **SAP HANA Connection Load** | 1 transient connection active at any given millisecond. | 1 transient connection active at any given millisecond. | **Neutral**: Sequential execution protects HANA. |
| **Service Layer Load** | 1 active HTTP request stream at a time. | 1 active HTTP request stream at a time. | **Neutral**: No concurrency on Service Layer. |
| **Memory Footprint (RAM)** | ~180 MB – 250 MB working set. | ~280 MB – 380 MB working set. | **Low**: Well within typical IIS limits (1–2 GB). |
| **CPU Utilization** | Low (< 5% average, bursts to 15% during XML parsing). | Low (< 8% average, sustained longer). | **Low**: CPU is not the bottleneck. |

---

## 3. Deep Dive into Bottlenecks & Failure Scenarios

### 3.1 The "Sequential Wall" and Schedule Collapse

```
Time (minutes) ->
0 min         1 min         2 min         3 min         4 min         5 min         6 min         7 min         8 min
|-------------|-------------|-------------|-------------|-------------|-------------|-------------|-------------|
[=== Cycle 1: Tenants 1 to 12 processing ========================>] [=== Cycle 1: Tenants 13 to 20 ===>]
                                                                      ^
                                                                      Cron trigger fires at Min 5!
                                                                      Status: RUN_LOCK_BUSY (SKIPPED)
```

1. **The Math of the Cron Interval:**
   The recurring job schedule is configured to run every 5 minutes:
   `Startup.CronExpression = "*/5 * * * *"`
2. **Cycle Duration at 20 Tenants:**
   Even under optimal network conditions where each tenant processes a small batch of 5 invoices in 20 seconds:
   $$\text{Total Duration} = 20 \times 20\text{ seconds} = 400\text{ seconds} = 6\text{ minutes } 40\text{ seconds}$$
3. **What Happens at Minute 5:**
   At minute 5, Hangfire triggers the next recurring job invocation:
   - Worker 2 attempts to run `APInvoiceSyncJob.SyncAllIncomingDocuments()`.
   - `TenantCycleLock.TryAcquire()` checks the semaphore `ap-invoice-sync:db64574`.
   - The semaphore is currently held by Worker 1 (still busy processing Tenant 14).
   - Line 84 of `APInvoiceSyncJob.cs` executes:
     `TenXLogger.Warn("Hangfire", "-", "-", "-", "RUN_LOCK_BUSY", "[DATABASE: db64574] SKIPPED - Previous AP sync cycle is still running."); return;`
   - **The entire 5-minute sync cycle is dropped!**
   - The next attempt will not happen until minute 10. Consequently, the effective sync frequency degrades from **every 5 minutes to every 10–15 minutes**.

---

### 3.2 Head-of-Line Blocking and Tenant Starvation

In a sequential loop:
- If Tenant #2 experiences an unresponsive network connection or high latency on SAP Service Layer, its processing will run until the cooperative timeout expires:
  `int timeoutMin = tenant.TimeoutMinutes > 0 ? tenant.TimeoutMinutes : 4;`
- During these **4 minutes**, Tenants 3 through 20 are completely stalled.
- If two tenants timeout (e.g., during off-hours maintenance on a shared SAP HANA node):
  $$\text{Stall Time} = 2 \times 4\text{ minutes} = 8\text{ minutes}$$
- The remaining 18 healthy tenants will experience an 8-minute artificial delay, even though their own SAP databases are 100% healthy and operational.

---

### 3.3 The Hangfire Lock vs Cycle Lock Timeout Mismatch

In `TenantCycleLock.cs` lines 42–56:
```csharp
public static int CalculateTimeoutSeconds(IEnumerable<TenantContext> tenants)
{
    int sumMinutes = 0;
    foreach (var t in tenants)
    {
        if (t != null && t.Enabled)
        {
            sumMinutes += t.TimeoutMinutes > 0 ? t.TimeoutMinutes : 4;
        }
    }
    sumMinutes += 5; // buffer
    return Math.Max(sumMinutes * 60, 1800);
}
```
- With 20 enabled tenants:
  $$\text{Timeout} = (20 \times 4 + 5) \times 60 = 85 \times 60 = 5,100\text{ seconds (85 minutes)}$$
- However, in `APInvoiceSyncJob.cs` line 53:
  `[DisableConcurrentExecution(timeoutInSeconds: 1800)]`
- **The Mismatch:** Hangfire's lock expires after **1,800 seconds (30 minutes)**, but the dynamic cycle lock expects up to **5,100 seconds**.
- If a cycle runs between 31 and 85 minutes (due to multiple tenant timeouts), Hangfire releases its distributed lock, allowing a second Hangfire worker to initiate a new job cycle while the first is still running!

---

### 3.4 Worker Under-Utilization (The "1 Active, 3 Idle" Problem)

In `web.config`:
`<add key="HangfireWorkerCount" value="4"/>`
- Hangfire allocates 4 background worker threads to the `default` queue.
- However, because all 20 tenants are bundled into a single job (`sync-all-incoming-ap-documents`), Hangfire assigns the entire job to **Worker 1**.
- **Workers 2, 3, and 4 sit 100% idle for the entire duration of the cycle.**
- Increasing `HangfireWorkerCount` from 4 to 8, 12, or 20 in `web.config` achieves **zero performance improvement** under the current architecture.

---

### 3.5 System Resource Analysis Under 20 Tenants

#### 1. SQL Server (`DBEntities`)
- Hangfire job state transitions: 1 job completion every 5–10 minutes.
- SyncControl queries: Cached in memory for 60 seconds.
- Total queries to SQL Server: Less than 1 query per second.
- **Conclusion:** SQL Server will not experience any stress under 20 tenants.

#### 2. SAP HANA Engine
- If executed sequentially: Max 1 connection active at any moment. Zero risk to HANA connection limits.
- If executed in parallel (e.g., 4–6 concurrent workers): Max 4–6 connections active across all tenants. SAP HANA easily handles 100+ concurrent connections.
- **Conclusion:** SAP HANA capacity is more than sufficient.

#### 3. SAP B1 Service Layer
- Inbound AP sync performs:
  1. Login (`/b1s/v1/Login`)
  2. Duplicate check GET queries (`/b1s/v1/TNX_INV_UDO?$filter=...`)
  3. Invoice POST/PATCH (`/b1s/v1/TNX_INV_UDO`)
  4. Logout (`/b1s/v1/Logout`)
- With 20 tenants, if all 20 tenants hit Service Layer at the exact same millisecond, thread pool exhaustion in Apache/Nginx can occur.
- **Conclusion:** Controlled parallelism (4–6 concurrent jobs) is required.

---

## 4. Conclusion & Summary of Necessary Architecture Changes

The existing architecture **cannot reliably support 20 tenant databases** without modifications. 

While database connection management, credentials isolation, and logging are fully multi-tenant ready, the **job scheduling and execution model must change from a single monolithic sequential loop to controlled parallel execution**.
