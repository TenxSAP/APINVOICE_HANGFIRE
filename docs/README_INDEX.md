# HangfireTemplate Multi-Tenant E-Invoicing System Documentation

Welcome to the comprehensive technical documentation for the **HangfireTemplate -MOBH** enterprise e-invoicing synchronization system.

This repository provides automated, multi-tenant e-invoice integration between SAP Business One (HANA) and Taxilla:
- **AP Inbound**: Taxilla &rarr; SAP Business One (`@TNX_INV_HDR` / `@TNX_INV_DTL` via Service Layer UDO `TNX_INV_UDO` with `U_TYPE = 'AP'`).
- **AR Outbound**: SAP Business One (`OINV` / `ORIN` with `U_XML`) &rarr; same UDO (`TNX_INV_UDO` with `U_TYPE = 'AR'`), updating tracking flags (`U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG`).

---

## Documentation Roadmap

```
docs/
├── README_INDEX.md                    <-- You are here (Master Navigation Index)
├── 01_ARCHITECTURE.md                 <-- System Architecture, Data Flow, Sequence Diagrams
├── 02_CLASS_REFERENCE.md              <-- Full Class Reference, Call Graphs, Preservation Matrix
├── 03_TEST_PLAN.md                    <-- Unit & Integration Test Plan, Go/No-Go Gate
├── 04_DATA_CONFIRMATION.sql           <-- Read-Only SAP HANA Audit SQL Queries
├── 04_DATA_CONFIRMATION.md            <-- Companion Guide & "Where to Look" Triage Matrix
├── 05_TROUBLESHOOTING_AND_RUNBOOK.md  <-- Incident Resolution, Runbooks, Password Rotation
└── 06_DIAGNOSTICS_TOOL.md             <-- Read-Only Diagnostics CLI Tool Manual
```

---

## Document Summaries

### [01. System Architecture & Workflows](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/01_ARCHITECTURE.md)
Comprehensive architectural overview detailing:
- Multi-tenant execution model and sequential loop processing.
- End-to-end Mermaid sequence diagrams for AP Inbound, AR Outbound, and Retry Backoff.
- Data model, SAP UDO structure, and party swap business rules (`U_TYPE = 'AP'` vs `U_TYPE = 'AR'`).
- Configuration schema reference (`tenants.config` and `Web.config`).
- Physical file and directory layouts (Logs, RetryState, DiagnosticsReports).

### [02. Class Reference & Technical Inventory](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/02_CLASS_REFERENCE.md)
Exhaustive reference of every class and interface across the solution:
- Detailed breakdown of jobs, managers, payloads, and transport adapters with `file:line` citations.
- Complete call graph matrix showing execution paths.
- Static field thread safety audit verifying absence of cross-tenant leakage.
- Strict code preservation matrix proving 100% untouched legacy AP signatures.

### [03. Test Plan & Go-Live Verification](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/03_TEST_PLAN.md)
Rigorous quality assurance and verification roadmap:
- Catalog of all 53 automated unit tests in `HangfireTemplate.Tests`.
- Pre-requisite environmental checklist (CUFD counts, UDO status, port readiness).
- 22 staged integration test procedures (T01 - T22) with setup, actions, and assertions.
- HANA SQL queries for selecting production-like test candidates.
- Formal Go/No-Go release gate criteria.

### [04. Data Confirmation SQL Scripts](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/04_DATA_CONFIRMATION.sql)
Suite of 18 read-only (`SELECT`) SAP HANA SQL queries:
- **Group A**: Metadata & Readiness Audits (CUFD UDF audit, UDO registration).
- **Group B**: AP Inbound Confirmation (Pending, Integrated, Duplicates, Mappings).
- **Group C**: AR Outbound Confirmation (Pending, Posted, Failed, Duplicates, Key Cross-Checks).
- **Group D**: System Invariants & Safety Checks (Key formatting, Cross-DB checks, Party swap).

### [04. Data Confirmation Guide & Triage Matrix](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/04_DATA_CONFIRMATION.md)
Operational companion to the SQL confirmation queries:
- Step-by-step execution instructions for SAP HANA Studio and SAP HANA Database Explorer.
- Schema context configuration guidelines and least-privilege audit roles.
- The **"Where to Look"** triage matrix mapping questions (e.g., *"Did invoice 1234 get synced?"*) directly to SQL queries, log greps, retry JSON files, dashboard pages, and CLI commands.

### [05. Troubleshooting Guide & Operations Runbook](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/05_TROUBLESHOOTING_AND_RUNBOOK.md)
Production operational support handbook:
- Comprehensive Error Catalog covering SAP -1000, -1116, 206, HTTP 400/500, `TENANT_NOT_READY`, `RUN_LOCK_BUSY`, `EXHAUSTED`, and `error-failsafe`.
- Daily and weekly maintenance checklists for system operators.
- Security runbook for password rotation and DPAPI configuration encryption using `aspnet_regiis`.
- Manual document retry reset procedures and SQL reset statements.
- Recommended SAP HANA indexes for high-volume performance.
- Architectural boundaries and known system limitations.

### [06. Diagnostics CLI Manual](file:///C:/MANOHAR/HangfireTemplate%20duplicate%20fix/HangfireTemplate%20-MOBH/docs/06_DIAGNOSTICS_TOOL.md)
Detailed user guide for `HangfireTemplate.Diagnostics.exe`:
- Safety architecture featuring non-destructive interceptors (`ReadOnlyHanaConnection`, `ReadOnlyHttpTransport`).
- Command reference for `config-check`, `health`, `preflight`, `reconcile`, `logs`, `serverrun`, and `all`.
- Command-line flags and parameters guide (`--tenant`, `--all`, `--ap`, `--ar`, `--max`, `--days`).
- Minimal database permissions needed for execution.
- Guide to interpreting Markdown and JSON diagnostic report outputs.

---

## Quick Reference: Solution Projects

| Project Name | Path | Purpose |
| :--- | :--- | :--- |
| **HangfireTemplate** | `HangfireTemplate\HangfireTemplate.csproj` | Core Hangfire scheduling and sync engine (AP inbound & AR outbound). |
| **HangfireTemplate.Tests** | `HangfireTemplate.Tests\HangfireTemplate.Tests.csproj` | Comprehensive test suite (53 unit tests). |
| **HangfireTemplate.Diagnostics** | `HangfireTemplate.Diagnostics\HangfireTemplate.Diagnostics.csproj` | Standalone read-only diagnostic and verification CLI tool. |
