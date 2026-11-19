# 02 - Database Connection & Configuration Reference

## 1. Complete Database Connection Analysis

The solution interacts with two distinct database engines across different business operational domains:
1. **Microsoft SQL Server**: Used exclusively for **Hangfire job storage**, **sync control metadata**, and legacy sample Entity Framework models (`Customers`/`Orders`).
2. **SAP HANA 2.0**: Used for **multi-tenant e-invoice data extraction**, **duplicate checking**, **tenant readiness verification**, and **sync flag updates**.
3. **SAP Service Layer (HTTPS)**: High-level REST API over SAP HANA used for transactional entity creation into the User-Defined Object (`TNX_INV_UDO`).

---

### 1.1 Database Connection Inventory Matrix

| Detail | Connection 1: Hangfire & App State | Connection 2: Legacy EF Context | Connection 3: Tenant SAP HANA (ADO.NET) | Connection 4: Legacy SAP HANA |
| :--- | :--- | :--- | :--- | :--- |
| **Database Engine** | Microsoft SQL Server | Microsoft SQL Server | SAP HANA 2.0 (HDB) | SAP HANA 2.0 (HDB) |
| **Server** | `Server=...` in `Web.config` | Same as Connection 1 | `Server=host:port` in `tenants.config` | `Server=host:port` in `Web.config` |
| **Default Port** | `1433` (or SQL Browser dynamic) | `1433` | `30015` (SQL/MDX engine) | `30015` |
| **Database / Catalog** | `Database=...` (e.g. `HangfireEInvoice`) | `Database=...` | `CurrentSchema=...` (Company DB) | `Current Schema=...` |
| **Authentication** | Windows Integrated or SQL Auth | Same as Connection 1 | Database User Authentication | Database User Authentication |
| **Username Setting** | `User Id=...` (or Integrated) | `User Id=...` | `UserName=...` in connection string | `UserName=...` in connection string |
| **Password Location** | `Password=...` in `connectionStrings` | Same as Connection 1 | `Password=...` in `tenants.config` | `Password=...` in `Web.config` |
| **Configuration Key**| `<connectionStrings>`: `DBEntities` | `<connectionStrings>`: `DBEntities` | `<tenant hanaConnection="..." />` | `<connectionStrings>`: `HanaConnection` |
| **Data Provider** | ADO.NET (`System.Data.SqlClient`) | Entity Framework 6 (`DbContext`) | ADO.NET (`Sap.Data.Hana.v4.5.dll`) | ADO.NET (`Sap.Data.Hana.v4.5.dll`) |
| **Primary Caller** | `Startup.cs:53`<br>`SyncControlService.cs:33` | `OrderLoggingJob.cs:32` | `TenantGuard.cs:28`<br>`APINVOICE_SYNC.cs:840`<br>`ARInvoiceSyncManager.cs:125` | `TenantRegistry.cs:175` (Legacy mode fallback) |
| **Purpose** | Background job queuing, retry tables, state locks, pause switch. | Legacy order logging template job. | Multi-tenant schema validation, duplicate verification, document updates. | Single-tenant fallback for legacy deployments. |

> [!CAUTION]
> **Secret Redaction**: In compliance with security standards, all passwords, secrets, and API tokens are masked with `[REDACTED_PASSWORD]` throughout this document.

---

## 2. Detailed Connection Analysis by Component

### 2.1 Microsoft SQL Server Connections (`DBEntities`)

#### A. Hangfire Storage Engine (`Startup.cs:52-54`)
- **Configuration Source**: `Web.config` &rarr; `<connectionStrings>` &rarr; `<add name="DBEntities" ... />`.
- **Target Schema**: Default is `[Hangfire]`.
- **Usage**:
  ```csharp
  GlobalConfiguration.Configuration.UseSqlServerStorage(connectionString);
  ```
