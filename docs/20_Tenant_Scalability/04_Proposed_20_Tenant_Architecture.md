# 04. Proposed 20-Tenant Architecture

## 1. Architectural Objectives

To support **20 tenant databases simultaneously and reliably**, the architecture must satisfy the following core requirements:
1. **Strict 5-Minute Schedule Adherence:** All 20 tenants must complete their sync cycle within the 5-minute recurring window (`*/5 * * * *`).
2. **Zero Head-of-Line Blocking:** A slow, unresponsive, or offline tenant database must not delay or prevent execution for the remaining 19 healthy tenants.
3. **Controlled Concurrency:** Execution must be throttled to prevent connection spikes on SAP HANA and SAP Service Layer.
4. **Complete Tenant Isolation:** Zero cross-tenant data contamination or shared state.
5. **Full Backward Compatibility:** The solution must preserve existing single-tenant legacy behavior, existing 5-tenant configurations, existing logging patterns, and existing dashboard controls.

---

## 2. Evaluation of Architectural Options

### Option A: Single Hangfire Server with Per-Tenant Job Sharding (RECOMMENDED)

In this architecture, the single Hangfire Server instance is retained in IIS. Instead of running a single monolithic job that iterates through all 20 tenants sequentially, the 5-minute recurring job acts as a **Dispatcher / Coordinator**, which enqueues a discrete, independent Hangfire background job for each enabled tenant:

$$\text{Recurring Job ("sync-all-incoming-ap-documents")} \longrightarrow \text{Enqueue } \text{Job(Tenant 1)}, \text{Job(Tenant 2)}, \dots, \text{Job(Tenant 20)}$$

Hangfire workers process these tenant jobs concurrently from the queue, throttled by the configured worker pool (`HangfireWorkerCount = 6` to `8`).

```mermaid
graph TD
    subgraph Recurring Scheduler [Every 5 Minutes]
        RJ[Recurring Job: Dispatcher]
    end

    subgraph Hangfire Job Queue [SQL Server Storage]
        Q1[Job: AP Sync - Tenant 1]
        Q2[Job: AP Sync - Tenant 2]
        Q3[Job: AP Sync - Tenant 3]
        QN[...]
        Q20[Job: AP Sync - Tenant 20]
    end

    subgraph Worker Pool [Single IIS Server - 6 Workers]
        W1[Worker 1]
        W2[Worker 2]
        W3[Worker 3]
        W4[Worker 4]
        W5[Worker 5]
        W6[Worker 6]
    end

    subgraph Tenant Databases [SAP HANA & Service Layer]
        T1[(Tenant 1 DB)]
        T2[(Tenant 2 DB)]
        T3[(Tenant 3 DB)]
        TN[...]
        T20[(Tenant 20 DB)]
    end

    RJ -->|Enqueues 20 Jobs| Hangfire Job Queue
    Q1 --> W1 --> T1
    Q2 --> W2 --> T2
    Q3 --> W3 --> T3
    QN --> W4
    Q20 --> W6 --> T20
```

---

### Option B: Distributed Hangfire Processing (Multi-Server / Clustered Nodes)

In this architecture, multiple independent Hangfire background servers (e.g., Node A and Node B on separate IIS servers or separate worker services) share the central SQL Server Hangfire storage. Tenants are partitioned across tenant-specific queues (e.g., `queue_zone_a` and `queue_zone_b`).

```mermaid
graph TD
    subgraph Storage [Central SQL Server]
        HFS[(Hangfire Storage: DBEntities)]
    end

    subgraph Node 1 [IIS Server 1]
        S1[Hangfire Server 1 - Workers: 4]
        Q1[Queue: tenants_1_10]
    end

    subgraph Node 2 [IIS Server 2]
        S2[Hangfire Server 2 - Workers: 4]
        Q2[Queue: tenants_11_20]
    end

    subgraph SAP HANA & Service Layer
        HANA1[(Tenants 1-10 Databases)]
        HANA2[(Tenants 11-20 Databases)]
    end

    HFS --- S1
    HFS --- S2
    S1 --> Q1 --> HANA1
    S2 --> Q2 --> HANA2
```

---

### Option C: In-Process Parallelized Loop (`Parallel.ForEach` inside Single Job)

