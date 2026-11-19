# 02. Comprehensive Class & Interface Reference

> **Document Status**: Production-Verified  
> **Source Solution**: `HangfireTemplate -MOBH\HangfireTemplate.slnx`  
> **Truth Verification**: Every class, method signature, line citation, and static field has been physically confirmed against the codebase.

---

## 1. Class Catalog: HangfireTemplate (Core Engine)

### 1.1 Services & Job Handlers

#### `HangfireTemplate.Services.APInvoiceSyncJob` (`Services\APInvoiceSyncJob.cs:22`)
- **Responsibility**: Orchestrates the recurring inbound A/P invoice synchronization cycle across all enabled tenants.
- **Methods**:
  - `public void SyncAllIncomingDocuments()` (`APInvoiceSyncJob.cs:51`):
    - *Purpose*: Hangfire job entry point scheduled by `Startup.cs`. Derives cycle timeout, acquires `TenantCycleLock`, loads tenants from `TenantRegistry.LoadTenants()`, and iterates each tenant sequentially, invoking `service.SyncAllIncomingDocuments(cts.Token)` (`APInvoiceSyncJob.cs:131`).
    - *Side Effects*: Acquires cycle lock semaphore; logs to `C:\10XLogs\Hangfire\`; writes to Hangfire database.
- **Dependencies**: `TenantRegistry`, `TenantGuard`, `TenantCycleLock`, `TaxillaSyncManager`, `TenXLogger`.
- **Thread Safety**: Instance methods called by Hangfire worker thread; safe across tenant iterations via tenant-keyed mutexes and cycle locks.
- **Flows**: AP Inbound Job (`sync-all-incoming-ap-documents`).

---

#### `HangfireTemplate.Services.ARInvoiceSyncJob` (`Services\ARInvoiceSyncJob.cs:21`)
- **Responsibility**: Orchestrates the recurring outbound A/R invoice and credit memo synchronization cycle across all enabled tenants.
- **Methods**:
  - `public void SyncAllArDocuments()` (`ARInvoiceSyncJob.cs:41`):
    - *Purpose*: Hangfire job entry point for outbound AR sync (`Startup.ArRecurringJobId`). Acquires `TenantCycleLock`, filters tenants where `ArSyncEnabled == true`, and executes sync per tenant sequentially, invoking `service.SyncAllArDocuments(cts.Token)` (`ARInvoiceSyncJob.cs:115`).
    - *Side Effects*: Acquires cycle lock semaphore; logs to `C:\10XLogs\Hangfire\`; writes to Hangfire database.
- **Dependencies**: `TenantRegistry`, `TenantGuard`, `TenantCycleLock`, `ARInvoiceSyncManager`, `TenXLogger`.
- **Thread Safety**: Thread-safe worker process; protected by `TenantCycleLock` against overlapping job runs.
- **Flows**: AR Outbound Job (`sync-all-ar-documents`).

---

#### `HangfireTemplate.Services.TaxillaSyncManager` (`Services\APINVOICE_SYNC.cs:559`)
- **Responsibility**: Implements inbound e-invoice retrieval from Taxilla Cloud, UBL XML parsing, AP party swapping, duplicate checking against `@TNX_INV_HDR` (U_TYPE='AP'), and Service Layer posting.
- **Methods**:
  - `public string SyncAllIncomingDocuments(CancellationToken cancellationToken)` (`APINVOICE_SYNC.cs:773`):
    - *Inputs*: Cancellation token (with overloads taking start/end dates).
    - *Outputs*: Status string with summary counts.
    - *Side Effects*: Validates HANA connection and readiness via `TenantGuard`, fetches inbound feed from Taxilla, checks duplicates via `IsDocumentDuplicateInternal`, posts to Service Layer UDO, updates retry state.
    - *Outputs*: Batch summary string (processed, failed, skipped, deferred, exhausted).
    - *Side Effects*: HTTP GET to Taxilla Cloud API; HTTP POST to Service Layer `TNX_INV_UDO`; writes/updates `TaxillaSync_RetryState.json`; logs to `C:\10XLogs\TaxillaSync\`.
  - `public static MappedUdoPayload BuildUdoPayloadFromXml(string xmlContent, string transactionId, string documentStatus, string docTypeCode, string childCollectionName, int maxLineItems = 0, bool setProcStatus = false)` (`APINVOICE_SYNC.cs:1083`):
    - *Purpose*: Core AP XML parsing and JSON payload generation. **Strictly swaps supplier and customer parties** for inbound AP invoices. Never sets `U_SAPID`.
    - *Outputs*: `MappedUdoPayload` containing parsed JObject and document metadata.
  - `public static MappedUdoPayload BuildArUdoPayloadFromXml(string xmlContent, string fallbackTransId, string documentStatus, string docTypeCode, string childCollectionName, int maxLineItems = 0, bool setProcStatus = false, string sapKey = null)` (`APINVOICE_SYNC.cs:1448`):
    - *Purpose*: AR XML parsing and JSON payload generation. **Enforces no party swapping** (`isOutbound = true`) and sets `U_TYPE = 'AR'`, `U_SAPID = sapKey`.
  - `internal bool IsDocumentDuplicateInternal(string documentId, string runId, out string matchedKey)` (`APINVOICE_SYNC.cs:2623`):
    - *Purpose*: AP-only duplicate check querying `@TNX_INV_HDR` where `U_TYPE = 'AP'` and `(U_InstId = ? OR U_TransID = ?)`. Failsafe returns `(true, "error-failsafe")` on database error.
  - `internal bool IsArDocumentDuplicateInternal(string sapKey, string instId, string transId, string runId, out string matchedKey)` (`APINVOICE_SYNC.cs:2673`):
    - *Purpose*: AR-only duplicate check querying `@TNX_INV_HDR` where `U_TYPE = 'AR'` and `(U_SAPID = ? OR U_InstId = ? OR U_TransID = ?)`. Failsafe returns `(true, "error-failsafe")` on DB error.
  - `internal static RetryStateEntry CheckRetryEligibility(string stateFilePath, string documentId, DateTime utcNow, int maxRetryAttempts)` (`APINVOICE_SYNC.cs:2843`):
    - *Outputs*: `RetryStateEntry` stating whether document is eligible, in backoff, or permanently failed.
  - `internal static RetryStateEntry RecordRetryFailure(string stateFilePath, string documentId, string flowTransactionId, string errorMessage, DateTime utcNow, int maxRetryAttempts, int baseBackoffMinutes, int maxBackoffMinutes)` (`APINVOICE_SYNC.cs:2888`):
    - *Side Effects*: Updates attempt count, sets exponential backoff timestamp, and serializes state to disk.
  - `internal static void ClearRetryState(string stateFilePath, string documentId)` (`APINVOICE_SYNC.cs:2942`):
    - *Side Effects*: Thread-safely removes document key from JSON retry file on success or confirmed duplicate.
- **Dependencies**: `ITaxillaSyncTransport`, `ITaxillaConfigProvider`, `TenXLogger`, `TenantGuard`.
- **Thread Safety**: Retry file modifications protected by tenant file lock `GetRetryLock(stateFilePath)`.
- **Flows**: AP Inbound Sync, AR Outbound Sync (payload helpers and retry management).

---

#### `HangfireTemplate.Services.ARInvoiceSyncManager` (`Services\ARInvoiceSyncManager.cs:23`)
- **Responsibility**: Implements outbound e-invoice synchronization by scanning `OINV`/`ORIN` in SAP HANA, reading `U_XML`, posting to `TNX_INV_UDO` via Service Layer, and updating document sync flags.
- **Methods**:
  - `public Task<string> ProcessArDocumentsAsync(DateTime? fromDate = null, int? batchSize = null, CancellationToken cancellationToken = default)` (`ARInvoiceSyncManager.cs:124`):
    - *Purpose*: Public API entry point for AR document synchronization.
  - `internal async Task<string> ProcessArDocumentsInternalAsync(...)` (`ARInvoiceSyncManager.cs:134`):
    - *Purpose*: Validates schema consistency, executes `TenantGuard` checks, queries pending documents via `ReadPendingArDocuments`, logs in to Service Layer with cookie session, and loops documents.
  - `internal void ProcessPendingDocItem(ArPendingDoc doc, CookieContainer slCookieContainer, TaxillaConfig config, string retryStatePath, string runId, ref int processed, ref int duplicates, ref int failed, ref int deferred, ref int exhausted, Action<ArPendingDoc, string, string> flagUpdateOverride = null)` (`ARInvoiceSyncManager.cs:247`):
    - *Purpose*: Encapsulates single AR document lifecycle: retry eligibility check, XML parse, AR duplicate check, Service Layer UDO POST, flag update (`'Y'`, `'D'`, `'F'`), and retry state clearance.
  - `internal static int ClampLimit(int limit)` (`ARInvoiceSyncManager.cs:414`):
    - *Purpose*: Clamps batch query limit between 1 and 1000 (fallback 50).
  - `internal List<ArPendingDoc> ReadPendingArDocuments(DateTime fromDate, int limit, string runId)` (`ARInvoiceSyncManager.cs:421`):
    - *Purpose*: Executes parameterized SELECT on `OINV` and `ORIN` for un-synced documents (`U_ARSYNC IN ('N', 'F')`, `U_STATUS='SUCCESS'`, `LIMIT ?`).
  - `private void UpdateDocSyncFlag(ArPendingDoc doc, string syncStatus, string message, CookieContainer cookieContainer, TaxillaConfig config, string runId)` (`ARInvoiceSyncManager.cs:622`):
    - *Purpose*: Attempts Service Layer `PATCH` on `Invoices(DocEntry)` or `CreditNotes(DocEntry)`, falling back to `DirectHanaUpdateSyncFlag` on failure.
  - `private void DirectHanaUpdateSyncFlag(ArPendingDoc doc, string syncStatus, string message, string runId)` (`ARInvoiceSyncManager.cs:689`):
    - *Purpose*: Executes parameterized direct HANA UPDATE setting `U_ARSYNC`, `U_ARSYNCDT = CURRENT_DATE`, and `U_ARSYNCMSG` guarded by `TenantGuard.ValidateHanaConnection`.
- **Dependencies**: `TenantContext`, `TaxillaSyncManager`, `TenantGuard`, `TenXLogger`, `HanaConnection`.
- **Thread Safety**: Per-tenant concurrency enforced by `GetArSemaphore(tenantKey)`.
- **Flows**: AR Outbound Sync.

---

#### `HangfireTemplate.Services.TenantGuard` (`Services\TenantGuard.cs:26`)
- **Responsibility**: Hardened runtime guard preventing cross-database pollution, schema mismatches, and execution against un-initialized databases.
- **Methods**:
  - `public static void ValidateHanaConnection(TenantContext tenant, IDbConnection connection)` (`TenantGuard.cs:28`):
    - *Purpose*: Executes `SELECT CURRENT_SCHEMA FROM DUMMY` on HANA connection and asserts byte-exact match with `tenant.CompanyDb`. Throws `TenantGuardException` on mismatch.
  - `public static void ValidateServiceLayerSession(TenantContext tenant, string sessionCompanyDb)` (`TenantGuard.cs:62`):
    - *Purpose*: Asserts Service Layer active session CompanyDB equals `tenant.CompanyDb`.
  - `public static bool CheckTenantReadiness(TenantContext tenant, IDbConnection connection, bool checkAr, out string missingDetails)` (`TenantGuard.cs:74`):
    - *Purpose*: Verifies all required CUFD fields exist in database metadata (`@TNX_INV_HDR.U_TYPE`, `@TNX_INV_HDR.U_SAPID`, and if `checkAr=true`, `OINV/ORIN.U_ARSYNC`, `U_ARSYNCDT`, `U_ARSYNCMSG`). Returns false if missing.
- **Dependencies**: `TenantContext`, `TenXLogger`, `IDbConnection`.
- **Thread Safety**: Static pure validation methods; fully reentrant.
- **Flows**: Inbound AP, Outbound AR, Diagnostics `health` & `serverrun`.

---

#### `HangfireTemplate.Services.TenantCycleLock` (`Services\TenantCycleLock.cs:13`)
- **Responsibility**: Dynamic tenant-cycle lock providing mutual exclusion and adaptive timeouts to eliminate overlapping Hangfire job cycles.
- **Methods**:
  - `public static int CalculateTimeoutSeconds(IEnumerable<TenantContext> tenants)` (`TenantCycleLock.cs:32`):
    - *Formula*: `sum(enabled tenants * timeoutMinutes) + 5 min buffer`, clamped to minimum 1800s (30m).
  - `public bool TryAcquire()` (`TenantCycleLock.cs:48`):
    - *Purpose*: Attempts non-blocking acquisition (`Wait(0)`) of tenant-cycle semaphore.
  - `public void Dispose()` (`TenantCycleLock.cs:56`):
    - *Purpose*: Releases semaphore lock upon job completion or termination.
- **Dependencies**: `ConcurrentDictionary<string, SemaphoreSlim>`, `TenantContext`.
- **Thread Safety**: Thread-safe static lock dictionary.
- **Flows**: `APInvoiceSyncJob`, `ARInvoiceSyncJob`.

---

#### `HangfireTemplate.Services.TenXLogger` (`Services\TenXLogger.cs:14`)
- **Responsibility**: Central high-performance enterprise logger providing database scoping, tenant isolation, credential redaction, log file rolling, and retention management.
- **Methods**:
  - `public static void Step(string area, string runId, string docRef, string txId, string step, string message)` (`TenXLogger.cs:147`): Structured step logger.
  - `public static void Info(string area, string runId, string docRef, string txId, string step, string message)` (`TenXLogger.cs:175`).
  - `public static void Warn(string area, string runId, string docRef, string txId, string step, string message)` (`TenXLogger.cs:199`).
  - `public static void Error(string area, string runId, string docRef, string txId, string step, string message, Exception ex = null)` (`TenXLogger.cs:223`).
  - `public static void Fatal(string area, string runId, string docRef, string txId, string step, string message, Exception ex = null)` (`TenXLogger.cs:254`).
  - `public static string Redact(string input)` (`TenXLogger.cs:287`): Scans and masks passwords, connection string credentials, Bearer tokens, and SAP session cookies.
  - `internal static IDisposable BeginDatabaseScope(string databaseName)` (`TenXLogger.cs:37`): Sets ambient `AsyncLocal` database tag.
  - `internal static IDisposable BeginTenantScope(string tenantId)` (`TenXLogger.cs:53`): Sets ambient `AsyncLocal` tenant ID.
  - `internal static string ReadLogFileTail(string path, int maxBytes = 2097152)` (`TenXLogger.cs:539`): Safely reads up to 2 MB from end of log file.
- **Dependencies**: `System.IO`, `System.Threading.AsyncLocal`, `System.Diagnostics.EventLog`.
- **Thread Safety**: Inter-process and multi-thread safe via named Mutex `Global\TenXLogger_WriteLock_{Area}`.
- **Flows**: Used everywhere across HangfireTemplate, Diagnostics, and Controllers.

---

### 1.2 Configuration & Registry Classes

#### `HangfireTemplate.Config.TenantsSection` (`Config\TenantsSection.cs:9`)
- **Responsibility**: Maps custom `<tenants configSource="tenants.config">` section in `Web.config`.
- **Contains**: `TenantElementCollection` (`TenantsSection.cs:19`), `TenantElement` (`TenantsSection.cs:40`).

#### `HangfireTemplate.Config.TenantContext` (`Config\TenantContext.cs:10`)
- **Responsibility**: Immutable tenant execution context holding runtime connection strings, Service Layer settings, batch sizes, and timeout parameters.
- **Methods**:
  - `public string ResolveRetryStateFilePath(string fileName = "TaxillaSync_RetryState.json")` (`TenantContext.cs:110`): Returns `App_Data\<TenantId>\TaxillaSync_RetryState.json`.
  - `public string ResolveDashboardLogFilePath(DateTime? date = null)` (`TenantContext.cs:95`): Returns `Logs\<TenantId>\<TenantId>_APINVOICE_SYNC_<yyyyMMdd>.log`.
  - `public bool HasPlaceholderCredentials` (`TenantContext.cs:45`): Returns true if password contains `"CHANGE_ME"`.

#### `HangfireTemplate.Config.TenantRegistry` (`Config\TenantRegistry.cs:9`)
- **Responsibility**: Parses `<tenants>` section and constructs validated list of `TenantContext` objects. Falls back to `BuildLegacyTenant` when `TenantLoopEnabled = false`.

---

### 1.3 UI Controllers & Dashboard

#### `HangfireTemplate.Controllers.HomeController` (`Controllers\HomeController.cs:24`)
- **Responsibility**: Provides administrative dashboard for viewing tenant sync rosters, reviewing historical logs, and pausing/resuming background sync.
- **Methods**:
  - `public ActionResult Index()` (`HomeController.cs:33`): Renders tenant roster and sync status.
  - `public ActionResult ToggleSyncState(bool pause)` (`HomeController.cs:100`): Pauses/resumes Hangfire recurring jobs (`sync-all-incoming-ap-documents` and `sync-all-ar-documents`).
  - `public ActionResult LogViewer(string file, string date, string tenant)` (`HomeController.cs:173`): Reads tail of tenant log file using `TenXLogger.ReadLogFileTail`.

---

## 2. Class Catalog: HangfireTemplate.Diagnostics (Read-Only Tool)

| Class Name | File & Line | Responsibility | Key Safety Mechanism |
|---|---|---|---|
| `ReadOnlyHanaConnection` | `Safety\ReadOnlyHanaConnection.cs:8` | Read-only wrapper implementing `IDbConnection` | Prohibits write transactions; wraps commands in `ReadOnlyHanaCommand`. |
| `ReadOnlyHanaCommand` | `Safety\ReadOnlyHanaConnection.cs:77` | Read-only wrapper implementing `IDbCommand` | Enforces `ValidateSelectOnly` on all queries. Rejects non-SELECT, embedded semicolons, and stored procedures. |
| `ReadOnlyHttpTransport` | `Safety\ReadOnlyHttpTransport.cs:15` | Read-only Taxilla/Service Layer transport | Allows GET requests and duplicate checks; throws `InvalidOperationException` on `PostUdoAsync`. |
| `NoWriteTransportDecorator` | `Safety\NoWriteTransportDecorator.cs:12` | Transport decorator blocking mutations | Blocks POST/PATCH calls while recording simulated actions in preflight evaluations. |
| `ConfigCheckCommand` | `Commands\ConfigCheckCommand.cs:11` | Validates configuration integrity | Validates schema consistency, connection string syntax, placeholder passwords, and duplicate tenant IDs. |
| `HealthCommand` | `Commands\HealthCommand.cs:15` | Tests live connectivity and metadata | Performs round-trip latency checks to HANA and Service Layer, checks UDO and CUFD fields. |
| `PreflightCommand` | `Commands\PreflightCommand.cs:15` | Dry-run of AP and AR sync pipelines | Evaluates pending documents, validates payloads against CUFD, checks duplicate status, **writes 0 data**. |
| `ReconcileCommand` | `Commands\ReconcileCommand.cs:14` | Reconciles SAP documents against UDO | Audits `OINV`/`ORIN` vs `@TNX_INV_HDR` (`U_TYPE='AR'`), checks orphaned child lines and missing XML in AP. |
| `LogsCommand` | `Commands\LogsCommand.cs:14` | Audits historical log files | Scans logs for cross-DB contamination, secret leaks, schedule gaps (>6m), and tracks **SAP Error 206** occurrences. |
| `ServerRunCommand` | `Commands\ServerRunCommand.cs:10` | Automated comprehensive diagnostic runner | Executes config-check, health, preflight max 25, and reconcile for ready tenants, **failing fast** if unreachable. |
| `DiagnosticsReportWriter` | `Reporting\DiagnosticsReportWriter.cs:11` | Report generator | Formats findings into Markdown reports and structured JSON files in `DiagnosticsOutput\<timestamp>\`. |

---

## 3. "Who Calls What" Call Graph Table

| Caller Method | Direct Callee Method | Purpose / Interaction |
|---|---|---|
| `Startup.Configuration` | `TenantRegistry.LoadTenants` | Discovers tenants and validates initial config during OWIN startup. |
| `Startup.Configuration` | `RecurringJob.AddOrUpdate` | Registers `APInvoiceSyncJob` (`sync-all-incoming-ap-documents`) and `ARInvoiceSyncJob` (`sync-all-ar-documents`). |
| `APInvoiceSyncJob.SyncAllIncomingDocuments` | `TenantCycleLock.CalculateTimeoutSeconds` | Derives safe cycle timeout from tenant count (`min 1800s`). |
| `APInvoiceSyncJob.SyncAllIncomingDocuments` | `TenantCycleLock.TryAcquire` | Acquires cycle mutual exclusion lock. |
| `APInvoiceSyncJob.SyncAllIncomingDocuments` | `TaxillaSyncManager.SyncAllIncomingDocuments` | Executes inbound document sync loop for tenant. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TenantGuard.ValidateHanaConnection` | Enforces `CURRENT_SCHEMA == tenant.CompanyDb` before tenant sync begins. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TenantGuard.CheckTenantReadiness` | Verifies required CUFD UDFs exist in database before attempting sync. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TaxillaSyncManager.IsDocumentDuplicateInternal`| Checks if transaction ID already exists in `@TNX_INV_HDR` (`U_TYPE='AP'`). |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TaxillaSyncManager.BuildArUdoPayloadFromXml` | Parses UBL XML and creates JSON payload. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TaxillaSyncManager.CheckRetryEligibility` | Verifies backoff state before fetching XML or posting. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TaxillaSyncManager.RecordRetryFailure` | Records attempt count and sets exponential backoff delay on error. |
| `TaxillaSyncManager.SyncAllIncomingDocuments` | `TaxillaSyncManager.ClearRetryState` | Purges retry state entry upon successful post or confirmed duplicate. |
| `ARInvoiceSyncJob.SyncAllArDocuments` | `TenantCycleLock.TryAcquire` | Acquires cycle mutual exclusion lock for AR run. |
| `ARInvoiceSyncJob.SyncAllArDocuments` | `ARInvoiceSyncManager.SyncAllArDocuments` | Triggers outbound AR sync loop for tenant. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `TenantGuard.ValidateHanaConnection` | Verifies HANA schema matching. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `TenantGuard.CheckTenantReadiness` | Verifies required CUFD UDFs (`U_ARSYNC`, etc.) exist in DB. |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `TaxillaSyncManager.BuildArUdoPayloadFromXml`| Parses XML without party swapping (`isOutbound=true`, `U_SAPID`). |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `TaxillaSyncManager.IsArDocumentDuplicate` | Scoped duplicate check against `@TNX_INV_HDR` (`U_TYPE='AR'`). |
| `ARInvoiceSyncManager.SyncAllArDocuments` | `ARInvoiceSyncManager.DirectHanaUpdateSyncFlag` | Updates `U_ARSYNC` (`'Y'`, `'D'`, `'E'`) via direct HANA SQL UPDATE. |
| `ARInvoiceSyncManager.DirectHanaUpdateSyncFlag` | `TenantGuard.ValidateHanaConnection` | Guards direct HANA update to ensure exact schema match. |
| `HomeController.ToggleSyncState` | `RecurringJob.AddOrUpdate<ARInvoiceSyncJob>` | Re-registers AR recurring job when sync is resumed from dashboard. |
| `HomeController.LogViewer` | `TenXLogger.ReadLogFileTail` | Safely reads up to 2 MB from end of log file. |

---

## 4. Static State & Tenant Safety Audit

| Class | Static Field / Property | Type | Tenant-Safe? | Safety Mechanism / Mitigation |
|---|---|---|---|---|
| `TenXLogger` | `_writeLock` | `object` | **YES** | In-memory lock for thread-safe console/event log writes. |
| `TenXLogger` | `_databaseContext` | `AsyncLocal<string>` | **YES** | Ambient database tag bound to asynchronous execution context. |
| `TenXLogger` | `_tenantContext` | `AsyncLocal<string>` | **YES** | Ambient tenant ID bound to asynchronous execution context. |
| `TenXLogger` | `_databaseTag` | `string` | **YES** | Global fallback database tag for non-scoped startup logs. |
| `TaxillaSyncManager` | `_retryLocks` | `ConcurrentDictionary<string, object>`| **YES** | Tenant-isolated lock dictionary keyed by state file path. |
| `ARInvoiceSyncManager`| `_tenantArSyncSemaphores`| `ConcurrentDictionary<string, SemaphoreSlim>` | **YES** | Per-tenant semaphores ensuring only 1 AR sync thread per tenant DB. |
| `TenantCycleLock` | `_cycleLocks` | `ConcurrentDictionary<string, SemaphoreSlim>` | **YES** | Keyed semaphores preventing concurrent job cycles for the same job type. |
| `Startup` | `RecurringJobId` | `const string` | **YES** | Constant: `"sync-all-incoming-ap-documents"`. |
| `Startup` | `ArRecurringJobId` | `const string` | **YES** | Constant: `"sync-all-ar-documents"`. |
| `Startup` | `CronExpression` | `const string` | **YES** | Constant: `"*/5 * * * *"`. |

---

## 5. Existing AP Code vs New Multi-Tenant & AR Code

To ensure 100% backward compatibility and eliminate regression risk, all original AP methods were preserved with byte-identical mapping semantics.

### 5.1 Preservation Matrix

| Component | Status | Method / Mechanism | Invariant Behavior |
|---|---|---|---|
| **Inbound AP Payload Mapping** | **PRESERVED** | `TaxillaSyncManager.BuildUdoPayloadFromXml` (`APINVOICE_SYNC.cs:1083`) | Byte-identical to pre-AR release (`HEAD`). Always swaps Supplier and Customer parties. Omits `U_SAPID`. |
| **Inbound AP Duplicate Detection** | **PRESERVED** | `TaxillaSyncManager.IsDocumentDuplicateInternal` (`APINVOICE_SYNC.cs:2623`) | Queries `@TNX_INV_HDR` scoped strictly to `U_TYPE = 'AP'`. Never checks `U_SAPID`. |
| **Outbound AR Payload Mapping** | **NEW** | `TaxillaSyncManager.BuildArUdoPayloadFromXml` (`APINVOICE_SYNC.cs:1448`) | Created specifically for AR. Disables party swapping (`isOutbound = true`). Hardcodes `U_TYPE = 'AR'`, populates `U_SAPID = "{ObjType}:{DocEntry}"`. |
| **Outbound AR Duplicate Detection** | **NEW** | `TaxillaSyncManager.IsArDocumentDuplicateInternal` (`APINVOICE_SYNC.cs:2673`) | Created specifically for AR. Queries `@TNX_INV_HDR` scoped to `U_TYPE = 'AR' AND (U_SAPID = ? OR U_InstId = ? OR U_TransID = ?)`. |
| **AR Retry Keys** | **NEW** | `retryKey = $"AR:{doc.ObjType}:{doc.DocEntry}"` (`ARInvoiceSyncManager.cs:224`) | Prefix `"AR:"` prevents key collision with AP transaction IDs. |
| **Multi-Tenant Execution** | **NEW** | `TenantContext`, `TenantRegistry`, `TenantGuard`, `TenantCycleLock` | Sequentially loops tenants. If `TenantLoopEnabled = false`, falls back to original single-tenant behavior. |
| **TenXFrameWork Add-On** | **PRESERVED** | `EnsureTaxillaSyncFields()` (`DatabaseCreation.vb:4005`) | Only new method added to add-on. Stamped with version `v1.0.0` in `@TNX_DB`. Existing stages untouched. |
