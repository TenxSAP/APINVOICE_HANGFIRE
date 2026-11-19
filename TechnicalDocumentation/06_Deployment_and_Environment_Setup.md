# HangfireTemplate Deployment and Environment Setup Guide

## 1. System Requirements & Infrastructure Prerequisites

To deploy and operate the **HangfireTemplate** multi-tenant synchronization system in a production or staging environment, ensure the target hosting environment satisfies the hardware, runtime, database, and network prerequisites outlined below.

### 1.1 Operating System & Hosting Environment
- **Operating System**: Microsoft Windows Server 2016, 2019, or 2022 (Standard or Datacenter 64-bit).
- **Web Server**: Internet Information Services (IIS) 10.0 or higher.
- **IIS Features Required**:
  - Web Server (IIS) -> Web Server -> Common HTTP Features (`Default Document`, `HTTP Errors`, `Static Content`).
  - Web Server -> Application Development -> `ASP.NET 4.7` / `ASP.NET 4.8`, `.NET Extensibility 4.7/4.8`, `ISAPI Extensions`, `ISAPI Filters`.
  - Web Server -> Application Development -> **Application Initialization** (`IIS-ApplicationInitialization` feature is mandatory for background worker cold-start prevention).
  - Management Tools -> IIS Management Console.

### 1.2 Runtime & Driver Prerequisites
1. **.NET Framework**: Microsoft .NET Framework 4.7.2 Runtime or Developer Pack.
2. **SAP HANA Client**:
   - 64-bit SAP HANA Client 2.0 (HDBClient) installed on the web server host.
   - The assembly `Sap.Data.Hana.v4.5.dll` is bundled locally inside the project's `lib\` directory and referenced via relative path (`..\lib\Sap.Data.Hana.v4.5.dll`), but requires the underlying HANA native C-libraries (`libhdbcli.dll`) to be discoverable in the system `PATH` if dynamic ADO.NET native binding is invoked.
3. **Microsoft Visual C++ Redistributable**: 2015-2022 (x64) required by native database drivers.
4. **SQL Server Connectivity**:
   - Microsoft OLE DB Driver for SQL Server (MSOLEDBSQL) or System.Data.SqlClient (standard .NET data provider).

### 1.3 Database Host Requirements
- **SQL Server (Hangfire Storage)**:
  - Microsoft SQL Server 2016 SP1, 2017, 2019, 2022, or Azure SQL Database.
  - Sizing: Small footprint (minimum 500 MB database space recommended for schema `[Hangfire]`, transaction logs, and sync audit logs).
  - Permissions: The SQL user must have `db_datareader`, `db_datawriter`, and `db_ddladmin` (or `CREATE SCHEMA`, `CREATE TABLE` rights) on the target database to auto-provision the `[Hangfire]` schema and `[Hangfire].[TNX_SyncControl]` table.
- **SAP HANA Databases**:
  - SAP HANA Database Server (1.0 SPS12 or 2.0 SPS03+).
  - Ports: Default port `30015` (for instance `00`) or `3{InstanceNumber}15`.
  - Schema: Valid SAP Business One company database schemas (e.g., `TEST_BIN_HAIDER_HOSPITALITY_EINV`).
  - SAP B1 Add-on: TenXFrameWork must be initialized on the company database to create user-defined tables (`@TNX_INV_HDR`, `@TNX_INV_DTL`) and custom fields (`U_ARSYNC`, `U_XML`, `U_InstId`, etc.).
- **SAP Business One Service Layer**:
  - SAP HANA Service Layer service running (HTTPS, default port `50000`).
  - Valid Service Layer credentials (User, Password, CompanyDB) with permissions to read/write the `TNX_INV_UDO` object.

---

## 2. IIS Configuration & Application Pool Tuning

Because Hangfire runs as an in-process background worker inside the ASP.NET IIS worker process (`w3wp.exe`), standard IIS power-saving and worker recycling defaults must be modified to prevent background sync jobs from going to sleep.

### 2.1 Application Pool Configuration
1. Open **Internet Information Services (IIS) Manager**.
2. Navigate to **Application Pools** and click **Add Application Pool...**:
   - **Name**: `HangfireTemplateAppPool`
   - **.NET CLR Version**: `.NET CLR Version v4.0.30319`
   - **Managed Pipeline Mode**: `Integrated`
   - Check **Start application pool immediately**.
