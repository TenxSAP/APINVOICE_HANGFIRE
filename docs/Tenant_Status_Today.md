# Current Multi-Tenant Status Report (`tenants.config`)

**Document Date:** November 2026  
**File Location:** `C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\tenants.config`  
**Referenced Code:** [TenantRegistry.cs](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L14-L580)

---

## 1. Executive Summary

As of the current codebase baseline:
- **Total Tenant Definitions in `tenants.config`:** 5
- **Enabled Tenants:** 1 (`SAMPLE1`)
- **Disabled Tenants:** 4 (`SAMPLE2`, `SAMPLE3`, `SAMPLE4`, `SAMPLE5`)
- **Ready for Sync Processing:** 1 (`SAMPLE1`)
- **Not Ready (Disabled / Template Placeholders):** 4 (`SAMPLE2`–`SAMPLE5`)
- **Engine Maximum Supported Capacity:** 20 concurrent enabled tenants (`TenantRegistry.MaxTenants = 20` at [TenantRegistry.cs:14](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L14)).

---

## 2. Tenant Inventory & Readiness Table

All sensitive passwords, tokens, and credentials below are strictly masked as `[REDACTED]`.

| Tenant ID | Enabled | Readiness Status | Reason Code / Guard Status | Placeholder Fields (Names Only) | Company DB / Schema | Inbound DocType | AR Sync Enabled |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`SAMPLE1`** | `true` | **READY** | Active (`ready`) | *None* (Valid credentials) | `ECCF_TESTLIVENEW` | `AP` | `true` |
| **`SAMPLE2`** | `false` | **NOT READY** | `disabled` *(template)* | `hanaConnection` password, `sapPassword` | `SAMPLE_DB2` | `AP` | `false` |
| **`SAMPLE3`** | `false` | **NOT READY** | `disabled` *(template)* | `hanaConnection` password, `sapPassword` | `SAMPLE_DB3` | `AP` | `false` |
| **`SAMPLE4`** | `false` | **NOT READY** | `disabled` *(template)* | `hanaConnection` password, `sapPassword` | `SAMPLE_DB4` | `AP` | `false` |
| **`SAMPLE5`** | `false` | **NOT READY** | `disabled` *(template)* | `hanaConnection` password, `sapPassword` | `SAMPLE_DB5` | `AP` | `false` |

### Validation Guard Assessment
- **`SAMPLE1`**: Passed all validation rules in [TenantRegistry.cs:140-275](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L140-L275). Host, schema matching `companyDb`, Service Layer URL formatting (`/b1s/v1/`), and credentials are valid.
- **`SAMPLE2` through `SAMPLE5`**: Currently marked `enabled="false"`. If an operator switches `enabled="true"` without replacing the placeholder values (`CHANGE_ME`), `ValidateTenantConfig()` will immediately reject them with reason code `hanaConnection_missing` (at [TenantRegistry.cs:180](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L180)) and `sapPassword_missing` (at [TenantRegistry.cs:254](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L254)), emitting log `TENANT_NOT_READY` and safeguarding the sync engine from connection failure.

---

## 3. Why `tenants.config` Shows 5 Tenants While the Code Supports 20

A common question is: **"Why does `tenants.config` currently contain only 5 tenants if the system was updated to support 20?"**

There are three key architectural and operational reasons:

### 1. Strict Configuration Separation & Safety Rules
Under enterprise safety guidelines:
> *"Do not change existing attribute values in `tenants.config`."*

The codebase engine and the configuration files have distinct lifecycles:
- The **engine code** defines maximum capabilities, thread pool limits, timeouts, rotation fairness, and concurrency guards. In [TenantRegistry.cs:14](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L14), `MaxTenants` was increased from 5 to 20.
- `tenants.config` is an **operator-owned configuration file**. It contains genuine database credentials, SAP schemas, and server endpoints. The engine never auto-generates or writes fabricated credentials into `tenants.config`.

### 2. Historical Baseline Template
The project originally shipped with 5 sample templates (`SAMPLE1` through `SAMPLE5`) to illustrate both ODBC (`Driver={HDBODBC32}`) and Native (`Server=...;UserName=...`) SAP HANA connection string syntaxes. Because only `SAMPLE1` was provisioned for live test/staging, `SAMPLE2`–`SAMPLE5` remained disabled template stubs.

