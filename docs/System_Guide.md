# SAP Business One & Taxilla Multi-Tenant Invoice Synchronization Engine
## Comprehensive Operator & Developer System Guide

**Project Baseline:** November 2026  
**Application Solution:** `HangfireTemplate.sln`  
**Root Path:** `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH`  
**Security Classification:** Strict Masking Applied (`[REDACTED]`, `example.invalid`, `CHANGE_ME`, `000000`)

---

## 1. Overview

### 10-Line System Summary
1. The system is a Windows IIS-hosted ASP.NET MVC / OWIN background synchronization service powered by Hangfire.
2. It polls incoming Peppol e-Invoices (Accounts Payable / AP) from Taxilla and extracts standard UBL XML payloads.
3. It resolves trading parties without swapping (supplier remains supplier, customer remains customer).
4. It performs HANA database-level duplicate detection against SAP B1 custom tables (`@TNX_INV_HDR` & `@TNX_INV_DTL`).
5. It posts validated AP documents to the SAP Business One Service Layer UDO endpoint via HTTPS REST calls.
6. Optionally, it synchronizes outbound Sales Invoices and Credit Memos (Accounts Receivable / AR) back to Taxilla.
7. It supports up to 20 isolated business tenants per deployment without cross-tenant state leakage.
8. The synchronization engine fires on a continuous 10-minute cron schedule (`*/10 * * * *`).
9. An operational state manager ensures auto-start on IIS boot and preserves intentional operator STOP actions.
10. A web-based operational dashboard provides real-time monitoring, tenant readiness, heartbeats, and STOP/START controls.

### High-Level Component Architecture Diagram

```mermaid
flowchart TD
    subgraph IIS["IIS Web Server & Application Pool"]
        W3SVC["W3SVC / WAS Service"] --> AppPool["AlwaysRunning AppPool"]
        AppPool --> AppInit["Application Initialization (/Home/Health)"]
        AppInit --> OwinStart["OWIN Startup (Startup.cs)"]
    end

    subgraph StateStorage["State & Configuration (App_Data & Local Files)"]
        WebCfg["Web.config (AppSettings)"]
        TenantsCfg["tenants.config (Tenant Definitions)"]
        StateJson["App_Data/service_state.json"]
        HangfireDB[("Hangfire Job Storage (SQL Server)")]
    end

    subgraph Engine["Hangfire Background Engine"]
        OwinStart --> ServiceMgr["ServiceStateManager"]
        StateJson -.-> ServiceMgr
        ServiceMgr -->|State = RUNNING| HfServer["Hangfire BackgroundJobServer"]
        HfServer --> RecurJob["RecurringJob: AP & AR Invoices (10-min Cron)"]
        RecurJob --> CycleGuard["Cycle & Concurrency Guard (TenantCycleLock)"]
        CycleGuard --> RotationMgr["TenantRotationManager (Fairness Order)"]
        RotationMgr --> TenantLoop["Tenant Loop (Up to 20 Tenants)"]
    end

    subgraph PerTenant["Per-Tenant Isolated Execution Context"]
        TenantLoop --> TenantCtx["AsyncLocal<TenantContext>"]
        TenantCtx --> HanaConn["HANA ODBC / Native Connection"]
        TenantCtx --> PartyRes["ResolveParties_NoSwap (APINVOICE_SYNC)"]
        TenantCtx --> ServiceLayer["SAP B1 Service Layer REST Client"]
    end

    subgraph External["External Systems"]
        HanaConn <--> SAPHana[("SAP HANA Database (@TNX_INV_*)")]
        ServiceLayer <--> SAPB1SL["SAP Business One Service Layer"]
        TenantCtx <--> TaxillaAPI["Taxilla Cloud E-Invoicing Platform"]
    end

    subgraph Dashboard["Operator UI (MVC Dashboard)"]
        Browser["Operator Browser"] <--> HomeCtrl["HomeController (/Home/Index & /SyncControl)"]
        HomeCtrl <--> ServiceMgr
        HomeCtrl <--> TenantReg["TenantRegistry"]
        HomeCtrl <--> Heartbeat["TenantRunHistoryTracker"]
    end
```

#### Plain-Text Fallback Diagram
```text
+----------------------------------------------------------------------------------------------------+
| IIS HOST: AlwaysRunning AppPool -> Application Initialization -> OWIN Startup (Startup.cs)        |
+----------------------------------------------------------------------------------------------------+
                                             |
                   +-------------------------+-------------------------+
                   | Reads Web.config & tenants.config                 | Reads App_Data/service_state.json
                   v                                                   v
+---------------------------------------+             +---------------------------------------+
| TenantRegistry (MaxTenants = 20)      |             | ServiceStateManager (Auto-Start / Stop)|
+---------------------------------------+             +---------------------------------------+
                   |                                                   |
                   +-------------------------+-------------------------+
                                             v
                      +---------------------------------------------+
                      | Hangfire Server & Recurring 10-Minute Jobs  |
                      +---------------------------------------------+
                                             |
                         [TenantCycleLock: No Overlapping Cycles]
                         [TenantRotationManager: Round-Robin Fairness]
                                             |
                                             v
+----------------------------------------------------------------------------------------------------+
| TENANT EXECUTION LOOP (Sequential or Parallelism max 3; Timeout 240s per tenant)                   |
|  * TenantContext.Current (AsyncLocal isolation)                                                    |
|  * Open Dedicated HANA Connection -> Query Pending Staging Rows                                   |
|  * Parse Taxilla UBL XML -> ResolveParties_NoSwap (Supplier=Supplier, Customer=Customer)          |
|  * Duplicate Check against @TNX_INV_HDR (U_DocNum / U_TaxillaDocId)                                |
|  * Post JSON Payload to SAP Service Layer UDO (/b1s/v1/TNX_INV_UDO)                                |
|  * Close & Dispose HANA Connection & HTTP Resources                                                |
|  * Record Heartbeat in TenantRunHistoryTracker                                                     |
+----------------------------------------------------------------------------------------------------+
                                             |
                      +----------------------+----------------------+
                      v                                             v
+---------------------------------------+             +---------------------------------------+
| SAP HANA DB & SAP B1 Service Layer    |             | Centralized Logs & Dashboard UI       |
+---------------------------------------+             +---------------------------------------+
```

---

## 2. Files and Who Reads Them

