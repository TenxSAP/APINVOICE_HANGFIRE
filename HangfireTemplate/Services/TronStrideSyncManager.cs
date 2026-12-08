using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using HangfireTemplate.Config;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Manages TronStride (Aigentrix) Inbound AP Invoice, AP Credit Memo, and Outbound AR Invoice integration.
    /// Supports:
    /// - GET AP Invoices (invoiceTypeCode: 380)
    /// - GET AP Credit Memos (invoiceTypeCode: 381)
    /// - GET Document by ID
    /// - GET Document original UBL XML
    /// - Parse and save to SAP Business One Service Layer UDO (@TNX_INV_HDR / @TNX_INV_DTL)
    /// - Strict party mapping (ResolveParties_NoSwap: Supplier -> U_Sup*, Customer -> U_Cst*)
    /// - Outbound AR Invoice reconciliation
    /// - Dynamic routing evaluation via U_TY check (1 = TronStride, 0 = Taxilla)
    /// - Zero hardcoded credentials: fully dynamic configuration resolution with precedence:
    ///   1. Tenant config (tenants.config attributes or active TenantContext)
    ///   2. HANA table @TNX_INVF (U_CPL, U_APIK, and Company/Profile IDs: U_APID, U_ABPID, U_IPU, U_LBPID, U_LIPU, U_BPID, U_BPIDB, U_BPI)
    ///   3. Web.config appSettings fallback (TronStrideBaseUrl, TronStrideApiKey, TronStrideCompanyId)
    /// </summary>
    public class TronStrideSyncManager
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _syncSemaphores =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);

        private sealed class CachedSlSession
        {
            public CookieContainer Cookies { get; set; }
            public DateTime ExpiresUtc { get; set; }
        }

        private static readonly ConcurrentDictionary<string, CachedSlSession> _slSessionCache =
            new ConcurrentDictionary<string, CachedSlSession>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, object> _slLoginLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        internal static SemaphoreSlim GetSyncSemaphore(string scope, string tenantId = null)
        {
            string tid = !string.IsNullOrWhiteSpace(tenantId)
                ? tenantId.Trim()
                : (!string.IsNullOrWhiteSpace(TenantContext.Current?.Id) ? TenantContext.Current.Id.Trim() : "__DEFAULT__");
            string key = $"{scope}:{tid}";
            return _syncSemaphores.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        }

        private static IDisposable BeginTenantLogScopeIfNeeded()
        {
            var cur = TenantContext.Current;
            if (cur != null && string.IsNullOrEmpty(TenXLogger.CurrentTenantId))
            {
                return TenXLogger.BeginTenantScope(cur.Id, cur.CompanyDb);
            }
            return null;
        }

        public string BaseUrl { get; set; }
        public string PostUrl { get; set; }
        public string ApiKey { get; set; }
        public string CompanyId { get; set; }

        public TronStrideSyncManager()
        {
            LoadConfiguration();
        }

        public TronStrideSyncManager(string baseUrl, string apiKey, string companyId)
        {
            BaseUrl = !string.IsNullOrWhiteSpace(baseUrl) ? baseUrl.TrimEnd('/') : null;
            ApiKey = apiKey;
            CompanyId = companyId;

            if (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(CompanyId))
            {
                LoadConfiguration();
            }
        }

        #region Configuration Resolution

        /// <summary>
        /// Dynamically loads TronStride credentials using precedence:
        /// 1. Tenant config (tenants.config attributes or active TenantContext)
        /// 2. HANA table @TNX_INVF (U_CPL, U_APIK, U_APID)
        /// 3. Web.config AppSettings
        /// </summary>
        private void LoadConfiguration()
        {
            // Precedence 1: Tenant config (from active TenantContext or tenants.config)
            string tenantUrl = null;
            string tenantKey = null;
            string tenantCmpId = null;

            try
            {
                var cur = TenantContext.Current;
                if (cur != null)
                {
                    if (!string.IsNullOrWhiteSpace(cur.TronStrideBaseUrl)) tenantUrl = cur.TronStrideBaseUrl;
                    if (!string.IsNullOrWhiteSpace(cur.TronStrideApiKey)) tenantKey = cur.TronStrideApiKey;
                    if (!string.IsNullOrWhiteSpace(cur.TronStrideCompanyId)) tenantCmpId = cur.TronStrideCompanyId;

                    if (string.IsNullOrEmpty(tenantUrl) || string.IsNullOrEmpty(tenantKey) || string.IsNullOrEmpty(tenantCmpId))
                    {
                        ReadFromTenantsConfig(cur.Id, out string xmlUrl, out string xmlKey, out string xmlCmpId);
                        if (string.IsNullOrEmpty(tenantUrl)) tenantUrl = xmlUrl;
                        if (string.IsNullOrEmpty(tenantKey)) tenantKey = xmlKey;
                        if (string.IsNullOrEmpty(tenantCmpId)) tenantCmpId = xmlCmpId;
                    }
                }
            }
            catch { }

            if (!string.IsNullOrEmpty(tenantUrl)) BaseUrl = tenantUrl.TrimEnd('/');
            if (!string.IsNullOrEmpty(tenantKey)) ApiKey = tenantKey;
            if (!string.IsNullOrEmpty(tenantCmpId)) CompanyId = tenantCmpId;

            // Precedence 2: Check HANA configuration table @TNX_INVF if any credential is still unset
            if (string.IsNullOrEmpty(BaseUrl) || string.IsNullOrEmpty(ApiKey) || string.IsNullOrEmpty(CompanyId))
            {
                LoadConfigFromDatabase();
            }

            // Precedence 3: Fallback from Web.config AppSettings
            if (string.IsNullOrEmpty(BaseUrl))
            {
                string wbUrl = ConfigurationManager.AppSettings["TronStrideBaseUrl"];
                if (!string.IsNullOrEmpty(wbUrl)) BaseUrl = wbUrl.TrimEnd('/');
            }
            if (string.IsNullOrEmpty(ApiKey))
            {
                ApiKey = ConfigurationManager.AppSettings["TronStrideApiKey"];
            }
            if (string.IsNullOrEmpty(CompanyId))
            {
                CompanyId = ConfigurationManager.AppSettings["TronStrideCompanyId"];
            }

            // Check if credentials are still missing and log warning without crashing
            if (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(ApiKey) || string.IsNullOrWhiteSpace(CompanyId))
            {
                string missing = $"BaseUrl={(string.IsNullOrEmpty(BaseUrl) ? "MISSING" : "OK")}, ApiKey={(string.IsNullOrEmpty(ApiKey) ? "MISSING" : "OK")}, CompanyId={(string.IsNullOrEmpty(CompanyId) ? "MISSING" : "OK")}";
                TenXLogger.Warn("TronStrideSync", "-", "-", "-", "CONFIG_MISSING", $"TronStride configuration is incomplete: {missing}. Verify tenants.config, @TNX_INVF, or Web.config.");
            }
        }

        private static void ReadFromTenantsConfig(string tenantId, out string url, out string key, out string companyId)
        {
            url = null;
            key = null;
            companyId = null;

            if (string.IsNullOrWhiteSpace(tenantId)) return;

            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string configPath = Path.Combine(baseDir, "tenants.config");
                if (!File.Exists(configPath))
                {
                    configPath = Path.Combine(baseDir, "HangfireTemplate", "tenants.config");
                }

                if (File.Exists(configPath))
                {
                    var xdoc = XDocument.Load(configPath);
                    var tenantNode = xdoc.Descendants("tenant")
                        .FirstOrDefault(x => string.Equals((string)x.Attribute("id"), tenantId, StringComparison.OrdinalIgnoreCase));

                    if (tenantNode != null)
                    {
                        url = (string)tenantNode.Attribute("tronStrideBaseUrl") ?? (string)tenantNode.Attribute("baseUrl");
                        key = (string)tenantNode.Attribute("tronStrideApiKey") ?? (string)tenantNode.Attribute("apiKey");
                        companyId = (string)tenantNode.Attribute("tronStrideCompanyId") ?? (string)tenantNode.Attribute("companyId");
                    }
                }
            }
            catch { }
        }

        private void LoadConfigFromDatabase()
        {
            try
            {
                string connStr = GetHanaConnectionString();
                if (string.IsNullOrEmpty(connStr)) return;

                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    var fields = ReadTnxInvfFields(conn, @"SELECT TOP 1 * FROM ""@TNX_INVF"" WHERE LOWER(""U_CPL"") LIKE '%aigentrix%' OR LOWER(""U_CPL"") LIKE '%tronstride%'");
                    if (fields == null || fields.Count == 0)
                    {
                        fields = ReadTnxInvfFields(conn, @"SELECT TOP 1 * FROM ""@TNX_INVF"" ORDER BY ""Code""");
                    }

                    if (fields == null || fields.Count == 0)
                    {
                        return;
                    }

                    string companyDb = GetCompanyDb();
                    ResolveTronStrideFieldsFromRecord(
                        fields,
                        companyDb,
                        out string postUrl,
                        out string baseUrl,
                        out string apiKey,
                        out string companyId,
                        out string companyIdSource);

                    if (string.IsNullOrEmpty(PostUrl) && !string.IsNullOrEmpty(postUrl)) PostUrl = postUrl;
                    if (string.IsNullOrEmpty(BaseUrl) && !string.IsNullOrEmpty(baseUrl)) BaseUrl = baseUrl;
                    if (string.IsNullOrEmpty(ApiKey) && !string.IsNullOrEmpty(apiKey)) ApiKey = apiKey;
                    if (string.IsNullOrEmpty(CompanyId) && !string.IsNullOrEmpty(companyId)) CompanyId = companyId;

                    TenXLogger.Info("TronStrideSync", "-", "-", "-", "CONFIG_DB_RESOLVED",
                        $"Resolved @TNX_INVF config for DB '{companyDb}': postUrl={(string.IsNullOrEmpty(postUrl) ? "-" : "@TNX_INVF.U_CPL")}, apiKeyPresent={!string.IsNullOrEmpty(apiKey)}, companyIdSource={companyIdSource ?? "-"}");
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("TronStrideSync", "-", "-", "-", "DB_CONFIG_FAIL", $"Failed to read TronStride config from @TNX_INVF: {ex.Message}");
            }
        }

        private static Dictionary<string, string> ReadTnxInvfFields(IDbConnection conn, string query)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                using (var reader = cmd.ExecuteReader())
                {
                    if (!reader.Read()) return null;

                    var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        string name = reader.GetName(i);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        string val = SafeReaderField(reader, i);
                        fields[name] = val;
                    }
                    return fields;
                }
            }
        }

        private static string SafeReaderField(IDataRecord record, int index)
        {
            try
            {
                if (record.IsDBNull(index)) return string.Empty;
                object raw = record.GetValue(index);
                return raw == null || raw == DBNull.Value
                    ? string.Empty
                    : Convert.ToString(raw, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        internal static string SafeRsField(IReadOnlyDictionary<string, string> fields, string fieldName)
        {
            if (fields == null || string.IsNullOrWhiteSpace(fieldName)) return string.Empty;
            return fields.TryGetValue(fieldName, out string val) && !string.IsNullOrWhiteSpace(val)
                ? val.Trim()
                : string.Empty;
        }

        internal static void ResolveTronStrideFieldsFromRecord(
            IReadOnlyDictionary<string, string> fields,
            string companyDb,
            out string postUrl,
            out string baseUrl,
            out string apiKey,
            out string companyId,
            out string companyIdSource)
        {
            postUrl = SafeRsField(fields, "U_CPL");
            baseUrl = string.Empty;
            if (!string.IsNullOrEmpty(postUrl))
            {
                if (Uri.TryCreate(postUrl, UriKind.Absolute, out Uri uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    baseUrl = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
                }
            }

            apiKey = SafeRsField(fields, "U_APIK");

            bool isTestEnv = (!string.IsNullOrWhiteSpace(companyDb) &&
                              (companyDb.IndexOf("TEST", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               companyDb.IndexOf("UAT", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                             (!string.IsNullOrWhiteSpace(postUrl) &&
                              (postUrl.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               postUrl.IndexOf("uat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                               postUrl.IndexOf("sandbox", StringComparison.OrdinalIgnoreCase) >= 0));

            string[] candidateColumns = isTestEnv
                ? new[] { "U_ABPID", "U_IPU", "U_BPIDB", "U_BPID", "U_LBPID", "U_LIPU", "U_BPI" }
                : new[] { "U_LBPID", "U_LIPU", "U_ABPID", "U_IPU", "U_BPIDB", "U_BPID", "U_BPI" };

            companyId = string.Empty;
            companyIdSource = null;
            foreach (string col in candidateColumns)
            {
                string candidate = SafeRsField(fields, col);
                if (!string.IsNullOrEmpty(candidate))
                {
                    companyId = candidate;
                    companyIdSource = "@TNX_INVF." + col;
                    break;
                }
            }
        }

        private static string GetHanaConnectionString()
        {
            var cur = TenantContext.Current;
            if (cur != null && !string.IsNullOrWhiteSpace(cur.HanaConnection))
            {
                return cur.HanaConnection;
            }
            return ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString;
        }

        private static string GetCurrentOrConfiguredHanaConnection()
        {
            return GetHanaConnectionString();
        }

        private static string GetServiceLayerUrl()
        {
            return TenantContext.Current?.ServiceLayerUrl
                ?? FirstNonEmpty(ConfigurationManager.AppSettings["ServiceLayerUrl"], ConfigurationManager.AppSettings["TaxillaServiceLayerUrl"])
                ?? "https://localhost:50000/b1s/v1/";
        }

        private static string GetCompanyDb()
        {
            if (!string.IsNullOrWhiteSpace(TenantContext.Current?.CompanyDb))
            {
                return TenantContext.Current.CompanyDb.Trim();
            }
            string appCfgDb = FirstNonEmpty(ConfigurationManager.AppSettings["CompanyDb"], ConfigurationManager.AppSettings["TaxillaSapCompanyDb"]);
            if (!string.IsNullOrWhiteSpace(appCfgDb))
            {
                return appCfgDb.Trim();
            }
            string schema = HanaConnectionFactory.ParseSchema(GetHanaConnectionString());
            return !string.IsNullOrWhiteSpace(schema) ? schema : string.Empty;
        }

        private static string GetSapUser()
        {
            return TenantContext.Current?.SapUser
                ?? FirstNonEmpty(ConfigurationManager.AppSettings["SapUser"], ConfigurationManager.AppSettings["TaxillaSapUser"])
                ?? "manager";
        }

        private static string GetSapPassword()
        {
            return TenantContext.Current?.SapPassword
                ?? FirstNonEmpty(ConfigurationManager.AppSettings["SapPassword"], ConfigurationManager.AppSettings["TaxillaSapPassword"])
                ?? "";
        }

        private static string FirstNonEmpty(string first, string second)
        {
            if (!string.IsNullOrWhiteSpace(first)) return first;
            if (!string.IsNullOrWhiteSpace(second)) return second;
            return null;
        }

        #endregion

        #region Routing Helper

        /// <summary>
        /// Determines whether to route to TronStride ("1") or Taxilla ("0").
        /// Checks ORIN, OINV, and @TNX_INV_HDR for U_TY.
        /// If docEntry corresponds to a TronStride entry ID, routes to TronStride ("1").
        /// Fallback checks @TNX_INVF.
        /// </summary>
        public static string GetRoutingType(int? docEntry = null)
        {
            // 0. Check active tenant in TenantContext or tenants.config
            try
            {
                var cur = TenantContext.Current;
                if (cur != null)
                {
                    if (!string.IsNullOrWhiteSpace(cur.RoutingType)) return cur.RoutingType.Trim();
                    if (string.Equals(cur.Provider, "TronStride", StringComparison.OrdinalIgnoreCase)) return "1";
                    if (string.Equals(cur.Provider, "Taxilla", StringComparison.OrdinalIgnoreCase)) return "0";

                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string configPath = Path.Combine(baseDir, "tenants.config");
                    if (!File.Exists(configPath)) configPath = Path.Combine(baseDir, "HangfireTemplate", "tenants.config");
                    if (File.Exists(configPath))
                    {
                        var xdoc = XDocument.Load(configPath);
                        var tenantNode = xdoc.Descendants("tenant")
                            .FirstOrDefault(x => string.Equals((string)x.Attribute("id"), cur.Id, StringComparison.OrdinalIgnoreCase));
                        if (tenantNode != null)
                        {
                            string tRoute = (string)tenantNode.Attribute("routingType") ?? (string)tenantNode.Attribute("routing");
                            if (!string.IsNullOrWhiteSpace(tRoute)) return tRoute.Trim();
                            string provider = (string)tenantNode.Attribute("provider");
                            if (string.Equals(provider, "TronStride", StringComparison.OrdinalIgnoreCase)) return "1";
                            if (string.Equals(provider, "Taxilla", StringComparison.OrdinalIgnoreCase)) return "0";
                        }
                    }
                }
            }
            catch { }

            if (docEntry.HasValue && docEntry.Value > 0)
            {
                string connStr = GetCurrentOrConfiguredHanaConnection();
                if (!string.IsNullOrEmpty(connStr))
                {
                    // 1. Check document-level UDF on ORIN (AR Credit Memo)
                    try
                    {
                        using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                        {
                            conn.Open();
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, @"SELECT ""U_TY"" FROM ""ORIN"" WHERE ""DocEntry"" = ?");
                                HanaConnectionFactory.AddParameter(cmd, "p1", docEntry.Value);
                                object res = cmd.ExecuteScalar();
                                if (res != null && res != DBNull.Value)
                                {
                                    string val = res.ToString().Trim();
                                    if (!string.IsNullOrEmpty(val)) return val;
                                }
                            }
                        }
                    }
                    catch { }

                    // 2. Check document-level UDF on OINV (AR Invoice)
                    try
                    {
                        using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                        {
                            conn.Open();
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, @"SELECT ""U_TY"" FROM ""OINV"" WHERE ""DocEntry"" = ?");
                                HanaConnectionFactory.AddParameter(cmd, "p1", docEntry.Value);
                                object res = cmd.ExecuteScalar();
                                if (res != null && res != DBNull.Value)
                                {
                                    string val = res.ToString().Trim();
                                    if (!string.IsNullOrEmpty(val)) return val;
                                }
                            }
                        }
                    }
                    catch { }

                    // 3. Check @TNX_INV_HDR (UDO Header)
                    try
                    {
                        using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                        {
                            conn.Open();
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, @"SELECT TOP 1 ""U_TY"" FROM ""@TNX_INV_HDR"" 
                                                 WHERE ""DocEntry"" = ? 
                                                    OR UPPER(TRIM(""U_InstId"")) = ?");
                                HanaConnectionFactory.AddParameter(cmd, "p1", docEntry.Value);
                                HanaConnectionFactory.AddParameter(cmd, "p2", docEntry.Value.ToString());
                                object res = cmd.ExecuteScalar();
                                if (res != null && res != DBNull.Value)
                                {
                                    string val = res.ToString().Trim();
                                    if (!string.IsNullOrEmpty(val)) return val;
                                }
                            }
                        }
                    }
                    catch { }
                }

                // 4. Check TronStride API directly if docEntry is a TronStride document ID (e.g. 54741)
                try
                {
                    var tronManager = new TronStrideSyncManager();
                    if (!string.IsNullOrWhiteSpace(tronManager.BaseUrl) && !string.IsNullOrWhiteSpace(tronManager.ApiKey))
                    {
                        var doc = tronManager.GetDocumentById(docEntry.Value.ToString());
                        if (doc != null && (doc["id"] != null || doc["success"]?.Value<bool>() == true))
                        {
                            return "1"; // Found directly in TronStride!
                        }
                    }
                }
                catch { }
            }

            // 5. Fallback to @TNX_INVF configuration table
            try
            {
                string connStr = GetCurrentOrConfiguredHanaConnection();
                if (!string.IsNullOrEmpty(connStr))
                {
                    using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                    {
                        conn.Open();
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, @"SELECT TOP 1 T0.""U_TY"" FROM ""@TNX_INVF"" T0");
                            object res = cmd.ExecuteScalar();
                            if (res != null && res != DBNull.Value)
                            {
                                string val = res.ToString().Trim();
                                if (!string.IsNullOrEmpty(val))
                                {
                                    return val;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            return "0"; // Default: Taxilla
        }

        #endregion

        #region TronStride GET Methods

        /// <summary>
        /// GET: Retrieves all inbound documents from TronStride within the given date range.
        /// Endpoint: GET {BaseUrl}/external/api/v1/eInvoiceEntry?companyId={companyId}&startDate={startDate}&endDate={endDate}&type=INBOUND
        /// Supports einvoiceEntryResponseDTOS structure and pagination (perPage=100).
        /// </summary>
        public JArray GetInboundDocuments(string startDate, string endDate)
        {
            var combinedDocs = new JArray();
            if (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(ApiKey))
            {
                TenXLogger.Warn("TronStrideSync", "-", "-", "-", "CONFIG_MISSING", "TronStride BaseUrl or ApiKey is missing. Cannot fetch inbound documents.");
                return combinedDocs;
            }

            int page = 0;
            int perPage = 100;
            bool hasMorePages = true;

            while (hasMorePages && page < 50)
            {
                string url = $"{BaseUrl}/external/api/v1/eInvoiceEntry?companyId={CompanyId}&startDate={startDate}&endDate={endDate}&type=INBOUND&page={page}&perPage={perPage}";
                string jsonResponse = CallGetApi(url);

                if (string.IsNullOrWhiteSpace(jsonResponse))
                {
                    break;
                }

                try
                {
                    JToken token = JToken.Parse(jsonResponse);
                    JArray pageItems = null;

                    if (token is JArray arr)
                    {
                        pageItems = arr;
                        hasMorePages = false;
                    }
                    else if (token is JObject obj)
                    {
                        if (obj["einvoiceEntryResponseDTOS"] is JArray dtoArr)
                        {
                            pageItems = dtoArr;
                        }
                        else if (obj["content"] is JArray contentArr)
                        {
                            pageItems = contentArr;
                        }
                        else if (obj["response"] is JArray respArr)
                        {
                            pageItems = respArr;
                        }
                        else
                        {
                            foreach (var prop in obj.Properties())
                            {
                                if (prop.Value is JArray arrayVal)
                                {
                                    pageItems = arrayVal;
                                    break;
                                }
                            }
                        }

                        int totalCount = obj["meta"]?["totalCount"]?.Value<int>() ?? 0;
                        if (pageItems != null && totalCount > 0)
                        {
                            hasMorePages = ((page + 1) * perPage) < totalCount;
                        }
                        else
                        {
                            hasMorePages = pageItems != null && pageItems.Count >= perPage;
                        }
                    }

                    if (pageItems != null && pageItems.Count > 0)
                    {
                        foreach (var item in pageItems)
                        {
                            combinedDocs.Add(item);
                        }
                    }
                    else
                    {
                        hasMorePages = false;
                    }
                }
                catch (Exception ex)
                {
                    WriteLogToFileAsync("TRONSTRIDE_GET", "ERROR", $"Failed to parse list response from {url}: {ex.Message}").GetAwaiter().GetResult();
                    hasMorePages = false;
                }

                page++;
            }

            return combinedDocs;
        }

        /// <summary>
        /// GET: Retrieves all outbound documents (AR Invoices, Credit Memos, Debit Notes) from TronStride.
        /// Endpoint: GET {BaseUrl}/external/api/v1/eInvoiceEntry?companyId={companyId}&startDate={startDate}&endDate={endDate}&type=OUTBOUND
        /// Supports einvoiceEntryResponseDTOS structure and pagination (perPage=100).
        /// </summary>
        public JArray GetOutboundDocuments(string startDate, string endDate)
        {
            var combinedDocs = new JArray();
            if (string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(ApiKey))
            {
                TenXLogger.Warn("TronStrideSync", "-", "-", "-", "CONFIG_MISSING", "TronStride BaseUrl or ApiKey is missing. Cannot fetch outbound documents.");
                return combinedDocs;
            }

            int page = 0;
            int perPage = 100;
            bool hasMorePages = true;

            while (hasMorePages && page < 50)
            {
                string url = $"{BaseUrl}/external/api/v1/eInvoiceEntry?companyId={CompanyId}&startDate={startDate}&endDate={endDate}&type=OUTBOUND&page={page}&perPage={perPage}";
                string jsonResponse = CallGetApi(url);

                if (string.IsNullOrWhiteSpace(jsonResponse))
                {
                    break;
                }

                try
                {
                    JToken token = JToken.Parse(jsonResponse);
                    JArray pageItems = null;

                    if (token is JArray arr)
                    {
                        pageItems = arr;
                        hasMorePages = false;
                    }
                    else if (token is JObject obj)
                    {
                        if (obj["einvoiceEntryResponseDTOS"] is JArray dtoArr)
                        {
                            pageItems = dtoArr;
                        }
                        else if (obj["content"] is JArray contentArr)
                        {
                            pageItems = contentArr;
                        }
                        else if (obj["response"] is JArray respArr)
                        {
                            pageItems = respArr;
                        }
                        else
                        {
                            foreach (var prop in obj.Properties())
                            {
                                if (prop.Value is JArray arrayVal)
                                {
                                    pageItems = arrayVal;
                                    break;
                                }
                            }
                        }

                        int totalCount = obj["meta"]?["totalCount"]?.Value<int>() ?? 0;
                        if (pageItems != null && totalCount > 0)
                        {
                            hasMorePages = ((page + 1) * perPage) < totalCount;
                        }
                        else
                        {
                            hasMorePages = pageItems != null && pageItems.Count >= perPage;
                        }
                    }

                    if (pageItems != null && pageItems.Count > 0)
                    {
                        foreach (var item in pageItems)
                        {
                            combinedDocs.Add(item);
                        }
                    }
                    else
                    {
                        hasMorePages = false;
                    }
                }
                catch (Exception ex)
                {
                    WriteLogToFileAsync("TRONSTRIDE_GET_OUTBOUND", "ERROR", $"Failed to parse list response from {url}: {ex.Message}").GetAwaiter().GetResult();
                    hasMorePages = false;
                }

                page++;
            }

            return combinedDocs;
        }

        /// <summary>
        /// GET: Retrieves AP Invoices (invoiceTypeCode == "380") from TronStride.
        /// </summary>
        public List<JObject> GetAPInvoices(string startDate, string endDate)
        {
            JArray allDocs = GetInboundDocuments(startDate, endDate);
            var invoices = new List<JObject>();

            foreach (JToken item in allDocs)
            {
                if (item is JObject doc)
                {
                    string typeCode = doc["invoiceTypeCode"]?.ToString()?.Trim();
                    if (string.Equals(typeCode, "380", StringComparison.OrdinalIgnoreCase))
                    {
                        invoices.Add(doc);
                    }
                }
            }

            return invoices;
        }

        /// <summary>
        /// GET: Retrieves AP Credit Memos (invoiceTypeCode == "381") from TronStride.
        /// </summary>
        public List<JObject> GetAPCreditMemos(string startDate, string endDate)
        {
            JArray allDocs = GetInboundDocuments(startDate, endDate);
            var creditMemos = new List<JObject>();

            foreach (JToken item in allDocs)
            {
                if (item is JObject doc)
                {
                    string typeCode = doc["invoiceTypeCode"]?.ToString()?.Trim();
                    if (string.Equals(typeCode, "381", StringComparison.OrdinalIgnoreCase))
                    {
                        creditMemos.Add(doc);
                    }
                }
            }

            return creditMemos;
        }

        /// <summary>
        /// GET: Retrieves a single document by its Aigentrix / TronStride ID.
        /// Endpoint: GET {BaseUrl}/external/api/v1/eInvoiceEntry/{id}
        /// </summary>
        public JObject GetDocumentById(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(BaseUrl)) return null;

            string url = $"{BaseUrl}/external/api/v1/eInvoiceEntry/{id}";
            string jsonResponse = CallGetApi(url);

            if (string.IsNullOrWhiteSpace(jsonResponse)) return null;

            try
            {
                return JObject.Parse(jsonResponse);
            }
            catch (Exception ex)
            {
                WriteLogToFileAsync("TRONSTRIDE_GET", "ERROR", $"Failed to parse document ID {id}: {ex.Message}").GetAwaiter().GetResult();
                return null;
            }
        }

        /// <summary>
        /// GET: Retrieves original UBL XML for a document from TronStride.
        /// Endpoint: GET {BaseUrl}/external/api/v1/print/orgxml/{id}?fileName=inbound_receive
        /// </summary>
        public string GetDocumentXmlStream(string id)
        {
            return GetDocumentXmlStream(id, "inbound_receive");
        }

        public string GetDocumentXmlStream(string id, string fileName)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(BaseUrl)) return string.Empty;

            string safeFileName = string.IsNullOrWhiteSpace(fileName) ? "inbound_receive" : fileName.Trim();
            string url = $"{BaseUrl}/external/api/v1/print/orgxml/{id}?fileName={Uri.EscapeDataString(safeFileName)}";
            return CallGetApi(url, acceptXml: true);
        }

        /// <summary>
        /// GET: Retrieves stored Peppol schematron validation errors for an entry.
        /// Endpoint: GET {BaseUrl}/external/api/v1/eInvoiceEntry/{id}/validationErrors
        /// </summary>
        public string GetDocumentValidationErrorsSummary(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(BaseUrl) || string.IsNullOrWhiteSpace(ApiKey))
                return string.Empty;

            string url = $"{BaseUrl}/external/api/v1/eInvoiceEntry/{id}/validationErrors";
            string jsonResponse = CallGetApi(url);
            if (string.IsNullOrWhiteSpace(jsonResponse)) return string.Empty;

            try
            {
                var obj = JObject.Parse(jsonResponse);
                if (obj["errors"] is JArray errors && errors.Count > 0)
                {
                    return string.Join("; ", errors.Select(e => e?.ToString()?.Trim()).Where(s => !string.IsNullOrEmpty(s)));
                }
            }
            catch { }
            return string.Empty;
        }

        private string CallGetApi(string url, bool acceptXml = false)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Headers.Add("X-API-KEY", ApiKey ?? string.Empty);
                request.Accept = acceptXml ? "application/xml, text/xml, */*" : "application/json";

                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    return reader.ReadToEnd();
                }
            }
            catch (Exception ex)
            {
                WriteLogToFileAsync("API", "ERROR", $"TronStride API Call Failed for URL {url}: {ex.Message}").GetAwaiter().GetResult();
                return string.Empty;
            }
        }

        #endregion

        #region Synchronization & UDO Processing

        /// <summary>
        /// Reads configured lookback window in days from TenantContext or Web.config.
        /// Defaults to 30 days if not configured.
        /// </summary>
        public int GetConfiguredLookbackDays()
        {
            var cur = TenantContext.Current;
            if (cur != null && cur.LookbackDays > 0)
            {
                return cur.LookbackDays;
            }

            int lookbackDays = 30;
            string configDays = ConfigurationManager.AppSettings["TronStrideSyncLookbackDays"] 
                             ?? ConfigurationManager.AppSettings["TaxillaSyncLookbackDays"];
            if (!int.TryParse(configDays, out lookbackDays) || lookbackDays <= 0)
            {
                lookbackDays = 30;
            }
            return lookbackDays;
        }

        public string SyncAllIncomingDocuments()
        {
            return SyncAllIncomingDocuments(CancellationToken.None);
        }

        public string SyncAllIncomingDocuments(CancellationToken cancellationToken)
        {
            int lookbackDays = GetConfiguredLookbackDays();
            string startDate = DateTime.Today.AddDays(-lookbackDays).ToString("yyyy-MM-dd");
            string endDate = DateTime.Today.ToString("yyyy-MM-dd");
            return SyncAllIncomingDocuments(startDate, endDate, cancellationToken);
        }

        public string SyncAllIncomingDocuments(int? docEntry)
        {
            if (docEntry.HasValue && docEntry.Value > 0)
            {
                return SyncSingleDocument(docEntry.Value);
            }

            return SyncAllIncomingDocuments(CancellationToken.None);
        }

        /// <summary>
        /// Synchronizes a single document from TronStride identified by its TronStride ID or documentId.
        /// </summary>
        public string SyncSingleDocument(int docEntry)
        {
            var syncSem = GetSyncSemaphore("AP");
            if (!syncSem.Wait(0))
            {
                string busyMsg = $"TronStride AP Single Document Sync for '{docEntry}' is waiting or another sync is running.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            using (var logScope = BeginTenantLogScopeIfNeeded())
            try
            {
                string targetId = docEntry.ToString();

                // 1. Direct lookup by TronStride Entry ID
                JObject doc = GetDocumentById(targetId);

                // 2. If not found via direct ID endpoint, search inbound documents list, then outbound list
                if (doc == null || doc["id"] == null)
                {
                    int lookbackDays = GetConfiguredLookbackDays();
                    string startDate = DateTime.Today.AddDays(-lookbackDays).ToString("yyyy-MM-dd");
                    string endDate = DateTime.Today.ToString("yyyy-MM-dd");
                    JArray allDocs = GetInboundDocuments(startDate, endDate);
                    if (allDocs != null)
                    {
                        doc = allDocs.OfType<JObject>().FirstOrDefault(d =>
                            string.Equals(d["id"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(d["documentId"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(d["invoiceRef"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(d["buyerReference"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase));
                    }

                    if (doc == null)
                    {
                        JArray outboundDocs = GetOutboundDocuments(startDate, endDate);
                        if (outboundDocs != null)
                        {
                            doc = outboundDocs.OfType<JObject>().FirstOrDefault(d =>
                                string.Equals(d["id"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(d["documentId"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(d["invoiceRef"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(d["buyerReference"]?.ToString()?.Trim(), targetId, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                }

                if (doc == null)
                {
                    string notFoundMsg = $"TronStride Sync: Document with ID/DocEntry '{targetId}' was not found in TronStride.";
                    WriteLogToFileAsync(targetId, "WARNING", notFoundMsg).GetAwaiter().GetResult();
                    return $"[WARNING] {notFoundMsg}";
                }

                string entryId = doc["id"]?.ToString() ?? targetId;
                string documentId = doc["documentId"]?.ToString() ?? doc["invoiceRef"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;
                string typeCode = doc["invoiceTypeCode"]?.ToString() ?? "380";
                string docType = doc["type"]?.ToString();
                string status = doc["status"]?.ToString() ?? "SUCCESS";

                // Handle OUTBOUND AR Invoice Reconciliation
                if (!string.IsNullOrEmpty(docType) && string.Equals(docType, "OUTBOUND", StringComparison.OrdinalIgnoreCase))
                {
                    bool reconSuccess = ReconcileOrSaveOutboundARInvoice(doc).GetAwaiter().GetResult();
                    if (reconSuccess)
                    {
                        return $"[SUCCESS] TronStride AR Document '{documentId}' (ID: {entryId}) successfully processed in SAP UDO (@TNX_INV_HDR).";
                    }
                    else
                    {
                        return $"[ERROR] Failed to process TronStride AR Document '{documentId}' (ID: {entryId}).";
                    }
                }

                // Inbound AP Invoice / Credit Memo Sync & Reconciliation
                return ProcessInboundAPDocument(doc);
            }
            catch (Exception ex)
            {
                string errMsg = $"Error syncing single TronStride document '{docEntry}': {ex.Message}";
                WriteLogToFileAsync(docEntry.ToString(), "ERROR", errMsg).GetAwaiter().GetResult();
                return $"[ERROR] {errMsg}";
            }
            finally
            {
                syncSem.Release();
            }
        }

        /// <summary>
        /// Synchronizes incoming documents from TronStride within the given date range.
        /// </summary>
        public string SyncAllIncomingDocuments(string startDate, string endDate)
        {
            return SyncAllIncomingDocuments(startDate, endDate, CancellationToken.None);
        }

        /// <summary>
        /// Synchronizes and reconciles incoming AP documents from TronStride within the given date range with cooperative cancellation support.
        /// </summary>
        public string SyncAllIncomingDocuments(string startDate, string endDate, CancellationToken cancellationToken)
        {
            return SyncInboundDocumentBatch(null, "Document", startDate, endDate, cancellationToken);
        }

        public string SyncAPInvoices(string startDate = null, string endDate = null)
        {
            if (string.IsNullOrEmpty(startDate)) startDate = DateTime.Today.AddDays(-GetConfiguredLookbackDays()).ToString("yyyy-MM-dd");
            if (string.IsNullOrEmpty(endDate)) endDate = DateTime.Today.ToString("yyyy-MM-dd");
            return SyncSpecificDocumentType("380", "AP Invoice", startDate, endDate);
        }

        public string SyncAPCreditMemos(string startDate = null, string endDate = null)
        {
            if (string.IsNullOrEmpty(startDate)) startDate = DateTime.Today.AddDays(-GetConfiguredLookbackDays()).ToString("yyyy-MM-dd");
            if (string.IsNullOrEmpty(endDate)) endDate = DateTime.Today.ToString("yyyy-MM-dd");
            return SyncSpecificDocumentType("381", "AP Credit Memo", startDate, endDate);
        }

        public string SyncARInvoices(string startDate = null, string endDate = null)
        {
            return SyncARInvoices(startDate, endDate, CancellationToken.None);
        }

        public string SyncARInvoices(string startDate, string endDate, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(startDate)) startDate = DateTime.Today.AddDays(-GetConfiguredLookbackDays()).ToString("yyyy-MM-dd");
            if (string.IsNullOrEmpty(endDate)) endDate = DateTime.Today.ToString("yyyy-MM-dd");

            var arSem = GetSyncSemaphore("AR");
            if (!arSem.Wait(0))
            {
                string busyMsg = "TronStride AR Document Sync is already actively running. Skipping concurrent execution.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            using (var logScope = BeginTenantLogScopeIfNeeded())
            try
            {
                int totalProcessed = 0;
                int totalSkipped = 0;
                var processedIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                JArray allDocs = GetOutboundDocuments(startDate, endDate);
                if (allDocs == null || allDocs.Count == 0)
                {
                    string noDocMsg = $"TronStride AR Sync: No outbound documents found for period {startDate} to {endDate}.";
                    WriteLogToFileAsync("GENERAL", "INFO", noDocMsg).GetAwaiter().GetResult();
                    return $"[SUCCESS] {noDocMsg}";
                }

                foreach (JToken item in allDocs)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        string cancelMsg = $"TronStride AR Sync cancellation requested; stopping cleanly after {totalProcessed} processed, {totalSkipped} skipped.";
                        WriteLogToFileAsync("GENERAL", "WARNING", cancelMsg).GetAwaiter().GetResult();
                        break;
                    }

                    if (!(item is JObject doc)) continue;

                    string entryId = doc["id"]?.ToString();
                    string documentId = doc["documentId"]?.ToString() ?? doc["invoiceRef"]?.ToString() ?? entryId;

                    if (string.IsNullOrEmpty(entryId)) continue;
                    if (processedIdentifiers.Contains(entryId) || processedIdentifiers.Contains(documentId)) continue;
                    processedIdentifiers.Add(entryId);
                    processedIdentifiers.Add(documentId);

                    try
                    {
                        bool statusResult = ReconcileOrSaveOutboundARInvoice(doc).GetAwaiter().GetResult();
                        if (statusResult)
                        {
                            totalProcessed++;
                        }
                        else
                        {
                            totalSkipped++;
                        }
                    }
                    catch (Exception exDoc)
                    {
                        string errMsg = $"Error processing TronStride AR Document {documentId} (ID: {entryId}): {exDoc.Message}";
                        WriteLogToFileAsync(documentId, "ERROR", errMsg).GetAwaiter().GetResult();
                        totalSkipped++;
                    }
                }

                string summaryMsg = $"TronStride AR Invoices Sync & Reconciliation Completed ({startDate} to {endDate}). Processed: {totalProcessed}, Skipped: {totalSkipped}.";
                WriteLogToFileAsync("GENERAL", "SUCCESS", summaryMsg).GetAwaiter().GetResult();
                return $"[SUCCESS] {summaryMsg}";
            }
            catch (Exception ex)
            {
                string globalErr = "TronStride AR Sync Error: " + ex.Message;
                WriteLogToFileAsync("GENERAL", "ERROR", globalErr).GetAwaiter().GetResult();
                return $"[ERROR] {globalErr}";
            }
            finally
            {
                arSem.Release();
            }
        }

        private string SyncSpecificDocumentType(string targetTypeCode, string documentLabel, string startDate, string endDate)
        {
            return SyncInboundDocumentBatch(targetTypeCode, documentLabel, startDate, endDate, CancellationToken.None);
        }

        private string SyncInboundDocumentBatch(string targetTypeCode, string documentLabel, string startDate, string endDate, CancellationToken cancellationToken)
        {
            var syncSem = GetSyncSemaphore("AP");
            if (!syncSem.Wait(0))
            {
                string busyMsg = $"TronStride {documentLabel} Sync is already actively running. Skipping concurrent execution.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            using (var logScope = BeginTenantLogScopeIfNeeded())
            try
            {
                int totalCreated = 0;
                int totalReconciled = 0;
                int totalSkipped = 0;
                var processedIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                JArray allDocs = GetInboundDocuments(startDate, endDate);
                List<JObject> docs = string.IsNullOrWhiteSpace(targetTypeCode)
                    ? allDocs.OfType<JObject>().ToList()
                    : allDocs.OfType<JObject>()
                        .Where(d => string.Equals(d["invoiceTypeCode"]?.ToString()?.Trim(), targetTypeCode, StringComparison.OrdinalIgnoreCase))
                        .ToList();

                if (docs.Count == 0)
                {
                    string noDocMsg = string.IsNullOrWhiteSpace(targetTypeCode)
                        ? $"TronStride Sync: No inbound documents found for period {startDate} to {endDate}."
                        : $"TronStride {documentLabel} Sync: No documents matching type {targetTypeCode} found for {startDate} to {endDate}.";
                    WriteLogToFileAsync("GENERAL", "INFO", noDocMsg).GetAwaiter().GetResult();
                    return $"[SUCCESS] {noDocMsg}";
                }

                foreach (JObject doc in docs)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        string cancelMsg = $"TronStride AP Sync cancellation requested; stopping cleanly after {totalCreated} created, {totalReconciled} reconciled, {totalSkipped} skipped.";
                        WriteLogToFileAsync("GENERAL", "WARNING", cancelMsg).GetAwaiter().GetResult();
                        break;
                    }

                    string entryId = doc["id"]?.ToString();
                    string documentId = doc["documentId"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;

                    if (string.IsNullOrEmpty(entryId)) continue;
                    if (processedIdentifiers.Contains(entryId) || processedIdentifiers.Contains(documentId)) continue;
                    processedIdentifiers.Add(entryId);
                    processedIdentifiers.Add(documentId);

                    try
                    {
                        var outcome = ProcessInboundAPDocumentCore(doc).GetAwaiter().GetResult();
                        if (outcome == InboundSyncOutcome.Created) totalCreated++;
                        else if (outcome == InboundSyncOutcome.Reconciled) totalReconciled++;
                        else totalSkipped++;
                    }
                    catch (Exception exDoc)
                    {
                        string errMsg = $"Error processing TronStride document {documentId} (ID: {entryId}): {exDoc.Message}";
                        WriteLogToFileAsync(documentId, "ERROR", errMsg).GetAwaiter().GetResult();
                        totalSkipped++;
                    }
                }

                string summaryMsg = $"TronStride {documentLabel} Sync & Reconciliation Completed ({startDate} to {endDate}). Created: {totalCreated}, Reconciled: {totalReconciled}, Skipped: {totalSkipped}.";
                WriteLogToFileAsync("GENERAL", "SUCCESS", summaryMsg).GetAwaiter().GetResult();
                return $"[SUCCESS] {summaryMsg}";
            }
            catch (Exception ex)
            {
                string globalErr = "TronStride Sync Error: " + ex.Message;
                WriteLogToFileAsync("GENERAL", "ERROR", globalErr).GetAwaiter().GetResult();
                return $"[ERROR] {globalErr}";
            }
            finally
            {
                syncSem.Release();
            }
        }

        private enum InboundSyncOutcome
        {
            Created,
            Reconciled,
            Skipped
        }

        private string ProcessInboundAPDocument(JObject doc)
        {
            string entryId = doc["id"]?.ToString();
            string documentId = doc["documentId"]?.ToString() ?? doc["invoiceRef"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;
            string typeCode = doc["invoiceTypeCode"]?.ToString() ?? "380";
            var outcome = ProcessInboundAPDocumentCore(doc).GetAwaiter().GetResult();
            if (outcome == InboundSyncOutcome.Created)
                return $"[SUCCESS] TronStride Document '{documentId}' (ID: {entryId}, Type: {typeCode}) successfully synced to SAP UDO.";
            if (outcome == InboundSyncOutcome.Reconciled)
                return $"[SUCCESS] TronStride AP Document '{documentId}' (ID: {entryId}, Type: {typeCode}) reconciled in SAP UDO (@TNX_INV_HDR).";
            return $"[ERROR] Failed to process TronStride AP Document '{documentId}' (ID: {entryId}).";
        }

        private async Task<InboundSyncOutcome> ProcessInboundAPDocumentCore(JObject doc)
        {
            string entryId = doc["id"]?.ToString() ?? "";
            string documentId = doc["documentId"]?.ToString() ?? doc["invoiceRef"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;
            string invoiceRef = doc["invoiceRef"]?.ToString() ?? documentId;
            string uuid = doc["invoiceUuid"]?.ToString() ?? "";
            string supplierParticipantId = doc["supplierParticipantId"]?.ToString() ?? "";
            string customerParticipantId = doc["customerParticipantId"]?.ToString() ?? "";
            string typeCode = doc["invoiceTypeCode"]?.ToString() ?? "380";
            string status = doc["status"]?.ToString() ?? "RECEIVED";
            string taxStatus = doc["taxStatus"]?.ToString() ?? "NOT_INITIATED";
            string errorLog = EnrichValidationErrorIfNeeded(entryId, status, doc["errorLog"]?.ToString());

            // 1. Reconcile against SAP Marketing Document (OPCH / ORPC) if posted in SAP
            var sapMatch = ReconcileWithSapMarketingDocument("AP", doc);
            string reconSummary = BuildReconciliationSummary(status, taxStatus, errorLog, sapMatch.MatchStatus, sapMatch.Variance);

            // 2. Check if already in @TNX_INV_HDR (matching U_TYPE='AP' or legacy untyped AP rows)
            int existingDocEntry = GetExistingDocEntry(documentId, invoiceRef, entryId, "AP", uuid);
            if (existingDocEntry > 0)
            {
                bool updated = await ReconcileExistingUdoDocument(existingDocEntry, "AP", documentId, entryId, status, taxStatus, reconSummary, uuid, supplierParticipantId, customerParticipantId);
                return updated ? InboundSyncOutcome.Reconciled : InboundSyncOutcome.Skipped;
            }

            // 3. Fallback duplicate safety check
            if (IsDocumentDuplicate(documentId) || IsDocumentDuplicate(entryId))
            {
                await WriteLogToFileAsync(documentId, "WARNING", $"Skipping TronStride Doc '{documentId}' (ID: {entryId}, Type: {typeCode}) - Already exists in SAP UDO (@TNX_INV_HDR).");
                return InboundSyncOutcome.Skipped;
            }

            // 4. Fetch original UBL XML from TronStride and insert into TNX_INV_UDO
            string xmlContent = GetDocumentXmlStream(entryId);
            if (string.IsNullOrWhiteSpace(xmlContent) || xmlContent.Contains("<errorKey>"))
            {
                await WriteLogToFileAsync(documentId, "ERROR", $"Could not retrieve XML stream for TronStride Doc '{documentId}' (ID: {entryId}).");
                return InboundSyncOutcome.Skipped;
            }

            bool saved = await ParseAndSaveComprehensiveDataToUDO(xmlContent, documentId, status, entryId, reconSummary, taxStatus, uuid, supplierParticipantId, customerParticipantId);
            return saved ? InboundSyncOutcome.Created : InboundSyncOutcome.Skipped;
        }

        public bool IsDocumentDuplicate(string documentId)
        {
            if (string.IsNullOrWhiteSpace(documentId)) return false;
            string connStr = GetHanaConnectionString();
            if (string.IsNullOrEmpty(connStr)) return false;

            string trimmedId = documentId.Trim();
            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string query = @"SELECT COUNT(*) FROM ""@TNX_INV_HDR"" 
                                     WHERE UPPER(TRIM(""U_InstId"")) = UPPER(?) 
                                        OR UPPER(TRIM(""U_TransID"")) = UPPER(?)";

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                        HanaConnectionFactory.AddParameter(cmd, "p1", trimmedId);
                        HanaConnectionFactory.AddParameter(cmd, "p2", trimmedId);
                        int count = Convert.ToInt32(cmd.ExecuteScalar());
                        return count > 0;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLogToFileAsync(documentId, "ERROR", "Error checking duplicates: " + ex.Message).GetAwaiter().GetResult();
                return true; // Failsafe
            }
        }

        private Task<bool> ParseAndSaveComprehensiveDataToUDO(
            string xmlContent,
            string transactionId,
            string docStatus)
        {
            return ParseAndSaveComprehensiveDataToUDO(xmlContent, transactionId, docStatus, null, null, null, null, null);
        }

        private async Task<bool> ParseAndSaveComprehensiveDataToUDO(
            string xmlContent,
            string transactionId,
            string docStatus,
            string entryId,
            string reconSummary,
            string taxStatus,
            string uuidFallback,
            string supplierParticipantId,
            string customerParticipantId = null)
        {
            try
            {
                XDocument xdoc = XDocument.Parse(xmlContent);
                var root = xdoc.Root;

                XNamespace sbdhNs = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
                XNamespace cbcNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
                XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
                XNamespace docNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
                XNamespace cnNs = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

                // SBDH Header Parsing
                var sbdhHeader = root.Element(sbdhNs + "StandardBusinessDocumentHeader");
                string senderId = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Value;
                string senderSch = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Attribute("Authority")?.Value;
                string receiverId = sbdhHeader?.Element(sbdhNs + "Receiver")?.Element(sbdhNs + "Identifier")?.Value;
                var docIdEl = sbdhHeader?.Element(sbdhNs + "DocumentIdentification");
                string stdType = docIdEl?.Element(sbdhNs + "Standard")?.Value;
                string typeVers = docIdEl?.Element(sbdhNs + "TypeVersion")?.Value;
                string instId = docIdEl?.Element(sbdhNs + "InstanceIdentifier")?.Value;
                string docType = docIdEl?.Element(sbdhNs + "Type")?.Value;
                string crtDate = docIdEl?.Element(sbdhNs + "CreationDateAndTime")?.Value;

                // Document Root Element: either Invoice or CreditNote
                var docElement = root.Element(docNs + "Invoice") ?? root.Element(cnNs + "CreditNote") ?? root;

                string custID = docElement.Element(cbcNs + "CustomizationID")?.Value;
                string profID = docElement.Element(cbcNs + "ProfileID")?.Value;
                string profExec = docElement.Element(cbcNs + "ProfileExecutionID")?.Value;
                string invNo = docElement.Element(cbcNs + "ID")?.Value;
                string uuid = docElement.Element(cbcNs + "UUID")?.Value;
                string invDate = docElement.Element(cbcNs + "IssueDate")?.Value;
                string invTime = docElement.Element(cbcNs + "IssueTime")?.Value;
                string dueDate = docElement.Element(cbcNs + "DueDate")?.Value;
                string invType = docElement.Element(cbcNs + "InvoiceTypeCode")?.Value 
                              ?? docElement.Element(cbcNs + "CreditNoteTypeCode")?.Value;
                string note = docElement.Element(cbcNs + "Note")?.Value;
                string taxDate = docElement.Element(cbcNs + "TaxPointDate")?.Value;
                string currCode = docElement.Element(cbcNs + "DocumentCurrencyCode")?.Value;
                string taxCurr = docElement.Element(cbcNs + "TaxCurrencyCode")?.Value;
                string acctCost = docElement.Element(cbcNs + "AccountingCost")?.Value;
                string buyerRef = docElement.Element(cbcNs + "BuyerReference")?.Value;
                string DOCSTATUS1 = "SUCCESS";

                // Invoice Period & References
                var invPeriod = docElement.Element(cacNs + "InvoicePeriod");
                string perStart = invPeriod?.Element(cbcNs + "StartDate")?.Value;
                string perEnd = invPeriod?.Element(cbcNs + "EndDate")?.Value;
                string perDesc = invPeriod?.Element(cbcNs + "Description")?.Value;

                var orderRef = docElement.Element(cacNs + "OrderReference");
                string poRef = orderRef?.Element(cbcNs + "ID")?.Value;
                string soRef = orderRef?.Element(cbcNs + "SalesOrderID")?.Value;
                string despatchRf = docElement.Element(cacNs + "DespatchDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string receiptRf = docElement.Element(cacNs + "ReceiptDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string stateRf = docElement.Element(cacNs + "StatementDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string projRf = docElement.Element(cacNs + "ProjectReference")?.Element(cbcNs + "ID")?.Value;
                string origRf = docElement.Element(cacNs + "OriginatorDocumentReference")?.Element(cbcNs + "ID")?.Value;
                string contRf = docElement.Element(cacNs + "ContractDocumentReference")?.Element(cbcNs + "ID")?.Value;

                // Party Role Mapping: Strict ResolveParties_NoSwap rule
                // AccountingSupplierParty -> U_Sup*, AccountingCustomerParty -> U_Cst*
                var xmlSupplierPartyNode = docElement.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party");
                var xmlCustomerPartyNode = docElement.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party");

                var supPartyNode = xmlSupplierPartyNode;
                var cstPartyNode = xmlCustomerPartyNode;

                // Supplier / External Vendor Mapping (from AccountingSupplierParty)
                string supEndpt = supPartyNode?.Element(cbcNs + "EndpointID")?.Value;
                string supEndSch = supPartyNode?.Element(cbcNs + "EndpointID")?.Attribute("schemeID")?.Value;
                string supId = supPartyNode?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string supTradNm = supPartyNode?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                var supPostal = supPartyNode?.Element(cacNs + "PostalAddress");
                string supStrt = supPostal?.Element(cbcNs + "StreetName")?.Value;
                string supStrt2 = supPostal?.Element(cbcNs + "AdditionalStreetName")?.Value;
                string supCity = supPostal?.Element(cbcNs + "CityName")?.Value;
                string supPost = supPostal?.Element(cbcNs + "PostalZone")?.Value;
                string supSub = supPostal?.Element(cbcNs + "CountrySubentity")?.Value;
                string supCtry = supPostal?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;
                var supTaxSchElement = supPartyNode?.Element(cacNs + "PartyTaxScheme");
                string supVAT = supTaxSchElement?.Element(cbcNs + "CompanyID")?.Value;
                string supTaxSch = supTaxSchElement?.Element(cbcNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
                var supLegal = supPartyNode?.Element(cacNs + "PartyLegalEntity");
                string supName = supLegal?.Element(cbcNs + "RegistrationName")?.Value;
                string supCmpId = supLegal?.Element(cbcNs + "CompanyID")?.Value;
                var supContact = supPartyNode?.Element(cacNs + "Contact");
                string supCntNm = supContact?.Element(cbcNs + "Name")?.Value;
                string supCntPh = supContact?.Element(cbcNs + "Telephone")?.Value;
                string supCntEm = supContact?.Element(cbcNs + "ElectronicMail")?.Value;

                // Customer / Buyer Mapping (from AccountingCustomerParty)
                string cstEndpt = cstPartyNode?.Element(cbcNs + "EndpointID")?.Value;
                string cstEndSch = cstPartyNode?.Element(cbcNs + "EndpointID")?.Attribute("schemeID")?.Value;
                string cstId = cstPartyNode?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string cstTradNm = cstPartyNode?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                var cstPostal = cstPartyNode?.Element(cacNs + "PostalAddress");
                string cstStrt = cstPostal?.Element(cbcNs + "StreetName")?.Value;
                string cstStrt2 = cstPostal?.Element(cbcNs + "AdditionalStreetName")?.Value;
                string cstCity = cstPostal?.Element(cbcNs + "CityName")?.Value;
                string cstPost = cstPostal?.Element(cbcNs + "PostalZone")?.Value;
                string cstSub = cstPostal?.Element(cbcNs + "CountrySubentity")?.Value;
                string cstCtry = cstPostal?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;
                var cstTaxSchElement = cstPartyNode?.Element(cacNs + "PartyTaxScheme");
                string cstVAT = cstTaxSchElement?.Element(cbcNs + "CompanyID")?.Value;
                string cstTaxSch = cstTaxSchElement?.Element(cbcNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
                var cstLegal = cstPartyNode?.Element(cacNs + "PartyLegalEntity");
                string cstName = cstLegal?.Element(cbcNs + "RegistrationName")?.Value;
                string cstCmpId = cstLegal?.Element(cbcNs + "CompanyID")?.Value;
                var cstContact = cstPartyNode?.Element(cacNs + "Contact");
                string cstCntNm = cstContact?.Element(cbcNs + "Name")?.Value;
                string cstCntPh = cstContact?.Element(cbcNs + "Telephone")?.Value;
                string cstCntEm = cstContact?.Element(cbcNs + "ElectronicMail")?.Value;

                // Payee, Delivery, PaymentMeans, Totals
                var payeeParty = docElement.Element(cacNs + "PayeeParty");
                string payeeId = payeeParty?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
                string payeeName = payeeParty?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
                string payeeCmpId = payeeParty?.Element(cacNs + "PartyLegalEntity")?.Element(cbcNs + "CompanyID")?.Value;

                var delivery = docElement.Element(cacNs + "Delivery");
                string actDelDate = delivery?.Element(cbcNs + "ActualDeliveryDate")?.Value;
                string delLocId = delivery?.Element(cbcNs + "DeliveryLocation")?.Element(cbcNs + "ID")?.Value;
                var delAddress = delivery?.Element(cbcNs + "DeliveryLocation")?.Element(cacNs + "Address");
                string delStrt = delAddress?.Element(cbcNs + "StreetName")?.Value;
                string delCity = delAddress?.Element(cbcNs + "CityName")?.Value;
                string delCtry = delAddress?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;

                var paymentMeans = docElement.Element(cacNs + "PaymentMeans");
                string pymtMeansId = paymentMeans?.Element(cbcNs + "ID")?.Value;
                string pymtCode = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Value;
                string pymtText = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Attribute("name")?.Value;
                string remitId = paymentMeans?.Element(cbcNs + "PaymentID")?.Value;
                string iban = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "ID")?.Value;
                string accName = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "Name")?.Value;
                string bicBranch = paymentMeans?.Element(cacNs + "PayeeFinancialAccount")?.Element(cbcNs + "FinancialInstitutionBranch")?.Element(cbcNs + "ID")?.Value;
                string pymtTerms = docElement.Element(cacNs + "PaymentTerms")?.Element(cbcNs + "Note")?.Value;

                var taxEx = docElement.Element(cacNs + "TaxExchangeRate");
                string srcCurr = taxEx?.Element(cbcNs + "SourceCurrencyCode")?.Value;
                string tgtCurr = taxEx?.Element(cbcNs + "TargetCurrencyCode")?.Value;
                double calcRate = 0.0;
                double.TryParse(taxEx?.Element(cbcNs + "CalculationRate")?.Value, out calcRate);

                if (string.IsNullOrWhiteSpace(srcCurr)) srcCurr = "AED";
                if (string.IsNullOrWhiteSpace(tgtCurr)) tgtCurr = "AED";
                if (calcRate == 0.0 && srcCurr.Equals(tgtCurr, StringComparison.OrdinalIgnoreCase)) calcRate = 1.0;

                string beneficiaryId = docElement.Element(cacNs + "BuyerCustomerParty")?
                                                .Element(cacNs + "Party")?
                                                .Element(cacNs + "PartyIdentification")?
                                                .Element(cbcNs + "ID")?.Value;
                string principalId = docElement.Element(cacNs + "AccountingSupplierParty")?
                                              .Element(cacNs + "Party")?
                                              .Element(cacNs + "PartyIdentification")?
                                              .Element(cbcNs + "ID")?.Value;

                var taxTotalEl = docElement.Element(cacNs + "TaxTotal");
                double taxTotalAmt = 0.0;
                double.TryParse(taxTotalEl?.Element(cbcNs + "TaxAmount")?.Value, out taxTotalAmt);

                var monetaryTotal = docElement.Element(cacNs + "LegalMonetaryTotal");
                double lineExt = 0.0, taxExcl = 0.0, taxIncl = 0.0;
                double allowTot = 0.0, chrgTot = 0.0, prepaid = 0.0;
                double rounding = 0.0, docTotal = 0.0;

                double.TryParse(monetaryTotal?.Element(cbcNs + "LineExtensionAmount")?.Value, out lineExt);
                double.TryParse(monetaryTotal?.Element(cbcNs + "TaxExclusiveAmount")?.Value, out taxExcl);
                double.TryParse(monetaryTotal?.Element(cbcNs + "TaxInclusiveAmount")?.Value, out taxIncl);
                double.TryParse(monetaryTotal?.Element(cbcNs + "AllowanceTotalAmount")?.Value, out allowTot);
                double.TryParse(monetaryTotal?.Element(cbcNs + "ChargeTotalAmount")?.Value, out chrgTot);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PrepaidAmount")?.Value, out prepaid);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PayableRoundingAmount")?.Value, out rounding);
                double.TryParse(monetaryTotal?.Element(cbcNs + "PayableAmount")?.Value, out docTotal);

                // Build Service Layer UDO Header Object (@TNX_INV_HDR)
                JObject oJson = new JObject();
                oJson["U_SenderId"] = senderId ?? "";
                oJson["U_SenderSch"] = senderSch ?? "";
                oJson["U_RecvId"] = receiverId ?? "";
                oJson["U_StdType"] = stdType ?? "";
                oJson["U_TypeVers"] = typeVers ?? "";
                oJson["U_InstId"] = instId ?? "";
                oJson["U_TYPE"] = !string.IsNullOrWhiteSpace(TenantContext.Current?.DocTypeCode)
                    ? TenantContext.Current.DocTypeCode.Trim()
                    : "AP";
                oJson["U_DocType"] = docType ?? "";
                oJson["U_CrtDate"] = crtDate ?? "";
                oJson["U_CustID"] = custID ?? "";
                oJson["U_ProfID"] = profID ?? "";
                oJson["U_ProfExec"] = profExec ?? "";
                oJson["U_InvNo"] = invNo ?? "";
                oJson["U_UUID"] = uuid ?? "";

                DateTime parsedDate;
                if (DateTime.TryParse(invDate, out parsedDate)) oJson["U_InvDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_InvTime"] = invTime ?? "";
                if (DateTime.TryParse(dueDate, out parsedDate)) oJson["U_DueDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_InvType"] = invType ?? "";
                oJson["U_Note"] = note ?? "";
                if (DateTime.TryParse(taxDate, out parsedDate)) oJson["U_TaxDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_CurrCode"] = currCode ?? "";
                oJson["U_TaxCurr"] = taxCurr ?? "";
                oJson["U_AcctCost"] = acctCost ?? "";
                oJson["U_BuyerRef"] = buyerRef ?? "";

                if (DateTime.TryParse(perStart, out parsedDate)) oJson["U_PerStart"] = parsedDate.ToString("yyyy-MM-dd");
                if (DateTime.TryParse(perEnd, out parsedDate)) oJson["U_PerEnd"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_PerDesc"] = perDesc ?? "";

                oJson["U_POref"] = poRef ?? "";
                oJson["U_SOref"] = soRef ?? "";
                oJson["U_DespatchRf"] = despatchRf ?? "";
                oJson["U_ReceiptRf"] = receiptRf ?? "";
                oJson["U_StateRf"] = stateRf ?? "";
                oJson["U_ProjRf"] = projRf ?? "";
                oJson["U_OrigRf"] = origRf ?? "";
                oJson["U_ContRf"] = contRf ?? "";

                ResolveEndpointAndScheme(supplierParticipantId, senderId, supEndpt, supEndSch, supVAT, out string resolvedSupEndSch, out string resolvedSupEndpt);
                ResolveEndpointAndScheme(customerParticipantId, receiverId, cstEndpt, cstEndSch, cstVAT, out string resolvedCstEndSch, out string resolvedCstEndpt);

                oJson["U_SupEndpt"] = ClampField(resolvedSupEndpt, 50);
                oJson["U_SupEndSch"] = ClampField(resolvedSupEndSch, 20);
                oJson["U_SupId"] = supId ?? "";
                oJson["U_SupTradNm"] = supTradNm ?? "";
                oJson["U_SupStrt"] = supStrt ?? "";
                oJson["U_SupStrt2"] = supStrt2 ?? "";
                oJson["U_SupCity"] = supCity ?? "";
                oJson["U_SupPost"] = supPost ?? "";
                oJson["U_SupSub"] = supSub ?? "";
                oJson["U_SupCtry"] = supCtry ?? "";
                oJson["U_SupVAT"] = supVAT ?? "";
                oJson["U_SupTaxSch"] = supTaxSch ?? "";
                oJson["U_SupName"] = supName ?? "";
                oJson["U_SupCmpId"] = ClampField(
                    ResolveSupplierPeppolId(supplierParticipantId, senderId, supEndSch, supEndpt, supCmpId, supVAT),
                    50);
                oJson["U_SupCntNm"] = supCntNm ?? "";
                oJson["U_SupCntPh"] = supCntPh ?? "";
                oJson["U_SupCntEm"] = supCntEm ?? "";

                oJson["U_CstEndpt"] = ClampField(resolvedCstEndpt, 50);
                oJson["U_CstEndSch"] = ClampField(resolvedCstEndSch, 20);
                oJson["U_CstId"] = cstId ?? "";
                oJson["U_CstTradNm"] = cstTradNm ?? "";
                oJson["U_CstStrt"] = cstStrt ?? "";
                oJson["U_CstStrt2"] = cstStrt2 ?? "";
                oJson["U_CstCity"] = cstCity ?? "";
                oJson["U_CstPost"] = cstPost ?? "";
                oJson["U_CstSub"] = cstSub ?? "";
                oJson["U_CstCtry"] = cstCtry ?? "";
                oJson["U_CstVAT"] = cstVAT ?? "";
                oJson["U_CstTaxSch"] = cstTaxSch ?? "";
                oJson["U_CstName"] = cstName ?? "";
                oJson["U_CstCmpId"] = cstCmpId ?? "";
                oJson["U_CstCntNm"] = cstCntNm ?? "";
                oJson["U_CstCntPh"] = cstCntPh ?? "";
                oJson["U_CstCntEm"] = cstCntEm ?? "";

                oJson["U_PayeeId"] = payeeId ?? "";
                oJson["U_PayeeName"] = payeeName ?? "";
                oJson["U_PayeeCmpId"] = payeeCmpId ?? "";

                if (DateTime.TryParse(actDelDate, out parsedDate)) oJson["U_ActDelDate"] = parsedDate.ToString("yyyy-MM-dd");
                oJson["U_DelLocId"] = delLocId ?? "";
                oJson["U_DelStrt"] = delStrt ?? "";
                oJson["U_DelCity"] = delCity ?? "";
                oJson["U_DelCtry"] = delCtry ?? "";

                oJson["U_PymtMeansId"] = pymtMeansId ?? "";
                oJson["U_PymtCode"] = pymtCode ?? "";
                oJson["U_PymtText"] = pymtText ?? "";
                oJson["U_RemitId"] = remitId ?? "";
                oJson["U_IBAN"] = iban ?? "";
                oJson["U_AccName"] = accName ?? "";
                oJson["U_BICBranch"] = bicBranch ?? "";
                oJson["U_PymtTerms"] = pymtTerms ?? "";

                oJson["U_SrcCurr"] = srcCurr ?? "";
                oJson["U_TgtCurr"] = tgtCurr ?? "";
                oJson["U_CalcRate"] = calcRate;
                oJson["U_TaxTotal"] = taxTotalAmt;

                oJson["U_LineExt"] = lineExt;
                oJson["U_TaxExcl"] = taxExcl;
                oJson["U_TaxIncl"] = taxIncl;
                oJson["U_AllowTot"] = allowTot;
                oJson["U_ChrgTot"] = chrgTot;
                oJson["U_Prepaid"] = prepaid;
                oJson["U_Rounding"] = rounding;
                oJson["U_DocTotal"] = docTotal;

                oJson["U_TransID"] = transactionId ?? "";
                if (string.IsNullOrWhiteSpace(oJson["U_UUID"]?.ToString()) && !string.IsNullOrWhiteSpace(uuidFallback))
                {
                    oJson["U_UUID"] = ClampField(uuidFallback, 50);
                }
                oJson["U_STATUS"] = docStatus ?? "";
                oJson["U_DOCSTATUS"] = DOCSTATUS1;
                if (!string.IsNullOrWhiteSpace(entryId)) oJson["U_RECONID"] = ClampField(entryId, 200);
                if (!string.IsNullOrWhiteSpace(reconSummary)) oJson["U_RECONSTS"] = ClampField(reconSummary, 200);
                if (!string.IsNullOrWhiteSpace(taxStatus)) oJson["U_XMLSTATUS"] = taxStatus.Trim();
                oJson["U_XML"] = xmlContent ?? "";
                oJson["U_Beneficiay"] = beneficiaryId ?? "";
                oJson["U_Principal"] = principalId ?? "";

                // Line items parsing: handles both <InvoiceLine> and <CreditNoteLine>
                JArray childLines = new JArray();
                var docLines = docElement.Elements(cacNs + "InvoiceLine")
                    .Concat(docElement.Elements(cacNs + "CreditNoteLine"));

                foreach (var line in docLines)
                {
                    JObject lineJson = new JObject();

                    string lineId = line.Element(cbcNs + "ID")?.Value;
                    string lineNote = line.Element(cbcNs + "Note")?.Value;

                    var quantityElement = line.Element(cbcNs + "InvoicedQuantity") 
                                       ?? line.Element(cbcNs + "CreditedQuantity");
                    double quantity = 0.0;
                    double.TryParse(quantityElement?.Value, out quantity);
                    string unitCode = quantityElement?.Attribute("unitCode")?.Value;

                    double lineTotal = 0.0;
                    double.TryParse(line.Element(cbcNs + "LineExtensionAmount")?.Value, out lineTotal);
                    string lineAcct = line.Element(cbcNs + "AccountingCost")?.Value;

                    var lineTaxEl = line.Element(cacNs + "ItemPriceExtension")?.Element(cacNs + "TaxTotal");
                    decimal lineTaxAmount = 0m;
                    string taxAmountText = lineTaxEl?.Element(cbcNs + "TaxAmount")?.Value;
                    if (!string.IsNullOrWhiteSpace(taxAmountText))
                    {
                        decimal.TryParse(taxAmountText.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out lineTaxAmount);
                    }

                    var linePer = line.Element(cacNs + "InvoicePeriod");
                    string linePerSt = linePer?.Element(cbcNs + "StartDate")?.Value;
                    string linePerEn = linePer?.Element(cbcNs + "EndDate")?.Value;

                    var itemElement = line.Element(cacNs + "Item");
                    string itemDesc = itemElement?.Element(cbcNs + "Description")?.Value;
                    string itemName = itemElement?.Element(cbcNs + "Name")?.Value;
                    string buyItemC = itemElement?.Element(cacNs + "BuyersItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string itemCode = itemElement?.Element(cacNs + "SellersItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string stdItemC = itemElement?.Element(cacNs + "StandardItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string srvAcctC = itemElement?.Element(cacNs + "AdditionalItemIdentification")?.Element(cbcNs + "ID")?.Value;
                    string originCt = itemElement?.Element(cacNs + "OriginCountry")?.Element(cbcNs + "IdentificationCode")?.Value;

                    var commClass = itemElement?.Element(cacNs + "CommodityClassification");
                    string natCode = commClass?.Element(cbcNs + "NatureCode")?.Value;
                    string itemClass = commClass?.Element(cbcNs + "ItemClassificationCode")?.Value;

                    var taxCategory = itemElement?.Element(cacNs + "ClassifiedTaxCategory");
                    string taxCode = taxCategory?.Element(cbcNs + "ID")?.Value;
                    double taxPct = 0.0;
                    double.TryParse(taxCategory?.Element(cbcNs + "Percent")?.Value, out taxPct);
                    string exemptCd = taxCategory?.Element(cbcNs + "TaxExemptionReasonCode")?.Value;
                    string exemptTxt = taxCategory?.Element(cbcNs + "TaxExemptionReason")?.Value;

                    var priceElement = line.Element(cacNs + "Price");
                    double price = 0.0;
                    double.TryParse(priceElement?.Element(cbcNs + "PriceAmount")?.Value, out price);
                    var baseQtyElement = priceElement?.Element(cacNs + "BaseQuantity");
                    double baseQty = 0.0;
                    double.TryParse(baseQtyElement?.Value, out baseQty);

                    var priceAllow = priceElement?.Element(cacNs + "AllowanceCharge");
                    double discAmt = 0.0;
                    double.TryParse(priceAllow?.Element(cbcNs + "Amount")?.Value, out discAmt);

                    lineJson["U_LineID"] = lineId ?? "";
                    lineJson["U_LineNote"] = lineNote ?? "";
                    lineJson["U_Quantity"] = quantity;
                    lineJson["U_UnitCode"] = unitCode ?? "";
                    lineJson["U_LineTotal"] = lineTotal;
                    lineJson["U_LineTax"] = new JValue(lineTaxAmount);
                    lineJson["U_LineAcct"] = lineAcct ?? "";

                    if (DateTime.TryParse(linePerSt, out parsedDate)) lineJson["U_LinePerSt"] = parsedDate.ToString("yyyy-MM-dd");
                    if (DateTime.TryParse(linePerEn, out parsedDate)) lineJson["U_LinePerEn"] = parsedDate.ToString("yyyy-MM-dd");

                    lineJson["U_ItemDesc"] = itemDesc ?? "";
                    lineJson["U_ItemName"] = itemName ?? "";
                    lineJson["U_BuyItemC"] = buyItemC ?? "";
                    lineJson["U_ItemCode"] = itemCode ?? "";
                    lineJson["U_StdItemC"] = stdItemC ?? "";
                    lineJson["U_SrvAcctC"] = srvAcctC ?? "";
                    lineJson["U_OriginCt"] = originCt ?? "";
                    lineJson["U_NatCode"] = natCode ?? "";
                    lineJson["U_ItemClass"] = itemClass ?? "";
                    lineJson["U_TaxCode"] = taxCode ?? "";
                    lineJson["U_TaxPct"] = taxPct;
                    lineJson["U_ExemptCd"] = exemptCd ?? "";
                    lineJson["U_ExemptTxt"] = exemptTxt ?? "";
                    lineJson["U_Price"] = price;
                    lineJson["U_BaseQty"] = baseQty;
                    lineJson["U_DiscAmt"] = discAmt;
                    lineJson["U_GrossPr"] = 0.0;

                    childLines.Add(lineJson);
                }

                string childCollectionName = !string.IsNullOrWhiteSpace(TenantContext.Current?.ChildCollection)
                    ? TenantContext.Current.ChildCollection
                    : "TNX_INV_DTLCollection";
                oJson[childCollectionName] = childLines;

                // Final duplicate check before POST
                if (IsDocumentDuplicate(instId) || IsDocumentDuplicate(transactionId))
                {
                    string skipMsg = $"Skipping UDO creation for InstId '{instId}', TransID '{transactionId}' - Already exists in SAP UDO (@TNX_INV_HDR).";
                    await WriteLogToFileAsync(transactionId, "WARNING", skipMsg);
                    return false;
                }

                return await PostJsonToServiceLayer(oJson, transactionId, invType);
            }
            catch (Exception ex)
            {
                string generalErrMsg = "Error mapping TronStride XML data and posting to SAP Business One Service Layer: " + ex.Message;
                await WriteLogToFileAsync(transactionId, "ERROR", generalErrMsg);
                throw new Exception(generalErrMsg, ex);
            }
        }

        private Task<bool> PostJsonToServiceLayer(JObject oJson, string transactionId, string invType)
        {
            return SendJsonToServiceLayer(oJson, transactionId, invType, "POST", null);
        }

        private Task<bool> PatchUdoFieldsToServiceLayer(int docEntry, JObject patchFields, string transactionId)
        {
            return SendJsonToServiceLayer(patchFields, transactionId, "PATCH", "PATCH", docEntry);
        }

        private CookieContainer GetOrLoginServiceLayerCookies(
            string serviceLayerUrl,
            string companyDb,
            string serviceUser,
            string servicePassword,
            string transactionId,
            bool forceRefresh)
        {
            string sessionKey = $"{serviceLayerUrl}|{companyDb}|{serviceUser}";
            if (!forceRefresh &&
                _slSessionCache.TryGetValue(sessionKey, out CachedSlSession existing) &&
                existing?.Cookies != null &&
                DateTime.UtcNow < existing.ExpiresUtc)
            {
                return existing.Cookies;
            }

            object loginLock = _slLoginLocks.GetOrAdd(sessionKey, _ => new object());
            lock (loginLock)
            {
                if (!forceRefresh &&
                    _slSessionCache.TryGetValue(sessionKey, out CachedSlSession rechecked) &&
                    rechecked?.Cookies != null &&
                    DateTime.UtcNow < rechecked.ExpiresUtc)
                {
                    return rechecked.Cookies;
                }

                string loginUrl = serviceLayerUrl + "Login";
                var dicLoginUser = new Dictionary<string, string>
                {
                    { "CompanyDB", companyDb },
                    { "UserName", serviceUser },
                    { "Password", servicePassword }
                };
                string loginJsonString = JsonConvert.SerializeObject(dicLoginUser);

                Exception lastEx = null;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        var container = new CookieContainer();
                        var loginRequest = (HttpWebRequest)WebRequest.Create(loginUrl);
                        loginRequest.ContentType = "application/json";
                        loginRequest.Method = "POST";
                        loginRequest.CookieContainer = container;
                        loginRequest.ProtocolVersion = HttpVersion.Version10;

                        using (var sw = new StreamWriter(loginRequest.GetRequestStream()))
                        {
                            sw.Write(loginJsonString);
                            sw.Flush();
                        }

                        using (var loginResponse = (HttpWebResponse)loginRequest.GetResponse())
                        {
                            Uri slUri = new Uri(serviceLayerUrl);
                            string[] setCookieHeaders = loginResponse.Headers.GetValues("Set-Cookie");
                            if (setCookieHeaders != null)
                            {
                                foreach (string headerVal in setCookieHeaders)
                                {
                                    if (string.IsNullOrWhiteSpace(headerVal)) continue;
                                    try
                                    {
                                        container.SetCookies(slUri, headerVal);
                                    }
                                    catch { }
                                }
                            }
                        }

                        _slSessionCache[sessionKey] = new CachedSlSession
                        {
                            Cookies = container,
                            ExpiresUtc = DateTime.UtcNow.AddMinutes(20)
                        };
                        return container;
                    }
                    catch (WebException ex)
                    {
                        string errRespBody = string.Empty;
                        if (ex.Response != null)
                        {
                            using (var sr = new StreamReader(ex.Response.GetResponseStream()))
                            {
                                errRespBody = sr.ReadToEnd();
                            }
                        }

                        bool isTransientSaml = (ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.InternalServerError ||
                                               errRespBody.IndexOf("SAML", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (attempt == 0 && isTransientSaml)
                        {
                            Thread.Sleep(500);
                            continue;
                        }

                        string loginErrMsg = "Service Layer Login Failed: " + ex.Message + " | Response: " + errRespBody;
                        lastEx = new Exception(loginErrMsg);
                        break;
                    }
                }

                _slSessionCache.TryRemove(sessionKey, out _);
                if (lastEx != null)
                {
                    WriteLogToFileAsync(transactionId, "ERROR", lastEx.Message).GetAwaiter().GetResult();
                    throw lastEx;
                }

                throw new Exception("Service Layer Login Failed.");
            }
        }

        private async Task<bool> SendJsonToServiceLayer(JObject oJson, string transactionId, string invType, string httpMethod, int? patchDocEntry)
        {
            string serviceLayerUrl = GetServiceLayerUrl();
            if (!serviceLayerUrl.EndsWith("/")) serviceLayerUrl += "/";

            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) => true;

            string companyDb = GetCompanyDb();
            string serviceUser = GetSapUser();
            string servicePassword = GetSapPassword();

            CookieContainer cookieContainer = GetOrLoginServiceLayerCookies(
                serviceLayerUrl, companyDb, serviceUser, servicePassword, transactionId, forceRefresh: false);

            // POST or PATCH UDO to Service Layer (with 401 session refresh retry)
            string targetUdo = TenantContext.Current?.UdoEndpoint ?? "TNX_INV_UDO";
            string udoUrl = patchDocEntry.HasValue
                ? $"{serviceLayerUrl}{targetUdo}({patchDocEntry.Value})"
                : $"{serviceLayerUrl}{targetUdo}";
            string jsonText = oJson.ToString(Formatting.None);
            string effectiveMethod = string.IsNullOrWhiteSpace(httpMethod) ? "POST" : httpMethod;

            string responseText = string.Empty;
            for (int udoAttempt = 0; udoAttempt < 2; udoAttempt++)
            {
                var udoRequest = (HttpWebRequest)WebRequest.Create(udoUrl);
                udoRequest.ContentType = "application/json";
                udoRequest.Method = effectiveMethod;
                udoRequest.CookieContainer = cookieContainer;
                udoRequest.ProtocolVersion = HttpVersion.Version10;

                using (var sw = new StreamWriter(udoRequest.GetRequestStream()))
                {
                    sw.Write(jsonText);
                    sw.Flush();
                }

                try
                {
                    using (var udoResponse = (HttpWebResponse)udoRequest.GetResponse())
                    using (var sr = new StreamReader(udoResponse.GetResponseStream()))
                    {
                        responseText = sr.ReadToEnd();
                    }
                    break;
                }
                catch (WebException ex)
                {
                    if (udoAttempt == 0 && (ex.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        cookieContainer = GetOrLoginServiceLayerCookies(
                            serviceLayerUrl, companyDb, serviceUser, servicePassword, transactionId, forceRefresh: true);
                        continue;
                    }

                    string errRespBody = string.Empty;
                    if (ex.Response != null)
                    {
                        using (var sr = new StreamReader(ex.Response.GetResponseStream()))
                        {
                            errRespBody = sr.ReadToEnd();
                        }
                    }
                    string udoErrMsg = $"Service Layer UDO {effectiveMethod} Failed: " + ex.Message + " | Response: " + errRespBody;
                    await WriteLogToFileAsync(transactionId, "ERROR", udoErrMsg);
                    throw new Exception(udoErrMsg);
                }
            }

            if (string.Equals(effectiveMethod, "PATCH", StringComparison.OrdinalIgnoreCase))
            {
                await WriteLogToFileAsync(transactionId, "INFO", $"[TRONSTRIDE] UDO patched successfully (DocEntry: {patchDocEntry}).");
                return true;
            }

            JObject responseObject = JObject.Parse(responseText);
            string createdCode = responseObject["DocEntry"]?.ToString()
                              ?? responseObject["Code"]?.ToString()
                              ?? responseObject["DocNum"]?.ToString()
                              ?? "";

            await WriteLogToFileAsync(transactionId, "SUCCESS", $"[TRONSTRIDE] UDO created successfully. DocEntry/Code: {createdCode} (DocType: {invType})");
            return true;
        }

        public async Task<bool> ReconcileOrSaveOutboundARInvoice(JObject doc)
        {
            if (doc == null) return false;

            string entryId = doc["id"]?.ToString();
            string documentId = doc["documentId"]?.ToString() ?? doc["invoiceRef"]?.ToString() ?? entryId;
            string invoiceRef = doc["invoiceRef"]?.ToString() ?? documentId;
            string uuid = doc["invoiceUuid"]?.ToString() ?? "";
            string status = doc["status"]?.ToString() ?? "DRAFT";
            string taxStatus = doc["taxStatus"]?.ToString() ?? "NOT_INITIATED";
            string typeCode = doc["invoiceTypeCode"]?.ToString() ?? "380";
            string issueDate = doc["issueDate"]?.ToString();
            string dueDate = doc["paymentDueDate"]?.ToString();
            string note = doc["noteEN"]?.ToString() ?? "";
            string currencyCode = doc["documentCurrencyCode"]?.ToString() ?? "AED";
            string sellerName = doc["sellerName"]?.ToString() ?? "";
            string sellerVat = doc["sellerVatTrn"]?.ToString() ?? "";
            string buyerName = doc["buyerName"]?.ToString() ?? "";
            string buyerVat = doc["buyerVatTrn"]?.ToString() ?? "";
            string supplierParticipantId = doc["supplierParticipantId"]?.ToString() ?? "";
            string customerParticipantId = doc["customerParticipantId"]?.ToString() ?? "";
            string buyerRef = doc["buyerReference"]?.ToString() ?? "";
            string errorLog = EnrichValidationErrorIfNeeded(entryId, status, doc["errorLog"]?.ToString());

            double docTotal = 0.0, taxAmount = 0.0, lineExt = 0.0;
            double.TryParse(doc["payableAmount"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out docTotal);
            if (docTotal == 0.0) double.TryParse(doc["totalIncludingTax"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out docTotal);
            double.TryParse(doc["taxAmount"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out taxAmount);
            double.TryParse(doc["lineExtensionTotal"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out lineExt);

            // 1. Reconcile against SAP Marketing Document (OINV / ORIN)
            var sapMatch = ReconcileWithSapMarketingDocument("AR", doc);
            string reconSummary = BuildReconciliationSummary(status, taxStatus, errorLog, sapMatch.MatchStatus, sapMatch.Variance);

            // 2. Check if invoice already exists in @TNX_INV_HDR (scoped to AR)
            int existingDocEntry = GetExistingDocEntry(documentId, invoiceRef, entryId, "AR", uuid);

            if (existingDocEntry > 0)
            {
                return await ReconcileExistingUdoDocument(existingDocEntry, "AR", documentId, entryId, status, taxStatus, reconSummary, uuid, supplierParticipantId, customerParticipantId);
            }
            else
            {
                // INSERT: Create record in @TNX_INV_HDR & @TNX_INV_DTL using Service Layer
                try
                {
                    JObject oJson = new JObject();
                    oJson["U_InvNo"] = invoiceRef ?? documentId;
                    oJson["U_TransID"] = documentId;
                    oJson["U_InstId"] = entryId;
                    if (!string.IsNullOrWhiteSpace(uuid)) oJson["U_UUID"] = ClampField(uuid, 50);
                    oJson["U_DocType"] = typeCode == "381" ? "CreditNote" : "Invoice";
                    oJson["U_TYPE"] = "AR";
                    oJson["U_InvType"] = typeCode;
                    oJson["U_STATUS"] = status;
                    oJson["U_RECONSTS"] = ClampField(reconSummary, 200);
                    oJson["U_RECONID"] = ClampField(entryId ?? "", 200);
                    oJson["U_DOCSTATUS"] = "SUCCESS";
                    oJson["U_XMLSTATUS"] = taxStatus;

                    if (DateTime.TryParse(issueDate, out DateTime parsedIssue))
                        oJson["U_InvDate"] = parsedIssue.ToString("yyyy-MM-dd");
                    if (DateTime.TryParse(dueDate, out DateTime parsedDue))
                        oJson["U_DueDate"] = parsedDue.ToString("yyyy-MM-dd");

                    oJson["U_Note"] = note ?? "";
                    oJson["U_CurrCode"] = currencyCode;
                    oJson["U_BuyerRef"] = buyerRef ?? "";
                    oJson["U_SupName"] = sellerName ?? "";
                    oJson["U_SupVAT"] = sellerVat ?? "";
                    ResolveEndpointAndScheme(supplierParticipantId, null, null, null, sellerVat, out string arSupSch, out string arSupEndpt);
                    oJson["U_SupEndpt"] = ClampField(arSupEndpt, 50);
                    oJson["U_SupEndSch"] = ClampField(arSupSch, 20);
                    oJson["U_SupCmpId"] = ClampField(
                        ResolveSupplierPeppolId(supplierParticipantId, null, null, null, null, sellerVat),
                        50);
                    ResolveEndpointAndScheme(customerParticipantId, null, null, null, buyerVat, out string arCstSch, out string arCstEndpt);
                    oJson["U_CstEndpt"] = ClampField(arCstEndpt, 50);
                    oJson["U_CstEndSch"] = ClampField(arCstSch, 20);
                    oJson["U_CstName"] = buyerName ?? "";
                    oJson["U_CstVAT"] = buyerVat ?? "";
                    oJson["U_DocTotal"] = docTotal;
                    oJson["U_TaxTotal"] = taxAmount;
                    oJson["U_LineExt"] = lineExt;

                    // Child Lines
                    JArray childLines = new JArray();
                    if (doc["lines"] is JArray linesArr)
                    {
                        int lineNum = 1;
                        foreach (JObject line in linesArr)
                        {
                            JObject lineJson = new JObject();
                            lineJson["U_LineID"] = lineNum.ToString();
                            lineJson["U_ItemDesc"] = line["itemDescription"]?.ToString() ?? line["itemName"]?.ToString() ?? "";
                            lineJson["U_ItemName"] = line["itemName"]?.ToString() ?? "";
                            lineJson["U_ItemCode"] = line["sellerItemId"]?.ToString() ?? "";
                            lineJson["U_Quantity"] = line["quantity"]?.Value<double>() ?? 1.0;
                            lineJson["U_UnitCode"] = line["quantityUom"]?.ToString() ?? "H87";
                            lineJson["U_Price"] = line["unitPrice"]?.Value<double>() ?? 0.0;
                            lineJson["U_LineTotal"] = line["lineNetAmount"]?.Value<double>() ?? 0.0;
                            lineJson["U_TaxPct"] = line["taxRatePercent"]?.Value<double>() ?? 5.0;
                            lineJson["U_TaxCode"] = line["taxCategory"]?.ToString() ?? "S";
                            lineJson["U_LineTax"] = line["lineTaxAmount"]?.Value<double>() ?? 0.0;
                            childLines.Add(lineJson);
                            lineNum++;
                        }
                    }
                    string childCollectionName = !string.IsNullOrWhiteSpace(TenantContext.Current?.ChildCollection)
                        ? TenantContext.Current.ChildCollection
                        : "TNX_INV_DTLCollection";
                    oJson[childCollectionName] = childLines;

                    string outboundXml = GetDocumentXmlStream(entryId, "outbound_sent");
                    if (!string.IsNullOrWhiteSpace(outboundXml) && !outboundXml.Contains("<errorKey>"))
                    {
                        oJson["U_XML"] = outboundXml;
                    }

                    bool saved = await PostJsonToServiceLayer(oJson, documentId, typeCode);
                    if (saved)
                    {
                        string succMsg = $"[SUCCESS] Created AR Invoice '{documentId}' (ID: {entryId}, Status: {status}, {sapMatch.MatchStatus}) in SAP UDO (@TNX_INV_HDR).";
                        await WriteLogToFileAsync(documentId, "SUCCESS", succMsg);
                        return true;
                    }
                    else
                    {
                        string failMsg = $"Failed to create AR Invoice '{documentId}' in SAP UDO.";
                        await WriteLogToFileAsync(documentId, "ERROR", failMsg);
                        return false;
                    }
                }
                catch (Exception exCreate)
                {
                    string errLog = $"Error creating AR Invoice '{documentId}': {exCreate.Message}";
                    await WriteLogToFileAsync(documentId, "ERROR", errLog);
                    return false;
                }
            }
        }

        internal static string ClampField(string value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string trimmed = value.Trim();
            return trimmed.Length > maxLength ? trimmed.Substring(0, maxLength) : trimmed;
        }

        internal static string ResolveSupplierPeppolId(
            string supplierParticipantId,
            string sbdhSenderId,
            string supEndSch,
            string supEndpt,
            string supCmpId,
            string supVat)
        {
            if (!string.IsNullOrWhiteSpace(supplierParticipantId))
            {
                return supplierParticipantId.Trim();
            }
            if (!string.IsNullOrWhiteSpace(sbdhSenderId))
            {
                return sbdhSenderId.Trim();
            }

            string trimmedVat = supVat?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(supEndpt))
            {
                string ep = supEndpt.Trim();
                if (!string.Equals(ep, trimmedVat, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(supEndSch) && !ep.Contains(":"))
                    {
                        return $"{supEndSch.Trim()}:{ep}";
                    }
                    return ep;
                }
            }

            if (!string.IsNullOrWhiteSpace(supCmpId))
            {
                string cmp = supCmpId.Trim();
                if (!string.Equals(cmp, trimmedVat, StringComparison.OrdinalIgnoreCase))
                {
                    return cmp;
                }
            }

            return string.Empty;
        }

        internal static void ResolveEndpointAndScheme(
            string participantId,
            string sbdhPartyId,
            string rawEndpt,
            string rawScheme,
            string partyVat,
            out string scheme,
            out string endpoint)
        {
            string trimmedVat = partyVat?.Trim() ?? string.Empty;
            string ep = rawEndpt?.Trim() ?? string.Empty;
            string sch = rawScheme?.Trim() ?? string.Empty;
            bool rawIsVat = !string.IsNullOrEmpty(ep) && !string.IsNullOrEmpty(trimmedVat) &&
                            string.Equals(ep, trimmedVat, StringComparison.OrdinalIgnoreCase);

            string chosen;
            if (!string.IsNullOrWhiteSpace(participantId))
            {
                chosen = participantId.Trim();
            }
            else if (!string.IsNullOrEmpty(ep) && !rawIsVat)
            {
                chosen = ep;
            }
            else if (!string.IsNullOrWhiteSpace(sbdhPartyId))
            {
                chosen = sbdhPartyId.Trim();
            }
            else
            {
                chosen = ep;
            }

            int colonIdx = chosen.IndexOf(':');
            if (colonIdx > 0 && colonIdx < chosen.Length - 1)
            {
                scheme = chosen.Substring(0, colonIdx).Trim();
                endpoint = chosen.Substring(colonIdx + 1).Trim();
            }
            else
            {
                scheme = sch;
                endpoint = chosen;
            }
        }

        internal static string ResolveSapTargetTable(string direction, string invoiceTypeCode)
        {
            bool isCreditNote = string.Equals(invoiceTypeCode?.Trim(), "381", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(direction?.Trim(), "AP", StringComparison.OrdinalIgnoreCase))
            {
                return isCreditNote ? "ORPC" : "OPCH";
            }
            return isCreditNote ? "ORIN" : "OINV";
        }

        internal static void EvaluateSapFinancialMatch(
            decimal portalTotal,
            decimal sapTotal,
            out string matchStatus,
            out decimal variance)
        {
            variance = Math.Round(portalTotal - sapTotal, 2, MidpointRounding.AwayFromZero);
            if (Math.Abs(variance) <= 0.01m)
            {
                variance = 0m;
                matchStatus = "MATCHED";
            }
            else
            {
                matchStatus = $"VARIANCE({variance.ToString("0.##", CultureInfo.InvariantCulture)})";
            }
        }

        internal static string BuildReconciliationSummary(
            string portalStatus,
            string taxStatus,
            string errorLog,
            string sapMatchStatus,
            decimal? variance)
        {
            string st = string.IsNullOrWhiteSpace(portalStatus) ? "UNKNOWN" : portalStatus.Trim();
            string tx = string.IsNullOrWhiteSpace(taxStatus) ? "NOT_INITIATED" : taxStatus.Trim();
            var parts = new List<string> { $"STATUS: {st}", $"Tax: {tx}" };

            if (!string.IsNullOrWhiteSpace(sapMatchStatus))
            {
                parts.Add($"SAP: {sapMatchStatus.Trim()}");
            }
            if (!string.IsNullOrWhiteSpace(errorLog))
            {
                parts.Add($"ERR: {ClampField(errorLog, 80)}");
            }

            return ClampField(string.Join(" | ", parts), 200);
        }

        private string EnrichValidationErrorIfNeeded(string entryId, string status, string existingErrorLog)
        {
            if (!string.IsNullOrWhiteSpace(existingErrorLog)) return existingErrorLog.Trim();
            if (string.Equals(status, "VALIDATION_FAILED", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "REJECTED", StringComparison.OrdinalIgnoreCase))
            {
                return GetDocumentValidationErrorsSummary(entryId);
            }
            return string.Empty;
        }

        private sealed class SapMatchOutcome
        {
            public string MatchStatus { get; set; } = "NOT_POSTED";
            public decimal? Variance { get; set; }
            public int? SapDocEntry { get; set; }
            public string SapTable { get; set; }
        }

        private SapMatchOutcome ReconcileWithSapMarketingDocument(string direction, JObject portalDoc)
        {
            var outcome = new SapMatchOutcome();
            string connStr = GetHanaConnectionString();
            if (string.IsNullOrEmpty(connStr) || portalDoc == null) return outcome;

            string entryId = portalDoc["id"]?.ToString()?.Trim() ?? "";
            string documentId = portalDoc["documentId"]?.ToString()?.Trim()
                             ?? portalDoc["invoiceRef"]?.ToString()?.Trim()
                             ?? entryId;
            string invoiceRef = portalDoc["invoiceRef"]?.ToString()?.Trim() ?? documentId;
            string uuid = portalDoc["invoiceUuid"]?.ToString()?.Trim() ?? "";
            string status = portalDoc["status"]?.ToString()?.Trim() ?? "";
            string taxStatus = portalDoc["taxStatus"]?.ToString()?.Trim() ?? "";
            string typeCode = portalDoc["invoiceTypeCode"]?.ToString()?.Trim() ?? "380";
            string targetTable = ResolveSapTargetTable(direction, typeCode);

            decimal portalTotal = 0m;
            if (!decimal.TryParse(portalDoc["payableAmount"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out portalTotal) || portalTotal == 0m)
            {
                decimal.TryParse(portalDoc["totalIncludingTax"]?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out portalTotal);
            }

            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    int sapDocEntry = 0;
                    decimal sapTotal = 0m;
                    string existingUuid = "";

                    // 1. Prefer exact UUID match
                    if (!string.IsNullOrWhiteSpace(uuid))
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, $@"SELECT TOP 1 ""DocEntry"", ""DocTotal"", COALESCE(""U_UUID"", '') FROM ""{targetTable}"" WHERE UPPER(TRIM(""U_UUID"")) = UPPER(?)");
                            HanaConnectionFactory.AddParameter(cmd, "pUuid", uuid);
                            using (var r = cmd.ExecuteReader())
                            {
                                if (r.Read())
                                {
                                    sapDocEntry = Convert.ToInt32(r.GetValue(0));
                                    decimal.TryParse(Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out sapTotal);
                                    existingUuid = Convert.ToString(r.GetValue(2), CultureInfo.InvariantCulture)?.Trim() ?? "";
                                }
                            }
                        }
                    }

                    // 2. Fallback match on DocNum (exact number) or NumAtCard (reference)
                    if (sapDocEntry == 0 && (!string.IsNullOrWhiteSpace(documentId) || !string.IsNullOrWhiteSpace(invoiceRef)))
                    {
                        string numKey = !string.IsNullOrWhiteSpace(documentId) ? documentId : invoiceRef;
                        string altKey = !string.IsNullOrWhiteSpace(invoiceRef) ? invoiceRef : numKey;
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, $@"SELECT TOP 1 ""DocEntry"", ""DocTotal"", COALESCE(""U_UUID"", '') FROM ""{targetTable}""
                                                 WHERE CAST(""DocNum"" AS NVARCHAR(50)) = ?
                                                    OR UPPER(TRIM(""NumAtCard"")) = UPPER(?)
                                                    OR UPPER(TRIM(""NumAtCard"")) = UPPER(?)");
                            HanaConnectionFactory.AddParameter(cmd, "p1", numKey);
                            HanaConnectionFactory.AddParameter(cmd, "p2", numKey);
                            HanaConnectionFactory.AddParameter(cmd, "p3", altKey);
                            using (var r = cmd.ExecuteReader())
                            {
                                if (r.Read())
                                {
                                    sapDocEntry = Convert.ToInt32(r.GetValue(0));
                                    decimal.TryParse(Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out sapTotal);
                                    existingUuid = Convert.ToString(r.GetValue(2), CultureInfo.InvariantCulture)?.Trim() ?? "";
                                }
                            }
                        }
                    }

                    if (sapDocEntry <= 0)
                    {
                        return outcome;
                    }

                    EvaluateSapFinancialMatch(portalTotal, sapTotal, out string matchStatus, out decimal variance);
                    outcome.SapTable = targetTable;
                    outcome.SapDocEntry = sapDocEntry;
                    outcome.MatchStatus = matchStatus;
                    outcome.Variance = variance;

                    string sapReconText = BuildReconciliationSummary(status, taxStatus, null, $"{targetTable}#{sapDocEntry}:{matchStatus}", variance);
                    string resolvedUuid = !string.IsNullOrWhiteSpace(existingUuid) ? existingUuid : uuid;

                    using (var upd = conn.CreateCommand())
                    {
                        upd.CommandText = HanaConnectionFactory.AdaptSql(conn, $@"UPDATE ""{targetTable}""
                                             SET ""U_RECONID"" = ?,
                                                 ""U_RECONSTS"" = ?,
                                                 ""U_STATUS"" = ?,
                                                 ""U_UUID"" = ?
                                             WHERE ""DocEntry"" = ?");
                        HanaConnectionFactory.AddParameter(upd, "p1", ClampField(entryId, 200));
                        HanaConnectionFactory.AddParameter(upd, "p2", ClampField(sapReconText, 200));
                        HanaConnectionFactory.AddParameter(upd, "p3", ClampField(status, 254));
                        HanaConnectionFactory.AddParameter(upd, "p4", ClampField(resolvedUuid, 254));
                        HanaConnectionFactory.AddParameter(upd, "p5", sapDocEntry);
                        upd.ExecuteNonQuery();
                    }

                    WriteLogToFileAsync(documentId, "INFO",
                        $"[SAP_RECONCILED] {direction} Doc '{documentId}' matched {targetTable} DocEntry={sapDocEntry}: {matchStatus}").GetAwaiter().GetResult();
                }
            }
            catch (Exception ex)
            {
                WriteLogToFileAsync(documentId, "WARNING", $"SAP {targetTable} reconciliation check failed for '{documentId}': {ex.Message}").GetAwaiter().GetResult();
            }

            return outcome;
        }

        private async Task<bool> ReconcileExistingUdoDocument(
            int existingDocEntry,
            string direction,
            string documentId,
            string entryId,
            string status,
            string taxStatus,
            string reconSummary,
            string uuid,
            string supplierParticipantId = null,
            string customerParticipantId = null)
        {
            bool needsXmlBackfill = false;
            try
            {
                string connStr = GetHanaConnectionString();
                if (!string.IsNullOrEmpty(connStr))
                {
                    using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                    {
                        conn.Open();
                        string peppolId = ClampField(supplierParticipantId, 50);
                        ResolveEndpointAndScheme(supplierParticipantId, null, null, null, null, out string supEndSchRaw, out string supEndptRaw);
                        ResolveEndpointAndScheme(customerParticipantId, null, null, null, null, out string cstEndSchRaw, out string cstEndptRaw);
                        string supEndpt = ClampField(supEndptRaw, 50);
                        string supEndSch = ClampField(supEndSchRaw, 20);
                        string cstEndpt = ClampField(cstEndptRaw, 50);
                        string cstEndSch = ClampField(cstEndSchRaw, 20);
                        string updateSql = @"UPDATE ""@TNX_INV_HDR""
                                             SET ""U_TYPE"" = ?,
                                                 ""U_STATUS"" = ?,
                                                 ""U_RECONSTS"" = ?,
                                                 ""U_RECONID"" = ?,
                                                 ""U_XMLSTATUS"" = ?,
                                                 ""U_UUID"" = CASE WHEN COALESCE(TRIM(""U_UUID""), '') = '' THEN ? ELSE ""U_UUID"" END,
                                                 ""U_SupCmpId"" = CASE WHEN ? <> '' THEN ? ELSE ""U_SupCmpId"" END,
                                                 ""U_SupEndpt"" = CASE WHEN ? <> '' THEN ? ELSE ""U_SupEndpt"" END,
                                                 ""U_SupEndSch"" = CASE WHEN ? <> '' THEN ? ELSE ""U_SupEndSch"" END,
                                                 ""U_CstEndpt"" = CASE WHEN ? <> '' THEN ? ELSE ""U_CstEndpt"" END,
                                                 ""U_CstEndSch"" = CASE WHEN ? <> '' THEN ? ELSE ""U_CstEndSch"" END
                                             WHERE ""DocEntry"" = ?";
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, updateSql);
                            HanaConnectionFactory.AddParameter(cmd, "p1", ClampField(direction, 15));
                            HanaConnectionFactory.AddParameter(cmd, "p2", status ?? "");
                            HanaConnectionFactory.AddParameter(cmd, "p3", ClampField(reconSummary, 200));
                            HanaConnectionFactory.AddParameter(cmd, "p4", ClampField(entryId ?? "", 200));
                            HanaConnectionFactory.AddParameter(cmd, "p5", taxStatus ?? "");
                            HanaConnectionFactory.AddParameter(cmd, "p6", ClampField(uuid ?? "", 50));
                            HanaConnectionFactory.AddParameter(cmd, "p7", peppolId);
                            HanaConnectionFactory.AddParameter(cmd, "p8", peppolId);
                            HanaConnectionFactory.AddParameter(cmd, "p9", supEndpt);
                            HanaConnectionFactory.AddParameter(cmd, "p10", supEndpt);
                            HanaConnectionFactory.AddParameter(cmd, "p11", supEndSch);
                            HanaConnectionFactory.AddParameter(cmd, "p12", supEndSch);
                            HanaConnectionFactory.AddParameter(cmd, "p13", cstEndpt);
                            HanaConnectionFactory.AddParameter(cmd, "p14", cstEndpt);
                            HanaConnectionFactory.AddParameter(cmd, "p15", cstEndSch);
                            HanaConnectionFactory.AddParameter(cmd, "p16", cstEndSch);
                            HanaConnectionFactory.AddParameter(cmd, "p17", existingDocEntry);
                            cmd.ExecuteNonQuery();
                        }

                        using (var xmlCheck = conn.CreateCommand())
                        {
                            xmlCheck.CommandText = HanaConnectionFactory.AdaptSql(conn, @"SELECT CASE WHEN (""U_XML"" IS NULL OR LENGTH(""U_XML"") = 0) THEN 1 ELSE 0 END FROM ""@TNX_INV_HDR"" WHERE ""DocEntry"" = ?");
                            HanaConnectionFactory.AddParameter(xmlCheck, "pDoc", existingDocEntry);
                            object res = xmlCheck.ExecuteScalar();
                            needsXmlBackfill = res != null && Convert.ToInt32(res) == 1;
                        }
                    }
                }

                if (needsXmlBackfill && !string.IsNullOrWhiteSpace(entryId))
                {
                    string fileName = string.Equals(direction, "AR", StringComparison.OrdinalIgnoreCase) ? "outbound_sent" : "inbound_receive";
                    string xml = GetDocumentXmlStream(entryId, fileName);
                    if (!string.IsNullOrWhiteSpace(xml) && !xml.Contains("<errorKey>"))
                    {
                        try
                        {
                            await PatchUdoFieldsToServiceLayer(existingDocEntry, new JObject { ["U_XML"] = xml }, documentId);
                        }
                        catch (Exception exXml)
                        {
                            await WriteLogToFileAsync(documentId, "WARNING", $"Unable to backfill U_XML for DocEntry {existingDocEntry}: {exXml.Message}");
                        }
                    }
                }

                string reconLog = $"[RECONCILED] {direction} Document '{documentId}' (DocEntry: {existingDocEntry}, ID: {entryId}): {reconSummary}";
                await WriteLogToFileAsync(documentId, "SUCCESS", reconLog);
                return true;
            }
            catch (Exception exRecon)
            {
                string errLog = $"Error reconciling {direction} Document '{documentId}' (DocEntry: {existingDocEntry}): {exRecon.Message}";
                await WriteLogToFileAsync(documentId, "ERROR", errLog);
                return false;
            }
        }

        private int GetExistingDocEntry(string documentId, string invoiceRef, string entryId, string docType = null, string uuid = null)
        {
            string connStr = GetHanaConnectionString();
            if (string.IsNullOrEmpty(connStr)) return 0;
            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string invNoParam = !string.IsNullOrWhiteSpace(invoiceRef) ? invoiceRef.Trim() : (!string.IsNullOrWhiteSpace(documentId) ? documentId.Trim() : "__NONE__");
                    string transParam = !string.IsNullOrWhiteSpace(documentId) ? documentId.Trim() : "__NONE__";
                    string entryParam = !string.IsNullOrWhiteSpace(entryId) ? entryId.Trim() : "__NONE__";
                    string uuidParam = !string.IsNullOrWhiteSpace(uuid) ? uuid.Trim() : "__NONE__";

                    string typeClause = "";
                    bool filterByType = !string.IsNullOrWhiteSpace(docType);
                    if (filterByType)
                    {
                        typeClause = string.Equals(docType.Trim(), "AP", StringComparison.OrdinalIgnoreCase)
                            ? @"(UPPER(TRIM(""U_TYPE"")) = 'AP' OR COALESCE(TRIM(""U_TYPE""), '') = '') AND "
                            : @"UPPER(TRIM(""U_TYPE"")) = UPPER(?) AND ";
                    }

                    string sql = $@"SELECT TOP 1 ""DocEntry"" FROM ""@TNX_INV_HDR""
                                   WHERE {typeClause}
                                     (UPPER(TRIM(""U_InvNo"")) = UPPER(?)
                                      OR UPPER(TRIM(""U_TransID"")) = UPPER(?)
                                      OR UPPER(TRIM(""U_InstId"")) = UPPER(?)
                                      OR UPPER(TRIM(""U_UUID"")) = UPPER(?))";
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, sql);
                        if (filterByType && !string.Equals(docType.Trim(), "AP", StringComparison.OrdinalIgnoreCase))
                        {
                            HanaConnectionFactory.AddParameter(cmd, "pType", docType.Trim());
                        }
                        HanaConnectionFactory.AddParameter(cmd, "p1", invNoParam);
                        HanaConnectionFactory.AddParameter(cmd, "p2", transParam);
                        HanaConnectionFactory.AddParameter(cmd, "p3", entryParam);
                        HanaConnectionFactory.AddParameter(cmd, "p4", uuidParam);
                        object res = cmd.ExecuteScalar();
                        if (res != null && int.TryParse(res.ToString(), out int de)) return de;
                    }
                }
            }
            catch { }
            return 0;
        }

        private async Task WriteLogToFileAsync(string transactionId, string status, string message)
        {
            try
            {
                // Structured TenXLogger
                string tenantId = TenantContext.Current?.Id ?? "-";
                if (status == "ERROR")
                {
                    TenXLogger.Error("TronStrideSync", "-", "-", transactionId, "TRONSTRIDE_ERR", message);
                }
                else if (status == "WARNING")
                {
                    TenXLogger.Warn("TronStrideSync", "-", "-", transactionId, "TRONSTRIDE_WARN", message);
                }
                else
                {
                    TenXLogger.Info("TronStrideSync", "-", "-", transactionId, "TRONSTRIDE_INFO", message);
                }

                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string logEntry = $"[{timestamp}] [TxID: {transactionId}] [{status}] {message}{Environment.NewLine}";

                string appDataDir = Path.Combine(baseDir, "App_Data");
                if (!Directory.Exists(appDataDir)) Directory.CreateDirectory(appDataDir);
                string appDataLogPath = Path.Combine(appDataDir, "APInvoiceSyncLogs.txt");
                using (var appDataWriter = new StreamWriter(appDataLogPath, append: true))
                {
                    await appDataWriter.WriteAsync(logEntry);
                }

                string logDirectory = Path.Combine(baseDir, "Logs");
                if (!Directory.Exists(logDirectory)) Directory.CreateDirectory(logDirectory);
                string logFilePath = Path.Combine(logDirectory, $"SyncLog_{DateTime.Now:yyyyMMdd}.txt");
                using (var writer = new StreamWriter(logFilePath, append: true))
                {
                    await writer.WriteAsync(logEntry);
                }
            }
            catch
            {
            }
        }

        #endregion
    }
}