3. Select `HangfireTemplateAppPool` and click **Advanced Settings...**:
   - **General -> Start Mode**: Change from `OnDemand` to **`AlwaysRunning`**.
   - **Process Model -> Idle Time-out (minutes)**: Change from `20` to **`0`** (Never time out).
   - **Process Model -> Identity**: Set to `ApplicationPoolIdentity` (or a dedicated domain service account with access to network shares and SQL Server).
   - **Recycling -> Regular Time Interval (minutes)**: Set to `0` (disable 1740-minute default recycle) or configure a scheduled off-peak recycle (e.g., `03:00 AM`).

### 2.2 IIS Web Application Setup
1. Expand **Sites** -> Right-click the target web site (e.g., `Default Web Site`) -> **Add Application...**:
   - **Alias**: `HangfireSync` (or root `/` if dedicated site).
   - **Application Pool**: `HangfireTemplateAppPool`.
   - **Physical Path**: `C:\inetpub\wwwroot\HangfireTemplate` (pointing to the published release folder).
2. Enable **Application Initialization**:
   - Select the web application -> Double-click **Configuration Editor**.
   - Navigate to section: `system.webServer/applicationInitialization`.
   - Set `doAppInitAfterRestart`: `True`.
   - Ensure `HangfireTemplate\Web.config` contains:
     ```xml
     <system.webServer>
       <applicationInitialization>
         <add initializationPage="/Home/Health" />
       </applicationInitialization>
     </system.webServer>
     ```
   *(Note: Do not include `doAppInitialRemapping="true"` as it causes HTTP 500.19 errors on standard IIS Express and IIS servers).*

### 2.3 Filesystem Permissions
Grant `Read & Execute`, `List Folder Contents`, and `Read` permissions to `IIS AppPool\HangfireTemplateAppPool` on:
- `C:\inetpub\wwwroot\HangfireTemplate\`
- Ensure write permissions exist on the directory containing `HangfireRetryState.json` (defaults to `App_Data\` or the execution root).

---

## 3. Configuration Setup & Management

All runtime behaviors, database targets, schedules, and credentials are governed by two configuration files located in the root of the web project: `Web.config` and `tenants.config`.

### 3.1 Web.config Configuration
Open `Web.config` and configure the core system infrastructure:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <configSections>
    <!-- Multi-tenant section declaration -->
    <section name="tenants" 
             type="HangfireTemplate.Config.TenantsSection, HangfireTemplate" 
             requirePermission="false" />
    <section name="entityFramework" 
             type="System.Data.Entity.Internal.ConfigFile.EntityFrameworkSection, EntityFramework, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" 
             requirePermission="false" />
  </configSections>

  <!-- External tenant configuration file reference -->
  <tenants configSource="tenants.config" />

  <connectionStrings>
    <!-- Hangfire SQL Server Database -->
    <add name="DBEntities" 
         connectionString="Server=tcp:sqlserver.corp.local,1433;Initial Catalog=HangfireSyncDB;Persist Security Info=False;User ID=hangfire_user;Password=[REDACTED_PASSWORD];MultipleActiveResultSets=True;Encrypt=True;TrustServerCertificate=True;Connection Timeout=30;" 
         providerName="System.Data.SqlClient" />
  </connectionStrings>

  <appSettings>
    <add key="webpages:Version" value="3.0.0.0" />
    <add key="webpages:Enabled" value="false" />
    <add key="ClientValidationEnabled" value="true" />
    <add key="UnobtrusiveJavaScriptEnabled" value="true" />

    <!-- Multi-Tenant Master Switch -->
    <add key="TenantLoopEnabled" value="true" />

    <!-- Hangfire Concurrency & Worker Tuning -->
    <add key="Hangfire:WorkerCount" value="5" />
    <add key="Hangfire:ServerNamePrefix" value="HANGFIRE-PROD" />
    <add key="Hangfire:HeartbeatIntervalSeconds" value="30" />
    <add key="Hangfire:ServerTimeoutSeconds" value="300" />
    <add key="Hangfire:ScheduleStartupRetryMinutes" value="1" />
    <add key="Hangfire:ScheduleStartupRetryMaxAttempts" value="5" />

    <!-- Global Sync Switches & Cron Schedules -->
    <add key="APInvoiceSyncEnabled" value="true" />
    <add key="APInvoiceSyncSchedule" value="*/2 * * * *" />

    <add key="ARInvoiceSyncEnabled" value="true" />
    <add key="ARInvoiceSyncSchedule" value="*/2 * * * *" />

    <!-- Logging & Health Configuration -->
    <add key="TenXLogger:LogLevel" value="Debug" />
    <add key="TenXLogger:MaxFileSizeBytes" value="10485760" />
    <add key="TenXLogger:RetainedFileCount" value="30" />
    <add key="TenXLogger:DashboardRecentMinutes" value="60" />
    <add key="Hangfire:HealthCheckIntervalMinutes" value="4" />
  </appSettings>
</configuration>
```

