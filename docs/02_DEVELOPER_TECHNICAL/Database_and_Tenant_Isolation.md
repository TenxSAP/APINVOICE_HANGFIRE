# Developer Technical Reference: Database Layer & Tenant Isolation Guard

## 1. Multi-Tenant Security & Isolation Architecture
In a multi-tenant ERP synchronization engine, the most catastrophic failure mode is **cross-tenant data leakage** (e.g., posting invoices belonging to Tenant A into Tenant B's SAP database).

The solution implements an unbypassable, multi-layered isolation barrier:
1. **Physical Schema Verification (`TenantGuard.cs`):** Directly queries the database session schema before executing any business queries.
2. **Context Isolation (`TenantContext.cs`):** Encapsulates tenant credentials within .NET `AsyncLocal<string>` scopes.
3. **Driver Compatibility Factory (`HanaConnectionFactory.cs`):** Auto-resolves bitness discrepancies between 32-bit and 64-bit ODBC drivers dynamically.
4. **Metadata Preflight Checks:** Verifies the existence of critical user-defined fields in `CUFD` before synchronization commences.

```
+---------------------------------------------------------------------------------------------------+
|                                  TENANT ISOLATION BARRIER                                         |
+---------------------------------------------------------------------------------------------------+
|                                                                                                   |
|  TenantContext.Current = tenant (AsyncLocal Scope)                                                |
|          |                                                                                        |
|          v                                                                                        |
|  HanaConnectionFactory.CreateConnection(tenant.HanaConnection)                                   |
|          |                                                                                        |
|          v                                                                                        |
|  TenantGuard.ValidateHanaConnection(tenant, connection)                                           |
|          |                                                                                        |
|          +--> SELECT CURRENT_SCHEMA FROM DUMMY                                                    |
|          |                                                                                        |
|          +--> Is currentSchema == tenant.CompanyDb?                                               |
|               ├── NO  -> Throw TenantGuardException (ABORT TENANT IMMEDIATELY)                    |
|               └── YES -> Proceed to Preflight Checks                                              |
|                                                                                                   |
|  TenantGuard.CheckTenantReadiness(tenant, connection, checkAr)                                    |
|          |                                                                                        |
|          +--> Query CUFD: TableID = '@TNX_INV_HDR' (Columns: TYPE, SAPID)                         |
|          +--> If checkAr: Query CUFD for OINV (U_STATUS1, U_UUID, U_QR, U_SYNCED)                 |
|               ├── Missing -> Mark NOT READY; Skip Tenant                                          |
|               └── Verified -> Grant Execution Clearance                                           |
+---------------------------------------------------------------------------------------------------+
```

---

## 2. `TenantGuard` Implementation (`TenantGuard.cs`)

### 2.1 Physical Schema Validation
Before any business logic runs, `TenantGuard.ValidateHanaConnection` executes:
```csharp
string currentSchema = null;
using (var cmd = connection.CreateCommand())
{
    cmd.CommandText = "SELECT CURRENT_SCHEMA FROM DUMMY";
    object result = cmd.ExecuteScalar();
    currentSchema = result?.ToString()?.Trim();
}

if (!string.Equals(currentSchema, tenant.CompanyDb, StringComparison.OrdinalIgnoreCase))
{
    string msg = $"TENANT_GUARD_FAIL: Schema mismatch for tenant '{tenant.Id}'. Expected DB: '{tenant.CompanyDb}', Actual CURRENT_SCHEMA: '{currentSchema}'";
    TenXLogger.Fatal("TenantGuard", "-", "-", "-", "TENANT_GUARD_FAIL", msg);
    throw new TenantGuardException(tenant.Id, tenant.CompanyDb, currentSchema, msg);
}
```

### 2.2 Logging Scope Verification
`TenantGuard` also checks that the active thread's logger scope matches the tenant being processed:
```csharp
string loggerTenant = TenXLogger.CurrentTenantId;
if (!string.IsNullOrEmpty(loggerTenant) && loggerTenant != "-" && 
    !string.Equals(loggerTenant, tenant.Id, StringComparison.OrdinalIgnoreCase))
{
    string msg = $"TENANT_GUARD_FAIL: Logging tenant scope mismatch. Expected: '{tenant.Id}', Current: '{loggerTenant}'";
    TenXLogger.Fatal("TenantGuard", "-", "-", "-", "TENANT_GUARD_FAIL", msg);
    throw new TenantGuardException(tenant.Id, tenant.CompanyDb, currentSchema, msg);
}
```

### 2.3 Service Layer Session Verification
When logging into the SAP Service Layer, `TenantGuard.ValidateServiceLayerSession` confirms that the session cookie's target `CompanyDB` matches the tenant's `CompanyDb`:
```csharp
if (!string.Equals(sessionCompanyDb?.Trim(), tenant.CompanyDb?.Trim(), StringComparison.OrdinalIgnoreCase))
{
    throw new TenantGuardException(tenant.Id, tenant.CompanyDb, sessionCompanyDb, "Service Layer session DB mismatch");
}
```

---

## 3. Dual-Mode Connection Factory & Driver Bitness Auto-Matching

### 3.1 Dual Protocol Support (`HanaConnectionFactory.cs`)
* **Native ADONET Driver:** `Sap.Data.Hana.HanaConnection` for direct high-performance TCP socket communication.
* **ODBC Driver:** `System.Data.Odbc.OdbcConnection` when connection strings specify `Driver={...}`.

### 3.2 Dynamic Driver Auto-Matching (`HanaConnectionFactory.cs:66-96`)
* **The Problem:** Developers or operators frequently configure `Driver={HDBODBC32}` in `tenants.config`, but the production IIS Application Pool runs as a **64-bit process** (where only `HDBODBC` is installed in the 64-bit ODBC registry). In standard applications, this causes an immediate `ERROR [IM002] [Microsoft][ODBC Driver Manager] Data source name not found`.
* **The Solution (`ResolveEffectiveDriver`):**
  1. Inspects `Environment.Is64BitProcess`.
  2. Queries the Windows Registry (`HKLM\SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers`).
  3. If the configured driver is `HDBODBC32` but only `HDBODBC` is registered for 64-bit, it auto-swaps the driver name in the connection string passed to `OdbcConnection`.
  4. The original configuration and logs remain untouched; only the in-memory driver token is resolved.

---

## 4. Metadata Preflight Readiness Verification
* **Location:** `TenantGuard.CheckTenantReadiness` (`TenantGuard.cs:74-149`)
* **Queries Executed:**
  - Inbound AP check:
    ```sql
    SELECT COUNT(*) FROM CUFD 
    WHERE "TableID" = '@TNX_INV_HDR' AND "AliasID" IN ('TYPE', 'SAPID')
    ```
    If count < 2, the tenant is flagged as `NOT READY` (`missing_udo_columns`).
  - Outbound AR check:
    ```sql
    SELECT COUNT(*) FROM CUFD 
    WHERE "TableID" = 'OINV' AND "AliasID" IN ('STATUS1', 'UUID', 'QR', 'SYNCED')
    ```
    If required user-defined fields are missing, AR synchronization is disabled for the tenant to prevent SQL runtime errors.
