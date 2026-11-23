# Developer & Operator Reference: Logging Architecture & Log Catalogue

## 1. Central Logging Overview
The solution routes all operational events through `TenXLogger` (`Services\TenXLogger.cs`).

Key logging properties:
* **Root Directory:** Default is `C:\10XLogs`.
* **Database Segregation:** Logs are placed in subdirectories named after the Hangfire SQL Server database (`<DatabaseTag>`).
* **Subsystem Segregation:** Three distinct area folders:
  - `Hangfire\`: Job registration, lifecycle, state changes, heartbeat, and cycle summaries.
  - `TaxillaSync\`: API calls, document mapping, Service Layer postings, and UBL validations.
  - `Errors\`: Warning, Error, and Fatal events mirrored for immediate triage.
* **Auto-Rolling:** Files roll at 20MB (`_001.log`, `_002.log`).
* **Automated Retention:** Daily maintenance purges log files older than 30 days.

```
C:\10XLogs\
└── ECCF_TESTLIVENEW\
    ├── Hangfire\
    │   └── ECCF_TESTLIVENEW_Hangfire_20261120.log
    ├── TaxillaSync\
    │   └── ECCF_TESTLIVENEW_TaxillaSync_20261120.log
    └── Errors\
        └── ECCF_TESTLIVENEW_Errors_20261120.log
```

---

## 2. Standard 8-Field Pipe-Delimited Log Format
Every line written by `TenXLogger` follows an unvarying 8-column layout:
```text
Timestamp | Level | Area | RunId | DocRef | TxId | Step | Message
```

| Column # | Field Name | Description | Example Value |
| :---: | :--- | :--- | :--- |
| **1** | `Timestamp` | Millisecond-precision timestamp (`yyyy-MM-dd HH:mm:ss.fff`) | `2026-11-20 10:45:01.123` |
| **2** | `Level` | Severity level (`INFO`, `WARNING`, `ERROR`, `FATAL`) | `INFO` |
| **3** | `Area` | Subsystem area (`Hangfire`, `TaxillaSync`, `TenantRegistry`) | `TaxillaSync` |
| **4** | `RunId` | Unique 8-character hex ID identifying a specific execution pass | `run12345` |
| **5** | `DocRef` | Invoice number, InstanceIdentifier, or Tenant ID | `1000684728_ARINV_10001` |
| **6** | `TxId` | Taxilla transaction ID or correlation token | `tx9876` |
| **7** | `Step` | Specific lifecycle step code | `DOC_POST_SUCCESS` |
| **8** | `Message` | Sanitized diagnostic message (credentials redacted) | `Posted UDO TNX_INV_UDO successfully. DocEntry=185` |

---

## 3. Complete Step Name Catalogue

### Cycle & Job Lifecycle Steps (`Hangfire`)
* `CYCLE_START`: Emitted when an AP or AR cycle begins, detailing enabled tenant count and budget.
* `CYCLE_END`: Emitted when all tenants are evaluated, outputting the formatted summary table.
* `CYCLE_DEADLINE`: Emitted if the 540-second budget is reached before all tenants finish.
* `CYCLE_SKIPPED`: Emitted when `TenantCycleLock` detects a previous cycle is still in progress.
* `CYCLE_FAILED`: Emitted when every enabled tenant in the cycle fails.
* `JOB_PAUSED`: Emitted when an execution pass is skipped due to an administrative pause.
* `HEARTBEAT`: Periodic 1-hour heartbeat detailing memory, thread pool, and disk space.

### Tenant-Level Lifecycle Steps (`Hangfire` / `TenantRegistry`)
* `TENANT_START`: Emitted when an individual tenant begins processing.
* `TENANT_END`: Emitted when an individual tenant finishes, reporting duration and status.
* `TENANT_NOT_READY`: Emitted when a tenant fails configuration validation.
* `TENANT_LIMIT_EXCEEDED`: Emitted when more than 20 enabled tenants are configured.
* `TENANT_BACKOFF_SKIP`: Emitted when a tenant is skipped due to active connect backoff.
* `TENANT_PAUSED`: Emitted when a tenant is paused via the dashboard.
* `TENANT_TIMEOUT`: Emitted when a tenant exceeds its timeout cap.
* `TENANT_GUARD_FAIL`: Emitted if `CURRENT_SCHEMA` does not match `tenant.CompanyDb`.

### Document Ingestion & Synchronization Steps (`TaxillaSync`)
* `DOC_MAP`: Emitted during UBL XML to UDO payload construction.
* `UUID_INVALID_FORMAT`: Emitted when `<cbc:UUID>` does not conform to RFC 4122 (8-4-4-4-12 hex).
* `UUID_MISSING`: Emitted when `<cbc:UUID>` is absent or empty.
* `DOC_SKIP_DUPLICATE`: Emitted when an invoice is already present in `@TNX_INV_HDR`.
* `DOC_POST_SUCCESS`: Emitted when Service Layer successfully creates `@TNX_INV_UDO` record.
* `SL_POST_FAIL`: Emitted when Service Layer rejects a document.
* `TAXILLA_AUTH_FAIL`: Emitted when Taxilla OAuth2 token acquisition fails.

---

## 4. Secret Redaction Rules
`TenXLogger.Redact` (`TenXLogger.cs:257-275`) executes automated regex scrubbing on all log messages before writing to disk:
1. **Bearer Tokens:** `Bearer eyJ...` $\rightarrow$ `Bearer ***REDACTED***`
2. **Basic Auth:** `Basic YWRt...` $\rightarrow$ `Basic ***REDACTED***`
3. **Connection Passwords:** `Password=secret;` or `PWD=secret;` $\rightarrow$ `Password=***REDACTED***;`
4. **Raw XML Payloads:** Any message containing `<StandardBusinessDocument`, `<Invoice`, or `<CreditNote` is stripped to prevent logging confidential customer tax data.

---

## 5. Useful PowerShell Commands for Operators

### Tail Live Inbound Sync Events:
```powershell
Get-Content -Path "C:\10XLogs\*\TaxillaSync\*.log" -Tail 20 -Wait
```

### Search for All UUID Format Warnings:
```powershell
Get-ChildItem -Path "C:\10XLogs" -Filter "*.log" -Recurse |
    Select-String -Pattern "UUID_INVALID_FORMAT|UUID_MISSING"
```

### Trace All Events for a Specific Invoice:
```powershell
Get-ChildItem -Path "C:\10XLogs" -Filter "*.log" -Recurse |
    Select-String -Pattern "1000684728_ARINV_10001"
```

### Inspect Recent Errors and Failures:
```powershell
Get-ChildItem -Path "C:\10XLogs\*\Errors\*.log" |
    Select-Object -Last 1 |
    Get-Content -Tail 50
```