In this option, the recurring job method remains a single Hangfire job, but inside `APInvoiceSyncJob.cs`, the sequential `foreach` loop is replaced with a throttled parallel loop:
```csharp
Parallel.ForEach(tenants, new ParallelOptions { MaxDegreeOfParallelism = 6 }, tenant => {
    // Process tenant in parallel
});
```

---

## 3. Comprehensive Architecture Comparison Matrix

| Evaluation Dimension | Option A: Per-Tenant Job Sharding (Single Server) | Option B: Distributed Multi-Server Clustering | Option C: In-Process Parallel Loop |
| :--- | :--- | :--- | :--- |
| **1. Performance & Throughput** | **Excellent:** 20 tenants finish in **45–75 seconds** with 6 workers. | **Excellent:** 20 tenants finish in **30–50 seconds** across 2 nodes. | **Good:** 20 tenants finish in **60–90 seconds**. |
| **2. Architectural Complexity** | **Low:** Uses standard Hangfire queuing primitives. Same codebase. | **High:** Requires multi-server deployment, load balancing, shared logs. | **Low:** Simple code change in job runner. |
| **3. Database Resource Usage** | **Optimal:** Throttled to 6 concurrent DB connections max. | **Optimal:** Throttled per node. | **Optimal:** Throttled by `MaxDegreeOfParallelism`. |
| **4. Failure Isolation** | **Complete:** Each tenant is a distinct Hangfire job. Tenant failure does not fail the cycle. | **Complete:** Isolated jobs and isolated hardware nodes. | **Partial:** A fatal unhandled crash in one thread can abort the entire job. |
| **5. Hangfire Dashboard Visibility**| **Exceptional:** Hangfire UI shows individual progress, retries, and errors per tenant. | **Exceptional:** Shows node distribution and per-tenant job status. | **Poor:** Entire 20-tenant run is 1 opaque job in the dashboard. |
| **6. Operational Maintenance** | **Minimal:** Single IIS app pool, existing deployment scripts work unchanged. | **Heavy:** Requires monitoring multiple servers, shared storage, and log aggregators. | **Minimal:** Single IIS app pool. |
| **7. Scalability Ceiling** | Easily scales up to **30–40 tenants** on standard VM (4–8 cores, 8–16 GB RAM). | Scales to **100+ tenants** across a server farm. | Scales to ~25 tenants before thread pool saturation. |
| **8. Deployment Requirements** | **Zero infrastructure changes:** Deploys to existing IIS site. | Requires new VMs, network routing, and shared file shares. | **Zero infrastructure changes:** Deploys to existing IIS site. |

---

## 4. Recommended Architecture: Option A (Single Hangfire Server with Per-Tenant Sharding)

### 4.1 Why Option A is the Superior Choice

1. **No Infrastructure Overhead:** Does not require provisioning secondary servers, network load balancers, or distributed log aggregators. It runs within the existing IIS environment on `SAPAPP22` / host machine.
2. **First-Class Hangfire Observability:** In the Hangfire Dashboard (`/hangfire`), each tenant's sync appears as an individual job entry with its own execution duration, arguments (`tenantId`), and failure details.
3. **True Fault Isolation:** If Tenant #3 encounters a database connection error, Hangfire marks only Tenant #3 as failed (or in retry), while Tenants 1, 2, and 4..20 succeed.
4. **Natural Concurrency Throttling:** Concurrency is strictly bounded by `HangfireWorkerCount`. Setting `HangfireWorkerCount = 6` guarantees that no more than 6 SAP HANA connections or Service Layer sessions will ever be active simultaneously.
5. **100% Backward Compatible:** If only 5 tenants are configured, it runs exactly 5 jobs in ~15 seconds. If a single legacy tenant is configured, it runs 1 job.

---

## 5. Detailed Design of the Recommended Architecture

### 5.1 Component Topology

