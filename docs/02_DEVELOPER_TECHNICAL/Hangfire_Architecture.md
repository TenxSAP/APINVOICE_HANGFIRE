# Developer Technical Reference: Hangfire Architecture & Concurrency Control

## 1. Architectural Overview
Hangfire orchestrates the periodic execution of the e-invoicing synchronization cycles. The architecture uses a dedicated Microsoft SQL Server database for job state persistence and runs in-process within the IIS worker process.

```
+---------------------------------------------------------------------------------------------------+
|                                  HANGFIRE ARCHITECTURE OVERVIEW                                   |
+---------------------------------------------------------------------------------------------------+
|                                                                                                   |
|  +--------------------+        +---------------------+        +--------------------+              |
|  |   RecurringJob     | -----> |  Hangfire Storage   | -----> | BackgroundJobServer|              |
|  |   Scheduler        |        |  (SQL Server DB)    |        | (Worker Threads)   |              |
|  +--------------------+        +---------------------+        +--------------------+              |
|                                                                         |                         |
|                                                                         v                         |
|                                                               +--------------------+              |
|                                                               | APInvoiceSyncJob   |              |
|                                                               | ARInvoiceSyncJob   |              |
|                                                               +--------------------+              |
|                                                                         |                         |
|                                                                         v                         |
|                                                               +--------------------+              |
|                                                               |  TenantCycleLock   |              |
|                                                               |  (Mutual Exclusion)|              |
|                                                               +--------------------+              |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. Storage & Queue Configuration
* **Database Connection:** Defined by the `DBEntities` connection string in `Web.config`.
* **Hangfire Schema Tables:**
  - `[HangFire].[Job]`: Primary job state, invocation arguments, and creation timestamps.
  - `[HangFire].[State]`: State machine transitions (Processing, Succeeded, Failed).
  - `[HangFire].[Set]`: Stores recurring job definitions and schedules.
  - `[HangFire].[Server]`: Active server heartbeat and worker registrations.
* **Storage Sizing Options (`Startup.cs:215-220`):**
  - `QueuePollInterval = 15s`: Checks for enqueued background jobs every 15 seconds.
  - `CommandBatchMaxTimeout = 5m`: Prevents long-running SQL batch deadlocks during heavy load.
  - `SlidingInvisibilityTimeout = 5m`: If a worker thread crashes mid-execution, the job becomes visible to another worker after 5 minutes.

---

## 3. Concurrency Protection & Overlapping Cycle Prevention
Preventing duplicate cycles is critical. If Cycle 1 runs long due to high invoice volume or slow network, Cycle 2 must not collide with it.

### Layer 1: Hangfire Job Filter Attributes
Both `APInvoiceSyncJob` (`APInvoiceSyncJob.cs:52-53`) and `ARInvoiceSyncJob` (`ARInvoiceSyncJob.cs:40-41`) are decorated with:
```csharp
[DisableConcurrentExecution(timeoutInSeconds: 0)]
[AutomaticRetry(Attempts = 0)]
```
* `[DisableConcurrentExecution(0)]`: Acquires a distributed lock in Hangfire storage. If another worker is already executing the job, the second invocation fails to acquire the lock immediately.
* `[AutomaticRetry(Attempts = 0)]`: Disables Hangfire's built-in automatic retry engine. Retries are handled strictly at the application and document level.

### Layer 2: Application Cycle Lock (`TenantCycleLock`)
* **Location:** `APInvoiceSyncJob.cs:85-103`
* **Lock Key:** `"ap-invoice-sync:" + dbTag`
* **Timeout Calculation:** Dynamically calculated based on the tenant roster and cycle budget (`TenantCycleLock.CalculateTimeoutSeconds(rawTenants, cycleBudgetSeconds)`).
* **Behavior on Collision:** If `cycleLock.TryAcquire()` returns false, the job logs:
  ```text
  2026-11-20 10:50:00.000 | WARNING | Hangfire | - | - | - | CYCLE_SKIPPED | CYCLE_SKIPPED reason=previous_running | [AP-Invoice-Sync] [DATABASE: ECCF_TESTLIVENEW] previous run still in progress (running for 42.5s). Lock timeout is 540s.
  ```
  The job exits cleanly with return code 0, without throwing an unhandled exception or polluting the Hangfire dashboard with false failure states.

---

## 4. Job State Transitions & Failure Philosophy

### Tenant-Level Exceptions vs. Cycle-Level Failures
The synchronization engine distinguishes between an individual tenant failing and the entire synchronization cycle failing:
1. **Single Tenant Failure:**
   If Tenant 4 throws a database connection error or Service Layer HTTP 500:
   - The exception is caught in `APInvoiceSyncJob.cs:339-347`.
   - The error is logged and recorded in `TenantFailureTracker`.
   - Tenant 4 is marked `ERROR` in the cycle summary.
   - The loop continues immediately to Tenant 5.
   - If other tenants succeed, the cycle completes successfully and Hangfire marks the job as **`SUCCEEDED`**.
2. **All-Tenants Failure (Cycle Failure):**
   If *every* enabled tenant fails or is in backoff:
   - `APInvoiceSyncJob.cs:434-470` aggregates all tenant error messages and inner exceptions.
   - Throws `InvalidOperationException`:
     ```text
     AP sync cycle failed: Every enabled tenant failed in this cycle (total failed: N).
     Tenant Failure Details:
       - Tenant 'SAMPLE1' (DB: 'ECCF_TESTLIVENEW' | Stage: Connection) [ERROR]: Network unreachable
     ```
   - Hangfire intercepts the `InvalidOperationException` and marks the job as **`FAILED`** in the Hangfire web UI, immediately alerting system operators.