- **Lifecycle**: Hangfire manages its own internal connection pool through `Hangfire.SqlServer.SqlServerStorage`. Connections are short-lived, opened only to fetch jobs, update heartbeat tokens, and mutate state.
- **Fail-Safe Behavior**: If the SQL Server is unreachable at startup, `Startup.cs` catches the exception, logs to `C:\10XLogs\Hangfire\`, and allows the web application to continue running so `/Home/Health` can report the degraded status.

#### B. Administrative Sync Control (`SyncControlService.cs:20-140`)
- **Target Table**: `[Hangfire].[TNX_SyncControl]`.
- **Schema Auto-Creation**:
  ```sql
  IF NOT EXISTS (SELECT * FROM sys.schemas WHERE name = 'Hangfire')
      EXEC('CREATE SCHEMA [Hangfire]');
  IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[Hangfire].[TNX_SyncControl]') AND type in (N'U'))
  BEGIN
      CREATE TABLE [Hangfire].[TNX_SyncControl] (
          [Id] INT NOT NULL PRIMARY KEY,
          [IsPaused] BIT NOT NULL DEFAULT (0),
          [ChangedBy] NVARCHAR(100) NULL,
          [ChangedAtUtc] DATETIME2(7) NOT NULL DEFAULT (SYSUTCDATETIME()),
          [Note] NVARCHAR(254) NULL
      );
      INSERT INTO [Hangfire].[TNX_SyncControl] ([Id], [IsPaused], [ChangedBy], [ChangedAtUtc], [Note])
      VALUES (1, 0, 'System', SYSUTCDATETIME(), 'Initial state: running');
  END;
  ```
- **Concurrency**: Synchronized with a static mutex lock (`_tableInitLock`) to ensure table creation only executes once per application domain.

#### C. Entity Framework Sample Context (`AppDbContext.cs:5-20`)
- **Context**: `HangfireTemplate.Models.AppDbContext` inheriting `System.Data.Entity.DbContext`.
- **Database Initializer**: `CreateDatabaseIfNotExists<AppDbContext>()`.
- **Entities**: Maps `Customer` &rarr; `[dbo].[Customers]` and `Order` &rarr; `[dbo].[Orders]`.
- **Status in Architecture**: **Sample template remnant**. Used only by `OrderLoggingJob.cs` (which is not scheduled in recurring jobs). Safe to remove in future refactoring.

---

### 2.2 SAP HANA 2.0 Database Connections (`Sap.Data.Hana`)

The application connects directly to SAP HANA using the native ADO.NET data provider `Sap.Data.Hana.v4.5.dll`.

#### Connection String Dialect & Normalization
SAP HANA ADO.NET requires exact syntax:
```text
Server=saphana:30015;UserName=SYSTEM;Password=[REDACTED_PASSWORD];CurrentSchema=TEST_BIN_HAIDER_HOSPITALITY_EINV;
```

> [!IMPORTANT]
> **Schema Normalization**: `TenantRegistry.NormalizeHanaConnectionString()` automatically replaces `CurrentSchema=` with `Current Schema=` if required by older SAP HANA client drivers to ensure cross-version compatibility.

#### Key Direct HANA Operations:
1. **Schema Integrity Check (`TenantGuard.ValidateHanaConnection`)**:
   ```sql
   SELECT CURRENT_SCHEMA FROM DUMMY;
   ```
   Ensures the active database connection matches the expected tenant's `CompanyDb`. Throws `TenantGuardException` on mismatch.
2. **Metadata Readiness Check (`TenantGuard.CheckTenantReadiness`)**:
   ```sql
   -- Verify U_TYPE and U_SAPID exist on @TNX_INV_HDR
   SELECT COUNT(*) FROM CUFD WHERE "TableID" = '@TNX_INV_HDR' AND "AliasID" IN ('TYPE', 'SAPID');

   -- Verify AR sync flags exist on OINV and ORIN
   SELECT COUNT(*) FROM CUFD WHERE "TableID" = 'OINV' AND "AliasID" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG');
   SELECT COUNT(*) FROM CUFD WHERE "TableID" = 'ORIN' AND "AliasID" IN ('ARSYNC', 'ARSYNCDT', 'ARSYNCMSG');
   ```
3. **AR Outbound Candidate Polling (`ARInvoiceSyncManager.ReadPendingArDocuments`)**:
   ```sql
   SELECT TOP ? T0."DocEntry", T0."DocNum", T0."DocDate", T0."CardCode", T0."CardName", 
          T0."DocTotal", T0."U_XML", T0."U_ARSYNC", 13 AS "ObjType"
   FROM "OINV" T0
   WHERE (T0."U_ARSYNC" IS NULL OR T0."U_ARSYNC" IN ('P', 'E'))
     AND IFNULL(T0."EDocExportFormat", 0) > 0
     AND T0."DocDate" >= ?
   ORDER BY T0."DocEntry" ASC;
   ```
4. **AR Document Flag Update (`ARInvoiceSyncManager.DirectHanaUpdateSyncFlag`)**:
   ```sql
   UPDATE "OINV" 
   SET "U_ARSYNC" = ?, "U_ARSYNCDT" = CURRENT_TIMESTAMP, "U_ARSYNCMSG" = ?
   WHERE "DocEntry" = ?;
   ```

---

### 2.3 SAP Business One Service Layer (HTTPS REST)

Transactional creation of documents into the User-Defined Object `TNX_INV_UDO` is routed through the SAP Service Layer rather than direct SQL inserts. This guarantees that SAP B1 business validation rules and audit logs remain intact.

- **URL Endpoint**: Configured via `serviceLayerUrl` in `tenants.config` (e.g. `https://saphana:50000/b1s/v1/`).
- **Session Authentication**:
  - `POST /b1s/v1/Login` with payload `{"CompanyDB": "...", "UserName": "...", "Password": "..."}`.
  - Receives `B1SESSION` cookie and `RouteId`.
  - Session verified via `TenantGuard.ValidateServiceLayerSession()` to confirm the active session database matches `tenant.CompanyDb`.
