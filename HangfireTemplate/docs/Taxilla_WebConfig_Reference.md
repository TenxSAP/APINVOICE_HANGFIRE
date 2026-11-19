# Taxilla Inbound Sync — `Web.config` Reference

Related documents:
- [Taxilla Inbound Sync Documentation](./Taxilla_Inbound_Sync_Documentation.md)
- [Taxilla Debugging Flowcharts](./Taxilla_Debugging_Flowcharts.md)

---

## 1. Configuration Keys (`appSettings` and `connectionStrings`)

All keys below are read from `Web.config` (or `App.config` in non-web hosts). Note that `Web.Debug.config` and `Web.Release.config` in this repository do not currently define Taxilla transforms.

### 1.1 `appSettings` Keys

| Key | What it controls | Read in code (`file:method:line`) | Default in code | Required? | Allowed values | Precedence (winner first) | Example placeholder | What happens if missing / wrong | Log step showing the issue |
|---|---|---|---|---|---|---|---|---|---|
| `TaxillaSyncLookbackDays` | Number of days back from today (`DateTime.Today.AddDays(-N)`) queried on each Hangfire run | `Services/APINVOICE_SYNC.cs:SyncAllIncomingDocuments:421,448` | `30` | Optional | Positive integer (`> 0`) | `Web.config` -> `30` | `30` | Non-numeric or `<= 0` silently falls back to `30` | `RUN_START` |
| `TaxillaTokenUrl` | Fallback full OAuth2 token endpoint URL | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:80` | None | Required if `@TNX_INVF.U_UTA` is empty | Absolute `http://` or `https://` URL | `@TNX_INVF.U_UTA` -> `Web.config` -> Error | `https://taxilla.example.com/accesspoint/v1/token` | Throws `InvalidOperationException` naming `TokenUrl`; sync returns `[ERROR]` | `CONFIG_LOAD` |
| `TaxillaClientId` | Fallback OAuth2 client ID for Basic Auth | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:85` | None | Required if `@TNX_INVF.U_USM` is empty | Non-empty string | `@TNX_INVF.U_USM` -> `Web.config` -> Error | `your-taxilla-client-id` | Throws `InvalidOperationException` naming `ClientId`; sync returns `[ERROR]` | `CONFIG_LOAD` / `TAXILLA_AUTH_FAIL` |
| `TaxillaClientSecret` | Fallback OAuth2 client secret (SECRET) | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:90` | None | Required if `@TNX_INVF.U_BPI` is empty | Non-empty string | `@TNX_INVF.U_BPI` -> `Web.config` -> Error | `<encrypted-or-env>` | Throws `InvalidOperationException` naming `ClientSecret` (never prints value) | `CONFIG_LOAD` / `TAXILLA_AUTH_FAIL` |
| `TaxillaPostUrl` | Fallback outbound post URL (exposed on `TaxillaConfig.PostUrl`; unused for inbound) | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:95` | Empty | Optional | URL string | `@TNX_INVF.U_CPL` -> `Web.config` -> Empty | `https://taxilla.example.com/accesspoint/v1/post` | Loaded as empty string; no error for inbound sync | `CONFIG_LOAD` |
| `TaxillaBaseUrl` | Base scheme+host URL for `instance-identifiers`, `transactions/INBOUND`, `artifacts/transaction-stream` | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:98` | Derived from `TokenUrl` | Optional (derived if omitted) | Absolute `http://` or `https://` URL | `Web.config` -> Derived from `TokenUrl` | `https://taxilla.example.com` | Invalid URL throws `InvalidOperationException` naming `BaseUrl` | `CONFIG_LOAD` / `TAXILLA_HTTP_GET` |
| `TaxillaServiceLayerUrl` | SAP B1 Service Layer base URL (normalized to single trailing `/`) | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:113` | None | **Required** | Absolute `http://` or `https://` URL | `Web.config` only -> Error | `https://sap-server:50000/b1s/v1/` | Throws `InvalidOperationException` naming `ServiceLayerUrl` | `CONFIG_LOAD` / `SL_LOGIN_FAIL` |
| `TaxillaSapCompanyDb` | SAP HANA company schema name passed in Service Layer `Login` | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:122` | None | **Required** | Valid SAP B1 company DB name | `Web.config` only -> Error | `MY_COMPANY_DB` | Missing throws `CONFIG_LOAD` error; wrong DB fails `Login` | `CONFIG_LOAD` / `SL_LOGIN_FAIL` |
| `TaxillaSapUser` | SAP B1 Service Layer username | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:128` | None | **Required** | Valid SAP B1 user | `Web.config` only -> Error | `b1_service_user` | Missing throws `CONFIG_LOAD` error; wrong user fails `Login` | `CONFIG_LOAD` / `SL_LOGIN_FAIL` |
| `TaxillaSapPassword` | SAP B1 Service Layer password (SECRET) | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:134` | None | **Required** | Non-empty password | `Web.config` only -> Error | `<encrypted-or-env>` | Missing throws `CONFIG_LOAD` error (never prints value); wrong fails `Login` | `CONFIG_LOAD` / `SL_LOGIN_FAIL` |
| `TaxillaUdoEndpoint` | Service Layer UDO resource name | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:140` | `TNX_INV_UDO` | Optional | Registered UDO code | `Web.config` -> `TNX_INV_UDO` | `TNX_INV_UDO` | Wrong endpoint returns HTTP 400 `-1002 Service Not Found` or 404 | `SL_POST_FAIL` |
| `TaxillaUdoChildCollection` | JSON array property name for child lines | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:152` | `TNX_INV_DTLCollection` | Optional | `<ChildTableNoAt>Collection` | `Web.config` -> `TNX_INV_DTLCollection` | `TNX_INV_DTLCollection` | Wrong name causes Service Layer to reject child rows | `SL_POST_FAIL` |
| `TaxillaDocTypeCode` | Value written to `@TNX_INV_HDR.U_TYPE` | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:163` | `AP` | Optional | `AR` or `AP` | `Web.config` -> `AP` | `AP` | Value other than `AR`/`AP` logs `WARNING` and falls back to `AP` | `CONFIG_LOAD` / `DOC_MAP` |
| `TaxillaSetProcStatus` | Enables sending `"U_PROCSTS": "N"` on UDO insert | `Services/APINVOICE_SYNC.cs:DefaultTaxillaConfigProvider.LoadConfig:186` | `false` | Optional | `true` or `false` | `Web.config` -> `false` | `false` | If `true` before `U_PROCSTS` UDF exists in SAP, Service Layer rejects POST | `DOC_MAP` / `SL_POST_FAIL` |
| `TaxillaMaxXmlLength` | Optional override cap on `U_XML` length (`0` = unlimited NCLOB) | `Services/APINVOICE_SYNC.cs:ParseAndSaveComprehensiveDataToUDO:926` | `0` | Optional | Integer `>= 0` | `Web.config` -> `0` (no limit) | `0` | Positive value truncates `U_XML`; `0` keeps full XML | `DOC_MAP` |
| `TaxillaMaxRetryAttempts` | Max failed attempts before marking `PermanentlyFailed` | `Services/APINVOICE_SYNC.cs:SyncAllIncomingDocuments:486` | `5` | Optional | Integer `> 0` | `Web.config` -> `5` | `5` | Non-positive falls back to `5` | `DOC_RETRY_CHECK` / `DOC_RETRY_RECORDED` |
| `TaxillaRetryBaseMinutes` | Base delay in minutes for exponential backoff (`base * 2^(attempt-1)`) | `Services/APINVOICE_SYNC.cs:SyncAllIncomingDocuments:487` | `5` | Optional | Integer `> 0` | `Web.config` -> `5` | `5` | Non-positive falls back to `5` | `DOC_RETRY_RECORDED` |
| `TaxillaRetryMaxBackoffMinutes` | Maximum delay cap in minutes between retries | `Services/APINVOICE_SYNC.cs:SyncAllIncomingDocuments:488` | `60` | Optional | Integer `> 0` | `Web.config` -> `60` | `60` | Non-positive falls back to `60` | `DOC_RETRY_RECORDED` |
| `TenXLogRoot` | Root directory for `Hangfire`, `TaxillaSync`, and `Errors` logs | `Services/TenXLogger.cs:GetConfiguredLogRoot:90` | `C:\10XLogs` | Optional | Valid local/UNC folder path | `Web.config` -> `C:\10XLogs` | `C:\10XLogs` | Unwritable path triggers fallback to `<BaseDirectory>\Logs\10XLogs\` + Event Log | `LOG_FALLBACK` |
| `TenXLogMaxFileMB` | Max size per daily log file before rolling to `_001`, `_002` | `Services/TenXLogger.cs:GetMaxFileBytes:112` | `20` | Optional | Integer `> 0` | `Web.config` -> `20` | `20` | Non-positive falls back to `20` MB | Log file creation |
| `TenXLogRetentionDays` | Age in days after which `*.log` files are deleted (once per day) | `Services/TenXLogger.cs:GetRetentionDays:125` | `30` | Optional | Integer `> 0` | `Web.config` -> `30` | `30` | Non-positive falls back to `30` days | Daily retention sweep |

### 1.2 `connectionStrings` Keys

| Name | What it controls | Read in code (`file:method:line`) | Default | Required? | What happens if missing / wrong | Log step |
|---|---|---|---|---|---|---|
| `HanaConnection` | SAP HANA ODBC/ADO.NET connection string for `@TNX_INVF` and `@TNX_INV_HDR` duplicate checks | `Services/APINVOICE_SYNC.cs:ReadHanaTnxInvfRow:304`, `_hanaConn:367` | None | **Required** | `@TNX_INVF` read fails (`CONFIG_LOAD` falls back or errors); `IsDocumentDuplicate` failsafe returns `true` (skips all docs) | `HANA_CONFIG_QUERY` / `DOC_DUPLICATE_CHECK` |
| `DBEntities` | SQL Server connection string for Hangfire job storage | `Startup.cs:Configuration:27` | None | **Required** | Application startup crashes when Hangfire initializes SQL storage | Startup / Event Log |

---

## 2. Taxilla Configuration Precedence

```mermaid
flowchart TD
    Start["Start LoadConfig()"] --> Query["Query @TNX_INVF first row:<br/>U_UTA, U_CPL, U_USM, U_BPI, U_ACMQRC"]
    Query --> RowFound{"Row found &<br/>field non-empty?"}
    RowFound -- "Yes" --> Trim["Use trimmed @TNX_INVF value"]
    RowFound -- "No / HANA error" --> Fallback["Check Web.config appSettings<br/>(TaxillaTokenUrl, TaxillaClientId, TaxillaClientSecret, TaxillaPostUrl)"]
    Fallback --> HasFallback{"Fallback<br/>non-empty?"}
    HasFallback -- "Yes" --> UseFallback["Use trimmed appSettings value"]
    HasFallback -- "No (required field)" --> ThrowErr["Throw InvalidOperationException<br/>naming missing setting (no secret value)"]

    Trim --> BaseCheck{"appSettings<br/>TaxillaBaseUrl set?"}
    UseFallback --> BaseCheck
    BaseCheck -- "Yes" --> ExplicitBase["Use TaxillaBaseUrl (trimmed)"]
    BaseCheck -- "No" --> DeriveBase["Derive scheme+host from TokenUrl"]
    DeriveBase --> Validate["Validate TokenUrl, BaseUrl, ServiceLayerUrl<br/>and required SAP settings"]
    ExplicitBase --> Validate
