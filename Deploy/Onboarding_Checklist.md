# SAP Tenant Onboarding Checklist

## Overview
This checklist governs the addition of new tenant databases into the multi-tenant Hangfire sync application (supporting up to 20 tenants simultaneously).

---

## Pre-Onboarding Validation (Database & Service Layer)

Before adding a tenant to `tenants.config`, complete these preliminary checks:

- [ ] **SAP HANA Schema & Tables**:
  - The SAP Business One company schema must exist in HANA.
  - The custom tables `@TNX_INV_HDR` and `@TNX_INV_DTL` must exist with proper columns (`U_InstId`, `U_TransID`, `U_DocRef`, `U_STATUS`).
- [ ] **Service Layer Accessibility**:
  - The SAP Service Layer endpoint must be reachable from the IIS server on port 50000 (HTTPS).
  - Test via PowerShell:
    ```powershell
    Invoke-WebRequest -Uri "https://sapb1sl:50000/b1s/v1/Login" -Method POST -Body '{"CompanyDB":"<COMPANY_DB>","UserName":"<SAP_USER>","Password":"<SAP_PASSWORD>"}' -ContentType "application/json" -SkipCertificateCheck
    ```
- [ ] **User Permissions**:
  - The SAP B1 user account must have read/write authorization for the UDO `@TNX_INV_UDO`.

---

## Step-by-Step Configuration in `tenants.config`

### Required Attributes for Every Tenant
Every enabled tenant in `tenants.config` MUST have all of the following 7 required attributes:
- `id`: Unique identifier (e.g., `TENANT01`). Cannot be empty or duplicated.
- `companyDb`: Target SAP Business One company database name.
- `hanaConnection`: ODBC connection string with valid driver, credentials, and `CS={companyDb}`.
- `serviceLayerUrl`: SAP Service Layer base URL (must end with `/b1s/v1/`).
- `sapUser`: SAP Service Layer login username.
- `sapPassword`: SAP Service Layer login password.
- `docTypeCode`: Document type code (must be `AP`, `AR`, or `BOTH`).

> [!NOTE]
> If any required attribute is missing or contains placeholder values (`CHANGE_ME`, `[REDACTED]`, or example hosts like `example.com`), the tenant is marked as `TENANT_NOT_READY` and skipped during sync cycles without interrupting other tenants.
> Common `TENANT_NOT_READY` reasons:
> - `companyDb_missing`: Database name is empty or placeholder.
> - `hanaConnection_missing`: ODBC connection string missing or contains placeholder credentials.
> - `serviceLayerUrl_missing`: Service layer URL missing or points to example host.
> - `sapUser_missing` / `sapPassword_missing`: SAP credentials missing or placeholder (`CHANGE_ME`, `[REDACTED]`).
> - `docTypeCode_missing` / `docTypeCode_invalid`: Document type missing or not AP/AR/BOTH.
> - `duplicate_tenant`: Duplicate tenant ID or duplicate `companyDb` + schema combination.

1. **Generate Tenant Block**:
   - Use `Deploy\New-TenantEntries.ps1` to create the XML snippet.
   - Configure with **`enabled="false"`** initially:
     ```xml
     <tenant id="TENANT06" companyDb="SBODEMO_US" enabled="false"
             hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=[REDACTED];SERVERNODE=sapdb:30015;CS={SBODEMO_US}"
             serviceLayerUrl="https://sapb1sl:50000/b1s/v1/" sapUser="manager" sapPassword="[REDACTED]"
             docTypeCode="AP" arSyncEnabled="true" timeoutMinutes="4" />
     ```
2. **Review XML Syntax**:
   - Verify all attribute quotes are closed.
   - Ensure NO trailing semicolons after attribute values (e.g., `enabled="false"` not `enabled="false";`).
   - Confirm schema in `CS={...}` matches `companyDb` exactly.
3. **Save `tenants.config`**:
   - Save the file directly on the server.
   - IIS does **not** recycle or restart.
4. **Pre-Flight Connectivity Test**:
   - Run `HangfireTemplate.Diagnostics.exe` or execute pre-flight connectivity verification.
5. **Activate Tenant**:
   - Edit `tenants.config` and change `enabled="true"`.
   - Save the file.
6. **Verify Dynamic Reload**:
   - Inspect `C:\10XLogs\Hangfire\`:
     - Look for log entry: `[TENANTS_RELOADED] Reloaded tenants.config. Active tenants: 6. Added: [TENANT06], Removed: [].`
   - Check `http://localhost/Home/SyncControl`:
     - Confirm `TENANT06` appears in the Configured Tenants table with status `ACTIVE`.
7. **Monitor First Cycle Execution**:
   - On the next scheduled tick:
     - Verify `SL_LOGIN_OK` in `C:\10XLogs\Tenant_TENANT06\`.
     - Verify `BATCH_DUP_CHECK` and `TENANT_PERF_SUMMARY`.
     - Check cycle duration with:
       ```powershell
       .\Deploy\Get-CycleStats.ps1 -FromDate (Get-Date).ToString("yyyy-MM-dd") -BudgetSeconds 540
       ```

---

## Emergency Rollback Procedure

If a newly enabled tenant causes errors or excessive cycle consumption:

### Option 1: Instant Administrative Pause (Zero Downtime)
1. Navigate to `http://localhost/Home/SyncControl`.
2. Locate the offending tenant row.
3. Click the **Pause** button.
4. The tenant is paused immediately for all subsequent cycles; all other tenants continue uninterrupted.

### Option 2: Configuration Disable
1. In `tenants.config`, set `enabled="false"` on the tenant entry.
2. Save the file.
3. On the next cycle, the system reloads the configuration and skips the tenant without restarting IIS.
