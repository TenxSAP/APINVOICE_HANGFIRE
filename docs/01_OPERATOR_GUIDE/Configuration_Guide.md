# Administrator Configuration Guide: Web.config & tenants.config

## 1. Overview & Configuration Architecture
The application separates global infrastructure settings from tenant-specific ERP parameters:
* **`Web.config`:** Governs ASP.NET runtime parameters, SQL Server storage connection (`DBEntities`), Hangfire server identity, worker counts, central logging thresholds, and global cron schedules. Modifying `Web.config` causes IIS to recycle the application pool.
* **`tenants.config`:** Defines the roster of up to 20 SAP Business One tenant databases. Modifying `tenants.config` **does not restart IIS**; changes are detected automatically and applied on the next 10-minute cycle (`restartOnExternalChanges="false"`).

---

## 2. Complete `Web.config` Reference Table

| Key / Setting | Section | Default Value | Required? | Purpose & Impact | Reload Behavior |
| :--- | :--- | :--- | :---: | :--- | :--- |
| `DBEntities` | `<connectionStrings>` | *None* | **Yes** | Connection string to Microsoft SQL Server hosting Hangfire job storage. | Recycles AppPool |
| `SyncIntervalMinutes` | `<appSettings>` | `10` | No | Base interval (in minutes) for recurring synchronization cycles. | Recycles AppPool |
| `APInvoiceSyncSchedule` | `<appSettings>` | `*/10 * * * *` | No | Cron expression for inbound AP invoice synchronization. | Recycles AppPool |
| `ARInvoiceSyncSchedule` | `<appSettings>` | `5-59/10 * * * *` | No | Cron expression for outbound AR invoice synchronization (5-minute offset). | Recycles AppPool |
| `CycleBudgetSeconds` | `<appSettings>` | `540` | No | Total time budget (in seconds) allowed for a complete cycle across all tenants. | Recycles AppPool |
| `TenantTimeoutSeconds` | `<appSettings>` | `240` | No | Default execution timeout cap (in seconds) for a single tenant sync pass. | Recycles AppPool |
| `HangfireWorkerCount` | `<appSettings>` | `4` | No | Number of background worker threads spawned by Hangfire (clamped 1–20). | Recycles AppPool |
| `TenantLoopEnabled` | `<appSettings>` | `true` | No | When `true`, processes multi-tenant `tenants.config`. When `false`, uses legacy single DB. | Recycles AppPool |
| `TenantStopOnFirstError` | `<appSettings>` | `false` | No | When `true`, an error on any tenant aborts the rest of the cycle. Recommended `false`. | Recycles AppPool |
| `TenXLogRoot` | `<appSettings>` | `C:\10XLogs` | No | Root filesystem directory where structured rolling logs are written. | Recycles AppPool |
| `TenXLogRetentionDays` | `<appSettings>` | `30` | No | Number of days to retain central log files before automated daily purging. | Recycles AppPool |
| `TenXLogMaxFileMB` | `<appSettings>` | `20` | No | Maximum size (in megabytes) of a log file before rolling over to `_001.log`. | Recycles AppPool |
| `LogDuplicateSkipDetail` | `<appSettings>` | `true` | No | When `true`, logs individual skipped duplicate document IDs during sync passes. | Recycles AppPool |

---

## 3. Complete `tenants.config` Reference Table

Every `<tenant>` element in `tenants.config` supports the following 15 attributes:

