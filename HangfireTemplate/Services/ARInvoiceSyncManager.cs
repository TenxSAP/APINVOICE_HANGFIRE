using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Hosting;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sap.Data.Hana;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    public class ARInvoiceSyncManager
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _tenantArSyncSemaphores = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private readonly ITaxillaConfigProvider _configProvider;
        private readonly ITaxillaSyncTransport _transport;
        private readonly TenantContext _tenant;
        private readonly string _instanceHanaConn;

        public ARInvoiceSyncManager()
            : this(new DefaultTaxillaConfigProvider(), null, null)
        {
        }

        public ARInvoiceSyncManager(TenantContext tenant)
            : this(tenant != null ? new TenantTaxillaConfigProvider(tenant) : (ITaxillaConfigProvider)new DefaultTaxillaConfigProvider(), null, tenant)
        {
        }

        internal ARInvoiceSyncManager(ITaxillaConfigProvider configProvider, ITaxillaSyncTransport transport = null, TenantContext tenant = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _tenant = tenant;
            _instanceHanaConn = tenant != null && !string.IsNullOrWhiteSpace(tenant.HanaConnection)
                ? tenant.HanaConnection
                : (TenantRegistry.IsTenantLoopEnabled ? null : ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString);
            _transport = transport ?? new ArSyncDefaultTransport(new TaxillaSyncManager(configProvider, null, tenant));
        }

        private SemaphoreSlim GetArSemaphore(string tenantKey)
        {
            string key = string.IsNullOrWhiteSpace(tenantKey) ? "__DEFAULT__" : tenantKey.Trim();
            return _tenantArSyncSemaphores.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        }

        private string GetEffectiveHanaConnectionString()
        {
            if (!string.IsNullOrWhiteSpace(_instanceHanaConn)) return _instanceHanaConn;
            if (TenantRegistry.IsTenantLoopEnabled)
            {
                var cur = TenantContext.Current;
                if (cur != null && !string.IsNullOrWhiteSpace(cur.HanaConnection))
                {
                    return cur.HanaConnection;
                }
                return null;
            }
            return ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString;
        }

        private sealed class ArSyncDefaultTransport : ITaxillaSyncTransport
        {
            private readonly TaxillaSyncManager _inner;

            public ArSyncDefaultTransport(TaxillaSyncManager inner)
            {
                _inner = inner;
            }

            public string GetAuthToken(TaxillaConfig config, string runId) => null;
            public string CallGetApi(string url, string token, string runId, string docRef, string txId) => null;

            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
            {
                return _inner.IsDocumentDuplicateInternal(documentId, runId, out matchedKey);
            }

            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
            {
                return _inner.BatchCheckDuplicatesInternal(documentIds, runId);
            }

            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
            {
                return _inner.IsArDocumentDuplicateInternal(sapKey, instId, transId, runId, out matchedKey);
            }

            public Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId)
            {
                return _inner.PostMappedUdoLiveAsync(mapped, mapped.Payload, instId, transactionId, attemptNumber, config, runId);
            }
        }

        internal sealed class ArPendingDoc
        {
            public int DocEntry { get; set; }
            public int DocNum { get; set; }
            public DateTime DocDate { get; set; }
            public string ObjType { get; set; }
            public string TableName { get; set; }
            public string XmlContent { get; set; }
            public string Status1 { get; set; }
        }

        public string SyncAllArDocuments()
        {
            return SyncAllArDocuments(CancellationToken.None);
        }

        public string SyncAllArDocuments(CancellationToken cancellationToken)
        {
            var config = _configProvider.LoadConfig();
            int lookbackDays = config.ArSyncLookbackDays > 0 ? config.ArSyncLookbackDays : 30;
            DateTime fromDate = DateTime.Today.AddDays(-lookbackDays);
            return SyncAllArDocuments(fromDate, cancellationToken);
        }

        public string SyncAllArDocuments(DateTime fromDate)
        {
            return SyncAllArDocuments(fromDate, CancellationToken.None);
        }

        public string SyncAllArDocuments(DateTime fromDate, CancellationToken cancellationToken)
        {
            string runId = Guid.NewGuid().ToString("N").Substring(0, 8);
            var runSw = System.Diagnostics.Stopwatch.StartNew();

            string tenantKey = _tenant?.Id ?? "-";
            var arSem = GetArSemaphore(tenantKey);
            if (!arSem.Wait(0))
            {
                TenXLogger.Warn("ARSync", runId, "-", "-", "AR_SYNC_SKIP", $"Previous AR sync run is still executing for tenant '{tenantKey}'. Skipping this trigger.");
                return "SKIPPED_ALREADY_RUNNING";
            }

            try
            {
                TaxillaConfig config;
                try
                {
                    config = _configProvider.LoadConfig();
                }
                catch (Exception ex)
                {
                    TenXLogger.Error("ARSync", runId, "-", "-", "CONFIG_LOAD", "Cannot start AR sync because configuration failed to load.", ex);
                    return "FAILED_CONFIG";
                }

                if (!config.ArSyncEnabled)
                {
                    TenXLogger.Info("ARSync", runId, "-", "-", "AR_SYNC_DISABLED", "TaxillaArSyncEnabled is false or missing; skipping AR sync execution.");
                    return "DISABLED";
                }

                using (IDisposable dbScope = TenXLogger.BeginDatabaseScope(TaxillaSyncManager.ResolveDatabaseName(config)))
                {
                    TenXLogger.Step("ARSync", runId, "-", "-", "AR_SYNC_START",
                        $"AR sync initiated | fromDate={fromDate:yyyy-MM-dd} | batchSize={config.ArSyncBatchSize} | lookbackDays={config.ArSyncLookbackDays} | ServiceLayer={config.ServiceLayerUrl} | CompanyDb={config.CompanyDb}");

                    // Check schema consistency between HANA connection and Service Layer CompanyDb
                    string schemaErr;
                    if (!ValidateSchemaConsistency(config, runId, out schemaErr))
                    {
                        runSw.Stop();
                        TenXLogger.Error("ARSync", runId, "-", "-", "AR_SYNC_ABORTED", $"AR sync run aborted due to schema mismatch: {schemaErr}");
                        return $"ABORTED_SCHEMA_MISMATCH: {schemaErr}";
                    }

                    // Check TenantGuard readiness if tenant context is available
                    if (_tenant != null)
                    {
                        string hConn = GetEffectiveHanaConnectionString();
                        if (!string.IsNullOrWhiteSpace(hConn))
                        {
                            using (var testConn = HanaConnectionFactory.CreateConnection(hConn))
                            {
                                TenantGuard.ValidateHanaConnection(_tenant, testConn);
                                string notReadyMsg;
                                if (!TenantGuard.CheckTenantReadiness(_tenant, testConn, true, out notReadyMsg))
                                {
                                    runSw.Stop();
                                    string skipMsg = $"Tenant '{_tenant.Id}' not ready for AR sync: {notReadyMsg}";
                                    TenXLogger.Warn("ARSync", runId, "-", "-", "TENANT_NOT_READY", skipMsg);
                                    return $"NOT_READY: {skipMsg}";
                                }
                            }
                        }
                    }

                    int batchSize = config.ArSyncBatchSize > 0 ? config.ArSyncBatchSize : 50;

                    // Query pending OINV and ORIN documents
                    List<ArPendingDoc> pendingDocs = ReadPendingArDocuments(fromDate, batchSize, runId);
                    TenXLogger.Step("ARSync", runId, "-", "-", "DOCS_FETCHED", $"Found {pendingDocs.Count} pending AR documents to process.");

                    if (pendingDocs.Count == 0)
                    {
                        runSw.Stop();
                        TenXLogger.Step("ARSync", runId, "-", "-", "AR_SYNC_END", $"Completed with 0 pending documents in {runSw.ElapsedMilliseconds} ms.");
                        return "0_DOCS";
                    }

                    string retryStatePath = ResolveRetryStateFilePath();

                    int processed = 0;
                    int duplicates = 0;
                    int failed = 0;
                    int deferred = 0;
                    int exhausted = 0;

                    CookieContainer slCookieContainer = null;
                    string serviceLayerUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);

                    try
                    {
                        // Open shared Service Layer session for this batch
                        slCookieContainer = LoginServiceLayer(config, runId);

                        // Preflight UDO endpoint check once per AR run
                        TaxillaSyncManager.ValidateUdoEndpointPreflight(config.ServiceLayerUrl, config.UdoEndpoint, slCookieContainer, _tenant?.Id, config.CompanyDb, runId);

                        foreach (var doc in pendingDocs)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                TenXLogger.Warn("ARSync", runId, "-", "-", "TENANT_CANCELED",
                                    $"Cancellation requested for tenant '{tenantKey}'. Stopping AR sync after completing previous document.");
                                break;
                            }

                            ProcessPendingDocItem(doc, slCookieContainer, config, retryStatePath, runId, ref processed, ref duplicates, ref failed, ref deferred, ref exhausted);
                        }
                    }
                    catch (ServiceLayerConfigException slEx)
                    {
                        TenXLogger.Error("ARSync", runId, "-", "-", "SL_CONFIG_ERROR",
                            $"AR Sync aborted due to Service Layer configuration error: stage={slEx.Stage}, udoUrl={slEx.UdoUrl}, companyDb={slEx.CompanyDb}, sapCode={slEx.SapCode}. Hint: verify UDO code in OUDO; restart/refresh Service Layer; check tenant udoEndpoint.", slEx);
                        throw;
                    }
                    finally
                    {
                        if (slCookieContainer != null)
                        {
                            TaxillaSyncManager.TryLogoutServiceLayer(serviceLayerUrl, slCookieContainer);
                        }
                    }

                    runSw.Stop();
                    string summary = $"AR Sync Run completed | Processed={processed}, Duplicates={duplicates}, Failed={failed}, Deferred={deferred}, Exhausted={exhausted}, TotalFound={pendingDocs.Count}, ElapsedMs={runSw.ElapsedMilliseconds}";
                    TenXLogger.Step("ARSync", runId, "-", "-", "AR_SYNC_SUMMARY", summary);
                    return summary;
                }
            }
            finally
            {
                arSem.Release();
            }
        }

        internal void ProcessPendingDocItem(
            ArPendingDoc doc,
            CookieContainer slCookieContainer,
            TaxillaConfig config,
            string retryStatePath,
            string runId,
            ref int processed,
            ref int duplicates,
            ref int failed,
            ref int deferred,
            ref int exhausted,
            Action<ArPendingDoc, string, string> flagUpdateOverride = null)
        {
            bool isApCreditMemo = string.Equals(doc.TableName, "ORPC", StringComparison.OrdinalIgnoreCase) || doc.ObjType == "19";
            string docTypeCode = isApCreditMemo ? "AP" : "AR";
            string sapKey = $"{doc.ObjType}:{doc.DocEntry}";
            string retryKey = $"{docTypeCode}:{doc.ObjType}:{doc.DocEntry}";
            string docRef = $"{doc.TableName}#{doc.DocNum} (Entry {doc.DocEntry})";
            var docSw = System.Diagnostics.Stopwatch.StartNew();

            // 1. Retry Eligibility Check
            var retryCheck = TaxillaSyncManager.CheckRetryEligibility(retryStatePath, retryKey, DateTime.UtcNow, 5);
            if (retryCheck.IsPermanentlyFailed)
            {
                exhausted++;
                docSw.Stop();
                TenXLogger.Warn("ARSync", runId, docRef, sapKey, "DOC_RESULT", $"outcome=EXHAUSTED (max attempts reached), elapsedMs={docSw.ElapsedMilliseconds}");
                return;
            }
            if (retryCheck.IsInBackoff)
            {
                deferred++;
                docSw.Stop();
                TenXLogger.Step("ARSync", runId, docRef, sapKey, "DOC_RESULT", $"outcome=DEFERRED (in backoff until {retryCheck.NextRetryUtc:yyyy-MM-dd HH:mm:ss} UTC), elapsedMs={docSw.ElapsedMilliseconds}");
                return;
            }

            int currentAttempt = retryCheck.NextAttemptNumber;

            try
            {
                // 2. Parse XML and build MappedUdoPayload with isOutbound: true (NO party swapping!)
                if (string.IsNullOrWhiteSpace(doc.XmlContent))
                {
                    throw new InvalidOperationException("U_XML content is empty or null.");
                }

                XDocument xdoc = XDocument.Parse(doc.XmlContent);
                string detectionMethod;
                TaxillaSyncManager.DocumentKind kind = TaxillaSyncManager.DetectDocumentKind(xdoc, out detectionMethod);

                string fallbackTransId = sapKey;
                TaxillaSyncManager.MappedUdoPayload mapped = TaxillaSyncManager.BuildArUdoPayloadFromXml(
                    doc.XmlContent,
                    fallbackTransId,
                    "SUCCESS",
                    docTypeCode,
                    config.ChildCollection,
                    0,
                    config.SetProcStatus,
                    sapKey);

                string finalInstId = !string.IsNullOrWhiteSpace(mapped.InstanceId) ? mapped.InstanceId : fallbackTransId;
                string finalTransId = !string.IsNullOrWhiteSpace(mapped.Payload?["U_TransID"]?.ToString()) ? mapped.Payload["U_TransID"].ToString() : fallbackTransId;

                // 3. Duplicate check against @TNX_INV_HDR (checks U_TYPE='AR' AND (U_SAPID=? OR U_InstId=? OR U_TransID=?))
                string matchedKey = "none";
                bool isDup = _transport.IsArDocumentDuplicate(sapKey, finalInstId, finalTransId, runId, out matchedKey);

                if (isDup)
                {
                    if (string.Equals(matchedKey, "error-failsafe", StringComparison.OrdinalIgnoreCase))
                    {
                        // Failsafe on DB error: do NOT set U_ARSYNC='D' or ClearRetryState!
                        // Leave flag unchanged, record retry failure with message "duplicate check unavailable", and continue.
                        failed++;
                        docSw.Stop();
                        var failEntry = TaxillaSyncManager.RecordRetryFailure(retryStatePath, retryKey, null, "duplicate check unavailable", DateTime.UtcNow, 5, 5, 60);
                        TenXLogger.Error("ARSync", runId, docRef, sapKey, "DOC_RESULT",
                            $"outcome=FAILED (duplicate check unavailable, attempt {failEntry.AttemptCount}/5, nextRetry={failEntry.NextRetryUtc:yyyy-MM-dd HH:mm:ss} UTC), elapsedMs={docSw.ElapsedMilliseconds}");
                        return;
                    }

                    duplicates++;
                    docSw.Stop();
                    TenXLogger.Step("ARSync", runId, docRef, finalTransId, "DOC_RESULT", $"outcome=SKIPPED_DUPLICATE, matchedKey={matchedKey}, elapsedMs={docSw.ElapsedMilliseconds}");
                    if (flagUpdateOverride != null) flagUpdateOverride(doc, "D", "Duplicate in @TNX_INV_HDR");
                    else UpdateDocSyncFlag(doc, "D", "Duplicate in @TNX_INV_HDR", slCookieContainer, config, runId);
                    TaxillaSyncManager.ClearRetryState(retryStatePath, retryKey);
                    return;
                }

                // 4. Post to TNX_INV_UDO via Service Layer using shared session
                string createdCode = PostUdoWithSession(mapped, finalInstId, finalTransId, currentAttempt, slCookieContainer, config, runId, docRef);

                if (!string.IsNullOrWhiteSpace(createdCode))
                {
                    processed++;
                    docSw.Stop();
                    TenXLogger.Step("ARSync", runId, docRef, finalTransId, "DOC_RESULT", $"outcome=PROCESSED, createdCode={createdCode}, elapsedMs={docSw.ElapsedMilliseconds}");
                    if (flagUpdateOverride != null) flagUpdateOverride(doc, "Y", string.Empty);
                    else UpdateDocSyncFlag(doc, "Y", string.Empty, slCookieContainer, config, runId);
                    TaxillaSyncManager.ClearRetryState(retryStatePath, retryKey);
                }
                else
                {
                    throw new Exception("Service Layer POST returned null/empty response code.");
                }
            }
            catch (ServiceLayerConfigException)
            {
                docSw.Stop();
                throw;
            }
            catch (Exception ex)
            {
                failed++;
                docSw.Stop();
                var failEntry = TaxillaSyncManager.RecordRetryFailure(retryStatePath, retryKey, null, ex.Message, DateTime.UtcNow, 5, 5, 60);
                TenXLogger.Error("ARSync", runId, docRef, sapKey, "DOC_RESULT",
                    $"outcome=FAILED (attempt {failEntry.AttemptCount}/5, nextRetry={failEntry.NextRetryUtc:yyyy-MM-dd HH:mm:ss} UTC, permFailed={failEntry.PermanentlyFailed}, elapsedMs={docSw.ElapsedMilliseconds}): {ex.Message}", ex);
                if (flagUpdateOverride != null) flagUpdateOverride(doc, "F", ex.Message);
                else UpdateDocSyncFlag(doc, "F", ex.Message, slCookieContainer, config, runId);
            }
        }

        private string ResolveRetryStateFilePath()
        {
            if (_tenant != null)
            {
                return _tenant.ResolveRetryStateFilePath();
            }

            string appData = HostingEnvironment.MapPath("~/App_Data")
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            if (!Directory.Exists(appData))
            {
                Directory.CreateDirectory(appData);
            }
            return Path.Combine(appData, "TaxillaArSync_RetryState.json");
        }

        private bool ValidateSchemaConsistency(TaxillaConfig config, string runId, out string errorMessage)
        {
            errorMessage = null;
            string connStr = GetEffectiveHanaConnectionString();
            if (string.IsNullOrWhiteSpace(connStr))
            {
                errorMessage = "HanaConnection string is not configured.";
                TenXLogger.Error("ARSync", runId, "-", "-", "SCHEMA_CHECK", errorMessage);
                return false;
            }

            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.GetCurrentSchemaQuery(conn);
                        object res = cmd.ExecuteScalar();
                        string hanaSchema = res?.ToString()?.Trim();
                        string slCompanyDb = config.CompanyDb?.Trim();
                        if (string.IsNullOrWhiteSpace(hanaSchema))
                        {
                            errorMessage = "HANA CURRENT_SCHEMA returned null or empty.";
                            TenXLogger.Error("ARSync", runId, "-", "-", "SCHEMA_CHECK", errorMessage);
                            return false;
                        }
                        if (string.IsNullOrWhiteSpace(slCompanyDb))
                        {
                            errorMessage = "Service Layer CompanyDB configuration is null or empty.";
                            TenXLogger.Error("ARSync", runId, "-", "-", "SCHEMA_CHECK", errorMessage);
                            return false;
                        }

                        if (!string.Equals(hanaSchema, slCompanyDb, StringComparison.OrdinalIgnoreCase))
                        {
                            errorMessage = $"HANA current schema '{hanaSchema}' differs from Service Layer CompanyDB '{slCompanyDb}'.";
                            TenXLogger.Error("ARSync", runId, "-", "-", "SCHEMA_MISMATCH", errorMessage);
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Failed to verify HANA current schema consistency: {ex.Message}";
                TenXLogger.Error("ARSync", runId, "-", "-", "SCHEMA_CHECK", errorMessage, ex);
                return false;
            }
        }

        public static int ClampLimit(int limit)
        {
            if (limit <= 0) return 50;
            if (limit > 1000) return 1000;
            return limit;
        }

        internal static string GetPendingDocsSql(string tableName)
        {
            if (string.Equals(tableName, "ORPC", StringComparison.OrdinalIgnoreCase))
            {
                return @"
                SELECT ""DocEntry"", ""DocNum"", ""DocDate"", ""ObjType"", IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", '')) AS ""STATUS1"", ""U_XML""
                FROM ""ORPC""
                WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)
                  AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')
                  AND IFNULL(""CANCELED"", 'N') = 'N'
                  AND (UPPER(IFNULL(""U_STATUS1"", '')) = 'SUCCESS' OR UPPER(IFNULL(""U_STATUS"", '')) = 'SUCCESS')
                  AND ""DocDate"" >= ?
                ORDER BY ""DocEntry"" ASC
                LIMIT ?";
            }

            if (string.Equals(tableName, "ORIN", StringComparison.OrdinalIgnoreCase))
            {
                return @"
                SELECT ""DocEntry"", ""DocNum"", ""DocDate"", ""ObjType"", IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", '')) AS ""STATUS1"", ""U_XML""
                FROM ""ORIN""
                WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)
                  AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')
                  AND IFNULL(""CANCELED"", 'N') = 'N'
                  AND (UPPER(IFNULL(""U_STATUS1"", '')) = 'SUCCESS' OR UPPER(IFNULL(""U_STATUS"", '')) = 'SUCCESS')
                  AND ""DocDate"" >= ?
                ORDER BY ""DocEntry"" ASC
                LIMIT ?";
            }

            return @"
                SELECT ""DocEntry"", ""DocNum"", ""DocDate"", ""ObjType"", IFNULL(""U_STATUS1"", IFNULL(""U_STATUS"", '')) AS ""STATUS1"", ""U_XML""
                FROM ""OINV""
                WHERE (""U_XML"" IS NOT NULL AND LENGTH(""U_XML"") > 0)
                  AND IFNULL(""U_ARSYNC"", 'N') IN ('N', 'F')
                  AND IFNULL(""CANCELED"", 'N') = 'N'
                  AND (UPPER(IFNULL(""U_STATUS1"", '')) = 'SUCCESS' OR UPPER(IFNULL(""U_STATUS"", '')) = 'SUCCESS')
                  AND ""DocDate"" >= ?
                ORDER BY ""DocEntry"" ASC
                LIMIT ?";
        }

        internal List<ArPendingDoc> ReadPendingArDocuments(DateTime fromDate, int limit, string runId)
        {
            var list = new List<ArPendingDoc>();
            string connStr = GetEffectiveHanaConnectionString();
            if (string.IsNullOrWhiteSpace(connStr))
            {
                TenXLogger.Error("ARSync", runId, "-", "-", "HANA_QUERY", "HanaConnection string is not configured.");
                return list;
            }

            int safeLimit = ClampLimit(limit);

            // OINV query (A/R Invoices)
            string oinvSql = GetPendingDocsSql("OINV");

            // ORIN query (A/R Credit Memos)
            string orinSql = GetPendingDocsSql("ORIN");

            using (var conn = HanaConnectionFactory.CreateConnection(connStr))
            {
                try
                {
                    conn.Open();
                }
                catch (Exception ex)
                {
                    string rawMsg = ex.Message ?? string.Empty;
                    string masked = HanaConnectionFactory.Mask(rawMsg);
                    if (masked.Length > 200) masked = masked.Substring(0, 200);
                    throw new InvalidOperationException("ReadPendingArDocuments OINV: " + masked, ex);
                }

                ReadDocsFromTable(conn, oinvSql, "OINV", "13", fromDate, safeLimit, list);
                if (list.Count < safeLimit)
                {
                    ReadDocsFromTable(conn, orinSql, "ORIN", "14", fromDate, safeLimit - list.Count, list);
                }
                if (list.Count < safeLimit)
                {
                    try
                    {
                        string orpcSql = GetPendingDocsSql("ORPC");
                        ReadDocsFromTable(conn, orpcSql, "ORPC", "19", fromDate, safeLimit - list.Count, list);
                    }
                    catch (Exception ex)
                    {
                        TenXLogger.Warn("ARSync", runId, "-", "-", "ORPC_FETCH_WARN",
                            $"Could not read pending ORPC documents: {HanaConnectionFactory.Mask(ex.Message)}. Proceeding with OINV and ORIN.");
                    }
                }
            }

            return list;
        }

        internal static void ReadDocsFromTable(IDbConnection conn, string query, string tableName, string defaultObjType, DateTime fromDate, int limit, List<ArPendingDoc> list)
        {
            string step = "ReadPendingArDocuments " + tableName;
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                    HanaConnectionFactory.AddParameter(cmd, "p1", fromDate.Date);
                    HanaConnectionFactory.AddParameter(cmd, "p2", limit);
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            int docEntry = reader.GetInt32(0);
                            int docNum = reader.GetInt32(1);
                            DateTime docDate = reader.GetDateTime(2);
                            string objType = reader.IsDBNull(3) ? defaultObjType : reader.GetString(3);
                            string status1 = reader.IsDBNull(4) ? "" : reader.GetString(4);

                            // Read NCLOB safely
                            string xml = string.Empty;
                            if (!reader.IsDBNull(5))
                            {
                                xml = reader.GetString(5);
                            }

                            if (!string.IsNullOrWhiteSpace(xml))
                            {
                                list.Add(new ArPendingDoc
                                {
                                    DocEntry = docEntry,
                                    DocNum = docNum,
                                    DocDate = docDate,
                                    ObjType = objType,
                                    TableName = tableName,
                                    Status1 = status1,
                                    XmlContent = xml
                                });
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string rawMsg = ex.Message ?? string.Empty;
                string maskedMsg = HanaConnectionFactory.Mask(rawMsg);
                if (maskedMsg.Length > 200) maskedMsg = maskedMsg.Substring(0, 200);
                string formatted = $"{step}: {maskedMsg}";
                throw new InvalidOperationException(formatted, ex);
            }
        }

        private CookieContainer LoginServiceLayer(TaxillaConfig config, string runId)
        {
            string serviceLayerUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);
            string loginUrl = serviceLayerUrl + "Login";

            TaxillaSyncManager.ConfigureSecurityProtocols();

            var cookieContainer = new CookieContainer();
            var loginRequest = (HttpWebRequest)WebRequest.Create(loginUrl);
            TaxillaSyncManager.ApplyHttpTimeouts(loginRequest);
            loginRequest.ContentType = "application/json";
            loginRequest.Method = "POST";
            loginRequest.CookieContainer = cookieContainer;
            loginRequest.ProtocolVersion = HttpVersion.Version10;

            var dicLoginUser = new Dictionary<string, string>
            {
                { "CompanyDB", (config.CompanyDb ?? string.Empty).Trim() },
                { "UserName", (config.SapUser ?? string.Empty).Trim() },
                { "Password", (config.SapPassword ?? string.Empty).Trim() }
            };

            string loginJsonString = JsonConvert.SerializeObject(dicLoginUser);
            byte[] loginPayloadBytes = Encoding.UTF8.GetBytes(loginJsonString);
            loginRequest.ContentLength = loginPayloadBytes.Length;

            using (var reqStream = loginRequest.GetRequestStream())
            {
                reqStream.Write(loginPayloadBytes, 0, loginPayloadBytes.Length);
            }

            TenXLogger.Step("ARSync", runId, "-", "-", "SL_LOGIN_START", $"Logging in to Service Layer for batch: {loginUrl}");
            try
            {
                using (var loginResponse = (HttpWebResponse)loginRequest.GetResponse())
                {
                    Uri slUri = new Uri(serviceLayerUrl);
                    TaxillaSyncManager.CaptureServiceLayerCookies(loginResponse, slUri, cookieContainer);
                    TenXLogger.Step("ARSync", runId, "-", "-", "SL_LOGIN_OK", $"Service Layer login succeeded for AR batch (HTTP {(int)loginResponse.StatusCode}).");
                }
            }
            catch (WebException ex)
            {
                string errRespBody = TaxillaSyncManager.ReadWebExceptionBody(ex);
                string sapCode;
                string sapMessage;
                TaxillaSyncManager.TryParseSapError(errRespBody, out sapCode, out sapMessage);
                string companyDb = (config.CompanyDb ?? string.Empty).Trim();
                throw new ServiceLayerConfigException("ServiceLayerLogin", loginUrl, _tenant?.Id, companyDb, sapCode, sapMessage ?? ex.Message, ex);
            }

            return cookieContainer;
        }

        private string PostUdoWithSession(
            TaxillaSyncManager.MappedUdoPayload mapped,
            string instId,
            string transactionId,
            int attemptNumber,
            CookieContainer cookieContainer,
            TaxillaConfig config,
            string runId,
            string docRef)
        {
            string serviceLayerUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);
            string udoEndpoint = (!string.IsNullOrWhiteSpace(config.UdoEndpoint) ? config.UdoEndpoint : TaxillaSyncManager.DefaultUdoEndpoint).TrimStart('/');
            string udoUrl = serviceLayerUrl + udoEndpoint;

            var udoRequest = (HttpWebRequest)WebRequest.Create(udoUrl);
            TaxillaSyncManager.ApplyHttpTimeouts(udoRequest);
            udoRequest.ContentType = "application/json";
            udoRequest.Method = "POST";
            udoRequest.CookieContainer = cookieContainer;
            udoRequest.ProtocolVersion = HttpVersion.Version10;

            TaxillaSyncManager.ConvertAndMapUStatus(mapped?.Payload);

            string jsonText = mapped.Payload.ToString(Formatting.None);
            byte[] udoPayloadBytes = Encoding.UTF8.GetBytes(jsonText);
            udoRequest.ContentLength = udoPayloadBytes.Length;

            var postSw = System.Diagnostics.Stopwatch.StartNew();
            TenXLogger.Step("ARSync", runId, docRef, transactionId, "SL_POST_START", $"endpoint={udoUrl}, payloadChars={jsonText.Length}");

            using (var reqStream = udoRequest.GetRequestStream())
            {
                reqStream.Write(udoPayloadBytes, 0, udoPayloadBytes.Length);
            }

            string responseText;
            try
            {
                using (var udoResponse = (HttpWebResponse)udoRequest.GetResponse())
                using (var sr = new StreamReader(udoResponse.GetResponseStream()))
                {
                    responseText = sr.ReadToEnd();
                }
                postSw.Stop();
            }
            catch (WebException ex)
            {
                postSw.Stop();
                string errRespBody = TaxillaSyncManager.ReadWebExceptionBody(ex);
                string httpStatus = TaxillaSyncManager.FormatHttpStatus(ex);
                string sapCode;
                string sapMessage;
                TaxillaSyncManager.TryParseSapError(errRespBody, out sapCode, out sapMessage);
                string sanitizedPayload = TaxillaSyncManager.SanitizePayloadForLog(mapped?.Payload).ToString(Formatting.None);

                string udoErrMsg = $"Service Layer UDO POST Failed | DocRef: {docRef} | HTTP: {httpStatus} | SAPCode: {sapCode} | SAPMessage: {sapMessage} | ResponseBody: {errRespBody} | SanitizedPayload: {sanitizedPayload}";
                TenXLogger.Error("ARSync", runId, docRef, transactionId, "SL_POST_FAIL", $"{udoErrMsg} | elapsedMs={postSw.ElapsedMilliseconds}", ex);

                if (sapCode == "-1002")
                {
                    string companyDb = (config.CompanyDb ?? string.Empty).Trim();
                    throw new ServiceLayerConfigException("UdoEndpoint", udoUrl, _tenant?.Id, companyDb, sapCode, sapMessage ?? "Service Not Found", ex);
                }

                throw new Exception($"Service Layer UDO POST Failed (HTTP {httpStatus}, SAP {sapCode}: {sapMessage})", ex);
            }

            JObject responseObject = JObject.Parse(responseText);
            string createdCode = responseObject["DocEntry"]?.ToString()
                              ?? responseObject["Code"]?.ToString()
                              ?? responseObject["DocNum"]?.ToString()
                              ?? "";

            TenXLogger.Step("ARSync", runId, docRef, transactionId, "SL_POST_OK", $"DocEntryOrCode={createdCode}, elapsedMs={postSw.ElapsedMilliseconds}");
            return createdCode;
        }

        private void UpdateDocSyncFlag(ArPendingDoc doc, string syncStatus, string message, CookieContainer cookieContainer, TaxillaConfig config, string runId)
        {
            string cleanMsg = message ?? string.Empty;
            if (cleanMsg.Length > 254)
            {
                cleanMsg = cleanMsg.Substring(0, 254);
            }

            bool patchedViaSl = false;
            if (cookieContainer != null && config != null)
            {
                try
                {
                    patchedViaSl = TryPatchServiceLayerDocFlag(doc, syncStatus, cleanMsg, cookieContainer, config, runId);
                }
                catch (Exception ex)
                {
                    TenXLogger.Warn("ARSync", runId, $"{doc.TableName}#{doc.DocNum}", doc.DocEntry.ToString(), "SL_PATCH_FAIL",
                        $"Service Layer PATCH failed for {doc.TableName}({doc.DocEntry}): {ex.Message}. Falling back to direct HANA update.");
                }
            }

            if (!patchedViaSl)
            {
                DirectHanaUpdateSyncFlag(doc, syncStatus, cleanMsg, runId);
            }
        }

        private bool TryPatchServiceLayerDocFlag(ArPendingDoc doc, string syncStatus, string message, CookieContainer cookieContainer, TaxillaConfig config, string runId)
        {
            string serviceLayerUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);
            string entityEndpoint;
            if (string.Equals(doc.TableName, "ORPC", StringComparison.OrdinalIgnoreCase) || doc.ObjType == "19")
            {
                entityEndpoint = $"PurchaseCreditNotes({doc.DocEntry})";
            }
            else if (string.Equals(doc.TableName, "ORIN", StringComparison.OrdinalIgnoreCase) || doc.ObjType == "14")
            {
                entityEndpoint = $"CreditNotes({doc.DocEntry})";
            }
            else
            {
                entityEndpoint = $"Invoices({doc.DocEntry})";
            }
            string patchUrl = serviceLayerUrl + entityEndpoint;

            var patchReq = (HttpWebRequest)WebRequest.Create(patchUrl);
            TaxillaSyncManager.ApplyHttpTimeouts(patchReq);
            patchReq.Method = "PATCH";
            patchReq.ContentType = "application/json";
            patchReq.CookieContainer = cookieContainer;
            patchReq.ProtocolVersion = HttpVersion.Version10;

            var patchObj = new JObject
            {
                ["U_ARSYNC"] = syncStatus,
                ["U_ARSYNCDT"] = DateTime.Today.ToString("yyyy-MM-dd"),
                ["U_ARSYNCMSG"] = message
            };

            byte[] bytes = Encoding.UTF8.GetBytes(patchObj.ToString(Formatting.None));
            patchReq.ContentLength = bytes.Length;

            using (var s = patchReq.GetRequestStream())
            {
                s.Write(bytes, 0, bytes.Length);
            }

            using (var resp = (HttpWebResponse)patchReq.GetResponse())
            {
                bool ok = (int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300;
                TenXLogger.Step("ARSync", runId, $"{doc.TableName}#{doc.DocNum}", doc.DocEntry.ToString(), "SL_PATCH_OK",
                    $"Service Layer PATCH {entityEndpoint} status={(int)resp.StatusCode}, U_ARSYNC={syncStatus}");
                return ok;
            }
        }

        private void DirectHanaUpdateSyncFlag(ArPendingDoc doc, string syncStatus, string message, string runId)
        {
            string connStr = GetEffectiveHanaConnectionString();
            if (string.IsNullOrWhiteSpace(connStr)) return;
            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    if (_tenant != null)
                    {
                        TenantGuard.ValidateHanaConnection(_tenant, conn);
                    }
                    string updateSql;
                    if (string.Equals(doc.TableName, "ORPC", StringComparison.OrdinalIgnoreCase) || doc.ObjType == "19")
                    {
                        updateSql = @"UPDATE ""ORPC"" SET ""U_ARSYNC"" = ?, ""U_ARSYNCDT"" = CURRENT_DATE, ""U_ARSYNCMSG"" = ? WHERE ""DocEntry"" = ?";
                    }
                    else if (string.Equals(doc.TableName, "ORIN", StringComparison.OrdinalIgnoreCase))
                    {
                        updateSql = @"UPDATE ""ORIN"" SET ""U_ARSYNC"" = ?, ""U_ARSYNCDT"" = CURRENT_DATE, ""U_ARSYNCMSG"" = ? WHERE ""DocEntry"" = ?";
                    }
                    else
                    {
                        updateSql = @"UPDATE ""OINV"" SET ""U_ARSYNC"" = ?, ""U_ARSYNCDT"" = CURRENT_DATE, ""U_ARSYNCMSG"" = ? WHERE ""DocEntry"" = ?";
                    }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, updateSql);
                        HanaConnectionFactory.AddParameter(cmd, "p1", syncStatus);
                        HanaConnectionFactory.AddParameter(cmd, "p2", message);
                        HanaConnectionFactory.AddParameter(cmd, "p3", doc.DocEntry);

                        int rows = cmd.ExecuteNonQuery();
                        TenXLogger.Step("ARSync", runId, $"{doc.TableName}#{doc.DocNum}", doc.DocEntry.ToString(), "HANA_FLAG_UPDATED",
                            $"Direct HANA update set U_ARSYNC='{syncStatus}', rowsAffected={rows}");
                    }
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Error("ARSync", runId, $"{doc.TableName}#{doc.DocNum}", doc.DocEntry.ToString(), "HANA_FLAG_FAIL",
                    $"Direct HANA update for {doc.TableName}({doc.DocEntry}) failed: {ex.Message}", ex);
            }
        }
    }
}