### 3.2 tenants.config Configuration
Company-specific SAP Business One and Taxilla endpoints are configured inside `tenants.config`. Each tenant requires a unique `companyDb` key:

```xml
<?xml version="1.0" encoding="utf-8"?>
<tenants loopDelaySeconds="5">
  <!-- Tenant 1: Production Hospitality Entity -->
  <tenant companyDb="BIN_HAIDER_HOSPITALITY_PRD" 
          description="Bin Haider Hospitality LLC" 
          enabled="true" 
          apEnabled="true" 
          arEnabled="true" 
          batchSize="50" 
          timeoutMinutes="15">
    
    <!-- SAP HANA Direct Connection (ADO.NET) -->
    <hanaConnection 
      connectionString="Server=hana-node01.corp.local:30015;UserName=SYSTEM;Password=[REDACTED_PASSWORD];CurrentSchema=BIN_HAIDER_HOSPITALITY_PRD;" />
    
    <!-- SAP Business One Service Layer Connection -->
    <serviceLayer 
      serviceLayerUrl="https://hana-node01.corp.local:50000/b1s/v1" 
      companyDb="BIN_HAIDER_HOSPITALITY_PRD" 
      userName="manager" 
      password=[REDACTED_PASSWORD] 
      timeoutSeconds="120" />
    
    <!-- Taxilla Inbound AP Portal Credentials -->
    <taxilla 
      baseUrl="https://api.taxilla.com" 
      userName="haider_api_user" 
      password=[REDACTED_PASSWORD] 
      clientId="CLIENT_HAIDER_001" 
      clientSecret=[REDACTED_SECRET] 
      authEndpoint="/oauth/token" 
      inboxEndpoint="/api/v1/inbound/invoices" />
  </tenant>
</tenants>
```

### 3.3 Encrypting Configuration Files
In high-security environments, prevent cleartext database and Service Layer passwords by encrypting the `tenants` and `connectionStrings` configuration sections using `aspnet_regiis`:

```powershell
# Open elevated PowerShell / Command Prompt
cd "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"

# Encrypt the connectionStrings section
.\aspnet_regiis.exe -pef "connectionStrings" "C:\inetpub\wwwroot\HangfireTemplate" -prov "DataProtectionConfigurationProvider"

# Encrypt the tenants section
.\aspnet_regiis.exe -pef "tenants" "C:\inetpub\wwwroot\HangfireTemplate" -prov "DataProtectionConfigurationProvider"
```
*(To decrypt for editing, substitute `-pef` with `-pdf`).*

---

## 4. Smoke Testing & Health Verification

Once deployed to IIS, perform the following verification steps:

### 4.1 Automated Health Endpoint
Execute an HTTP GET request against the `/Home/Health` endpoint:
```powershell
Invoke-RestMethod -Uri "http://localhost/HangfireSync/Home/Health" -Method GET
```
**Expected Response (HTTP 200 OK)**:
```json
{
  "status": "Healthy",
  "storageHealthy": true,
  "storageError": null,
  "serverName": "HANGFIRE-PROD-SQL-01:1433:4812",
  "activeJobCount": 2,
  "timestamp": "2026-11-14T17:45:00.1234567Z"
}
```

### 4.2 Sync Control & Master Pause/Resume
Inspect the operational sync state via `/Home/SyncControl`:
```powershell
Invoke-RestMethod -Uri "http://localhost/HangfireSync/Home/SyncControl" -Method GET
```
**Expected Response**:
```json
{
  "isPaused": false,
  "pausedBy": null,
  "pausedDate": null,
  "pauseReason": null,
  "isTenantLoopEnabled": true,
  "isApEnabled": true,
  "isArEnabled": true
}
```

### 4.3 Diagnostic CLI Execution
Run the standalone diagnostic utility to verify network access, SQL tables, HANA schemas, and Service Layer authentication without modifying state:
```cmd
cd "C:\inetpub\wwwroot\HangfireTemplate\Diagnostics"
HangfireTemplate.Diagnostics.exe --all
```
Verify that all tenant checks pass with green `[OK]` status.

### 4.4 Hangfire Management Dashboard
Open a browser and navigate to:
```
http://localhost/HangfireSync/hangfire
```
- Under **Servers**, verify your server instance is visible with state `Active`.
- Under **Recurring Jobs**, confirm:
  - `sync-all-incoming-ap-documents` (Cron: `*/2 * * * *`, Queue: `default`).
  - `sync-all-ar-documents` (Cron: `*/2 * * * *`, Queue: `default`).
- Click **Trigger Now** on `sync-all-ar-documents` to verify that the job completes successfully and displays duration logs.