```

**Legend:** `@TNX_INVF` values always win for `TokenUrl` (`U_UTA`), `ClientId` (`U_USM`), `ClientSecret` (`U_BPI`), and `PostUrl` (`U_CPL`). `U_ACMQRC` is read and unused. `BaseUrl` uses `TaxillaBaseUrl` if present, otherwise `scheme://host[:port]` derived from `TokenUrl`. Service Layer settings (`TaxillaServiceLayerUrl`, `TaxillaSapCompanyDb`, `TaxillaSapUser`, `TaxillaSapPassword`) are not in `@TNX_INVF` and come only from `Web.config`.

---

## 3. Securing Secrets

The following settings are **secrets** and must never be stored in plaintext in source control:
- `TaxillaClientSecret` (or `@TNX_INVF.U_BPI`)
- `TaxillaSapPassword`
- `HanaConnection` (`PWD=...`)
- `DBEntities` (`Password=...`)

### Option A: Encrypt `appSettings` and `connectionStrings` in `Web.config` (Recommended for IIS)
Run from an **elevated Developer Command Prompt** on the IIS server:
```cmd
%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -pef "appSettings" "C:\inetpub\wwwroot\YourAppFolder"
%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -pef "connectionStrings" "C:\inetpub\wwwroot\YourAppFolder"
```
To decrypt for inspection on the same machine:
```cmd
%windir%\Microsoft.NET\Framework64\v4.0.30319\aspnet_regiis.exe -pdf "appSettings" "C:\inetpub\wwwroot\YourAppFolder"
```

