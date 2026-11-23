# HangfireTemplate Multi-Tenant E-Invoicing System Documentation

Welcome to the comprehensive, multi-tiered technical documentation suite for **HangfireTemplate -MOBH**.

This solution delivers an enterprise background e-invoicing engine connecting **up to 20 SAP Business One (HANA) tenants** with the **Taxilla Cloud e-Invoicing Platform**:
- **AP Inbound**: Taxilla Cloud API &rarr; Inbound XML Parsing &rarr; SAP Business One (`@TNX_INV_HDR` / `@TNX_INV_DTL` via Service Layer UDO `TNX_INV_UDO` with `U_TYPE = 'AP'`).
- **AR Outbound**: SAP Business One (`OINV` / `ORIN`) &rarr; UDO (`TNX_INV_UDO` with `U_TYPE = 'AR'`) &rarr; Taxilla Cloud API, updating tracking flags (`U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG`).

---

## 🌐 Offline HTML Documentation Portal

For support engineers, system operators, and IT personnel who prefer a responsive, interactive web portal without running any local web server, open the zero-dependency offline portal directly in any browser:

👉 **[Open Offline HTML Documentation Portal](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/index.html)**

Portal Pages:
- **[Executive Dashboard (`index.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/index.html)**: System overview, key statistics, quick navigation cards.
- **[Architecture & Evolution (`architecture.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/architecture.html)**: 1-to-5-to-20 tenant scaling model, memory benchmarks, schema isolation.
- **[Startup & Tenant Loop (`startup-and-loop.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/startup-and-loop.html)**: Flowcharts, OWIN storage resilience loop, cooperative deadline timer.
- **[Configuration Reference (`configuration.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/configuration.html)**: Interactive dictionaries for `Web.config` and all 15 `tenants.config` attributes.
- **[Monitoring & Logging (`monitoring-and-logs.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/monitoring-and-logs.html)**: 8-field log format, step catalogue, and copyable PowerShell tools.
- **[Troubleshooting & Runbook (`troubleshooting.html`)](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/HTML_PORTAL/troubleshooting.html)**: Error code lookup, disaster recovery, emergency pause, password rotation.

---

## 📚 Complete Documentation Roadmap

```
docs/
├── README_INDEX.md                            <-- Master Navigation Hub (You are here)
├── System_Guide.md                            <-- Upgraded Single-Document Master Guide
│
├── HTML_PORTAL/                               <-- Responsive Offline HTML Documentation Portal
│   ├── index.html                             <-- Portal Home & Executive Dashboard
│   ├── architecture.html                      <-- Evolution & Multi-Tenant Capacity
│   ├── startup-and-loop.html                  <-- Startup Resilience & Tenant Loop Flows
│   ├── configuration.html                     <-- Complete Configuration Reference
│   ├── monitoring-and-logs.html               <-- Log Formats & PowerShell Tooling
│   ├── troubleshooting.html                   <-- Error Catalog & Operations Runbook
│   └── styles.css                             <-- Modern, Zero-Dependency Offline CSS
│
├── 00_OVERVIEW/                               <-- Executive & Strategic Architecture
│   ├── Architecture_Evolution.md              <-- Deep-dive: Single DB -> 5 DBs -> 20 Tenants
│   ├── Executive_Overview.md                  <-- Mission, Tech Stack, Key Guarantees
│   └── System_Capabilities_Matrix.md          <-- Verified Limits & System Boundaries
│
├── 01_OPERATOR_GUIDE/                         <-- Production Operations & Maintenance
│   ├── Configuration_Guide.md                 <-- Web.config & tenants.config Attribute Reference
│   ├── Tenant_Management_Guide.md             <-- SOP: Onboarding Tenants 6-20 Safely
│   └── Dashboard_and_SyncControl.md           <-- Web Dashboard & Emergency Controls Guide
│
├── 02_DEVELOPER_TECHNICAL/                    <-- Core Engine Mechanics & Internals
│   ├── Startup_and_Resilience_Flow.md         <-- OWIN Boot & Storage Retry Circuit
│   ├── Hangfire_Architecture.md               <-- SQL Storage, Workers & TenantCycleLock
│   ├── AP_Inbound_Sync_Engine.md              <-- SBDH Parsing, Party Rules & UUID Validation
│   ├── AR_Outbound_Sync_Engine.md             <-- HANA Polling, Idempotency & Taxilla Dispatch
│   ├── Database_and_Tenant_Isolation.md       <-- TenantGuard, 32/64-Bit Drivers & CUFD Checks
│   └── Logging_and_Audit_Catalogue.md         <-- C:\10XLogs Structure & Step Catalogue
│
├── 03_DIAGRAMS/                               <-- Source Mermaid Architectural Diagrams
│   ├── Startup_Flow.mmd                       <-- OWIN Boot & Retry Sequence
│   ├── Tenant_Loop_Execution.mmd              <-- Sequential Multi-Tenant Cycle Flow
│   ├── Single_Tenant_Sequence.mmd             <-- End-to-End Inbound Execution Sequence
│   ├── Twenty_Tenant_Architecture.mmd         <-- 20-Tenant Isolation Topology
│   └── Error_Handling_StateMachine.mmd        <-- Document Failure & Backoff Transitions
│
├── 01_ARCHITECTURE.md                         <-- Baseline System Architecture & Sequence Flows
├── 02_CLASS_REFERENCE.md                      <-- Exhaustive Class Reference & Preservation Matrix
├── 03_TEST_PLAN.md                            <-- Test Plan, Test Cases & Release Gates
├── 04_DATA_CONFIRMATION.sql                   <-- 18 Read-Only SAP HANA Audit SQL Queries
├── 04_DATA_CONFIRMATION.md                    <-- SQL Query Guide & "Where to Look" Matrix
├── 05_TROUBLESHOOTING_AND_RUNBOOK.md          <-- Incident Resolution, Error Codes & Runbooks
└── 06_DIAGNOSTICS_TOOL.md                     <-- HangfireTemplate.Diagnostics.exe User Manual
```

---

## 📑 Core Documentation Modules

### 1. Executive & System Architecture Overview
* **[00_OVERVIEW/Architecture_Evolution.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/Architecture_Evolution.md)**: Details the transformation across 3 eras:
  1. *Single DB (Pre-2024)*: Hardcoded configurations, single-thread, zero isolation.
  2. *5 Databases (Mid-2024)*: Initial multi-tenancy, risk of thread starvation, uncoordinated concurrency.
  3. *20 Tenants (Current)*: Strictly enforced `MaxTenants = 20`, sequential execution, `TenantRotationManager` fairness, `TenantGuard` schema verification, and cooperative cycle budgets.
* **[00_OVERVIEW/Executive_Overview.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/Executive_Overview.md)**: High-level system purpose, enterprise ROI, compliance alignment, and operational guarantees.
* **[00_OVERVIEW/System_Capabilities_Matrix.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/00_OVERVIEW/System_Capabilities_Matrix.md)**: Precise engineering parameters, hard limits, capacity thresholds, and testing status.

### 2. Operational & Configuration Runbooks
* **[01_OPERATOR_GUIDE/Configuration_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Configuration_Guide.md)**: Complete guide covering:
  - `Web.config`: Connection strings, Taxilla credentials, cycle budgets (`CycleBudgetSeconds = 540`).
  - `tenants.config`: Full dictionary of all 15 XML attributes (`id`, `name`, `companyDb`, `dbServer`, `sapUser`, `serviceLayerUrl`, `batchSize`, etc.).
* **[01_OPERATOR_GUIDE/Tenant_Management_Guide.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Tenant_Management_Guide.md)**: Step-by-step SOP for provisioning new tenants (6 through 20) with pre-onboarding checklists, CUFD audits, validation CLI checks, and rollback plans.
* **[01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_OPERATOR_GUIDE/Dashboard_and_SyncControl.md)**: How to monitor and control jobs using the Hangfire Web UI and `SyncControl.cshtml` (global pause via `service_state.json`, per-tenant toggle, and execution locks).

### 3. Developer & Technical References
* **[02_DEVELOPER_TECHNICAL/Startup_and_Resilience_Flow.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Startup_and_Resilience_Flow.md)**: OWIN boot pipeline, background SQL Server storage health check, exponential backoff (5s, 10s, 30s, 60s), and delayed job scheduling.
* **[02_DEVELOPER_TECHNICAL/Hangfire_Architecture.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Hangfire_Architecture.md)**: SQL Server job storage, queue layout (`default`, `ap`, `ar`), `TenantCycleLock`, job state transitions, and server lifecycle.
* **[02_DEVELOPER_TECHNICAL/AP_Inbound_Sync_Engine.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/AP_Inbound_Sync_Engine.md)**: Complete inbound pipeline: Taxilla OAuth2 token caching, XML payload parsing, strict supplier/customer party preservation (`ResolveParties_NoSwap`), raw XML UUID extraction (no fallback), and Service Layer UDO POSTing.
* **[02_DEVELOPER_TECHNICAL/AR_Outbound_Sync_Engine.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/AR_Outbound_Sync_Engine.md)**: Outbound pipeline: querying `OINV`/`ORIN` by `U_ARSYNC = 'P'`, duplicate prevention via `U_SAPID`, Taxilla dispatch, and atomic HANA flag updates.
* **[02_DEVELOPER_TECHNICAL/Database_and_Tenant_Isolation.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Database_and_Tenant_Isolation.md)**: Anti-pollution mechanisms: `TenantGuard.ValidateHanaConnection` (`SELECT CURRENT_SCHEMA FROM DUMMY`), 32/64-bit HANA client auto-detection, and CUFD metadata verification.
* **[02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md)**: Log architecture under `C:\10XLogs`, standard 8-field pipeline format, complete step code glossary, secret masking, and operational PowerShell scripts.

---

## 🛠️ Verification & Diagnostic Utilities

| Utility / Script | Location | Purpose |
| :--- | :--- | :--- |
| **Diagnostics CLI** | `HangfireTemplate.Diagnostics.exe` | Non-destructive CLI tool for health checks, preflights, and log triage. |
| **HANA SQL Suite** | `docs/04_DATA_CONFIRMATION.sql` | 18 read-only SQL queries to verify UDO data, party mapping, and sync status. |
| **Automated Unit Tests** | `HangfireTemplate.Tests` | 99 automated unit tests verifying party mappings, UUID checks, and isolation. |
| **PowerShell Log Triage** | `docs/02_DEVELOPER_TECHNICAL/Logging_and_Audit_Catalogue.md#powershell` | Fast search and error log aggregators for support engineers. |

---

## 🛡️ Architectural Invariants & Guarantees

1. **Max Tenant Guard**: `TenantRegistry.MaxTenants = 20`. Any excess tenants are rejected at startup with `TENANT_LIMIT_EXCEEDED`.
2. **Deterministic Concurrency**: Inbound and Outbound cycles process tenants **sequentially**, eliminating CPU spikes and multi-tenant memory thrashing.
3. **Strict Data Isolation**: Every database connection verifies `CURRENT_SCHEMA == tenant.CompanyDb`. Cross-database writing is architecturally impossible.
4. **No-Swap Party Invariant**: SBDH Sender is mapped directly to `U_Sup*` and Receiver to `U_Cst*` for all AP rows.
5. **No UUID Fallback**: AP invoices preserve the raw XML UUID. Non-canonical formats log `UUID_INVALID_FORMAT` without corrupting the value or substituting invoice numbers.
6. **Cooperative Cycle Budget**: The tenant loop respects `CycleBudgetSeconds = 540` (9 minutes), gracefully suspending processing before the next 10-minute cycle fires.