- **Target Entity**: `POST /b1s/v1/TNX_INV_UDO`.

---

## 3. Database Routing & Flow Architecture

```mermaid
graph TD
    classDef sql fill:#ffebee,stroke:#c62828,stroke-width:2px;
    classDef hana fill:#e8f5e9,stroke:#2e7d32,stroke-width:2px;
    classDef sl fill:#e1f5fe,stroke:#0288d1,stroke-width:2px;
    classDef app fill:#f3e5f5,stroke:#7b1fa2,stroke-width:2px;

    App["HangfireTemplate Sync Engine"]:::app
    WebConfig["Web.config"]
    TenantsConfig["tenants.config"]

    SqlHangfire["SQL Server: [Hangfire] Tables"]:::sql
    SqlSyncControl["SQL Server: [Hangfire].[TNX_SyncControl]"]:::sql
    SqlEF["SQL Server: [dbo].[Customers], [Orders] (Unused)"]:::sql

    HanaTenantA["SAP HANA: Tenant A Schema (e.g. MOBH_PROD)"]:::hana
    HanaTenantB["SAP HANA: Tenant B Schema (e.g. MOBH_RE)"]:::hana

    ServiceLayerA["Service Layer: https://saphana:50000 (Tenant A)"]:::sl
    ServiceLayerB["Service Layer: https://saphana:50000 (Tenant B)"]:::sl

    WebConfig -->|DBEntities| App
    TenantsConfig -->|<tenant> entries| App

    App -->|ADO.NET SqlClient| SqlHangfire
    App -->|ADO.NET SqlClient| SqlSyncControl
    App -.->|EF6 AppDbContext| SqlEF

    App -->|Sap.Data.Hana.HanaConnection (Tenant A)| HanaTenantA
    App -->|Sap.Data.Hana.HanaConnection (Tenant B)| HanaTenantB

    App -->|HttpClient /b1s/v1/ (Tenant A)| ServiceLayerA
    App -->|HttpClient /b1s/v1/ (Tenant B)| ServiceLayerB

    ServiceLayerA -->|Internal Commits| HanaTenantA
    ServiceLayerB -->|Internal Commits| HanaTenantB
```

---

## 4. Configuration Sources & Precedence Guide

The application uses a **hybrid configuration architecture**:
- `Web.config`: Global defaults, fallback single-tenant configuration, logging parameters, and Hangfire SQL connection.
- `tenants.config`: Multi-tenant company database connection strings, Service Layer URLs, and tenant-specific toggles.

### 4.1 Configuration Settings Master Reference

