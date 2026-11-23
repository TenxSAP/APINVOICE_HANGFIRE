# System Capabilities & Limits Matrix

## 1. Verified Operational Limits

| Parameter / Capability | Configured / Default Value | Maximum / Hard Limit | Code Enforcement Location | Operational Notes |
| :--- | :--- | :--- | :--- | :--- |
| **Tenant Capacity** | 20 Tenants | **20 Enabled Tenants** | `TenantRegistry.cs:14, 524-538` | Hardcoded `MaxTenants = 20`. Any excess triggers `TENANT_LIMIT_EXCEEDED` and an amber dashboard banner. |
| **Cycle Budget Deadline** | 540 seconds (9 min) | Configurable via `CycleBudgetSeconds` | `Startup.cs:60-68`, `APInvoiceSyncJob.cs:83, 169` | Cooperative deadline stops the tenant loop to prevent overlapping the 10-minute cron interval. |
| **Default Tenant Timeout** | 240 seconds (4 min) | Bound by remaining cycle budget | `TenantRegistry.cs:89-97`, `APInvoiceSyncJob.cs:257-263` | Effective timeout = `min(configuredTimeout, remainingBudget)`. |
| **Hangfire Worker Count** | 4 Workers | Bound between 1 and 20 | `Startup.cs:293-298` | Configured via `HangfireWorkerCount`. |
| **Sync Interval** | 10 Minutes | Defined by Cron (`*/10 * * * *`) | `Startup.cs:30, 48` | AP schedule defaults to `*/10 * * * *`; AR schedule defaults to `5-59/10 * * * *`. |
| **Storage Queue Poll** | 15 Seconds | SQL Server Storage Option | `Startup.cs:217` | `QueuePollInterval = TimeSpan.FromSeconds(15)`. |
| **Storage Batch Timeout** | 5 Minutes | SQL Server Storage Option | `Startup.cs:218` | `CommandBatchMaxTimeout = TimeSpan.FromMinutes(5)`. |
| **Invisibility Timeout** | 5 Minutes | SQL Server Storage Option | `Startup.cs:219` | `SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5)`. |
| **Connect Failure Backoff** | 1 minute | **15 minutes maximum** | `TenantFailureTracker.cs:87-94` | Backoff sequence: 1m -> 2m -> 4m -> 8m -> 15m. |
| **Central Log Retention** | 30 Days | Configurable via `TenXLogRetentionDays` | `TenXLogger.cs:18, 210-220` | Automated daily deletion of log files older than retention threshold. |
| **Log File Size Limit** | 20 MB | Configurable via `TenXLogMaxFileMB` | `TenXLogger.cs:17, 197-208` | Automated rolling (`_001.log`, `_002.log`) when file size reaches threshold. |
| **Dashboard Log Tail Cap** | 2 MB | Hardcoded Safety Cap | `HomeController.cs:65-75` | Prevents high memory consumption when viewing logs on the web dashboard. |

---

## 2. Feature Implementation Status Matrix

| Subsystem / Feature | Implementation Status | Verification Evidence | Notes & Practical Considerations |
| :--- | :---: | :--- | :--- |
| **Sequential Tenant Processing** | **VERIFIED** | `APInvoiceSyncJob.cs:127-390` | Executes tenants sequentially on one thread to guarantee zero database cross-contamination. |
| **Fairness Rotation** | **VERIFIED** | `TenantRotationManager.cs:13-95` | Remembers the last completed tenant index across cycles to eliminate tenant starvation. |
| **Dynamic Configuration Reload** | **VERIFIED** | `TenantRegistry.cs:326-344` | Checks file write timestamp; applies changes on the next cycle without restarting IIS. |
| **Fallback to Last Known Good** | **VERIFIED** | `TenantRegistry.cs:357-366` | Prevents application failure during XML syntax errors in `tenants.config`. |
| **Physical Schema Validation** | **VERIFIED** | `TenantGuard.cs:28-60` | Queries `CURRENT_SCHEMA` via SQL before executing tenant operations. |
| **ODBC Bitness Auto-Matching** | **VERIFIED** | `HanaConnectionFactory.cs:66-96` | Auto-detects 32-bit vs. 64-bit drivers in registry and swaps driver name in-memory. |
| **SQL Server Storage Resilience** | **VERIFIED** | `Startup.cs:109-119, 161-185` | Background retry loop prevents boot crashes when SQL Server is slow to start. |
| **Direct Party Mapping (No-Swap)** | **VERIFIED** | `APINVOICE_SYNC.cs:2640-2645` | Supplier maps to `U_Sup*`, Customer maps to `U_Cst*` directly for both AP and AR. |
| **UUID RFC 4122 Validation** | **VERIFIED** | `APINVOICE_SYNC.cs:2593-2605` | Emits `UUID_INVALID_FORMAT` or `UUID_MISSING` warnings while persisting raw XML values unchanged. |
| **Parallel Tenant Execution** | *Configured Only* | `TenantRegistry.cs:76-87` | `TenantParallelism` is read from config (max 3), but jobs run sequentially in code for safety. |
| **Automatic Outbound UUID Repair** | *Needs Approval* | `APINVOICE.cs:473` | Proposed as text; not implemented in code to preserve existing outbound procedures. |