| Attribute | Data Type | Required? | Default Value | Validation Rule & Constraints | Description |
| :--- | :--- | :---: | :--- | :--- | :--- |
| `id` | String | **Yes** | *None* | Alphanumeric (`^[A-Za-z0-9]+$`). Must be unique. Cannot contain `CHANGE_ME`. | Unique tenant identifier (e.g., `SAMPLE1`, `MOBH01`). |
| `enabled` | Boolean | **Yes** | `false` | Must be `true` or `false`. | When `true`, tenant is evaluated for processing. Maximum 20 enabled tenants allowed. |
| `companyDb` | String | **Yes** | *None* | Valid SAP DB name. Must match `CS` or `CurrentSchema` in `hanaConnection`. | The physical SAP HANA database schema name. |
| `hanaConnection` | String | **Yes** | *None* | Must be valid ODBC (`Driver={...}`) or ADONET (`Server=...;CurrentSchema=...;`). | Full HANA connection string. Host and schema cannot be placeholders. |
| `serviceLayerUrl` | String | **Yes** | *None* | Valid HTTP/HTTPS absolute URI ending in `/b1s/v1/`. Cannot be example host. | SAP Business One Service Layer endpoint URL. |
| `sapUser` | String | **Yes** | *None* | Non-empty string. Cannot be `CHANGE_ME`. | SAP B1 Service Layer authentication username. |
| `sapPassword` | String | **Yes** | *None* | Non-empty string. Cannot be `CHANGE_ME`. | SAP B1 Service Layer authentication password. Masked in all logs. |
| `docTypeCode` | String | No | `AP` | Must be either `AP` or `AR`. Case-insensitive. | Sets default `U_TYPE` on inbound UDO records (`AP` recommended). |
| `arSyncEnabled` | Boolean | No | `false` | Must be `true` or `false`. | Enables outbound synchronization of `OINV` and `ORIN` documents to Taxilla. |
| `lookbackDays` | Integer | No | `30` | Positive integer (e.g., `15`, `30`, `90`). | Historical query window in days for retrieving un-synced documents. |
| `batchSize` | Integer | No | `50` | Positive integer (e.g., `25`, `50`, `100`). | Maximum number of documents processed per tenant cycle pass. |
| `timeoutMinutes` | Integer | No | `4` | Positive integer (e.g., `3`, `4`, `5`). | Per-tenant execution timeout cap in minutes (converted to seconds). |
| `udoEndpoint` | String | No | `TNX_INV_UDO` | Valid SAP B1 UDO Service Layer endpoint name. | Target User-Defined Object collection endpoint in Service Layer. |
| `childCollection`| String | No | `TNX_INV_DTLCollection`| Valid child collection property name. | Target child line collection property on the header UDO. |
| `setProcStatus` | Boolean | No | `false` | Must be `true` or `false`. | If `true`, sets `U_ProcStatus='Y'` upon successful posting. |

---

## 4. Sanitized Configuration Template (`tenants.config`)

```xml
<?xml version="1.0" encoding="utf-8" ?>
<tenants>
  <!-- Tenant 1: Active Production / Demonstration Tenant -->
  <tenant id="SAMPLE1"
          enabled="true"
          companyDb="ECCF_TESTLIVENEW"
          hanaConnection="Driver={HDBODBC32};UID=SYSTEM;PWD=[REDACTED];SERVERNODE=sapdb:30015;CS={ECCF_TESTLIVENEW}"
          serviceLayerUrl="https://sapdb:50000/b1s/v1/"
          sapUser="manager"
          sapPassword="[REDACTED]"
          docTypeCode="AP"
          arSyncEnabled="true"
          lookbackDays="90"
          batchSize="50"
          timeoutMinutes="4"
          udoEndpoint="TNX_INV_UDO"
          childCollection="TNX_INV_DTLCollection"
          setProcStatus="false" />

  <!-- Tenant 2: Secondary Template Tenant (Disabled until configured) -->
  <tenant id="SAMPLE2"
          enabled="false"
          companyDb="SAMPLE_DB2"
          hanaConnection="Server=hanahost1:30015;UserName=SYSTEM;Password=CHANGE_ME;CurrentSchema=SAMPLE_DB2;"
          serviceLayerUrl="https://hanahost1:50000/b1s/v1/"
          sapUser="manager"
          sapPassword="CHANGE_ME"
          docTypeCode="AP"
          arSyncEnabled="false"
          lookbackDays="30"
          batchSize="25"
          timeoutMinutes="3"
          udoEndpoint="TNX_INV_UDO"
          childCollection="TNX_INV_DTLCollection"
          setProcStatus="false" />
</tenants>
```