| Configuration Key | Location | Purpose | Required / Default | Consumed By |
| :--- | :--- | :--- | :--- | :--- |
| `DBEntities` | `Web.config`<br>`<connectionStrings>` | SQL Server connection for Hangfire storage & SyncControl. | Required | `Startup.cs:34`<br>`SyncControlService.cs:33` |
| `HanaConnection` | `Web.config`<br>`<connectionStrings>` | Legacy single-tenant SAP HANA connection string. | Required if `TenantLoopEnabled=false` | `TenantRegistry.cs:175` |
| `<tenants configSource="...">` | `Web.config`<br>`<tenants>` | Externalized multi-tenant configuration file path. | Default: `tenants.config` | `TenantsSection.cs:6` |
| `TenantLoopEnabled` | `Web.config`<br>`<appSettings>` | Master toggle: `true` enables multi-tenant loop; `false` uses legacy single-tenant settings. | Default: `true` | `TenantRegistry.cs:18` |
| `TenantDefaultTimeoutMin`| `Web.config`<br>`<appSettings>` | Per-tenant execution timeout in minutes. | Default: `4` | `APInvoiceSyncJob.cs:127`<br>`ARInvoiceSyncJob.cs:111` |
| `TenantStopOnFirstError` | `Web.config`<br>`<appSettings>` | If `true`, halts tenant loop upon any tenant failure; if `false`, continues to next tenant. | Default: `false` | `APInvoiceSyncJob.cs:79`<br>`ARInvoiceSyncJob.cs:76` |
| `TenXLogRoot` | `Web.config`<br>`<appSettings>` | Root directory for application logs. | Default: `C:\10XLogs` | `TenXLogger.cs:18` |
| `TenXLogMaxFileMB` | `Web.config`<br>`<appSettings>` | Maximum log file size before rolling (`_001.log`). | Default: `20` | `TenXLogger.cs:19` |
| `TenXLogRetentionDays` | `Web.config`<br>`<appSettings>` | Log retention period before daily purge. | Default: `30` | `TenXLogger.cs:20` |
| `TaxillaArSyncEnabled` | `Web.config`<br>`<appSettings>` | Global fallback for outbound AR synchronization. | Default: `false` | `Startup.cs:148` |
| `TaxillaArSyncLookbackDays`| `Web.config`<br>`<appSettings>` | Number of days in the past to query for pending AR invoices. | Default: `30` | `TenantRegistry.cs:46` |
| `TaxillaArSyncBatchSize` | `Web.config`<br>`<appSettings>` | Batch size limit for AR candidate polling. | Default: `50` | `TenantRegistry.cs:47` |
| `TaxillaHttpTimeoutSeconds`| `Web.config`<br>`<appSettings>` | HTTP client request timeout for Service Layer / Taxilla. | Default: `100` | `APINVOICE_SYNC.cs:255` |
| `TaxillaAllowAnyServerCertificate`| `Web.config`<br>`<appSettings>`| Permits self-signed SSL certificates for Service Layer endpoints. | Default: `true` | `APINVOICE_SYNC.cs:265` |

---

### 4.2 `tenants.config` XML Attributes Reference

Each `<tenant>` entry in `tenants.config` defines an isolated database context:

```xml
<tenant id="MOBH_PROD"
        enabled="true"
        companyDb="TEST_BIN_HAIDER_HOSPITALITY_EINV"
        hanaConnection="Server=saphana:30015;UserName=SYSTEM;Password=[REDACTED];CurrentSchema=TEST_BIN_HAIDER_HOSPITALITY_EINV;"
        serviceLayerUrl="https://saphana:50000/b1s/v1/"
        sapUser="manager"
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

| Attribute | Required | Valid Values | Description |
| :--- | :---: | :--- | :--- |
| `id` | Yes | `[A-Za-z0-9]+` | Unique alphanumeric tenant identifier (used in logs and retry directories). |
| `enabled` | Yes | `true` \| `false` | Master switch for the tenant. When `false`, both AP and AR sync skip this tenant. |
| `companyDb` | Yes | String | Exact SAP Business One database schema name in SAP HANA. |
| `hanaConnection` | Yes | Connection String | ADO.NET HANA connection string. Must contain `CurrentSchema=<companyDb>`. |
| `serviceLayerUrl`| Yes | HTTPS URL | SAP Service Layer root API URL ending with `/b1s/v1/`. |
| `sapUser` | Yes | String | SAP Business One user with permissions to query and post to `TNX_INV_UDO`. |
| `sapPassword` | Yes | String | Password for the SAP Business One user. |
| `docTypeCode` | Yes | `AP` \| `AR` | Document classification code for inbound Taxilla rows (typically `AP`). |
| `arSyncEnabled` | No | `true` \| `false` | Enables outbound synchronization of `OINV`/`ORIN` e-invoices. |
| `lookbackDays` | No | Integer (> 0) | Overrides global lookback period for polling documents. Default: `30`. |
| `batchSize` | No | Integer (> 0) | Overrides maximum document batch size per sync cycle. Default: `50`. |
| `timeoutMinutes` | No | Integer (> 0) | Overrides per-tenant cooperative timeout. Default: `4`. |
| `udoEndpoint` | No | String | SAP Service Layer UDO endpoint name. Default: `TNX_INV_UDO`. |
| `childCollection`| No | String | SAP Service Layer UDO child lines collection name. Default: `TNX_INV_DTLCollection`. |
| `setProcStatus` | No | `true` \| `false` | Sets `U_PROCSTS='P'` only if the UDF exists in SAP B1. Default: `false`. |