```mermaid
sequenceDiagram
    autonumber
    participant Scheduler as Hangfire Recurring Scheduler
    participant Dispatcher as APInvoiceSyncJob (Dispatcher)
    participant Queue as Hangfire Job Queue (SQL Server)
    participant Workers as Hangfire Worker Pool (6 Workers)
    participant Runner as TenantSyncRunner
    participant SAP as SAP HANA & Service Layer

    Note over Scheduler: Every 5 Minutes (*/5 * * * *)
    Scheduler->>Dispatcher: DispatchAllIncomingDocuments()
    Dispatcher->>Dispatcher: LoadTenants() from tenants.config
    Dispatcher->>Dispatcher: Filter enabled & non-backoff tenants
    loop For each enabled tenant (20 tenants)
        Dispatcher->>Queue: BackgroundJob.Enqueue<TenantSyncRunner>(r => r.ExecuteTenantApSync(tenant.Id))
    end
    Dispatcher-->>Scheduler: Enqueued 20 tenant jobs (Elapsed: < 100ms)

    par Concurrent Execution (Max 6 concurrent workers)
        Workers->>Queue: Dequeue next tenant job
        Queue-->>Workers: Job: ExecuteTenantApSync("SAMPLE1")
        Workers->>Runner: ExecuteTenantApSync("SAMPLE1")
        Runner->>SAP: Process AP Invoices for SAMPLE1
        SAP-->>Runner: Synced 5 invoices (Elapsed: 18s)
        Runner-->>Workers: Success
    and
        Workers->>Queue: Dequeue next tenant job
        Queue-->>Workers: Job: ExecuteTenantApSync("SAMPLE2")
        Workers->>Runner: ExecuteTenantApSync("SAMPLE2")
        Runner->>SAP: Process AP Invoices for SAMPLE2
        SAP-->>Runner: Synced 0 invoices (Elapsed: 4s)
        Runner-->>Workers: Success
    end
```

### 5.2 Concurrency and Queue Configuration

- **Worker Pool Sizing:**
  ```xml
  <add key="HangfireWorkerCount" value="6" />
  ```
  A worker count of **6** provides the optimal balance:
  - 20 tenants / 6 workers = ~3.3 waves of execution.
  - Average tenant duration = 15 seconds.
  - Total cycle time = $3.3 \times 15\text{ seconds} \approx \mathbf{50\text{ seconds}}$.
  - The entire 20-tenant sync completes in under **1 minute**, leaving 4 full minutes of idle headroom before the next 5-minute schedule trigger!
- **Queue Separation (Optional Cleanliness):**
  - Queue `ap-sync`: Dedicated for Inbound AP tenant jobs.
  - Queue `ar-sync`: Dedicated for Outbound AR tenant jobs.
  - Queue `default`: System tasks, dispatchers, and health checks.
  - Configured in `BackgroundJobServerOptions`:
    ```csharp
    serverOptions.Queues = new[] { "ap-sync", "ar-sync", "default" };
    ```

### 5.3 Per-Tenant Execution Isolation & Concurrency Guard

To prevent overlapping executions for the *same tenant* (for example, if Tenant 1 is processing a massive backlog of 500 documents and takes 6 minutes), each tenant job uses the per-tenant semaphore:
```csharp
public class TenantSyncRunner
{
    [AutomaticRetry(Attempts = 0)]
    public void ExecuteTenantApSync(string tenantId)
    {
        var tenant = TenantRegistry.GetTenant(tenantId);
        if (tenant == null || !tenant.Enabled) return;

        // Ensure this specific tenant is not already running
        var sem = GetSyncSemaphore(tenant.Id);
        if (!sem.Wait(0))
        {
            TenXLogger.Warn("TaxillaSync", "-", "-", "-", "RUN_LOCK_BUSY", 
                $"AP Sync already running for tenant '{tenant.Id}'. Skipping overlapping run.");
            return;
        }

        try
        {
            using (TenXLogger.BeginTenantScope(tenant.Id, tenant.CompanyDb))
            {
                var service = new TaxillaSyncManager(tenant);
                service.SyncAllIncomingDocuments();
            }
        }
        finally
        {
            sem.Release();
        }
    }
}
```

### 5.4 Graceful Degradation & Failure Containment

| Failure Scenario | Behavior Under Recommended Architecture |
| :--- | :--- |
| **1 Tenant Offline (HANA or SL down)** | Worker fails only that tenant's job. `TenantFailureTracker` records failure and applies exponential backoff (1m, 2m, 4m..). The remaining 19 tenants execute with zero delay. |
| **5 Tenants Offline** | The 5 failed tenants back off independently. The 15 healthy tenants finish in ~35 seconds. |
| **Hangfire Restarts Mid-Cycle** | Hangfire automatically re-queues incomplete jobs upon server restart. Completed tenant jobs remain completed; no duplicate processing occurs due to database UDO duplicate checks. |
| **Sync Paused via Dashboard** | `SyncControlService.IsPaused` is checked by the Dispatcher. If paused, no tenant jobs are enqueued. |
