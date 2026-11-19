# 06 - Diagnostics CLI Manual & Safety Architecture

This document provides a comprehensive operational manual for the **HangfireTemplate Diagnostics CLI** (`HangfireTemplate.Diagnostics.exe`), located in `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate.Diagnostics`.

---

## 1. Overview & Architecture

The Diagnostics Tool is a standalone, read-only diagnostic and verification utility designed to audit multi-tenant configurations, validate SAP HANA and Service Layer connectivity, perform preflight dry-runs without committing database transactions, reconcile document synchronization states, and parse historical logs for errors and cross-database contamination.

```
+-------------------------------------------------------------------------------+
|                       HangfireTemplate.Diagnostics.exe                        |
|                                                                               |
|   +-------------------+  +--------------------+  +------------------------+   |
|   |   config-check    |  |       health       |  |       preflight        |   |
|   +-------------------+  +--------------------+  +------------------------+   |
|   +-------------------+  +--------------------+  +------------------------+   |
|   |     reconcile     |  |        logs        |  |  serverrun / all       |   |
|   +-------------------+  +--------------------+  +------------------------+   |
+-------------------------------------------------------------------------------+
                                      |
         +----------------------------+-----------------------------+
         |                                                          |
         v                                                          v
+-------------------------------+                         +---------------------+
|  Safety / Isolation Boundary   |                         |  Reporting Engine   |
|  - ReadOnlyHanaConnection     |                         |  - Markdown (.md)   |
|  - ReadOnlyHttpTransport      |                         |  - JSON (.json)     |
|  - NoWriteTransportDecorator  |                         |  - Console Summaries|
+-------------------------------+                         +---------------------+
```

---

## 2. Read-Only Safety Architecture

The Diagnostics Tool is engineered to be **strictly non-destructive**. It can be safely executed against live production databases and Service Layer endpoints without risking data corruption or flag modifications.

### 2.1 `ReadOnlyHanaConnection` (`Safety\ReadOnlyHanaConnection.cs:15-120`)
- Wraps the underlying `Sap.Data.Hana.HanaConnection`.
- Inspects every SQL command text before execution.
- Intercepts and rejects any statement matching `INSERT`, `UPDATE`, `DELETE`, `DROP`, `ALTER`, `TRUNCATE`, `CREATE`, or `MERGE` with an `InvalidOperationException`.
- Ensures that only `SELECT` queries are permitted to execute against SAP HANA.

### 2.2 `ReadOnlyHttpTransport` & `NoWriteTransportDecorator` (`Safety\NoWriteTransportDecorator.cs:10-55`)
- Wraps `ITaxillaHttpTransport`.
- Permits `GET` and read queries (e.g. testing Service Layer login session or checking metadata).
- Replaces any outbound `POST`, `PUT`, or `PATCH` call with a simulated dry-run response.
- Guarantees that no actual records are inserted into SAP Service Layer (`TNX_INV_UDO`) or updated in Taxilla during preflight runs.

---

## 3. Command Reference

### 3.1 `config-check`
Audits `tenants.config` and `Web.config` for structural validity, credential completeness, and configuration risks.

- **Class**: `ConfigCheckCommand.cs:15-180`
- **What it checks**:
  - Connection string format matches `Server=host:30015;UserName=...;Password=...;CurrentSchema=...`.
  - Service Layer URLs use valid HTTPS scheme and port.
  - Detects duplicate `Id` or `CompanyDb` entries.
  - Warns on placeholder credentials (`CHANGEME`, `your_password`).
  - Validates `RetryCount` and backoff settings.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe config-check
  ```

---

### 3.2 `health`
Tests live network connectivity and API responsiveness across all configured tenants.

- **Class**: `HealthCommand.cs:18-240`
- **What it checks**:
  - Direct HANA DB TCP connection and schema existence.
  - SAP Service Layer `/b1s/v1/Login` authentication.
  - UDO `TNX_INV_UDO` registration verification.
  - Required CUFD user-defined fields verification.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe health --tenant MOBH_PROD
  ```

---

### 3.3 `preflight`
Performs a safe dry-run synchronization of pending documents. Evaluates duplicate detection, payload serialization, and schema validation without posting or altering flags.

- **Class**: `PreflightCommand.cs:20-310`
- **Flags**:
  - `--max <n>`: Limit number of candidate documents to evaluate (default: 50).
  - `--ap`: Run preflight for AP inbound documents only.
  - `--ar`: Run preflight for AR outbound documents only.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe preflight --tenant MOBH_PROD --ar --max 10
  ```

---

### 3.4 `reconcile`
Performs deep database reconciliation between source documents (`OINV`/`ORIN`) and target tables (`@TNX_INV_HDR`/`@TNX_INV_DTL`).

- **Class**: `ReconcileCommand.cs:18-295`
- **What it identifies**:
  - Documents flagged `U_ARSYNC = 'Y'` but missing in `@TNX_INV_HDR`.
  - Documents present in `@TNX_INV_HDR` but whose source flag is not `'Y'`.
  - Stuck pending documents (`U_ARSYNC = 'P'` older than 2 hours).
  - Documents in failed retry state (`U_ARSYNC = 'E'`).
  - AP header records with 0 child lines in `@TNX_INV_DTL`.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe reconcile --tenant MOBH_PROD
  ```

