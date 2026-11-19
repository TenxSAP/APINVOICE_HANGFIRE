# 15 to 20 Tenant Rollout Plan

## 1. Executive Summary
This document outlines the phased deployment strategy to scale the Hangfire synchronization platform from the initial 5 tenants to 15 tenants (and up to 20 tenants).

Key architectural milestones achieved:
- Cycle budget: 540 seconds (9 minutes) within a 10-minute cron interval (`*/10 * * * *` for AP, `5-59/10 * * * *` for AR).
- Service Layer session reuse (saves ~3.6s per document).
- Batch duplicate check in HANA (reduces N roundtrips to 1).
- Dynamic hot-reload of `tenants.config` without IIS recycles.
- Per-tenant pause and cooperative deadline enforcement.

---

## 2. Phased Rollout Schedule

```
+---------------------------------------------------------------------------------------+
| Phase 1: Baseline Verification  | 5 Tenants   | Production Baseline (Day 1)            |
| Phase 2: Pilot Expansion        | 8 Tenants   | Add 3 Tenants, Observe 24h (Day 2)     |
| Phase 3: Intermediate Expansion | 12 Tenants  | Add 4 Tenants, Observe 48h (Day 3-4)   |
| Phase 4: Target Capacity        | 15 Tenants  | Add 3 Tenants, 7-Day Soak (Day 5+)     |
| Phase 5: Headroom Expansion     | 20 Tenants  | Final Scale Gate                       |
+---------------------------------------------------------------------------------------+
```

### Phase 1: Baseline Verification (5 Tenants)
- **Objective**: Validate the optimized codebase in production with the 5 existing tenants.
- **Actions**:
  - Deploy updated assembly, `web.config`, and `tenants.config`.
  - Apply `Deploy\Set-IISAlwaysRunning.ps1` and `Deploy\Install-Watchdog-Task.ps1`.
  - Monitor 10-minute cycle times and Service Layer session reuse metrics.
- **Gate Criteria**:
  - Cycle time $\le 120\text{ s}$ across all 5 tenants.
  - Zero `RUN_LOCK_BUSY` overrun events.

### Phase 2: Pilot Expansion (8 Tenants)
- **Objective**: Add 3 pilot tenants into `tenants.config`.
- **Actions**:
  - Follow `Deploy\Onboarding_Checklist.md` to add `TENANT06`, `TENANT07`, `TENANT08`.
  - Save `tenants.config` and verify hot reload (`TENANTS_RELOADED`).
  - Observe for 24 continuous hours.
- **Gate Criteria**:
  - P95 cycle duration $\le 250\text{ s}$ ($\le 46\%$ of 540s budget).
  - Memory consumption working set $\le 500\text{ MB}$.

### Phase 3: Intermediate Expansion (12 Tenants)
- **Objective**: Onboard 4 additional tenants (`TENANT09` through `TENANT12`).
- **Actions**:
  - Add tenant entries and verify dynamic reload without IIS recycle.
  - Observe for 48 hours.
- **Gate Criteria**:
  - P95 cycle duration $\le 380\text{ s}$ ($\le 70\%$ of 540s budget).
  - No `CYCLE_DEADLINE` aborts.

### Phase 4: Target Capacity (15 Tenants)
- **Objective**: Full rollout of 15 tenant databases.
- **Actions**:
  - Onboard remaining 3 tenants (`TENANT13` through `TENANT15`).
  - Run continuous performance monitoring via `Deploy\Get-CycleStats.ps1`.
- **Gate Criteria**:
  - P95 cycle duration $\le 450\text{ s}$ ($\le 83\%$ of 540s budget).
  - All tenants processed within schedule window.
  - Heartbeat status consistently returns HTTP 200.

### Phase 5: Headroom Expansion (20 Tenants)
- **Objective**: Scale to theoretical maximum of 20 tenants.
- **Trigger**: When business onboardings require >15 tenants.
- **Actions**:
  - With batch duplicate checking and session reuse, average tenant execution is ~15-20s.
  - 20 tenants $\times 20\text{ s} = 400\text{ s} < 540\text{ s}$ budget.
  - If heavy tenants push cycle $> 500\text{ s}$, fairness rotation ensures equal priority across consecutive cycles.

---

## 3. Monitoring & Verification Runbook

### Daily Cycle Health Check
Run the automated stats script:
```powershell
.\Deploy\Get-CycleStats.ps1 -FromDate (Get-Date).ToString("yyyy-MM-dd") -BudgetSeconds 540
```

Inspect output tables for:
1. `AvgDurationSec` and `MaxDurationSec` per job type.
2. `OverrunWarningCount` (must be 0).
3. Tenants with elevated durations or backoff skips.

### Heartbeat Endpoint Check
```powershell
Invoke-RestMethod -Uri "http://localhost/Home/Heartbeat" | ConvertTo-Json
```
Confirm:
- `IsHealthy`: `true`
- `StatusCode`: `200`
- `UptimeMinutes` reflects continuous uptime.
