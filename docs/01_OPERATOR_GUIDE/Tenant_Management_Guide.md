# Tenant Management & Onboarding Guide (Scale up to 20 Tenants)

## 1. Tenant Lifecycle & Operational Principles
* **Maximum Tenant Capacity:** The engine supports a strict maximum of **20 enabled tenants** (`MaxTenants = 20` in `TenantRegistry.cs`).
* **Zero Downtime Configuration:** Adding, editing, enabling, or disabling tenants in `tenants.config` takes effect dynamically on the next scheduled 10-minute cycle without restarting the IIS application pool.
* **Preflight Isolation:** Every tenant is strictly validated upon loading. If credentials are placeholders (`CHANGE_ME`) or the database schema cannot be confirmed, the tenant is flagged as `NOT READY` and safely skipped without interrupting other running tenants.

---

## 2. Step-by-Step Procedure: Onboarding a New Tenant

### Step 1: Open `tenants.config`
Navigate to the root solution directory:
```text
C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\tenants.config
```

### Step 2: Choose an Available Template Slot
Locate an unconfigured tenant slot (e.g., `<tenant id="SAMPLE6" enabled="false" ... />`).

### Step 3: Configure Real Parameters
Update the tenant element with valid, production-ready connection details:
1. Set `id` to a unique alphanumeric identifier (e.g., `MOBH06`).
2. Set `companyDb` to the exact SAP HANA database name (e.g., `MOBH_RETAIL_PROD`).
3. Set `hanaConnection` to a valid ODBC or ADONET string. Ensure the schema parameter (`CS={...}` or `CurrentSchema=...;`) matches `companyDb` character-for-character.
4. Set `serviceLayerUrl` to the live Service Layer endpoint (ending in `/b1s/v1/`).
5. Set `sapUser` and `sapPassword` to authorized SAP B1 credentials.
6. Set `enabled="true"` only when all connection settings are verified.

```xml
<!-- Example Production Configuration for Tenant 6 -->
<tenant id="MOBH06"
        enabled="true"
        companyDb="MOBH_RETAIL_PROD"
        hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=CHANGE_TO_REAL_SECRET;SERVERNODE=10.0.1.25:30015;CS={MOBH_RETAIL_PROD}"
        serviceLayerUrl="https://10.0.1.25:50000/b1s/v1/"
        sapUser="taxilla_svc"
        sapPassword="CHANGE_TO_REAL_SECRET"
        docTypeCode="AP"
        arSyncEnabled="true"
        lookbackDays="30"
        batchSize="50"
        timeoutMinutes="4"
        udoEndpoint="TNX_INV_UDO"
        childCollection="TNX_INV_DTLCollection"
        setProcStatus="false" />
```

### Step 4: Save the File & Monitor Dashboard
1. Save `tenants.config`.
2. Open the browser and navigate to:
   ```text
   http://localhost:PORT/Home/SyncControl
   ```
3. Verify that `MOBH06` appears in the **Configured Tenants** table with **Readiness: READY**.
4. Check the central log file (`C:\10XLogs\<DbTag>\TaxillaSync\`) for the `TENANTS_RELOADED` confirmation step:
   ```text
   Reloaded tenants.config. Active tenants: 6. Added: [MOBH06], Removed: [].
   ```

---

## 3. The 20-Tenant Capacity Guard

### What Happens if a 21st Tenant is Enabled?
If an operator configures 21 or more enabled tenants in `tenants.config`:
1. **Capacity Clamping:** `TenantRegistry.cs:531-533` automatically clamps execution to the **first 20 enabled tenants** in file order. Tenants 21+ are ignored during execution cycles.
2. **Warning Log Emitted:**
   ```text
   2026-11-20 10:50:00.000 | WARNING | TenantRegistry | - | - | - | TENANT_LIMIT_EXCEEDED | WARN TENANT_LIMIT_EXCEEDED count=21 max=20
   ```
3. **Dashboard Amber Banner Displayed:**
   The `SyncControl.cshtml` dashboard immediately renders a prominent warning banner:
   > ⚠️ **TENANT LIMIT EXCEEDED:** Configured enabled tenants (21) exceeds maximum allowed (20). Only the first 20 enabled tenants are loaded and executed.
4. **Resolution:** To resolve, edit `tenants.config` and set `enabled="false"` on one of the existing tenants to restore total enabled count to 20 or fewer.

---

## 4. Tenant Readiness Error Index

If a tenant fails configuration validation, its status is displayed as `NOT READY` with one of the following exact reasons:

| Readiness Reason Code | Root Cause | Operator Action Required |
| :--- | :--- | :--- |
| `id_missing` | The `id` attribute is missing, whitespace, or contains `CHANGE_ME`. | Provide a valid alphanumeric ID. |
| `id_invalid` | The `id` attribute contains invalid characters (non-alphanumeric). | Ensure ID matches regex `^[A-Za-z0-9]+$`. |
| `duplicate_tenant` | Two or more tenants share the same `id` or host:schema pair. | Ensure each tenant has a distinct ID and database target. |
| `companyDb_missing` | The `companyDb` attribute is empty or contains placeholder text. | Set `companyDb` to the real SAP B1 database name. |
| `companyDb_invalid` | The `companyDb` attribute contains whitespace or invalid characters. | Remove spaces and invalid filename characters. |
| `hanaConnection_missing` | Connection string missing, host is an example, or password placeholder. | Provide reachable HANA host and valid credentials. |
| `hanaConnection_invalid` | Schema in connection string (`CS` or `CurrentSchema`) does not match `companyDb`. | Align connection string schema with `companyDb`. |
| `serviceLayerUrl_missing` | URL is empty, contains example host, or is not absolute URI. | Provide valid Service Layer URL (e.g. `https://host:50000/b1s/v1/`). |
| `serviceLayerUrl_invalid` | URL does not end with `/b1s/v1/` or scheme is not HTTP/HTTPS. | Append `/b1s/v1/` to the Service Layer endpoint URL. |
| `sapUser_missing` | Username is empty or contains `CHANGE_ME`. | Supply valid Service Layer username. |
| `sapPassword_missing` | Password is empty or contains `CHANGE_ME`. | Supply valid Service Layer password. |
| `docTypeCode_invalid` | `docTypeCode` is set to something other than `AP` or `AR`. | Change value to `AP` (recommended) or `AR`. |