---

### 3.5 `logs` & `logs --errors 206`
Scans and parses historical `TenXLogger` log files to extract operational metrics, performance statistics, and anomalous patterns.

- **Class**: `LogsCommand.cs:25-420`
- **Flags**:
  - `--days <n>`: Number of days of historical logs to scan (default: 30).
  - `--path <path>`: Custom log folder path to search.
  - `--errors 206`: Dedicated filter for SAP Service Layer login failures and field validation errors.
- **What it detects**:
  - Cross-database schema contamination (e.g. tenant A operations logged under tenant B).
  - Unredacted credentials or cleartext passwords logged.
  - Hangfire schedule gaps (> 6 minutes between runs).
  - Unfinished/interrupted sync runs.
  - Latency percentiles ($p_{50}$, $p_{95}$) per tenant database.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe logs --days 14
  HangfireTemplate.Diagnostics.exe logs --errors 206
  ```

---

### 3.6 `serverrun`
Automated sequential health and sanity check designed for automated deployment pipelines or pre-go-live verification.

- **Class**: `ServerRunCommand.cs:15-140`
- **Execution Flow**:
  1. `config-check` across all tenants.
  2. `health` check on target tenants.
  3. **Fail-Fast Barrier**: If health check fails for a tenant, aborts further testing for that tenant.
  4. `preflight` dry-run (capped at 25 docs).
  5. `reconcile` audit.
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe serverrun --tenant MOBH_PROD
  ```

---

### 3.7 `all`
Runs the complete diagnostic suite (`config-check`, `health`, `preflight`, `reconcile`, and `logs`) across all active tenants that do not have placeholder credentials.

- **Class**: `Program.cs:150-175`
- **Example**:
  ```cmd
  HangfireTemplate.Diagnostics.exe all
  ```

---

## 4. Command-Line Options & Flags Reference

| Flag / Option | Argument | Description | Default |
| :--- | :--- | :--- | :--- |
| `--tenant` | `<tenant_id>` | Restrict diagnostic operations to a single tenant ID (matches `id` in `tenants.config`). | All configured tenants |
| `--all` | None | Run explicitly across all configured tenants. | False |
| `--ap` | None | Evaluate only AP Inbound sync pipelines. | Both AP and AR enabled |
| `--ar` | None | Evaluate only AR Outbound sync pipelines. | Both AP and AR enabled |
| `--max` | `<integer>` | Maximum number of documents to evaluate during `preflight`. | 50 |
| `--days` | `<integer>` | Number of historical calendar days to scan during `logs`. | 30 |
| `--errors` | `<code>` | Filter specific error codes during `logs` scan (e.g. `206`, `-1000`). | None |
| `--path` | `<directory>` | Override default log search folder for `logs` command. | Configured `LogPath` |

---

## 5. Required SAP HANA Permissions for Diagnostics

To adhere to the principle of least privilege, run the Diagnostics CLI under a dedicated read-only database user:

```sql
-- Create read-only diagnostics user
CREATE USER "EINV_DIAG_USER" PASSWORD "SecureDiagnosticPassword123!" 
    NO FORCE_FIRST_PASSWORD_CHANGE;

-- Grant metadata and table read permissions
GRANT CATALOG READ TO "EINV_DIAG_USER";
GRANT SELECT ON SCHEMA "MOBH_PROD" TO "EINV_DIAG_USER";

-- Specifically required tables:
-- "CUFD", "OUDO", "OINV", "ORIN", "@TNX_INV_HDR", "@TNX_INV_DTL"
```

---

## 6. Interpreting Diagnostic Reports

All reports are automatically written to:
`<AppDomain.BaseDirectory>\DiagnosticsReports\<yyyyMMdd_HHmmss>\`

### 6.1 Report Artifacts
Each run produces two output formats:
1. **Markdown Report (`.md`)**: Human-readable tables with status icons, executive summaries, and remediation action items.
2. **JSON Report (`.json`)**: Machine-readable structured telemetry for ingestion by monitoring systems or CI/CD pipelines.

### 6.2 Key Result Indicators
- **`[PASS]` / `Ready=True`**: Component is healthy and ready for live synchronization.
- **`[WARN]` / `RiskWarnings`**: Non-critical issue (e.g. placeholder tenant found, or high latency).
- **`[FAIL]` / `FailedFast=True`**: Critical issue preventing synchronization. Sync will be refused by `TenantGuard`.