### Option B: Read from Machine/Process Environment Variables
If you customize `DefaultTaxillaConfigProvider` to check environment variables before `ConfigurationManager.AppSettings`:
```csharp
string secret = Environment.GetEnvironmentVariable("TAXILLA_SAP_PASSWORD")
    ?? ConfigurationManager.AppSettings["TaxillaSapPassword"];
```

---

## 4. Ready-to-Copy `Web.config` `appSettings` Block & Environment Matrix

```xml
<appSettings>
  <!-- Hangfire / OWIN startup -->
  <add key="owin:AppStartup" value="HangfireTemplate.Startup" />
  <add key="owin:AutomaticAppStartup" value="true" />

  <!-- Number of days back from today to query Taxilla -->
  <add key="TaxillaSyncLookbackDays" value="30" />

  <!-- Taxilla fallback settings (used only when @TNX_INVF row is missing or empty) -->
  <add key="TaxillaTokenUrl" value="" />
  <add key="TaxillaBaseUrl" value="" />
  <add key="TaxillaClientId" value="" />
  <!-- SECRET: Encrypt appSettings via aspnet_regiis -pef or move to environment variable -->
  <add key="TaxillaClientSecret" value="" />
  <add key="TaxillaPostUrl" value="" />

  <!-- SAP Business One Service Layer settings (not in @TNX_INVF) -->
  <add key="TaxillaServiceLayerUrl" value="https://sap-host:50000/b1s/v1/" />
  <add key="TaxillaSapCompanyDb" value="" />
  <add key="TaxillaSapUser" value="" />
  <!-- SECRET: Encrypt appSettings via aspnet_regiis -pef or move to environment variable -->
  <add key="TaxillaSapPassword" value="" />
  <add key="TaxillaUdoEndpoint" value="TNX_INV_UDO" />
  <add key="TaxillaUdoChildCollection" value="TNX_INV_DTLCollection" />

  <!-- Stored in @TNX_INV_HDR.U_TYPE (must be AR or AP; default AP for inbound) -->
  <add key="TaxillaDocTypeCode" value="AP" />

  <!-- Optional processing flag: set to true ONLY after U_PROCSTS, U_PROCDATE, U_PROCMSG exist on @TNX_INV_HDR -->
  <add key="TaxillaSetProcStatus" value="false" />

  <!-- Optional XML clamp override (0 = unlimited NCLOB) -->
  <add key="TaxillaMaxXmlLength" value="0" />

  <!-- Bounded retry / exponential backoff settings -->
  <add key="TaxillaMaxRetryAttempts" value="5" />
  <add key="TaxillaRetryBaseMinutes" value="5" />
  <add key="TaxillaRetryMaxBackoffMinutes" value="60" />

  <!-- Central 10X logging settings -->
  <add key="TenXLogRoot" value="C:\10XLogs" />
  <add key="TenXLogMaxFileMB" value="20" />
  <add key="TenXLogRetentionDays" value="30" />
</appSettings>
```

