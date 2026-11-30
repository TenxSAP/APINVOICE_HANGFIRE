using System;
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
    ///   2. HANA table @TNX_INVF (U_CPL, U_APIK, U_APID where LOWER(U_CPL) LIKE '%tronstride%' OR '%aigentrix%')
    ///   3. Web.config appSettings fallback (TronStrideBaseUrl, TronStrideApiKey, TronStrideCompanyId)
    /// </summary>
    public class TronStrideSyncManager
    {
        private static readonly SemaphoreSlim _syncSemaphore = new SemaphoreSlim(1, 1);

        public string BaseUrl { get; set; }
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
                    ReadFromTenantsConfig(cur.Id, out tenantUrl, out tenantKey, out tenantCmpId);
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
                    string query = @"SELECT TOP 1 ""U_CPL"", ""U_APIK"", ""U_APID"" FROM ""@TNX_INVF"" 
                                     WHERE LOWER(""U_CPL"") LIKE '%aigentrix%' OR LOWER(""U_CPL"") LIKE '%tronstride%'";

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = query;
                        using (var reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                string cpl = reader["U_CPL"]?.ToString()?.Trim();
                                string apik = reader["U_APIK"]?.ToString()?.Trim();
                                string apid = reader["U_APID"]?.ToString()?.Trim();

                                if (string.IsNullOrEmpty(ApiKey) && !string.IsNullOrEmpty(apik)) ApiKey = apik;
                                if (string.IsNullOrEmpty(CompanyId) && !string.IsNullOrEmpty(apid)) CompanyId = apid;

                                if (string.IsNullOrEmpty(BaseUrl) && !string.IsNullOrEmpty(cpl))
                                {
                                    try
                                    {
                                        Uri uri = new Uri(cpl);
                                        BaseUrl = uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
                                    }
                                    catch { }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("TronStrideSync", "-", "-", "-", "DB_CONFIG_FAIL", $"Failed to read TronStride config from @TNX_INVF: {ex.Message}");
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
                ?? ConfigurationManager.AppSettings["ServiceLayerUrl"] 
                ?? "https://localhost:50000/b1s/v1/";
        }

        private static string GetCompanyDb()
        {
            return TenantContext.Current?.CompanyDb 
                ?? ConfigurationManager.AppSettings["CompanyDb"] 
                ?? "EINVOICE";
        }

        private static string GetSapUser()
        {
            return TenantContext.Current?.SapUser 
                ?? ConfigurationManager.AppSettings["SapUser"] 
                ?? "manager";
        }

        private static string GetSapPassword()
        {
            return TenantContext.Current?.SapPassword 
                ?? ConfigurationManager.AppSettings["SapPassword"] 
                ?? "";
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
                                cmd.CommandText = @"SELECT ""U_TY"" FROM ""ORIN"" WHERE ""DocEntry"" = ?";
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
                                cmd.CommandText = @"SELECT ""U_TY"" FROM ""OINV"" WHERE ""DocEntry"" = ?";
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
                                cmd.CommandText = @"SELECT TOP 1 ""U_TY"" FROM ""@TNX_INV_HDR"" 
                                                 WHERE ""DocEntry"" = ? 
                                                    OR UPPER(TRIM(""U_InstId"")) = ?";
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
                            cmd.CommandText = @"SELECT TOP 1 T0.""U_TY"" FROM ""@TNX_INVF"" T0";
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
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(BaseUrl)) return string.Empty;

            string url = $"{BaseUrl}/external/api/v1/print/orgxml/{id}?fileName=inbound_receive";
            return CallGetApi(url, acceptXml: true);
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
            return SyncAllIncomingDocuments((int?)null);
        }

        public string SyncAllIncomingDocuments(int? docEntry)
        {
            if (docEntry.HasValue && docEntry.Value > 0)
            {
                return SyncSingleDocument(docEntry.Value);
            }

            int lookbackDays = GetConfiguredLookbackDays();
            string startDate = DateTime.Today.AddDays(-lookbackDays).ToString("yyyy-MM-dd");
            string endDate = DateTime.Today.ToString("yyyy-MM-dd");
            return SyncAllIncomingDocuments(startDate, endDate);
        }

        /// <summary>
        /// Synchronizes a single document from TronStride identified by its TronStride ID or documentId.
        /// </summary>
        public string SyncSingleDocument(int docEntry)
        {
            if (!_syncSemaphore.Wait(0))
            {
                string busyMsg = $"TronStride AP Single Document Sync for '{docEntry}' is waiting or another sync is running.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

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

                // Check for duplicates in SAP HANA UDO (@TNX_INV_HDR)
                if (IsDocumentDuplicate(documentId) || IsDocumentDuplicate(entryId))
                {
                    string skipMsg = $"Skipping TronStride Doc '{documentId}' (ID: {entryId}, Type: {typeCode}) - Already exists in SAP UDO (@TNX_INV_HDR).";
                    WriteLogToFileAsync(documentId, "WARNING", skipMsg).GetAwaiter().GetResult();
                    return $"[WARNING] {skipMsg}";
                }

                // Fetch original UBL XML
                string xmlContent = GetDocumentXmlStream(entryId);
                if (string.IsNullOrWhiteSpace(xmlContent) || xmlContent.Contains("<errorKey>"))
                {
                    string noXmlMsg = $"Could not retrieve XML stream for TronStride Doc '{documentId}' (ID: {entryId}).";
                    WriteLogToFileAsync(documentId, "ERROR", noXmlMsg).GetAwaiter().GetResult();
                    return $"[ERROR] {noXmlMsg}";
                }

                // Parse XML and save into SAP UDO (@TNX_INV_HDR / @TNX_INV_DTL)
                bool saved = ParseAndSaveComprehensiveDataToUDO(xmlContent, documentId, status).GetAwaiter().GetResult();
                if (saved)
                {
                    string succMsg = $"TronStride Document '{documentId}' (ID: {entryId}, Type: {typeCode}) successfully synced to SAP UDO.";
                    WriteLogToFileAsync(documentId, "SUCCESS", succMsg).GetAwaiter().GetResult();
                    return $"[SUCCESS] {succMsg}";
                }
                else
                {
                    string failMsg = $"Failed to save TronStride Document '{documentId}' (ID: {entryId}) into SAP UDO.";
                    WriteLogToFileAsync(documentId, "ERROR", failMsg).GetAwaiter().GetResult();
                    return $"[ERROR] {failMsg}";
                }
            }
            catch (Exception ex)
            {
                string errMsg = $"Error syncing single TronStride document '{docEntry}': {ex.Message}";
                WriteLogToFileAsync(docEntry.ToString(), "ERROR", errMsg).GetAwaiter().GetResult();
                return $"[ERROR] {errMsg}";
            }
            finally
            {
                _syncSemaphore.Release();
            }
        }

        /// <summary>
        /// Synchronizes incoming documents from TronStride within the given date range.
        /// </summary>
        public string SyncAllIncomingDocuments(string startDate, string endDate)
        {
            if (!_syncSemaphore.Wait(0))
            {
                string busyMsg = "TronStride AP Document Sync is already actively running. Skipping concurrent execution.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            try
            {
                int totalProcessed = 0;
                int totalSkipped = 0;
                var processedIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                JArray allDocs = GetInboundDocuments(startDate, endDate);
                if (allDocs == null || allDocs.Count == 0)
                {
                    string noDocMsg = $"TronStride Sync: No inbound documents found for period {startDate} to {endDate}.";
                    WriteLogToFileAsync("GENERAL", "INFO", noDocMsg).GetAwaiter().GetResult();
                    return $"[SUCCESS] {noDocMsg}";
                }

                foreach (JToken item in allDocs)
                {
                    if (!(item is JObject doc)) continue;

                    string entryId = doc["id"]?.ToString();
                    string documentId = doc["documentId"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;
                    string typeCode = doc["invoiceTypeCode"]?.ToString() ?? "380";
                    string status = doc["status"]?.ToString() ?? "SUCCESS";

                    if (string.IsNullOrEmpty(entryId)) continue;

                    if (processedIdentifiers.Contains(entryId) || processedIdentifiers.Contains(documentId))
                    {
                        continue;
                    }
                    processedIdentifiers.Add(entryId);
                    processedIdentifiers.Add(documentId);

                    try
                    {
                        // 1. Deduplication check in HANA DB (@TNX_INV_HDR)
                        if (IsDocumentDuplicate(documentId) || IsDocumentDuplicate(entryId))
                        {
                            totalSkipped++;
                            string skipMsg = $"Skipping TronStride Doc '{documentId}' (ID: {entryId}, Type: {typeCode}) - Already exists in SAP UDO (@TNX_INV_HDR).";
                            WriteLogToFileAsync(documentId, "WARNING", skipMsg).GetAwaiter().GetResult();
                            continue;
                        }

                        // 2. Fetch original UBL XML from TronStride
                        string xmlContent = GetDocumentXmlStream(entryId);
                        if (string.IsNullOrWhiteSpace(xmlContent))
                        {
                            string noXmlMsg = $"Could not retrieve XML stream for TronStride Doc '{documentId}' (ID: {entryId}).";
                            WriteLogToFileAsync(documentId, "ERROR", noXmlMsg).GetAwaiter().GetResult();
                            totalSkipped++;
                            continue;
                        }

                        // 3. Parse XML and save into SAP UDO (@TNX_INV_HDR / @TNX_INV_DTL)
                        bool saved = ParseAndSaveComprehensiveDataToUDO(xmlContent, documentId, status).GetAwaiter().GetResult();
                        if (saved)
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
                        string errMsg = $"Error processing TronStride document {documentId} (ID: {entryId}): {exDoc.Message}";
                        WriteLogToFileAsync(documentId, "ERROR", errMsg).GetAwaiter().GetResult();
                        totalSkipped++;
                    }
                }

                string summaryMsg = $"TronStride Document Sync Completed for range {startDate} to {endDate}. Processed: {totalProcessed}, Skipped (Duplicates/Errors): {totalSkipped}.";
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
                _syncSemaphore.Release();
            }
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
            if (string.IsNullOrEmpty(startDate)) startDate = DateTime.Today.AddDays(-GetConfiguredLookbackDays()).ToString("yyyy-MM-dd");
            if (string.IsNullOrEmpty(endDate)) endDate = DateTime.Today.ToString("yyyy-MM-dd");

            if (!_syncSemaphore.Wait(0))
            {
                string busyMsg = "TronStride AR Document Sync is already actively running. Skipping concurrent execution.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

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
                _syncSemaphore.Release();
            }
        }

        private string SyncSpecificDocumentType(string targetTypeCode, string documentLabel, string startDate, string endDate)
        {
            if (!_syncSemaphore.Wait(0))
            {
                string busyMsg = $"TronStride {documentLabel} Sync is already running. Skipping concurrent execution.";
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            try
            {
                int totalProcessed = 0;
                int totalSkipped = 0;
                var processedIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                JArray allDocs = GetInboundDocuments(startDate, endDate);
                var filtered = allDocs.OfType<JObject>()
                    .Where(d => string.Equals(d["invoiceTypeCode"]?.ToString()?.Trim(), targetTypeCode, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (filtered.Count == 0)
                {
                    string noDocMsg = $"TronStride {documentLabel} Sync: No documents matching type {targetTypeCode} found for {startDate} to {endDate}.";
                    WriteLogToFileAsync("GENERAL", "INFO", noDocMsg).GetAwaiter().GetResult();
                    return $"[SUCCESS] {noDocMsg}";
                }

                foreach (JObject doc in filtered)
                {
                    string entryId = doc["id"]?.ToString();
                    string documentId = doc["documentId"]?.ToString() ?? doc["documentIdEN"]?.ToString() ?? entryId;
                    string status = doc["status"]?.ToString() ?? "SUCCESS";

                    if (string.IsNullOrEmpty(entryId)) continue;
                    if (processedIdentifiers.Contains(entryId) || processedIdentifiers.Contains(documentId)) continue;
                    processedIdentifiers.Add(entryId);
                    processedIdentifiers.Add(documentId);

                    try
                    {
                        if (IsDocumentDuplicate(documentId) || IsDocumentDuplicate(entryId))
                        {
                            totalSkipped++;
                            string skipMsg = $"Skipping TronStride {documentLabel} '{documentId}' (ID: {entryId}) - Already exists in SAP UDO (@TNX_INV_HDR).";
                            WriteLogToFileAsync(documentId, "WARNING", skipMsg).GetAwaiter().GetResult();
                            continue;
                        }

                        string xmlContent = GetDocumentXmlStream(entryId);
                        if (string.IsNullOrWhiteSpace(xmlContent))
                        {
                            totalSkipped++;
                            WriteLogToFileAsync(documentId, "ERROR", $"No XML returned for {documentLabel} '{documentId}'.").GetAwaiter().GetResult();
                            continue;
                        }

                        bool saved = ParseAndSaveComprehensiveDataToUDO(xmlContent, documentId, status).GetAwaiter().GetResult();
                        if (saved) totalProcessed++;
                        else totalSkipped++;
                    }
                    catch (Exception exDoc)
                    {
                        WriteLogToFileAsync(documentId, "ERROR", $"Error processing {documentLabel} {documentId}: {exDoc.Message}").GetAwaiter().GetResult();
                        totalSkipped++;
                    }
                }

                string resultMsg = $"TronStride {documentLabel} Sync Completed ({startDate} to {endDate}). Processed: {totalProcessed}, Skipped: {totalSkipped}.";
                WriteLogToFileAsync("GENERAL", "SUCCESS", resultMsg).GetAwaiter().GetResult();
                return $"[SUCCESS] {resultMsg}";
            }
            finally
            {
                _syncSemaphore.Release();
            }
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
                        cmd.CommandText = query;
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

        private async Task<bool> ParseAndSaveComprehensiveDataToUDO(
            string xmlContent,
            string transactionId,
            string docStatus)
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

                oJson["U_SupEndpt"] = supEndpt ?? "";
                oJson["U_SupEndSch"] = supEndSch ?? "";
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
                oJson["U_SupCmpId"] = supCmpId ?? "";
                oJson["U_SupCntNm"] = supCntNm ?? "";
                oJson["U_SupCntPh"] = supCntPh ?? "";
                oJson["U_SupCntEm"] = supCntEm ?? "";

                oJson["U_CstEndpt"] = cstEndpt ?? "";
                oJson["U_CstEndSch"] = cstEndSch ?? "";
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
                oJson["U_STATUS"] = docStatus ?? "";
                oJson["U_DOCSTATUS"] = DOCSTATUS1;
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

                oJson["TNX_INV_DTLCollection"] = childLines;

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

        private async Task<bool> PostJsonToServiceLayer(JObject oJson, string transactionId, string invType)
        {
            string serviceLayerUrl = GetServiceLayerUrl();
            if (!serviceLayerUrl.EndsWith("/")) serviceLayerUrl += "/";
            string loginUrl = serviceLayerUrl + "Login";

            ServicePointManager.Expect100Continue = true;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) => true;

            var loginRequest = (HttpWebRequest)WebRequest.Create(loginUrl);
            loginRequest.ContentType = "application/json";
            loginRequest.Method = "POST";

            string companyDb = GetCompanyDb();
            string serviceUser = GetSapUser();
            string servicePassword = GetSapPassword();

            var dicLoginUser = new Dictionary<string, string>
            {
                { "CompanyDB", companyDb },
                { "UserName", serviceUser },
                { "Password", servicePassword }
            };

            string loginJsonString = JsonConvert.SerializeObject(dicLoginUser);
            using (var sw = new StreamWriter(loginRequest.GetRequestStream()))
            {
                sw.Write(loginJsonString);
                sw.Flush();
            }

            loginRequest.ProtocolVersion = HttpVersion.Version10;

            string b1SessionCookie = string.Empty;
            try
            {
                using (var loginResponse = (HttpWebResponse)loginRequest.GetResponse())
                {
                    for (int i = 0; i < loginResponse.Headers.Count; i++)
                    {
                        string headerKey = loginResponse.Headers.GetKey(i);
                        if (headerKey == "Set-Cookie")
                        {
                            string headerVal = loginResponse.Headers.Get(i);
                            if (headerVal.Contains("B1SESSION"))
                            {
                                var parts = headerVal.Split(';');
                                b1SessionCookie = parts[0].Trim();
                                break;
                            }
                        }
                    }
                }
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
                string loginErrMsg = "Service Layer Login Failed: " + ex.Message + " | Response: " + errRespBody;
                await WriteLogToFileAsync(transactionId, "ERROR", loginErrMsg);
                throw new Exception(loginErrMsg);
            }

            // POST UDO to Service Layer
            string targetUdo = TenantContext.Current?.UdoEndpoint ?? "TNX_INV_UDO";
            string udoUrl = serviceLayerUrl + targetUdo;
            var udoRequest = (HttpWebRequest)WebRequest.Create(udoUrl);
            udoRequest.ContentType = "application/json";
            udoRequest.Method = "POST";

            if (!string.IsNullOrEmpty(b1SessionCookie))
            {
                var container = new CookieContainer();
                container.Add(new Uri(udoUrl), new Cookie("B1SESSION", b1SessionCookie.Replace("B1SESSION=", "")));
                udoRequest.CookieContainer = container;
            }

            string jsonText = oJson.ToString(Formatting.None);
            using (var sw = new StreamWriter(udoRequest.GetRequestStream()))
            {
                sw.Write(jsonText);
                sw.Flush();
            }

            udoRequest.ProtocolVersion = HttpVersion.Version10;

            string responseText = string.Empty;
            try
            {
                using (var udoResponse = (HttpWebResponse)udoRequest.GetResponse())
                using (var sr = new StreamReader(udoResponse.GetResponseStream()))
                {
                    responseText = sr.ReadToEnd();
                }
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
                string udoErrMsg = "Service Layer UDO POST Failed: " + ex.Message + " | Response: " + errRespBody;
                await WriteLogToFileAsync(transactionId, "ERROR", udoErrMsg);
                throw new Exception(udoErrMsg);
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
            string buyerRef = doc["buyerReference"]?.ToString() ?? "";
            string errorLog = doc["errorLog"]?.ToString();

            double docTotal = 0.0, taxAmount = 0.0, lineExt = 0.0;
            double.TryParse(doc["payableAmount"]?.ToString(), out docTotal);
            if (docTotal == 0.0) double.TryParse(doc["totalIncludingTax"]?.ToString(), out docTotal);
            double.TryParse(doc["taxAmount"]?.ToString(), out taxAmount);
            double.TryParse(doc["lineExtensionTotal"]?.ToString(), out lineExt);

            // 1. Check if invoice already exists in @TNX_INV_HDR
            int existingDocEntry = GetExistingDocEntry(documentId, invoiceRef, entryId);

            if (existingDocEntry > 0)
            {
                // RECONCILIATION: Update status on existing @TNX_INV_HDR record
                try
                {
                    string connStr = GetHanaConnectionString();
                    if (!string.IsNullOrEmpty(connStr))
                    {
                        using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                        {
                            conn.Open();
                            string updateSql = @"UPDATE ""@TNX_INV_HDR"" 
                                                 SET ""U_STATUS"" = ?,
                                                     ""U_RECONSTS"" = ?,
                                                     ""U_RECONID"" = ?,
                                                     ""U_XMLSTATUS"" = ?
                                                 WHERE ""DocEntry"" = ?";
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = updateSql;
                                string shortStatus = status.Length > 8 ? status.Substring(0, 8) : status;
                                string reconDesc = !string.IsNullOrEmpty(errorLog) 
                                    ? $"STATUS: {status} | ERR: {(errorLog.Length > 150 ? errorLog.Substring(0, 150) : errorLog)}"
                                    : $"STATUS: {status} | Tax: {taxStatus}";
                                if (reconDesc.Length > 200) reconDesc = reconDesc.Substring(0, 200);

                                HanaConnectionFactory.AddParameter(cmd, "p1", shortStatus);
                                HanaConnectionFactory.AddParameter(cmd, "p2", reconDesc);
                                HanaConnectionFactory.AddParameter(cmd, "p3", entryId ?? "");
                                HanaConnectionFactory.AddParameter(cmd, "p4", taxStatus.Length > 20 ? taxStatus.Substring(0, 20) : taxStatus);
                                HanaConnectionFactory.AddParameter(cmd, "p5", existingDocEntry);
                                cmd.ExecuteNonQuery();
                            }
                        }
                    }

                    string reconLog = $"[RECONCILED] AR Invoice '{documentId}' (DocEntry: {existingDocEntry}, ID: {entryId}): Status updated to '{status}' (Tax: {taxStatus}).";
                    await WriteLogToFileAsync(documentId, "SUCCESS", reconLog);
                    return true;
                }
                catch (Exception exRecon)
                {
                    string errLog = $"Error reconciling AR Invoice '{documentId}' (DocEntry: {existingDocEntry}): {exRecon.Message}";
                    await WriteLogToFileAsync(documentId, "ERROR", errLog);
                    return false;
                }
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
                    oJson["U_DocType"] = typeCode == "381" ? "CreditNote" : "Invoice";
                    oJson["U_TYPE"] = "AR";
                    oJson["U_InvType"] = typeCode;
                    oJson["U_STATUS"] = status.Length > 8 ? status.Substring(0, 8) : status;
                    oJson["U_RECONSTS"] = $"NEW: {status} (Tax: {taxStatus})";
                    oJson["U_RECONID"] = entryId;
                    oJson["U_DOCSTATUS"] = "SUCCESS";
                    oJson["U_XMLSTATUS"] = taxStatus.Length > 20 ? taxStatus.Substring(0, 20) : taxStatus;

                    if (DateTime.TryParse(issueDate, out DateTime parsedIssue))
                        oJson["U_InvDate"] = parsedIssue.ToString("yyyy-MM-dd");
                    if (DateTime.TryParse(dueDate, out DateTime parsedDue))
                        oJson["U_DueDate"] = parsedDue.ToString("yyyy-MM-dd");

                    oJson["U_Note"] = note ?? "";
                    oJson["U_CurrCode"] = currencyCode;
                    oJson["U_BuyerRef"] = buyerRef ?? "";
                    oJson["U_SupName"] = sellerName ?? "";
                    oJson["U_SupVAT"] = sellerVat ?? "";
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
                    oJson["TNX_INV_DTLCollection"] = childLines;

                    // Post via Service Layer
                    bool saved = await PostJsonToServiceLayer(oJson, documentId, typeCode);
                    if (saved)
                    {
                        string succMsg = $"[SUCCESS] Created AR Invoice '{documentId}' (ID: {entryId}, Status: {status}) in SAP UDO (@TNX_INV_HDR).";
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

        private int GetExistingDocEntry(string documentId, string invoiceRef, string entryId)
        {
            string connStr = GetHanaConnectionString();
            if (string.IsNullOrEmpty(connStr)) return 0;
            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string sql = @"SELECT TOP 1 ""DocEntry"" FROM ""@TNX_INV_HDR""
                                   WHERE UPPER(TRIM(""U_InvNo"")) = UPPER(?)
                                      OR UPPER(TRIM(""U_TransID"")) = UPPER(?)
                                      OR UPPER(TRIM(""U_InstId"")) = UPPER(?)";
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = sql;
                        HanaConnectionFactory.AddParameter(cmd, "p1", (invoiceRef ?? documentId ?? "").Trim());
                        HanaConnectionFactory.AddParameter(cmd, "p2", (documentId ?? "").Trim());
                        HanaConnectionFactory.AddParameter(cmd, "p3", (entryId ?? "").Trim());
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
