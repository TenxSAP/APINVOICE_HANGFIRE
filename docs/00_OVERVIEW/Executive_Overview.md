# Executive Overview: Multi-Tenant Hangfire Invoice Synchronization Engine

## 1. System Mission & Scope
The **HangfireTemplate** synchronization engine is a mission-critical middleware solution designed to bridge **SAP Business One** on SAP HANA with the **Taxilla Cloud E-Invoicing Platform**.

The system automates:
* **Inbound AP E-Invoicing:** Retrieves UAE PINT compliant StandardBusinessDocument (UBL 2.1) XML invoices and credit notes from Taxilla, extracts header and item details, checks for duplicate submissions, maps party data directly (no-swap), and posts records directly into SAP Business One User-Defined Objects (`@TNX_INV_HDR` / `@TNX_INV_DTL`) via the SAP Service Layer.
* **Outbound AR E-Invoicing:** Queries approved SAP Business One sales invoices (`OINV`) and credit notes (`ORIN`), validates tax compliance, maps data into standard UDO format, and submits documents to Taxilla for tax authority clearance.
* **Multi-Tenant Operations:** Scaled to manage up to **20 isolated tenants/databases** on a scheduled 10-minute cadence without cross-tenant database leakage or mutual starvation.

---

## 2. Technology Stack

| Layer | Technologies & Frameworks | Description |
| :--- | :--- | :--- |
| **Runtime & Host** | .NET Framework 4.8 / ASP.NET MVC 5 / OWIN | Hosted on Microsoft Internet Information Services (IIS 8.5+) |
| **Job Orchestration** | Hangfire Core 1.8.14, Hangfire.SqlServer | Persistent background job processing with SQL Server storage |
| **Database Engines** | SAP HANA (2.0 SPS04+) & Microsoft SQL Server (2016+) | SAP HANA for ERP business data; SQL Server for Hangfire state |
| **Database Drivers** | `Sap.Data.Hana` (v2.24+) & `System.Data.Odbc` (`HDBODBC` / `HDBODBC32`) | Dual ADONET and ODBC support with auto-bitness resolution |
| **API Protocols** | REST / JSON / HTTPs / TLS 1.2+ / XML (UBL 2.1 / Peppol BIS / UAE PINT) | Service Layer & Taxilla OAuth2 API communication |
| **Logging & Diagnostics** | `TenXLogger` / Pipe-Delimited Structured File Logging | Central rolling logs in `C:\10XLogs`, secret redaction, auto-retention |

---

## 3. Core Architectural Pillars

```
+---------------------------------------------------------------------------------------------------+
|                                 CORE ARCHITECTURAL PILLARS                                        |
+---------------------------------------------------------------------------------------------------+
|  1. CAPACITY GUARD          | Strictly enforces a maximum of 20 active tenants (TenantRegistry.cs)|
|  2. RESILIENT BOOT          | Probes SQL storage; background loop avoids IIS startup crashes     |
|  3. DEADLINE & ROTATION     | 540s cooperative deadline + fairness rotation eliminates starvation  |
|  4. PHYSICAL SCHEMA GUARD   | Verifies CURRENT_SCHEMA via SQL to guarantee zero cross-db leakage|
|  5. FAULT ISOLATION         | Exponential connect backoff (1m..15m) skips failing tenants in 0ms  |
|  6. HOT RELOAD              | Updates tenants.config on next cycle without recycling IIS AppPool  |
|  7. OPERATOR CONTROL        | Master SyncControl UI with One-Click Stop/Start & per-tenant pause  |
+---------------------------------------------------------------------------------------------------+
```

---

## 4. Operational Guarantees
1. **Zero Cross-Database Contamination:** `TenantGuard.ValidateHanaConnection` physically issues `SELECT CURRENT_SCHEMA FROM DUMMY` over every connection. If the returned schema does not match the configured tenant database name, execution halts immediately with a fatal error.
2. **Deterministic Processing Deadlines:** No single tenant can hang or monopolize the synchronization engine. Every tenant is constrained by `Math.Min(tenantTimeout, remainingBudget)`, and the total cycle is bound to 540 seconds.
3. **Continuous Operation During Partial Outages:** If 3 out of 20 tenant databases are offline, the 3 failing tenants enter exponential backoff and are skipped instantly. The remaining 17 healthy tenants process their invoices without delay.
4. **Resilient Configuration Governance:** If an administrator introduces a typo or syntax error into `tenants.config`, the engine logs the parse error, displays a clear red alert banner on the dashboard, and continues running smoothly with the last known good configuration.