### Test vs. Production Differences

| Setting | Test / UAT | Production |
|---|---|---|
| `TaxillaTokenUrl` / `@TNX_INVF.U_UTA` | UAT Taxilla token URL | Production Taxilla token URL |
| `TaxillaBaseUrl` | UAT host (or blank to derive) | Production host (or blank to derive) |
| `TaxillaClientId` / `TaxillaClientSecret` | UAT tenant credentials | Production tenant credentials |
| `TaxillaServiceLayerUrl` | Test Service Layer URL | Production Service Layer URL |
| `TaxillaSapCompanyDb` | Test company schema | Live production schema |
| `TaxillaSapUser` / `TaxillaSapPassword` | Test B1 service user | Dedicated production B1 service user |
| `HanaConnection` / `DBEntities` | Test HANA & SQL instances | Production HANA & SQL instances |

---

## 5. Go-Live Order Checklist (`TaxillaSetProcStatus`)

1. Confirm `@TNX_INV_HDR` in the target SAP company DB already has UDFs `U_PROCSTS`, `U_PROCDATE`, and `U_PROCMSG` created and registered in `CUFD`.
2. Keep `TaxillaSetProcStatus` as `false` (or empty) until Step 1 is verified—otherwise **every** Service Layer `POST` to `TNX_INV_UDO` will fail with an unknown-property error (which can surface as HTTP 400 / `-1116`).
3. Once the UDFs exist in SAP, set `TaxillaSetProcStatus` to `true` so new inserts set `"U_PROCSTS": "N"` (without sending `U_PROCDATE` or `U_PROCMSG` on insert).