| File Path | Purpose | Who Edits It | When Read by System | Reload Behavior | Code Citation |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `HangfireTemplate\Web.config` | Global settings, schedules, framework assembly bindings, database connection strings. | Operator / DevOps | Application startup. | Changes trigger immediate IIS AppPool recycle. | [Startup.cs:17](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Startup.cs#L17) |
| `HangfireTemplate\tenants.config` | Multi-tenant connection parameters, HANA ODBC strings, Service Layer URLs, credentials. | Operator / System Administrator | Read at cycle start and whenever file write time changes. | **Hot-reload on next cycle** without restarting IIS (`restartOnExternalChanges="false"`). | [TenantRegistry.cs:329](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L329) |
| `App_Data\service_state.json` | Persisted operational state (`RUNNING` vs `STOPPED`), change timestamp, operator user tag, reason note. | Written by `HomeController` via UI STOP/START buttons. | Read on OWIN Startup and before every recurring job cycle. | Dynamic JSON read; survives application pool recycles and server reboots. | [ServiceStateManager.cs:22](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/ServiceStateManager.cs#L22) |
| `App_Data\Logs\log-*.txt` / `C:\10XLogs\*` | Structured diagnostic events, tenant lifecycle, errors, warnings, audit trail. | Written continuously by `TenXLogger`. | Read by `HomeController` to render live console on Dashboard. | Append-only with daily rolling and size-capped rotation. | [TenXLogger.cs:15](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/TenXLogger.cs#L15) |
| Hangfire Storage Database (`DBEntities`) | Hangfire recurring job definitions, job history, server heartbeats, retry state. | Written/read by Hangfire background runtime. | Continuously polled by Hangfire server workers. | Internal Hangfire SQL transactional tables (`[HangFire].*`). | [Startup.cs:25](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Startup.cs#L25) |

---

## 3. Web.config Reference Table

All sensitive keys below use fake redacted examples (`[REDACTED]`, `example.invalid`, `CHANGE_ME`).

| Setting Key | Meaning | Default Value | Valid Range | Fake Example | Failure / Invalid Behavior | Code Citation |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `TenantLoopEnabled` | Master switch for multi-tenant registry vs legacy single-tenant mode. | `true` | `true`, `false` | `true` | Fallback to `true` if empty or invalid. | [TenantRegistry.cs:313](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L313) |
| `SyncIntervalMinutes` | Base recurrence interval in minutes for synchronization cycle. | `10` | Positive integer (1–60) | `10` | Falls back to `10`; logs `WARN CONFIG_DEFAULT_USED`. | [TenantRegistry.cs:71](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L71) |
| `TenantParallelism` | Number of tenants processed concurrently in one cycle. | `1` | 1 to 3 (Hard-capped) | `1` | Values > 3 clamped to `3`; non-integers default to `1`. | [TenantRegistry.cs:83](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L83) |
| `TenantTimeoutSeconds` | Maximum wall-clock execution time allowed for a single tenant. | `240` | Positive integer (30–900) | `240` | Falls back to `240`; logs `WARN CONFIG_DEFAULT_USED`. | [TenantRegistry.cs:94](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L94) |
| `TenantDefaultTimeoutMin`| Fallback timeout for tenant XML if `timeoutMinutes` omitted. | `4` | Positive integer | `4` | Falls back to `4`. | [TenantRegistry.cs:391](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L391) |
| `TenantStopOnFirstError` | If `true`, aborts remainder of tenant loop upon first error. | `false` | `true`, `false` | `false` | Treated as `false` if invalid; loop continues. | [APInvoiceSyncJob.cs:122](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/APInvoiceSyncJob.cs#L122) |
| `APInvoiceSyncSchedule` | Cron expression for recurring AP Inbound sync job. | `*/10 * * * *` | Valid 5-part cron | `*/10 * * * *` | Falls back to `*/10 * * * *` if missing or malformed. | [Startup.cs:33](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Startup.cs#L33) |
| `ARInvoiceSyncSchedule` | Cron expression for recurring AR Outbound sync job. | `5-59/10 * * * *`| Valid 5-part cron | `5-59/10 * * * *`| Defaults to offset 5-59/10 cron schedule. | [ARInvoiceSyncJob.cs:35](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/ARInvoiceSyncJob.cs#L35) |
| `CycleBudgetSeconds` | Maximum total duration for an entire multi-tenant cycle. | `540` | Positive integer (60–1200) | `540` | Falls back to `540`; logs `WARN CONFIG_DEFAULT_USED`. | [TenantRegistry.cs:104](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L104) |
| `LogDuplicateSkipDetail` | Log verbose payload info when document is skipped as duplicate. | `true` | `true`, `false` | `true` | Treated as `false` if not "true". | [APINVOICE_SYNC.cs:2140](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/APINVOICE_SYNC.cs#L2140) |
| `TaxillaSyncLookbackDays`| Number of past days to query Taxilla for unprocessed AP rows. | `30` | 1–365 | `30` | Falls back to `30`. | [TenantRegistry.cs:392](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L392) |
| `TaxillaArSyncBatchSize` | Maximum number of AR invoices extracted per tenant per cycle. | `50` | 1–500 | `50` | Falls back to `50`. | [TenantRegistry.cs:393](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L393) |
| `TaxillaAllowAnyServerCertificate` | Allows self-signed SSL/TLS certificates for Service Layer. | `true` | `true`, `false` | `true` | If false, enforces strict X.509 chain trust. | [Web.config:56](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L56) |
| `TaxillaHttpTimeoutSeconds` | HTTP connection establishment timeout for Service Layer. | `100` | Positive integer | `100` | Falls back to 100 seconds. | [Web.config:57](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L57) |
| `TaxillaHttpReadWriteTimeoutSeconds` | HTTP socket read/write timeout for large UDO payloads. | `300` | Positive integer | `300` | Falls back to 300 seconds. | [Web.config:58](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L58) |
| `TenXLogRoot` | File system root directory for structured application log files.| `C:\10XLogs` | Valid folder path | `C:\10XLogs` | Falls back to `App_Data\Logs` if directory invalid. | [TenXLogger.cs:42](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/TenXLogger.cs#L42) |
| `TenXLogMaxFileMB` | Size limit per log file before rolling over to a new file. | `20` | Positive integer | `20` | Falls back to 20 MB. | [TenXLogger.cs:51](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/TenXLogger.cs#L51) |
| `TenXLogRetentionDays` | Age in days before archived log files are automatically purged. | `30` | Positive integer | `30` | Falls back to 30 days. | [TenXLogger.cs:58](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/TenXLogger.cs#L58) |
| `HangfireWorkerCount` | Thread pool size for Hangfire background execution server. | `4` | 1–20 | `4` | Clamped to environment processor count if invalid. | [Startup.cs:28](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Startup.cs#L28) |
| `HanaConnection` (ConnStr) | Fallback single-tenant HANA connection string (legacy mode). | `""` | Valid ODBC string | `Driver={HDBODBC32};...` | In multi-tenant mode, ignored in favor of `tenants.config`. | [Web.config:63](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L63) |
| `DBEntities` (ConnStr) | SQL Server database connection string for Hangfire storage. | *(Required)* | Valid ADO.NET SQL | `Server=sql.example.invalid;...` | If unreachable, Hangfire server throws exception on boot. | [Web.config:64](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L64) |

---

## 4. `tenants.config` Reference

### Annotated Full XML Example (Fake Values)
```xml
<!--
  Example Multi-Tenant Definition for a Single Enterprise Tenant
  All credentials, endpoints, and identifiers are sanitized examples.
-->
<tenant id="TENANT01"
        enabled="true"
        companyDb="SB1_COMPANY_01"
        hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=saphanadb01.example.invalid:30015;CS={SB1_COMPANY_01}"
        serviceLayerUrl="https://saphanadb01.example.invalid:50000/b1s/v1/"
        sapUser="b1_sync_user"
        sapPassword="CHANGE_ME"
        docTypeCode="AP"
        arSyncEnabled="true"
        lookbackDays="30"
        batchSize="50"
        timeoutMinutes="4"
        udoEndpoint="TNX_INV_UDO"
        childCollection="TNX_INV_DTLCollection"
        setProcStatus="false" />
```

### Complete Attribute Reference Table

| Attribute Name | Required? | Format / Type | Validation Rule | `TENANT_NOT_READY` Reason Code | Fake Example | Code Citation |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `id` | **Yes** | Alphanumeric string | Must not be empty, placeholder, or duplicate. Matches `^[A-Za-z0-9]+$`. | `id_missing`, `id_invalid`, `duplicate_tenant` | `"TENANT01"` | [TenantRegistry.cs:148-163](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L148-L163) |
| `enabled` | **Yes** | Boolean (`"true"`/`"false"`) | Case-insensitive boolean flag. | *(None; skipped if false)* | `"true"` | [TenantRegistry.cs:400](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L400) |
| `companyDb` | **Yes** | String (Identifier) | Must match schema in `hanaConnection`. No whitespace or invalid file chars. | `companyDb_missing`, `companyDb_invalid` | `"SB1_COMPANY_01"` | [TenantRegistry.cs:166-176](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L166-L176) |
| `hanaConnection` | **Yes** | Connection String | Valid ODBC (`Driver={HDBODBC32}`) or Native (`Server=...`). Non-empty host/schema. | `hanaConnection_missing`, `hanaConnection_invalid`, `duplicate_tenant` | `"Driver={HDBODBC32};UID=...;SERVERNODE=db:30015;CS={DB}"` | [TenantRegistry.cs:179-217](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L179-L217) |
| `serviceLayerUrl`| **Yes** | Absolute URL | HTTP/HTTPS URL, not example host, **must terminate with `/b1s/v1/`**. | `serviceLayerUrl_missing`, `serviceLayerUrl_invalid` | `"https://b1sl.example.invalid:50000/b1s/v1/"` | [TenantRegistry.cs:220-242](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L220-L242) |
| `sapUser` | **Yes** | String | SAP B1 Service Layer username. Must not be empty or placeholder. | `sapUser_missing` | `"sync_manager"` | [TenantRegistry.cs:245-250](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L245-L250) |
| `sapPassword` | **Yes** | String | SAP B1 Service Layer password. Must not contain `CHANGE_ME` or `[REDACTED]`. | `sapPassword_missing` | `"[REDACTED]"` | [TenantRegistry.cs:253-258](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L253-L258) |
| `docTypeCode` | **Yes** | String | Must be `"AP"` or `"AR"`. | `docTypeCode_missing`, `docTypeCode_invalid` | `"AP"` | [TenantRegistry.cs:261-272](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L261-L272) |
| `arSyncEnabled` | Optional | Boolean | `"true"` to enable outbound AR OINV/ORIN extraction. Defaults to `false`. | *(None)* | `"true"` | [TenantRegistry.cs:412](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L412) |
| `lookbackDays` | Optional | Integer | Query window for Taxilla inbound rows. Defaults to `30`. | *(None)* | `"30"` | [TenantRegistry.cs:413](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L413) |
| `batchSize` | Optional | Integer | Max invoices to pull per cycle. Defaults to `50`. | *(None)* | `"50"` | [TenantRegistry.cs:414](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L414) |
| `timeoutMinutes` | Optional | Integer | Per-tenant execution timeout. Defaults to `4` (240s). | *(None)* | `"4"` | [TenantRegistry.cs:415](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L415) |
| `udoEndpoint` | Optional | String | Target UDO route in Service Layer. Defaults to `"TNX_INV_UDO"`. | *(None)* | `"TNX_INV_UDO"` | [TenantRegistry.cs:416](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L416) |
| `childCollection`| Optional | String | Child lines JSON collection name. Defaults to `"TNX_INV_DTLCollection"`. | *(None)* | `"TNX_INV_DTLCollection"` | [TenantRegistry.cs:417](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L417) |
| `setProcStatus` | Optional | Boolean | Update Taxilla staging status after sync. Defaults to `false`. | *(None)* | `"false"` | [TenantRegistry.cs:418](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L418) |

---

## 5. How a Tenant is Validated

```mermaid
flowchart TD
    Start["Read tenants.config Element"] --> CheckEnabled{"enabled == true ?"}
    CheckEnabled -- "No" --> MarkDisabled["Mark Disabled (isReady=false, notReadyReason=null)"]
    
    CheckEnabled -- "Yes" --> CheckId{"Valid ID?<br>(Alphanumeric & non-placeholder)"}
    CheckId -- "No" --> FailId["Reject: id_missing / id_invalid"]
    
    CheckId -- "Yes" --> CheckDupId{"ID already seen<br>in cycle?"}
    CheckDupId -- "Yes" --> FailDupId["Reject: duplicate_tenant"]
    
    CheckDupId -- "No" --> CheckCompanyDb{"Valid companyDb?<br>(No spaces/illegal chars)"}
    CheckCompanyDb -- "No" --> FailCompanyDb["Reject: companyDb_missing / companyDb_invalid"]
    
    CheckCompanyDb -- "Yes" --> CheckHanaConn{"HANA Connection:<br>Valid Host, Port & Schema?"}
    CheckHanaConn -- "No" --> FailHana["Reject: hanaConnection_missing"]
    
    CheckHanaConn -- "Yes" --> CheckSchemaMatch{"HANA Schema == companyDb ?"}
    CheckSchemaMatch -- "No" --> FailSchema["Reject: hanaConnection_invalid"]
    
    CheckSchemaMatch -- "Yes" --> CheckDupDb{"Host:Schema already<br>registered by another tenant?"}
    CheckDupDb -- "Yes" --> FailDupDb["Reject: duplicate_tenant"]
    
    CheckDupDb -- "Yes" --> CheckSLUrl{"Service Layer URL:<br>Valid HTTP/S & ends with /b1s/v1/ ?"}
    CheckSLUrl -- "No" --> FailSL["Reject: serviceLayerUrl_missing / serviceLayerUrl_invalid"]
    
    CheckSLUrl -- "Yes" --> CheckCreds{"SAP User & Password:<br>Not empty or placeholder?"}
    CheckCreds -- "No" --> FailCreds["Reject: sapUser_missing / sapPassword_missing"]
    
    CheckCreds -- "Yes" --> CheckDocType{"docTypeCode == 'AP' or 'AR' ?"}
    CheckDocType -- "No" --> FailDocType["Reject: docTypeCode_missing / docTypeCode_invalid"]
    
    CheckDocType -- "Yes" --> CheckLimit{"Total Valid Enabled Tenants <= 20 ?"}
    CheckLimit -- "Yes" --> MarkReady["Mark READY (Active for Execution)"]
    CheckLimit -- "No" --> Truncate20["Emit WARN TENANT_LIMIT_EXCEEDED<br>Load first 20; ignore 21+"]

    FailId & FailDupId & FailCompanyDb & FailHana & FailSchema & FailDupDb & FailSL & FailCreds & FailDocType --> EmitError["Emit ERROR: TENANT_NOT_READY<br>Display reason on Dashboard"]
```

#### Plain-Text Validation Logic
```text
1. Read <tenant> from tenants.config.
2. If enabled == "false": tenant is marked DISABLED and skipped.
3. Validate id: alphanumeric only, not empty, not placeholder ("CHANGE_ME"). Rejection: "id_missing" / "id_invalid".
4. Check ID uniqueness: if seen previously in file -> "duplicate_tenant".
5. Validate companyDb: non-empty, no whitespace, valid characters. Rejection: "companyDb_missing" / "companyDb_invalid".
6. Parse hanaConnection: extract host, port, and schema. Rejection: "hanaConnection_missing".
7. Verify HANA schema matches companyDb exactly. Rejection: "hanaConnection_invalid".
8. Check DB:Schema uniqueness: two tenants cannot connect to identical DB + Schema -> "duplicate_tenant".
9. Validate serviceLayerUrl: must be absolute HTTP/HTTPS URL, not example.com, must end in "/b1s/v1/". Rejection: "serviceLayerUrl_missing" / "serviceLayerUrl_invalid".
10. Validate sapUser and sapPassword: not empty, not "CHANGE_ME" or "[REDACTED]". Rejection: "sapUser_missing" / "sapPassword_missing".
11. Validate docTypeCode: must be "AP" or "AR". Rejection: "docTypeCode_missing" / "docTypeCode_invalid".
12. Check 20-Tenant Cap: if total enabled tenants > 20, load only the first 20 and log "WARN TENANT_LIMIT_EXCEEDED".
```

---

## 6. How to Add Tenant 6 to 20

### Step-by-Step Operator Checklist

1. **Obtain Tenant Details:** Ensure you have the tenant's SAP HANA ODBC connection string, company database schema name, Service Layer URL, and Service Layer credentials.
2. **Open `tenants.config`:** Located at `HangfireTemplate\tenants.config` on the hosting server.
3. **Insert XML Element:** Paste the new `<tenant>` block inside `<tenants>...</tenants>`.
4. **Populate Real Credentials:** Replace placeholders with actual server endpoints, database schemas, and passwords.
5. **Set `enabled="true"`:** Set the attribute to `"true"` to activate.
6. **Save File:** Save `tenants.config`. Do **NOT** restart IIS or touch `Web.config`.
7. **Verify on Dashboard:** Open `http://<server>/Home/SyncControl`. The new tenant will appear with status `READY`.
8. **Check Log Output:** Confirm `TENANTS_RELOADED` is logged in `App_Data\Logs\log-*.txt`.

### Worked Example: Adding Tenant 6

#### XML Snippet to Paste
```xml
  <!-- Production Tenant 06 -->
  <tenant id="TENANT06"
          enabled="true"
          companyDb="SB1_COMPANY_06"
          hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=saphanadb02.example.invalid:30015;CS={SB1_COMPANY_06}"
          serviceLayerUrl="https://saphanadb02.example.invalid:50000/b1s/v1/"
          sapUser="b1_sync_user"
          sapPassword="CHANGE_ME"
          docTypeCode="AP"
          arSyncEnabled="true"
          lookbackDays="30"
          batchSize="50"
          timeoutMinutes="4"
          udoEndpoint="TNX_INV_UDO"
          childCollection="TNX_INV_DTLCollection"
          setProcStatus="false" />
```

#### What Log and Dashboard Show Initially (Not Ready)
Because `sapPassword="CHANGE_ME"` and `PWD=CHANGE_ME` are placeholders:
- **Log Message:**
  ```text
  ERROR [TenantGuard] [TENANT06] [-] [-] [TENANT_NOT_READY] TENANT_NOT_READY tenant=TENANT06 reason=hanaConnection_missing
  ```
- **Dashboard Display:**
  The tenant row for `TENANT06` renders with a red badge:
  ```text
  Tenant ID: TENANT06 | Status: NOT READY | Reason: hanaConnection_missing
  ```

#### What Log and Dashboard Show Once Corrected
After replacing `CHANGE_ME` with genuine credentials:
- **Log Message:**
  ```text
  INFO [TenantRegistry] [-] [-] [-] [TENANTS_RELOADED] Reloaded tenants.config. Active tenants: 2. Added: [TENANT06], Removed: [].
  INFO [TenantRegistry] [-] [-] [-] [TENANTS_LOAD] Successfully loaded 2 valid tenant(s) from <tenants> section.
  ```
- **Dashboard Display:**
  The tenant row immediately switches to a green badge:
  ```text
  Tenant ID: TENANT06 | Status: READY | Enabled: Yes
  ```

### Automating Tenant Creation with `Deploy\New-TenantEntries.ps1`

The PowerShell script `Deploy\New-TenantEntries.ps1` allows generating compliant XML snippets from a CSV file.

#### Command Example
```powershell
.\Deploy\New-TenantEntries.ps1 -CsvPath "C:\Deploy\NewTenants.csv" -OutFile "C:\Deploy\generated_tenants.xml"
```

#### Sample Generated Output
```xml
    <!-- Generated Tenant Entries -->
    <tenant id="TENANT06" companyDb="SB1_COMPANY_06" enabled="false" hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_ME;SERVERNODE=sapdb02:30015;CS={SB1_COMPANY_06}" serviceLayerUrl="https://sapb1sl:50000/b1s/v1/" sapUser="manager" sapPassword="CHANGE_ME" docTypeCode="AP" arSyncEnabled="false" timeoutMinutes="4" />
```

---

## 7. Startup and Auto-Start Flow

```mermaid
flowchart TD
    Boot["Server Reboot / IIS Recycle / W3SVC Start"] --> AppInit["IIS Application Initialization Preload"]
    AppInit --> Owin["OWIN Startup.Configuration(IAppBuilder app)"]
    Owin --> CheckFile{"Read App_Data/service_state.json<br>Exists?"}
    
    CheckFile -- "File Missing" --> DefaultRun["Create state file: RUNNING (IsServiceStopped = false)"]
    CheckFile -- "File Present" --> ParseState["Parse JSON: Check IsServiceStopped"]
    
    DefaultRun --> StartEngine["Initialize Hangfire Server & Register Recurring Jobs"]
    ParseState -- "IsServiceStopped == false" --> StartEngine
    
    StartEngine --> LogStart["Log: SERVICE_STARTED (Schedule: */10 * * * *)"]
    
    ParseState -- "IsServiceStopped == true" --> SkipEngine["Skip Hangfire Job Registration<br>(RecurringJob.RemoveIfExists)"]
    SkipEngine --> LogSkip["Log: SERVICE_START_SKIPPED reason=persisted_stop"]
```

#### Plain-Text Auto-Start Lifecycle
```text
1. Operating System reboots or IIS worker process recycles.
2. IIS Application Initialization immediately invokes OWIN Startup (without waiting for HTTP requests).
3. Startup.cs invokes AutoStartSyncIfEnabled().
4. ServiceStateManager reads App_Data/service_state.json:
   a) If state file does not exist: defaults to RUNNING.
   b) If file contains IsServiceStopped == false: service runs.
   c) If file contains IsServiceStopped == true: service stays stopped.
5. If RUNNING:
   - Registers RecurringJob "sync-all-incoming-ap-documents" with cron "*/10 * * * *".
   - Registers RecurringJob "sync-all-outgoing-ar-documents" with cron "5-59/10 * * * *".
   - Logs: "SERVICE_STARTED".
6. If STOPPED:
   - Purges recurring jobs from scheduler.
   - Logs: "SERVICE_START_SKIPPED reason=persisted_stop".
   - Leaves service idle until an operator explicitly clicks START on dashboard.
```

---

## 8. The 10-Minute Cycle

```mermaid
sequenceDiagram
    autonumber
    participant Sch as Hangfire Scheduler
    participant Job as APInvoiceSyncJob
    participant Lock as TenantCycleLock
    participant Rot as TenantRotationManager
    participant Reg as TenantRegistry
    participant Ctx as TenantContext
    participant HANA as SAP HANA DB
    participant SL as SAP Service Layer
    participant Hist as TenantRunHistoryTracker

    Sch->>Job: Trigger Recurring Job (*/10 * * * *)
    Job->>Lock: TryAcquireCycleLock("AP_INVOICE_CYCLE")
    alt Lock Already Held
        Lock-->>Job: Lock Failed (Previous Cycle Running)
        Job->>Job: Log CYCLE_SKIPPED reason=previous_running
    else Lock Acquired
        Lock-->>Job: Lock Granted
        Job->>Reg: LoadTenants(includeNotReady=false)
        Reg-->>Job: List of Ready Tenants (Up to 20)
        Job->>Rot: GetRotatedOrder(ReadyTenants)
        Rot-->>Job: Rotated Tenant List (Fairness Index)
        
        loop For Each Tenant in Rotated List
            Job->>Ctx: Set Current TenantContext (AsyncLocal)
            Job->>Job: Log AP_PARTY_MODE tenant=<id> mode=no_swap
            
            rect rgb(240, 248, 255)
                note over Job,HANA: Per-Tenant Timeout Watchdog (240s)
                Job->>HANA: Open Connection & Read Pending Inbound Rows
                HANA-->>Job: XML Invoices
                Job->>Job: ResolveParties_NoSwap (Supplier=Supplier, Customer=Customer)
                Job->>HANA: Duplicate Check against @TNX_INV_HDR
                Job->>SL: POST /b1s/v1/TNX_INV_UDO
                SL-->>Job: HTTP 201 Created (DocEntry)
                Job->>HANA: Close & Dispose Connection
            end
            
            Job->>Hist: Record Heartbeat (Status=SUCCESS, Duration, Docs)
        end
        
        Job->>Lock: ReleaseCycleLock()
        Job->>Job: Log CYCLE_COMPLETED
    end
```

### Timeline & Rotation Example (20 Tenants Across 3 Consecutive Cycles)

Each cycle starts with a rotated tenant to guarantee fairness under heavy load:

| Cycle Number | Start Tenant | Execution Order of Tenants | Handled Overrun / Timeout |
| :--- | :--- | :--- | :--- |
| **Cycle 1 (10:00)** | `TENANT01` | `TENANT01` -> `TENANT02` -> ... -> `TENANT20` | Normal completion. |
| **Cycle 2 (10:10)** | `TENANT02` | `TENANT02` -> `TENANT03` -> ... -> `TENANT20` -> `TENANT01` | Normal completion. |
| **Cycle 3 (10:20)** | `TENANT03` | `TENANT03` -> `TENANT04` -> ... -> `TENANT01` -> `TENANT02` | `TENANT05` times out at 240s; isolated and skipped; `TENANT06`–`TENANT02` proceed cleanly. |

#### What Happens If Tenant 5 Times Out?
1. At 240 seconds, `CancellationTokenSource` cancels the execution of `TENANT05`.
2. The engine catches `OperationCanceledException` / `TimeoutException`.
3. Dedicated HANA connection for `TENANT05` is immediately aborted and disposed.
4. Log emitted:
   ```text
   ERROR [TenantGuard] [TENANT05] [-] [-] [TENANT_TIMEOUT] TENANT_TIMEOUT tenant=TENANT05 elapsed=240s
   ```
5. `TenantRunHistoryTracker` marks `TENANT05` status as `TIMEOUT`.
6. The loop moves to `TENANT06`. Remaining tenants execute without delay.

---

## 9. AP vs AR Party Handling

### Architectural Comparison
- **Accounts Payable (AP - Inbound):** Invoices received from outside vendors. The external vendor is the **Supplier**; the internal SAP company is the **Customer**.
- **Accounts Receivable (AR - Outbound):** Invoices issued to customers. The internal SAP company is the **Supplier**; the external client is the **Customer**.

### Party Flow Diagram

```mermaid
flowchart TD
    subgraph AP_Path["AP Inbound Flow (ResolveParties_NoSwap)"]
        XML_AP["Taxilla Inbound UBL XML"] --> ParseAP["Parse cac:AccountingSupplierParty & cac:AccountingCustomerParty"]
        ParseAP --> SwitchAP["APINVOICE_SYNC.cs:2555<br>ResolveParties_NoSwap()"]
        SwitchAP --> OutputAP["U_SupName = XML Supplier Name<br>U_SupTrn  = XML Supplier TRN<br>U_CstName = XML Customer Name<br>U_CstTrn  = XML Customer TRN"]
        OutputAP --> PostAP["POST to SAP B1 @TNX_INV_HDR"]
    end

    subgraph AR_Path["AR Outbound Flow (ARInvoiceSyncManager)"]
        SAP_AR["SAP OINV / ORIN Records"] --> ParseAR["Direct Outbound Mapping<br>(isOutbound = true)"]
        ParseAR --> OutputAR["Supplier = Internal Company<br>Customer = Bill-to Business Partner"]
        OutputAR --> PostAR["POST to Taxilla Cloud API"]
    end
```

### Worked Examples (Fake XML Payloads)

#### Scenario 1: Normal Standard XML
- **Input XML:**
  ```xml
  <Invoice>
    <cac:AccountingSupplierParty>
      <cac:Party><cac:PartyName><cbc:Name>ACME Supplies LLC</cbc:Name></cac:PartyName>
      <cac:PartyTaxScheme><cbc:CompanyID>100000000100003</cbc:CompanyID></cac:PartyTaxScheme></cac:Party>
    </cac:AccountingSupplierParty>
    <cac:AccountingCustomerParty>
      <cac:Party><cac:PartyName><cbc:Name>Global Retailers Ltd</cbc:Name></cac:PartyName>
      <cac:PartyTaxScheme><cbc:CompanyID>100000000200003</cbc:CompanyID></cac:PartyTaxScheme></cac:Party>
    </cac:AccountingCustomerParty>
  </Invoice>
  ```
- **Mapped SAP UDO Header Output:**
  ```text
  U_SupName = "ACME Supplies LLC"
  U_SupTrn  = "100000000100003"
  U_CstName = "Global Retailers Ltd"
  U_CstTrn  = "100000000200003"
  ```

#### Scenario 2: Reversed Party Order in XML
- **Input XML:** XML document contains `<cac:AccountingCustomerParty>` placed physically above `<cac:AccountingSupplierParty>`.
- **Mapped SAP UDO Header Output:**
  Because parser selects nodes by explicit XML element tag name (not ordinal position), `ResolveParties_NoSwap` preserves exact identity:
  ```text
  U_SupName = "ACME Supplies LLC"
  U_SupTrn  = "100000000100003"
  U_CstName = "Global Retailers Ltd"
  U_CstTrn  = "100000000200003"
  ```

#### Scenario 3: Missing Customer Party
- **Input XML:** `<cac:AccountingCustomerParty>` is omitted or empty.
- **Mapped SAP UDO Header Output:**
  Supplier fields map normally; customer fields default gracefully to empty string without null reference exception:
  ```text
  U_SupName = "ACME Supplies LLC"
  U_SupTrn  = "100000000100003"
  U_CstName = ""
  U_CstTrn  = ""
  ```

### Single Switch Point Location & Reversion Procedure
The active party resolution is governed by a single line in:
- **File:** `HangfireTemplate\Services\APINVOICE_SYNC.cs`
- **Line:** [APINVOICE_SYNC.cs:2555](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/APINVOICE_SYNC.cs#L2555)

```csharp
// ACTIVE NO-SWAP IMPLEMENTATION (Line 2555):
return ResolveParties_Direct(doc, ns, invoice);

// EMERGENCY REVERSION TO LEGACY SWAPPED LOGIC:
// To revert, change Line 2555 to call the preserved legacy method:
// return ResolveParties_Swapped_Legacy(doc, ns, invoice);
```

The legacy method `ResolveParties_Swapped_Legacy` remains intact at [APINVOICE_SYNC.cs:2587](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Services/APINVOICE_SYNC.cs#L2587).

---

## 10. Duplicate Prevention and Retry/Backoff

### Duplicate Prevention Mechanics
Before posting any document to the SAP Service Layer, the engine performs a pre-flight duplicate verification against the SAP HANA database:
1. Queries table `@TNX_INV_HDR` for matching `U_DocNum` or `U_TaxillaDocId` within the tenant's schema.
2. If an existing record is found:
   - Sync is skipped.
   - Log emitted:
     ```text
     INFO [SyncEngine] [TENANT01] [INV-9901] [-] [DOC_DUPLICATE_SKIPPED] Document already exists in @TNX_INV_HDR.
     ```
   - No HTTP call is made to Service Layer, preventing duplicate invoice creation.

### Exponential Backoff & Retry
When SAP Service Layer returns a transient error (e.g., HTTP 500/503 or network failure):
1. Document is passed to `TenXRetryManager`.
2. Delay increases exponentially: $1 \text{ min} \rightarrow 2 \text{ min} \rightarrow 4 \text{ min} \rightarrow 8 \text{ min} \rightarrow 15 \text{ min}$ (capped).
3. If max retries (5 attempts) are exhausted, the document is tagged `FAILED` and logged for operator investigation.

### What Happens When AppPool Recycles Mid-Document?
- If the IIS worker process is recycled while an invoice is posting to Service Layer:
  - If Service Layer did not finish: transaction rolls back; no row exists in `@TNX_INV_HDR`. On the next cycle, the engine re-fetches the pending row and processes it cleanly.
  - If Service Layer finished but worker crashed before updating local log: on next cycle, pre-flight duplicate check detects the record in `@TNX_INV_HDR` and skips duplicate insertion.

---

## 11. Dashboard Overview

The dashboard is accessible at `/Home/Index` and `/Home/SyncControl`.

### UI Sections & Visual Components
1. **Header & Global Operational State Badge:**
   - Displays current state (`RUNNING` in green, `STOPPED` in red).
   - Shows database tag (`DBEntities`), active server name, and last state change metadata.
2. **STOP / START Controls:**
   - `STOP Service` (Red button): requires confirmation prompt; immediately pauses recurring jobs and active cycles.
   - `START Service` (Green button): resumes 10-minute recurring schedule.
3. **Tenant Limit Warning Banner (`TENANT_LIMIT_EXCEEDED`):**
   - Appears in amber when enabled tenants in `tenants.config` exceed 20.
4. **Tenant Configuration Readiness Table:**
   - Columns: `Tenant ID`, `Company DB`, `Enabled`, `Readiness`, `Reason Code`.
   - Displays real-time validation results (`READY` vs `NOT READY`).
5. **Tenant Heartbeat & Performance Table:**
   - Columns: `Last Run Time`, `Result` (`OK`, `FAIL`, `TIMEOUT`), `Duration (s)`, `Docs Processed`.
6. **Live AP Sync Console:**
   - Embedded terminal window displaying tail of `App_Data\APInvoiceSyncLogs.txt`.
   - Includes `Clear Log` button and `Refresh` button.

### Security Rules for Dashboard Controls
- All state-altering actions (`StartService`, `StopService`, `TriggerAPSyncNow`, `ClearAPSyncLogs`) require:
  1. HTTP `POST` method.
  2. Anti-Forgery Token validation (`@Html.AntiForgeryToken()` at [Index.cshtml:84](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Views/Home/Index.cshtml#L84)).
  3. Audit log entry with operator identity (`HttpContext.User.Identity.Name` or IP).

---

## 12. STOP / START Flow

```mermaid
stateDiagram-v2
    [*] --> RUNNING: Server Boot (Auto-Start Default)
    
    state RUNNING {
        [*] --> SchedulerActive
        SchedulerActive --> ExecutingCycle: 10-Min Schedule
        ExecutingCycle --> SchedulerActive: Cycle Finished
    }
    
    RUNNING --> STOPPED: Operator clicks 'STOP Service'
    
    state STOPPED {
        [*] --> SchedulerDeregistered
        SchedulerDeregistered --> SuppressExecution: Manual Trigger Blocked
    }
    
    STOPPED --> RUNNING: Operator clicks 'START Service'
```

### `App_Data\service_state.json` Schema

#### Example 1: Active Service State
```json
{
  "IsServiceStopped": false,
  "ChangedAtUtc": "2026-11-19T10:00:00.000Z",
  "ChangedBy": "DOMAIN\\Administrator",
  "Note": "Service started by operator via web dashboard."
}
```

#### Example 2: Operator Paused State
```json
{
  "IsServiceStopped": true,
  "ChangedAtUtc": "2026-11-19T10:30:00.000Z",
  "ChangedBy": "DOMAIN\\Administrator",
  "Note": "Paused for monthly SAP database maintenance."
}
```

### Behavior Across Restarts
- If IIS recycles or the physical server reboots while `IsServiceStopped: true`, the engine reads `service_state.json` and skips job registration:
  ```text
  INFO [Startup] [-] [-] [-] [SERVICE_START_SKIPPED] Service remains stopped due to persisted operator action.
  ```

---

## 13. IIS Settings & `Set-IISAlwaysRunning.ps1`

### Essential IIS Configuration Matrix

| IIS Setting | Target Value | Why It Matters |
| :--- | :--- | :--- |
| `startMode` | `AlwaysRunning` | Starts worker process (`w3wp.exe`) on system boot without waiting for first HTTP request. |
| `idleTimeout` | `00:00:00` (Disabled) | Prevents IIS from terminating the application pool after periods of HTTP inactivity. |
| `periodicRestart.time` | `00:00:00` (Disabled) | Eliminates unexpected mid-cycle restarts during business hours. |
| `periodicRestart.schedule` | `"03:00:00"` (Off-Peak) | Confines routine worker recycling to an off-peak maintenance window. |
| `disallowOverlappedRotation` | `False` | Ensures seamless handover: new worker initializes before old worker shuts down. |
| `preloadEnabled` | `True` | Forces IIS to send synthetic request to `/Home/Health` on startup. |
| Windows Feature `IIS-ApplicationInit` | Installed | Required for `preloadEnabled` and `applicationInitialization` modules to function. |

### Applying Settings via PowerShell
Execute the deployment script in administrator PowerShell:
```powershell
# Review changes (Dry run):
.\Deploy\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool"

# Apply changes to IIS:
.\Deploy\Set-IISAlwaysRunning.ps1 -SiteName "Default Web Site" -AppPoolName "HangfireAppPool" -WhatIf:$false
```

---

## 14. Log Line Catalogue

| Log Level | Event Code | Example Log Message (Fake Values) | Meaning | Operator Action |
| :--- | :--- | :--- | :--- | :--- |
| `INFO` | `SERVICE_STARTED` | `SERVICE_STARTED schedule=*/10 * * * *` | Engine initialized and recurring 10-minute job scheduled. | None; normal startup. |
| `INFO` | `SERVICE_START_SKIPPED`| `SERVICE_START_SKIPPED reason=persisted_stop` | Engine booted but remained idle due to operator STOP action. | None unless startup was expected; click START on dashboard. |
| `INFO` | `SERVICE_STATE_CHANGED`| `SERVICE_STATE_CHANGED state=STOPPED by=ADMIN note=Maintenance` | Operator changed global state via UI. | Audit trail verification. |
| `WARN` | `CYCLE_SKIPPED` | `CYCLE_SKIPPED reason=previous_running` | 10-minute timer fired while previous cycle was still active. | Monitor duration; check for slow database queries. |
| `INFO` | `TENANTS_LOAD` | `Successfully loaded 20 valid tenant(s) from <tenants> section.` | Tenant registry parsed successfully. | None; normal operation. |
| `INFO` | `TENANTS_RELOADED` | `Reloaded tenants.config. Active tenants: 2. Added: [TENANT06].` | Configuration file changed and dynamically reloaded. | Verify new tenants are online. |
| `WARN` | `TENANT_LIMIT_EXCEEDED`| `WARN TENANT_LIMIT_EXCEEDED count=22 max=20` | Config contains more than 20 enabled tenants; only first 20 run. | Reduce enabled tenants in `tenants.config` to 20 or fewer. |
| `ERROR`| `TENANT_NOT_READY` | `TENANT_NOT_READY tenant=TENANT06 reason=sapPassword_missing` | Tenant skipped due to missing or placeholder credentials. | Edit `tenants.config` and provide real credentials. |
| `INFO` | `AP_PARTY_MODE` | `AP_PARTY_MODE tenant=TENANT01 mode=no_swap` | Party mapping executed without vendor/customer inversion. | None; expected behavior. |
| `ERROR`| `TENANT_TIMEOUT` | `TENANT_TIMEOUT tenant=TENANT05 elapsed=240s` | Single tenant exceeded 240s deadline; aborted to save cycle. | Inspect tenant's SAP HANA database performance. |
| `INFO` | `DOC_DUPLICATE_SKIPPED`| `DOC_DUPLICATE_SKIPPED docNum=INV-1002 reason=exists_in_hdr` | Invoice skipped because it was already synchronized. | None; duplicate prevention working. |
| `INFO` | `DOC_POST_SUCCESS` | `DOC_POST_SUCCESS docNum=INV-1002 docEntry=84210` | Invoice successfully posted to SAP Service Layer UDO. | None; successful sync. |
| `ERROR`| `DOC_POST_ERROR` | `DOC_POST_ERROR docNum=INV-1002 status=500 msg=Invalid Tax Code`| Service Layer rejected invoice payload. | Inspect Taxilla tax codes and business partner setup. |
| `WARN` | `UUID_INVALID_FORMAT` | `UUID_INVALID_FORMAT docRef=INV-1002 value=1000684728_ARINV_10002` | UBL `cbc:UUID` contains invoice number instead of RFC 4122 UUID. | Notify sender to upgrade Peppol XML generator. Document stored as-is. |
| `WARN` | `UUID_MISSING` | `UUID_MISSING docRef=INV-1002` | Inbound UBL XML omitted `<cbc:UUID>` element. | Notify sender; document stored with empty UUID. |
| `FATAL`| `TENANT_GUARD_FAIL` | `TENANT_GUARD_FAIL: Schema mismatch for tenant 'T1'` | Session CURRENT_SCHEMA did not match configured companyDb. | Verify connection string; operation aborted to protect database. |
| `WARN` | `CONFIG_DEFAULT_USED` | `WARN CONFIG_DEFAULT_USED key=TenantTimeoutSeconds` | Invalid setting in `Web.config`; engine fell back to default. | Review `Web.config` key for typos or non-numeric values. |

---

## 15. Troubleshooting Guide

| Symptom | Probable Cause | Diagnostic Location | Resolution Procedure |
| :--- | :--- | :--- | :--- |
| **No sync runs after reboot** | AppPool idle or service stopped by operator. | `App_Data\service_state.json` and IIS AppPool settings. | Check dashboard: if STOPPED, press START. Run `Deploy\Set-IISAlwaysRunning.ps1` to configure `AlwaysRunning`. |
| **Tenant shows `NOT READY`** | Placeholder password (`CHANGE_ME`) or mismatched schema. | Dashboard Readiness table & `App_Data\Logs\log-*.txt`. | Verify `hanaConnection` schema matches `companyDb`; ensure passwords do not contain `CHANGE_ME`. |
| **`CYCLE_SKIPPED` logged frequently** | Tenant timeout too high or database locking. | `App_Data\Logs\log-*.txt`. | Check which tenant is slow. Verify HANA database indexes on `@TNX_INV_HDR`. |
| **`TENANT_TIMEOUT` on specific tenant**| Network latency or unindexed `@TNX_INV_*` tables in HANA. | Heartbeat duration column on dashboard. | Review HANA database performance; increase `tenantTimeoutSeconds` if payload is exceptionally large. |
| **SAP Service Layer HTTP 401 Unauthorized** | Expired password or incorrect `sapUser`. | `App_Data\Logs\log-*.txt`. | Update `sapUser` and `sapPassword` in `tenants.config` and save. |
| **Changes in `tenants.config` not applying** | Syntax error (unclosed XML tag or special characters). | Amber warning banner on Dashboard. | Fix XML formatting errors in `tenants.config`. The engine maintains last known good config until fixed. |

---

## 16. Static State & Concurrency Analysis

To guarantee safe concurrent multi-tenant execution up to 20 tenants, all static fields and shared services were reviewed:

| Class / Manager | Field / State Object | Scope & Thread Safety Mechanism | Cross-Tenant Leakage Risk? |
| :--- | :--- | :--- | :--- |
| `TenantContext` | `_current` | `AsyncLocal<TenantContext>` scoped to asynchronous execution chain. | **Zero Risk:** Never leaks across concurrent tasks. |
| `TenantRegistry` | `_lastKnownGoodTenants`, `_syncLock` | Protected by `lock (_syncLock)`; returns read-only immutable lists. | **Zero Risk:** Thread-safe read/write. |
| `TenantCycleLock` | `_locks` | `ConcurrentDictionary<string, SemaphoreSlim>` keyed by cycle ID. | **Zero Risk:** Independent locks. |
| `TenantRotationManager` | `_rotationIndices` | `ConcurrentDictionary<string, int>` updated via `AddOrUpdate`. | **Zero Risk:** Atomic thread-safe increment. |
| `TenantRunHistoryTracker`| `_history` | `ConcurrentDictionary<string, TenantRunSummary>` keyed by tenant ID. | **Zero Risk:** Partitioned per tenant. |
| `TenantFailureTracker` | `_tenantFailures` | `ConcurrentDictionary<string, FailureInfo>` keyed by tenant ID. | **Zero Risk:** Isolated backoff tracking. |
| `ServiceStateManager` | `_stateLock`, `service_state.json` | Disk file synchronization protected by `lock (_stateLock)`. | **Zero Risk:** Global state cleanly isolated. |
| `HanaConnectionFactory` | Transient `OdbcConnection` | Connections are instantiated locally inside `using` blocks and disposed immediately. | **Zero Risk:** No pooled static connection leakage. |

*Parallelism Assessment:* Setting `TenantParallelism = 2` or `3` in `Web.config` is completely safe because all per-tenant state is isolated in `TenantContext.Current` and connections are strictly thread-confined.

---

## 17. Known Limits, Operational Risks & Verification Checklist

### System Limits
- **Maximum Enabled Tenants:** Hard limit of 20 (`MaxTenants = 20`).
- **Maximum Parallelism:** Clamped to 3 (`TenantParallelism <= 3`) to prevent socket and memory saturation on SAP HANA.
- **Per-Tenant Timeout:** Default 240 seconds; hard timeout enforced by cooperative `CancellationToken`.
- **Cycle Budget:** Default 540 seconds (9 minutes) ensuring clean completion before next 10-minute cycle.

### Operational Verification Checklist (Pre-Production)
- [ ] `tenants.config` has valid credentials (no `CHANGE_ME` or placeholders in active tenants).
- [ ] IIS Application Initialization feature is installed (`IIS-ApplicationInit`).
- [ ] Application Pool has `startMode="AlwaysRunning"` and `idleTimeout="0"`.
- [ ] Application has `preloadEnabled="true"` in IIS configuration.
- [ ] `App_Data` folder has Full Control write permissions for IIS AppPool identity (`IIS AppPool\HangfireAppPool`).
- [ ] Central log folder (`C:\10XLogs`) exists and has write permissions.
- [ ] Dashboard is accessible and displays `RUNNING` status.
- [ ] Pre-flight test cycle completes within 10 minutes without `CYCLE_SKIPPED` warnings.