### 3. Dynamic Zero-Downtime Hot-Reload
The configuration section for `<tenants>` in `Web.config` is declared with `restartOnExternalChanges="false"` ([Web.config:14](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Web.config#L14)).
This means:
- The operator can edit `tenants.config` at any time on the live server.
- The sync engine dynamically detects changes (`File.GetLastWriteTimeUtc` at [TenantRegistry.cs:329](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L329)) and reloads tenant records at the start of the next cycle.
- **No IIS recycle, application restart, or service downtime is required.**

---

## 4. Step-by-Step Operator Guide: Scaling from 5 to 20 Tenants

To expand the system to 15–20 active tenants:

### Step 1: Prepare Tenant Credentials
For each new tenant (e.g., `TENANT06` to `TENANT20`), obtain:
1. SAP HANA Server Host/IP and SQL Port (e.g., `sapdb02:30015`).
2. HANA Database Schema name matching SAP Company DB (e.g., `COMPANY_DB_06`).
3. HANA DB User and Password.
4. SAP Service Layer URL (e.g., `https://sapsl02:50000/b1s/v1/`).
5. SAP B1 Service Layer User and Password.

### Step 2: Reference the Full 20-Tenant Template
Inspect the newly provided reference template:
- `Docs\tenants.config.EXAMPLE_20.txt`

This file provides 20 pre-formatted XML blocks with detailed comments for each attribute.

### Step 3: Append Entries to `HangfireTemplate\tenants.config`
Open `HangfireTemplate\tenants.config` in a text editor (Notepad, VS Code) and add the tenant elements inside the `<tenants>` root:

```xml
<tenant id="TENANT06"
        enabled="true"
        companyDb="COMPANY_DB_06"
        hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=[REDACTED];SERVERNODE=sapdb02:30015;CS={COMPANY_DB_06}"
        serviceLayerUrl="https://sapsl02:50000/b1s/v1/"
        sapUser="sl_sync_user"
        sapPassword="[REDACTED]"
        docTypeCode="AP"
        arSyncEnabled="true"
        lookbackDays="30"
        batchSize="50"
        timeoutMinutes="4"
        udoEndpoint="TNX_INV_UDO"
        childCollection="TNX_INV_DTLCollection"
        setProcStatus="false" />
```

### Step 4: Save and Verify Dynamic Pick-Up
1. Save `tenants.config`.
2. Inspect the dashboard at `/Home/SyncControl`. The new tenants will appear in the **Tenant Readiness** table.
3. Check the application log (`App_Data\Logs\log-*.txt`). Within 10 minutes (or on next cycle start), look for:
   ```text
   INFO [TenantRegistry] [-] [-] [-] [TENANTS_RELOADED] Reloaded tenants.config. Active tenants: 2. Added: [TENANT06], Removed: [].
   ```
4. If an attribute is invalid or contains placeholder text, the engine safely skips the tenant and logs:
   ```text
   ERROR [TenantGuard] [TENANT06] [-] [-] [TENANT_NOT_READY] TENANT_NOT_READY tenant=TENANT06 reason=sapPassword_missing
   ```

### Step 5: What Happens If More Than 20 Tenants Are Enabled?
If more than 20 enabled tenants are defined in `tenants.config`:
- The engine loads the **first 20 enabled tenants** ([TenantRegistry.cs:531](file:///C:/MANOHAR/HangfireTemplate duplicate fix/HangfireTemplate -MOBH/HangfireTemplate/Config/TenantRegistry.cs#L531)).
- The remaining tenants (21st onwards) are ignored for sync execution.
- The engine logs:
  ```text
  WARN [TenantRegistry] [-] [-] [-] [TENANT_LIMIT_EXCEEDED] WARN TENANT_LIMIT_EXCEEDED count=<n> max=20
  ```
- An amber alert banner is displayed at the top of the dashboard:
  > **Tenant Limit Exceeded:** `<n>` tenants enabled, but maximum capacity is 20. Only the first 20 tenants are active.
