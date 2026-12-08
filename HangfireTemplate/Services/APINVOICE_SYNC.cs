using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Data.Common;
using Sap.Data.Hana;
using System.Configuration;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    internal sealed class TnxInvfRow
    {
        public string TokenUrl { get; set; }
        public string PostUrl { get; set; }
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }
        public string AcmQrc { get; set; }
    }

    internal sealed class TaxillaConfig
    {
        public string TokenUrl { get; set; }
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }
        public string BaseUrl { get; set; }
        public string PostUrl { get; set; }
        public string ServiceLayerUrl { get; set; }
        public string CompanyDb { get; set; }
        public string SapUser { get; set; }
        public string SapPassword { get; set; }
        public string UdoEndpoint { get; set; }
        public string ChildCollection { get; set; }
        public string DocTypeCode { get; set; }
        public bool SetProcStatus { get; set; }
        public bool ArSyncEnabled { get; set; }
        public int ArSyncLookbackDays { get; set; }
        public int ArSyncBatchSize { get; set; }
        public IReadOnlyDictionary<string, string> Sources { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal sealed class TenantTaxillaConfigProvider : ITaxillaConfigProvider
    {
        private readonly TenantContext _tenant;

        public TenantTaxillaConfigProvider(TenantContext tenant)
        {
            _tenant = tenant ?? throw new ArgumentNullException(nameof(tenant));
        }

        public TaxillaConfig LoadConfig()
        {
            TnxInvfRow row = null;
            string rowSourceNote = null;
            if (!string.IsNullOrWhiteSpace(_tenant.HanaConnection))
            {
                try
                {
                    row = ReadHanaTnxInvfRowFromConn(_tenant.HanaConnection);
                }
                catch (Exception ex)
                {
                    rowSourceNote = $"@TNX_INVF read failed ({ex.Message})";
                }
            }

            var sources = new Dictionary<string, string>(StringComparer.Ordinal);

            string tokenUrl = row?.TokenUrl;
            if (!string.IsNullOrWhiteSpace(tokenUrl))
            {
                sources["TokenUrl"] = "@TNX_INVF.U_UTA";
            }
            else
            {
                tokenUrl = ConfigurationManager.AppSettings["TaxillaTokenUrl"]?.Trim();
                if (!string.IsNullOrWhiteSpace(tokenUrl)) sources["TokenUrl"] = "appSettings:TaxillaTokenUrl";
            }

            string clientId = row?.ClientId;
            if (!string.IsNullOrWhiteSpace(clientId))
            {
                sources["ClientId"] = "@TNX_INVF.U_USM";
            }
            else
            {
                clientId = ConfigurationManager.AppSettings["TaxillaClientId"]?.Trim();
                if (!string.IsNullOrWhiteSpace(clientId)) sources["ClientId"] = "appSettings:TaxillaClientId";
            }

            string clientSecret = row?.ClientSecret;
            if (!string.IsNullOrWhiteSpace(clientSecret))
            {
                sources["ClientSecret"] = "@TNX_INVF.U_BPI";
            }
            else
            {
                clientSecret = ConfigurationManager.AppSettings["TaxillaClientSecret"]?.Trim();
                if (!string.IsNullOrWhiteSpace(clientSecret)) sources["ClientSecret"] = "appSettings:TaxillaClientSecret";
            }

            string postUrl = row?.PostUrl;
            if (!string.IsNullOrWhiteSpace(postUrl))
            {
                sources["PostUrl"] = "@TNX_INVF.U_CPL";
            }
            else
            {
                postUrl = ConfigurationManager.AppSettings["TaxillaPostUrl"]?.Trim();
                if (!string.IsNullOrWhiteSpace(postUrl)) sources["PostUrl"] = "appSettings:TaxillaPostUrl";
            }

            string baseUrl = ConfigurationManager.AppSettings["TaxillaBaseUrl"]?.Trim();
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                baseUrl = baseUrl.TrimEnd('/');
                sources["BaseUrl"] = "appSettings:TaxillaBaseUrl";
            }
            else if (!string.IsNullOrWhiteSpace(tokenUrl))
            {
                baseUrl = DefaultTaxillaConfigProvider.DeriveBaseUrlFromTokenUrl(tokenUrl);
                if (!string.IsNullOrWhiteSpace(baseUrl)) sources["BaseUrl"] = "derived from TokenUrl";
            }

            string serviceLayerUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(_tenant.ServiceLayerUrl);
            sources["ServiceLayerUrl"] = $"tenant:{_tenant.Id}";

            string companyDb = _tenant.CompanyDb;
            sources["CompanyDb"] = $"tenant:{_tenant.Id}";

            string sapUser = _tenant.SapUser;
            sources["SapUser"] = $"tenant:{_tenant.Id}";

            string sapPassword = _tenant.SapPassword;
            sources["SapPassword"] = $"tenant:{_tenant.Id}";

            string udoEndpoint = !string.IsNullOrWhiteSpace(_tenant.UdoEndpoint) ? _tenant.UdoEndpoint : TaxillaSyncManager.DefaultUdoEndpoint;
            sources["UdoEndpoint"] = $"tenant:{_tenant.Id}";

            string childCollection = !string.IsNullOrWhiteSpace(_tenant.ChildCollection) ? _tenant.ChildCollection : TaxillaSyncManager.DefaultUdoChildCollection;
            sources["ChildCollection"] = $"tenant:{_tenant.Id}";

            string docTypeCode = !string.IsNullOrWhiteSpace(_tenant.DocTypeCode) ? _tenant.DocTypeCode : "AP";
            sources["DocTypeCode"] = $"tenant:{_tenant.Id}";

            return new TaxillaConfig
            {
                TokenUrl = tokenUrl,
                ClientId = clientId,
                ClientSecret = clientSecret,
                BaseUrl = baseUrl,
                PostUrl = postUrl,
                ServiceLayerUrl = serviceLayerUrl,
                CompanyDb = companyDb,
                SapUser = sapUser,
                SapPassword = sapPassword,
                UdoEndpoint = udoEndpoint,
                ChildCollection = childCollection,
                DocTypeCode = docTypeCode,
                SetProcStatus = _tenant.SetProcStatus,
                ArSyncEnabled = _tenant.ArSyncEnabled,
                ArSyncLookbackDays = _tenant.LookbackDays,
                ArSyncBatchSize = _tenant.BatchSize,
                Sources = sources
            };
        }

        private static TnxInvfRow ReadHanaTnxInvfRowFromConn(string connStr)
        {
            const string query = @"SELECT ""U_UTA"",""U_CPL"",""U_USM"",""U_BPI"",""U_ACMQRC"" FROM ""@TNX_INVF"" ORDER BY ""Code"" LIMIT 1";
            using (var conn = HanaConnectionFactory.CreateConnection(connStr))
            {
                conn.Open();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                    using (var reader = cmd.ExecuteReader())
                    {
                        if (!reader.Read()) return null;
                        return new TnxInvfRow
                        {
                            TokenUrl = reader.IsDBNull(0) ? string.Empty : reader.GetString(0)?.Trim(),
                            PostUrl = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)?.Trim(),
                            ClientId = reader.IsDBNull(2) ? string.Empty : reader.GetString(2)?.Trim(),
                            ClientSecret = reader.IsDBNull(3) ? string.Empty : reader.GetString(3)?.Trim(),
                            AcmQrc = reader.IsDBNull(4) ? string.Empty : reader.GetString(4)?.Trim()
                        };
                    }
                }
            }
        }
    }

    internal interface ITaxillaConfigProvider
    {
        TaxillaConfig LoadConfig();
    }

    internal sealed class DefaultTaxillaConfigProvider : ITaxillaConfigProvider
    {
        private readonly Func<TnxInvfRow> _rowReader;
        private readonly Func<string, string> _appSettingReader;

        public DefaultTaxillaConfigProvider(
            Func<TnxInvfRow> rowReader = null,
            Func<string, string> appSettingReader = null)
        {
            _rowReader = rowReader ?? ReadHanaTnxInvfRow;
            _appSettingReader = appSettingReader ?? (key => ConfigurationManager.AppSettings[key]);
        }

        public TaxillaConfig LoadConfig()
        {
            TnxInvfRow row = null;
            string rowSourceNote = null;
            try
            {
                row = _rowReader();
            }
            catch (Exception ex)
            {
                rowSourceNote = $"@TNX_INVF read failed ({ex.Message})";
            }

            var sources = new Dictionary<string, string>(StringComparer.Ordinal);

            string tokenUrl = ResolveWithFallback(
                row?.TokenUrl, "@TNX_INVF.U_UTA",
                ReadSetting("TaxillaTokenUrl"), "appSettings:TaxillaTokenUrl",
                "TokenUrl", sources, rowSourceNote);

            string clientId = ResolveWithFallback(
                row?.ClientId, "@TNX_INVF.U_USM",
                ReadSetting("TaxillaClientId"), "appSettings:TaxillaClientId",
                "ClientId", sources, rowSourceNote);

            string clientSecret = ResolveWithFallback(
                row?.ClientSecret, "@TNX_INVF.U_BPI",
                ReadSetting("TaxillaClientSecret"), "appSettings:TaxillaClientSecret",
                "ClientSecret", sources, rowSourceNote);

            string postUrl = ResolveWithFallback(
                row?.PostUrl, "@TNX_INVF.U_CPL",
                ReadSetting("TaxillaPostUrl"), "appSettings:TaxillaPostUrl",
                "PostUrl", sources, rowSourceNote);

            string baseUrl = ReadSetting("TaxillaBaseUrl");
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                baseUrl = baseUrl.Trim().TrimEnd('/');
                sources["BaseUrl"] = "appSettings:TaxillaBaseUrl";
            }
            else if (!string.IsNullOrWhiteSpace(tokenUrl))
            {
                baseUrl = DeriveBaseUrlFromTokenUrl(tokenUrl);
                if (!string.IsNullOrWhiteSpace(baseUrl))
                {
                    sources["BaseUrl"] = "derived from TokenUrl";
                }
            }

            string serviceLayerRaw = ReadSetting("TaxillaServiceLayerUrl");
            string serviceLayerUrl = string.IsNullOrWhiteSpace(serviceLayerRaw)
                ? string.Empty
                : TaxillaSyncManager.NormalizeServiceLayerBaseUrl(serviceLayerRaw);
            if (!string.IsNullOrWhiteSpace(serviceLayerUrl))
            {
                sources["ServiceLayerUrl"] = "appSettings:TaxillaServiceLayerUrl";
            }

            string companyDb = ReadSetting("TaxillaSapCompanyDb");
            if (!string.IsNullOrWhiteSpace(companyDb))
            {
                sources["CompanyDb"] = "appSettings:TaxillaSapCompanyDb";
            }

            string sapUser = ReadSetting("TaxillaSapUser");
            if (!string.IsNullOrWhiteSpace(sapUser))
            {
                sources["SapUser"] = "appSettings:TaxillaSapUser";
            }

            string sapPassword = ReadSetting("TaxillaSapPassword");
            if (!string.IsNullOrWhiteSpace(sapPassword))
            {
                sources["SapPassword"] = "appSettings:TaxillaSapPassword";
            }

            string udoEndpoint = ReadSetting("TaxillaUdoEndpoint");
            if (!string.IsNullOrWhiteSpace(udoEndpoint))
            {
                udoEndpoint = udoEndpoint.Trim().TrimStart('/');
                sources["UdoEndpoint"] = "appSettings:TaxillaUdoEndpoint";
            }
            else
            {
                udoEndpoint = TaxillaSyncManager.DefaultUdoEndpoint;
                sources["UdoEndpoint"] = "default:TNX_INV_UDO";
            }

            string childCollection = ReadSetting("TaxillaUdoChildCollection");
            if (!string.IsNullOrWhiteSpace(childCollection))
            {
                sources["ChildCollection"] = "appSettings:TaxillaUdoChildCollection";
            }
            else
            {
                childCollection = TaxillaSyncManager.DefaultUdoChildCollection;
                sources["ChildCollection"] = "default:TNX_INV_DTLCollection";
            }

            string docTypeCode = ReadSetting("TaxillaDocTypeCode");
            if (!string.IsNullOrWhiteSpace(docTypeCode))
            {
                if (!string.Equals(docTypeCode, "AR", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(docTypeCode, "AP", StringComparison.OrdinalIgnoreCase))
                {
                    TenXLogger.Warn("TaxillaSync", "-", "-", "-", "CONFIG_LOAD",
                        $"Invalid TaxillaDocTypeCode '{docTypeCode}' in appSettings (expected AR or AP); falling back to 'AP'.");
                    docTypeCode = TaxillaSyncManager.DefaultTaxillaDocTypeCode;
                    sources["DocTypeCode"] = "default:AP (invalid appSettings fallback)";
                }
                else
                {
                    docTypeCode = docTypeCode.ToUpperInvariant();
                    sources["DocTypeCode"] = "appSettings:TaxillaDocTypeCode";
                }
            }
            else
            {
                docTypeCode = TaxillaSyncManager.DefaultTaxillaDocTypeCode;
                sources["DocTypeCode"] = "default:AP";
            }

            string setProcRaw = ReadSetting("TaxillaSetProcStatus");
            bool setProcStatus = false;
            if (!string.IsNullOrWhiteSpace(setProcRaw))
            {
                bool parsedFlag;
                if (bool.TryParse(setProcRaw, out parsedFlag))
                {
                    setProcStatus = parsedFlag;
                    sources["SetProcStatus"] = $"appSettings:TaxillaSetProcStatus ({setProcStatus})";
                }
                else
                {
                    TenXLogger.Warn("TaxillaSync", "-", "-", "-", "CONFIG_LOAD",
                        $"Invalid TaxillaSetProcStatus '{setProcRaw}' in appSettings (expected true/false); defaulting to false.");
                    sources["SetProcStatus"] = "default:false (invalid appSettings fallback)";
                }
            }
            else
            {
                sources["SetProcStatus"] = "default:false";
            }

            string arEnabledRaw = ReadSetting("TaxillaArSyncEnabled");
            bool arSyncEnabled = false;
            if (!string.IsNullOrWhiteSpace(arEnabledRaw))
            {
                bool parsed;
                if (bool.TryParse(arEnabledRaw, out parsed))
                {
                    arSyncEnabled = parsed;
                    sources["ArSyncEnabled"] = $"appSettings:TaxillaArSyncEnabled ({arSyncEnabled})";
                }
                else
                {
                    sources["ArSyncEnabled"] = "default:false (invalid appSettings fallback)";
                }
            }
            else
            {
                sources["ArSyncEnabled"] = "default:false";
            }

            string arLookbackRaw = ReadSetting("TaxillaArSyncLookbackDays");
            int arSyncLookbackDays = 30;
            if (!string.IsNullOrWhiteSpace(arLookbackRaw) && int.TryParse(arLookbackRaw, out int lb) && lb > 0)
            {
                arSyncLookbackDays = lb;
                sources["ArSyncLookbackDays"] = $"appSettings:TaxillaArSyncLookbackDays ({arSyncLookbackDays})";
            }
            else
            {
                sources["ArSyncLookbackDays"] = "default:30";
            }

            string arBatchRaw = ReadSetting("TaxillaArSyncBatchSize");
            int arSyncBatchSize = 50;
            if (!string.IsNullOrWhiteSpace(arBatchRaw) && int.TryParse(arBatchRaw, out int bs) && bs > 0)
            {
                arSyncBatchSize = bs;
                sources["ArSyncBatchSize"] = $"appSettings:TaxillaArSyncBatchSize ({arSyncBatchSize})";
            }
            else
            {
                sources["ArSyncBatchSize"] = "default:50";
            }

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(tokenUrl)) missing.Add("TokenUrl (@TNX_INVF.U_UTA or appSettings:TaxillaTokenUrl)");
            if (string.IsNullOrWhiteSpace(clientId)) missing.Add("ClientId (@TNX_INVF.U_USM or appSettings:TaxillaClientId)");
            if (string.IsNullOrWhiteSpace(clientSecret)) missing.Add("ClientSecret (@TNX_INVF.U_BPI or appSettings:TaxillaClientSecret)");
            if (string.IsNullOrWhiteSpace(baseUrl)) missing.Add("BaseUrl (appSettings:TaxillaBaseUrl or valid TokenUrl)");
            if (string.IsNullOrWhiteSpace(serviceLayerUrl)) missing.Add("ServiceLayerUrl (appSettings:TaxillaServiceLayerUrl)");
            if (string.IsNullOrWhiteSpace(companyDb)) missing.Add("CompanyDb (appSettings:TaxillaSapCompanyDb)");
            if (string.IsNullOrWhiteSpace(sapUser)) missing.Add("SapUser (appSettings:TaxillaSapUser)");
            if (string.IsNullOrWhiteSpace(sapPassword)) missing.Add("SapPassword (appSettings:TaxillaSapPassword)");

            if (missing.Count > 0)
            {
                string prefix = string.IsNullOrWhiteSpace(rowSourceNote) ? string.Empty : rowSourceNote + "; ";
                throw new InvalidOperationException($"{prefix}Missing required configuration setting(s): {string.Join(", ", missing)}.");
            }

            ValidateAbsoluteHttpUri(tokenUrl, "TokenUrl");
            ValidateAbsoluteHttpUri(baseUrl, "BaseUrl");
            ValidateAbsoluteHttpUri(serviceLayerUrl, "ServiceLayerUrl");

            return new TaxillaConfig
            {
                TokenUrl = tokenUrl,
                ClientId = clientId,
                ClientSecret = clientSecret,
                BaseUrl = baseUrl,
                PostUrl = postUrl,
                ServiceLayerUrl = serviceLayerUrl,
                CompanyDb = companyDb?.Trim(),
                SapUser = sapUser?.Trim(),
                SapPassword = sapPassword?.Trim(),
                UdoEndpoint = udoEndpoint,
                ChildCollection = childCollection,
                DocTypeCode = docTypeCode,
                SetProcStatus = setProcStatus,
                ArSyncEnabled = arSyncEnabled,
                ArSyncLookbackDays = arSyncLookbackDays,
                ArSyncBatchSize = arSyncBatchSize,
                Sources = sources
            };
        }

        internal static string DeriveBaseUrlFromTokenUrl(string tokenUrl)
        {
            if (string.IsNullOrWhiteSpace(tokenUrl)) return string.Empty;
            Uri uri;
            if (!Uri.TryCreate(tokenUrl.Trim(), UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return string.Empty;
            }
            return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        }

        private static void ValidateAbsoluteHttpUri(string value, string settingName)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException($"Configuration setting '{settingName}' is not a valid absolute HTTP/HTTPS URL.");
            }
        }

        private string ReadSetting(string key)
        {
            string val = _appSettingReader(key);
            return string.IsNullOrWhiteSpace(val) ? string.Empty : val.Trim();
        }

        private static string ResolveWithFallback(
            string primaryValue,
            string primarySource,
            string fallbackValue,
            string fallbackSource,
            string settingKey,
            Dictionary<string, string> sources,
            string rowErrorNote)
        {
            if (!string.IsNullOrWhiteSpace(primaryValue))
            {
                sources[settingKey] = primarySource;
                return primaryValue.Trim();
            }

            if (!string.IsNullOrWhiteSpace(fallbackValue))
            {
                sources[settingKey] = string.IsNullOrWhiteSpace(rowErrorNote)
                    ? fallbackSource
                    : $"{fallbackSource} (fallback after {rowErrorNote})";
                return fallbackValue.Trim();
            }

            return string.Empty;
        }

        private static TnxInvfRow ReadHanaTnxInvfRow()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string hanaConn = null;
            if (TenantRegistry.IsTenantLoopEnabled)
            {
                var cur = TenantContext.Current;
                if (cur != null) hanaConn = cur.HanaConnection;
            }
            if (string.IsNullOrWhiteSpace(hanaConn) && !TenantRegistry.IsTenantLoopEnabled)
            {
                hanaConn = ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString;
            }

            if (string.IsNullOrWhiteSpace(hanaConn))
            {
                throw new InvalidOperationException("HanaConnection connection string is missing.");
            }

            const string query = @"SELECT ""U_UTA"",""U_CPL"",""U_USM"",""U_BPI"",""U_ACMQRC"" FROM ""@TNX_INVF"" ORDER BY ""Code"" LIMIT 1";
            try
            {
                using (var conn = HanaConnectionFactory.CreateConnection(hanaConn))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                        using (var reader = cmd.ExecuteReader())
                    {
                        if (!reader.Read())
                        {
                            sw.Stop();
                            TenXLogger.Info("TaxillaSync", "-", "-", "-", "HANA_CONFIG_QUERY", $"Query @TNX_INVF returned 0 rows (elapsedMs={sw.ElapsedMilliseconds}).");
                            return null;
                        }

                        var row = new TnxInvfRow
                        {
                            TokenUrl = reader.IsDBNull(0) ? string.Empty : reader.GetString(0)?.Trim(),
                            PostUrl = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)?.Trim(),
                            ClientId = reader.IsDBNull(2) ? string.Empty : reader.GetString(2)?.Trim(),
                            ClientSecret = reader.IsDBNull(3) ? string.Empty : reader.GetString(3)?.Trim(),
                            AcmQrc = reader.IsDBNull(4) ? string.Empty : reader.GetString(4)?.Trim()
                        };
                        sw.Stop();
                        TenXLogger.Info("TaxillaSync", "-", "-", "-", "HANA_CONFIG_QUERY", $"Query @TNX_INVF returned 1 row (elapsedMs={sw.ElapsedMilliseconds}).");
                        return row;
                    }
                }
            }
            }
            catch (Exception ex)
            {
                sw.Stop();
                TenXLogger.Error("TaxillaSync", "-", "-", "-", "HANA_CONFIG_QUERY", $"Query @TNX_INVF failed (elapsedMs={sw.ElapsedMilliseconds})", ex);
                throw;
            }
        }
    }

    public class TaxillaApiException : Exception
    {
        public int StatusCode { get; }
        public TaxillaApiException(int statusCode, string message, Exception inner = null)
            : base(message, inner)
        {
            StatusCode = statusCode;
        }
    }

    public class ServiceLayerConfigException : Exception
    {
        public string Stage { get; }
        public string UdoUrl { get; }
        public string TenantId { get; }
        public string CompanyDb { get; }
        public string SapCode { get; }
        public string SapMessage { get; }

        public ServiceLayerConfigException(string stage, string udoUrl, string tenantId, string companyDb, string sapCode, string sapMessage, Exception inner = null)
            : base($"Service Layer configuration error at stage '{stage}' for DB '{companyDb}', URL '{udoUrl}': SAP {sapCode} - {sapMessage}", inner)
        {
            Stage = stage;
            UdoUrl = udoUrl;
            TenantId = tenantId;
            CompanyDb = companyDb;
            SapCode = sapCode;
            SapMessage = sapMessage;
        }
    }

    internal interface ITaxillaSyncTransport
    {
        string GetAuthToken(TaxillaConfig config, string runId);
        string CallGetApi(string url, string token, string runId, string docRef, string txId);
        bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey);
        Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId);
        bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey);
        Task<string> PostUdoAsync(TaxillaSyncManager.MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId);
    }

    public class TaxillaSyncManager : IDiagnosticAPInvoiceService
    {
        public Exception LastException { get; private set; }
        public string LastFailureStage { get; private set; }
        internal bool LastApiCallFailed { get; private set; }
        internal string LastApiErrorMessage { get; private set; }
        private Exception _lastAuthException = null;

        internal const string DefaultUdoEndpoint = "TNX_INV_UDO";
        internal const string DefaultUdoChildCollection = "TNX_INV_DTLCollection";
        private const int DefaultMaxRetryAttempts = 5;
        private const int DefaultRetryBaseMinutes = 5;
        private const int DefaultRetryMaxBackoffMinutes = 60;
        private const int DefaultMaxXmlLength = 0;
        internal const string DefaultTaxillaDocTypeCode = "AP";
        public const string DefaultAPPartyMode = "NoSwap";
        public static string APPartyMode => GetConfigString("APPartyMode", DefaultAPPartyMode);
        private static readonly System.Text.RegularExpressions.Regex Rfc4122UuidRegex = new System.Text.RegularExpressions.Regex(
            @"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _tenantSyncSemaphores = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _tenantArSyncSemaphores = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, object> _tenantRetryLocks = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, object> _fileWriteLocks = new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        internal static string LogBaseDirectoryOverride { get; set; }
        internal static Func<DateTime> NowProvider { get; set; }
        private readonly ITaxillaConfigProvider _configProvider;
        private readonly ITaxillaSyncTransport _transport;
        private readonly TenantContext _tenant;
        private readonly string _instanceHanaConn;

        private CookieContainer _sessionCookieContainer = null;
        private string _sessionServiceLayerUrl = null;
        private bool _hasActiveSession = false;
        private long _totalSlLoginMs = 0;
        private int _slLoginCount = 0;
        private int _slPostCount = 0;
        private long _totalHanaQueryMs = 0;

        internal static string SanitizeDatabaseNameForFileName(string databaseName)
        {
            if (string.IsNullOrWhiteSpace(databaseName))
            {
                return "UNKNOWN";
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(databaseName.Length);
            foreach (char ch in databaseName.Trim())
            {
                if (char.IsWhiteSpace(ch) || ch == '/' || ch == '\\' || invalidChars.Contains(ch))
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }

            string sanitized = sb.ToString().Trim('_', '.');
            return string.IsNullOrWhiteSpace(sanitized) ? "UNKNOWN" : sanitized;
        }

        internal static string BuildDatabaseLogFileName(string databaseName, DateTime date)
        {
            string hfDbTag = TenXLogger.DatabaseTag;
            string safeDb = SanitizeDatabaseNameForFileName(databaseName);
            return $"{hfDbTag}_APINVOICE_SYNC_{safeDb}_{date:yyyyMMdd}.log";
        }

        internal static string ResolveDatabaseName(TaxillaConfig config, string liveHanaSchema = null)
        {
            if (!string.IsNullOrWhiteSpace(liveHanaSchema))
            {
                return liveHanaSchema.Trim();
            }

            if (!string.IsNullOrWhiteSpace(config?.CompanyDb))
            {
                return config.CompanyDb.Trim();
            }

            return "UNKNOWN";
        }

        private static string TryReadHanaCurrentSchema(IDbConnection openConn)
        {
            if (openConn == null || openConn.State != System.Data.ConnectionState.Open)
            {
                return null;
            }

            try
            {
                using (var cmd = openConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.GetCurrentSchemaQuery(openConn);
                    object result = cmd.ExecuteScalar();
                    string schema = result != null && result != DBNull.Value ? result.ToString()?.Trim() : null;
                    if (!string.IsNullOrWhiteSpace(schema))
                    {
                        return schema;
                    }
                }
            }
            catch
            {
                // Fall back to connection property if query fails
            }

            return string.IsNullOrWhiteSpace(openConn.Database) ? null : openConn.Database.Trim();
        }

        private static void AppendLineThreadSafe(string filePath, string content)
        {
            string fullPath = Path.GetFullPath(filePath);
            object fileLock = _fileWriteLocks.GetOrAdd(fullPath, _ => new object());
            string mutexName = TenXLogger.BuildFileMutexName(fullPath);
            lock (fileLock)
            {
                Mutex fileMutex = null;
                bool acquired = false;
                try
                {
                    fileMutex = new Mutex(false, mutexName);
                    try { acquired = fileMutex.WaitOne(5000); } catch (AbandonedMutexException) { acquired = true; }

                    using (var fs = new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    using (var writer = new StreamWriter(fs, Encoding.UTF8))
                    {
                        writer.Write(content);
                        writer.Flush();
                        fs.Flush();
                    }
                }
                catch
                {
                    // Logging should never throw into callers
                }
                finally
                {
                    if (acquired && fileMutex != null)
                    {
                        try { fileMutex.ReleaseMutex(); } catch { }
                    }
                    fileMutex?.Dispose();
                }
            }
        }

        public TaxillaSyncManager()
            : this(new DefaultTaxillaConfigProvider(), null, null)
        {
        }

        public TaxillaSyncManager(TenantContext tenant)
            : this(tenant != null ? new TenantTaxillaConfigProvider(tenant) : (ITaxillaConfigProvider)new DefaultTaxillaConfigProvider(), null, tenant)
        {
        }

        internal TaxillaSyncManager(ITaxillaConfigProvider configProvider, ITaxillaSyncTransport transport = null, TenantContext tenant = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _tenant = tenant;
            _instanceHanaConn = tenant != null && !string.IsNullOrWhiteSpace(tenant.HanaConnection)
                ? tenant.HanaConnection
                : (TenantRegistry.IsTenantLoopEnabled ? null : System.Configuration.ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString);
            _transport = transport ?? new DefaultTaxillaSyncTransport(this);
        }

        private SemaphoreSlim GetSyncSemaphore(string tenantKey)
        {
            string key = string.IsNullOrWhiteSpace(tenantKey) ? "__DEFAULT__" : tenantKey.Trim();
            return _tenantSyncSemaphores.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        }

        private static SemaphoreSlim GetArSyncSemaphore(string tenantKey)
        {
            string key = string.IsNullOrWhiteSpace(tenantKey) ? "__DEFAULT__" : tenantKey.Trim();
            return _tenantArSyncSemaphores.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        }

        internal static object GetRetryLock(string tenantKey)
        {
            string key = string.IsNullOrWhiteSpace(tenantKey) ? "__DEFAULT__" : tenantKey.Trim();
            return _tenantRetryLocks.GetOrAdd(key, _ => new object());
        }

        private sealed class DefaultTaxillaSyncTransport : ITaxillaSyncTransport
        {
            private readonly TaxillaSyncManager _owner;

            public DefaultTaxillaSyncTransport(TaxillaSyncManager owner)
            {
                _owner = owner;
            }

            public string GetAuthToken(TaxillaConfig config, string runId)
            {
                return _owner.GetTaxillaAuthToken(config, runId);
            }

            public string CallGetApi(string url, string token, string runId, string docRef, string txId)
            {
                return _owner.CallGetApi(url, token, runId, docRef, txId);
            }

            public bool IsDocumentDuplicate(string documentId, string runId, out string matchedKey)
            {
                return _owner.IsDocumentDuplicateInternal(documentId, runId, out matchedKey);
            }

            public Dictionary<string, string> BatchCheckDuplicates(IEnumerable<string> documentIds, string runId)
            {
                return _owner.BatchCheckDuplicatesInternal(documentIds, runId);
            }

            public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
            {
                return _owner.IsArDocumentDuplicateInternal(sapKey, instId, transId, runId, out matchedKey);
            }

            public Task<string> PostUdoAsync(MappedUdoPayload mapped, string instId, string transactionId, int attemptNumber, TaxillaConfig config, string runId)
            {
                return _owner.PostMappedUdoLiveAsync(mapped, mapped.Payload, instId, transactionId, attemptNumber, config, runId);
            }
        }

        /// <summary>
        /// Default parameterless sync method for Hangfire scheduling (syncs past configured days to today).
        /// </summary>
        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments()
        {
            return SyncAllIncomingDocuments(CancellationToken.None);
        }

        private T RunWithTenantScope<T>(Func<T> action)
        {
            if (_tenant == null)
            {
                return action();
            }

            var prev = TenantContext.Current;
            try
            {
                TenantContext.Current = _tenant;
                return action();
            }
            finally
            {
                TenantContext.Current = prev;
            }
        }

        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments(int? docEntry)
        {
            string routing = GetRoutingType(docEntry);
            if (routing == "1")
            {
                return RunWithTenantScope(() =>
                {
                    var tronManager = new TronStrideSyncManager();
                    return tronManager.SyncAllIncomingDocuments(docEntry);
                });
            }
            return SyncAllIncomingDocuments();
        }

        public string SyncTronStrideAPInvoices(string startDate = null, string endDate = null)
        {
            return RunWithTenantScope(() =>
            {
                var tronManager = new TronStrideSyncManager();
                return tronManager.SyncAPInvoices(startDate, endDate);
            });
        }

        public string SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null)
        {
            return RunWithTenantScope(() =>
            {
                var tronManager = new TronStrideSyncManager();
                return tronManager.SyncAPCreditMemos(startDate, endDate);
            });
        }

        public string SyncTronStrideARInvoices(string startDate = null, string endDate = null)
        {
            return RunWithTenantScope(() =>
            {
                var tronManager = new TronStrideSyncManager();
                return tronManager.SyncARInvoices(startDate, endDate);
            });
        }

        public string GetRoutingType(int? docEntry = null)
        {
            return RunWithTenantScope(() => TronStrideSyncManager.GetRoutingType(docEntry));
        }

        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments(CancellationToken cancellationToken)
        {
            string routing = GetRoutingType(null);
            if (routing == "1")
            {
                return RunWithTenantScope(() =>
                {
                    var tronManager = new TronStrideSyncManager();
                    return tronManager.SyncAllIncomingDocuments(cancellationToken);
                });
            }

            int lookbackDays = _tenant != null && _tenant.LookbackDays > 0 ? _tenant.LookbackDays : GetConfigInt("TaxillaSyncLookbackDays", 30);
            string startDate = DateTime.Today.AddDays(-lookbackDays).ToString("yyyy-MM-dd");
            string endDate = DateTime.Today.ToString("yyyy-MM-dd");
            return SyncAllIncomingDocuments(startDate, endDate, cancellationToken);
        }

        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments(string startDate, string endDate)
        {
            return SyncAllIncomingDocuments(startDate, endDate, CancellationToken.None);
        }

        [Hangfire.DisableConcurrentExecution(timeoutInSeconds: 1800)]
        public string SyncAllIncomingDocuments(string startDate, string endDate, CancellationToken cancellationToken)
        {
            string routing = GetRoutingType(null);
            if (routing == "1")
            {
                return RunWithTenantScope(() =>
                {
                    var tronManager = new TronStrideSyncManager();
                    return tronManager.SyncAllIncomingDocuments(startDate, endDate, cancellationToken);
                });
            }

            LastException = null;
            LastFailureStage = null;
            _lastAuthException = null;

            string runId = Guid.NewGuid().ToString("N").Substring(0, 8);
            var runSw = System.Diagnostics.Stopwatch.StartNew();

            string tenantKey = _tenant?.Id ?? "-";
            var syncSem = GetSyncSemaphore(tenantKey);
            if (!syncSem.Wait(0))
            {
                string busyMsg = $"AP Invoice Sync is already actively running for tenant '{tenantKey}'. Skipping concurrent execution to prevent duplicates.";
                TenXLogger.Warn("TaxillaSync", runId, "-", "-", "RUN_LOCK_BUSY", busyMsg);
                WriteLogToFileAsync("GENERAL", "WARNING", busyMsg, runId, "-", "RUN_LOCK_BUSY", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return $"[WARNING] {busyMsg}";
            }

            string machineName = Environment.MachineName;
            int pid = Process.GetCurrentProcess().Id;
            string jobId = TenXHangfireJobFilter.JobId;
            TenXLogger.Step("TaxillaSync", runId, "RUN_LOCK_ACQUIRED",
                $"Acquired exclusive sync semaphore for tenant '{tenantKey}'. machine={machineName}, pid={pid}, jobId={jobId}");

            IDisposable tenantScope = null;
            IDisposable dbScope = null;
            int totalDocsFound = 0;
            int totalProcessed = 0;
            int totalSkipped = 0;
            int totalFailed = 0;
            int totalDeferred = 0;
            int totalExhausted = 0;
            int totalSkippedUnsupportedType = 0;
            var permanentlyFailedDocs = new List<(string Id, string LastError)>();
            string activeDb = _tenant?.CompanyDb ?? "UNKNOWN";
            try
            {
                int lookbackDays = _tenant != null && _tenant.LookbackDays > 0 ? _tenant.LookbackDays : GetConfigInt("TaxillaSyncLookbackDays", 30);
                TaxillaConfig config;
                try
                {
                    config = _configProvider.LoadConfig();
                }
                catch (Exception cfgEx)
                {
                    LastFailureStage = "Configuration";
                    LastException = cfgEx;
                    TenXLogger.Error("TaxillaSync", runId, "-", "-", "CONFIG_LOAD", "Failed to load Taxilla/SAP configuration.", cfgEx);
                    WriteLogToFileAsync("CONFIG", "ERROR", "Failed to load Taxilla/SAP configuration: " + cfgEx.Message, runId, "-", "CONFIG_LOAD", alreadyLoggedToTenX: true, databaseName: "UNKNOWN").GetAwaiter().GetResult();
                    throw;
                }

                activeDb = ResolveDatabaseName(config);
                tenantScope = TenXLogger.BeginTenantScope(tenantKey, activeDb);
                TenXLogger.Info("TaxillaSync", runId, "-", "-", "AP_PARTY_MODE", $"AP_PARTY_MODE tenant={tenantKey} mode={APPartyMode}");
                dbScope = TenXLogger.BeginDatabaseScope(activeDb);

                // Run TenantGuard validation if tenant context is available
                if (_tenant != null)
                {
                    string hConn = !string.IsNullOrWhiteSpace(_tenant.HanaConnection)
                        ? _tenant.HanaConnection
                        : _instanceHanaConn;

                    if (!string.IsNullOrWhiteSpace(hConn))
                    {
                        using (var testConn = HanaConnectionFactory.CreateConnection(hConn))
                        {
                            try
                            {
                                TenantGuard.ValidateHanaConnection(_tenant, testConn);
                            }
                            catch (Exception connEx)
                            {
                                LastFailureStage = "Connection";
                                LastException = connEx;
                                TenXLogger.Error("TaxillaSync", runId, "-", "-", "CONNECTION_FAIL",
                                    $"HANA connection/validation failed for tenant '{tenantKey}' (DB: {activeDb}): {connEx.Message}", connEx);
                                throw;
                            }

                            string notReadyMsg;
                            if (!TenantGuard.CheckTenantReadiness(_tenant, testConn, false, out notReadyMsg))
                            {
                                runSw.Stop();
                                string skipMsg = $"Tenant '{_tenant.Id}' not ready: {notReadyMsg}";
                                LastFailureStage = "Readiness";
                                LastException = new InvalidOperationException(skipMsg);
                                TenXLogger.Warn("TaxillaSync", runId, "-", "-", "TENANT_NOT_READY", skipMsg);
                                return $"[SKIPPED] {skipMsg}";
                            }
                        }
                    }
                }

                string sourceSummary = FormatConfigSources(config);
                TenXLogger.Step("TaxillaSync", runId, "CONFIG_LOAD", sourceSummary);
                TenXLogger.Step("TaxillaSync", runId, "RUN_START",
                    $"RunId={runId}, tenant={tenantKey}, startDate={startDate}, endDate={endDate}, lookbackDays={lookbackDays}, setProcStatus={config.SetProcStatus}, {sourceSummary}");
                WriteLogToFileAsync("CONFIG", "INFO", "Loaded Taxilla/SAP config sources: " + sourceSummary, runId, "-", "CONFIG_LOAD", alreadyLoggedToTenX: true).GetAwaiter().GetResult();

                string accessToken = _transport.GetAuthToken(config, runId);
                if (string.IsNullOrEmpty(accessToken))
                {
                    LastFailureStage = "Authentication";
                    LastException = _lastAuthException ?? new InvalidOperationException("Taxilla Auth Failed: No access token returned.");
                    string authDetail = _lastAuthException != null ? $" ({_lastAuthException.GetType().Name}: {_lastAuthException.Message})" : "";
                    string errorMsg = "Taxilla Auth Failed." + authDetail;
                    TenXLogger.Error("TaxillaSync", runId, "-", "-", "TAXILLA_AUTH_FAIL", errorMsg, _lastAuthException);
                    WriteLogToFileAsync("GENERAL", "ERROR", errorMsg, runId, "-", "TAXILLA_AUTH_FAIL", alreadyLoggedToTenX: true, databaseName: activeDb).GetAwaiter().GetResult();
                    runSw.Stop();
                    TenXLogger.Error("TaxillaSync", runId, "-", "-", "RUN_END", $"Processed=0, Failed=0, Skipped=0, Deferred=0, PermanentlyFailed=0, elapsedMs={runSw.ElapsedMilliseconds}, finalLevel=ERROR");
                    return $"[ERROR] {errorMsg}";
                }

                int pagingState = 1;
                int fetchSize = 100;
                bool hasMorePages = true;

                int maxRetryAttempts = GetConfigInt("TaxillaMaxRetryAttempts", DefaultMaxRetryAttempts);
                int retryBaseMinutes = GetConfigInt("TaxillaRetryBaseMinutes", DefaultRetryBaseMinutes);
                int retryMaxBackoffMinutes = GetConfigInt("TaxillaRetryMaxBackoffMinutes", DefaultRetryMaxBackoffMinutes);
                string retryStatePath = GetRetryStateFilePath();

                // In-memory deduplication set across the current batch execution
                var processedIdentifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                bool logDupDetail = Startup.GetLogDuplicateSkipDetail();

                while (hasMorePages)
                {
                    string listUrl = $"{config.BaseUrl}/accesspoint/v1/instance-identifiers?startDate={startDate}&endDate={endDate}&fetchSize={fetchSize}&pagingState={pagingState}&status=SUCCESS";
                    var pageSw = System.Diagnostics.Stopwatch.StartNew();
                    string jsonResponse = null;
                    try
                    {
                        jsonResponse = ExecuteGetWithAuthRetry(listUrl, ref accessToken, config, runId, "-", "LIST_PAGE");
                    }
                    catch (TaxillaApiException taxEx) when (taxEx.StatusCode == 401)
                    {
                        LastFailureStage = "Authentication";
                        throw;
                    }
                    catch (Exception)
                    {
                        LastFailureStage = "ListPageFetch";
                        throw;
                    }
                    pageSw.Stop();

                    if (string.IsNullOrEmpty(jsonResponse))
                    {
                        if (LastApiCallFailed)
                        {
                            LastFailureStage = "ListPageFetch";
                            throw new InvalidOperationException($"Taxilla list page API call failed for page {pagingState}: {LastApiErrorMessage}");
                        }
                        TenXLogger.Step("TaxillaSync", runId, "LIST_PAGE", $"page={pagingState}, url={listUrl}, itemCount=0, elapsedMs={pageSw.ElapsedMilliseconds}");
                        break;
                    }

                    JObject parsedResponse = JObject.Parse(jsonResponse);
                    JArray items = (JArray)parsedResponse["response"];

                    int itemCount = items?.Count ?? 0;
                    totalDocsFound += itemCount;
                    TenXLogger.Step("TaxillaSync", runId, "LIST_PAGE", $"page={pagingState}, url={listUrl}, itemCount={itemCount}, elapsedMs={pageSw.ElapsedMilliseconds}");
                    if (items == null || items.Count == 0) break;

                    // Process every document returned by Taxilla API without prefix-based filtering
                    var candidateItems = items != null ? items.OfType<JObject>().ToList() : new List<JObject>();
                    if (candidateItems.Count == 0) continue;

                    // Preflight UDO endpoint check is validated on demand before post via cached ValidateUdoEndpointPreflight

                    // Batch duplicate checking for the filtered page items
                    var pageIds = candidateItems.Select(it => it["instanceIdentifier"]?.ToString()).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
                    var batchDups = _transport.BatchCheckDuplicates(pageIds, runId);
                    int pageDuplicatesCount = 0;

                    int docPos = 0;
                    bool canceledBetweenDocs = false;
                    foreach (JObject item in candidateItems)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            canceledBetweenDocs = true;
                            TenXLogger.Warn("TaxillaSync", runId, "-", "-", "TENANT_CANCELED",
                                $"Cancellation requested for tenant '{tenantKey}'. Stopping after completing previous document.");
                            break;
                        }

                        docPos++;
                        string transactionId = item["instanceIdentifier"]?.ToString();

                        if (string.IsNullOrEmpty(transactionId)) continue;

                        // 1. In-memory check for current batch
                        if (processedIdentifiers.Contains(transactionId))
                        {
                            continue;
                        }
                        processedIdentifiers.Add(transactionId);

                        var docSw = System.Diagnostics.Stopwatch.StartNew();
                        TenXLogger.Step("TaxillaSync", runId, transactionId, transactionId, "DOC_BEGIN", $"instanceId={transactionId}, position={docPos} of {itemCount} on page={pagingState}");

                        int currentAttempt = 1;
                        try
                        {
                            // ==========================================
                            // PREVENT DUPLICATES: Check Database First
                            // ==========================================
                            string matchedKey = "none";
                            bool isDup = false;
                            if (batchDups != null)
                            {
                                isDup = batchDups.TryGetValue(transactionId, out matchedKey);
                            }
                            else
                            {
                                var hsw = System.Diagnostics.Stopwatch.StartNew();
                                isDup = _transport.IsDocumentDuplicate(transactionId, runId, out matchedKey);
                                hsw.Stop();
                                _totalHanaQueryMs += hsw.ElapsedMilliseconds;
                            }

                            if (isDup)
                            {
                                if (!string.Equals(matchedKey, "error-failsafe", StringComparison.OrdinalIgnoreCase))
                                {
                                    ClearRetryState(retryStatePath, transactionId);
                                }
                                pageDuplicatesCount++;
                                totalSkipped++;
                                docSw.Stop();
                                if (logDupDetail)
                                {
                                    string skipMsg = $"Skipping {transactionId} - Already exists in SAP UDO (@TNX_INV_HDR).";
                                    TenXLogger.Step("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT", $"outcome=SKIPPED_DUPLICATE, matchedKey={matchedKey}, elapsedMs={docSw.ElapsedMilliseconds}");
                                    WriteLogToFileAsync(transactionId, "WARNING", skipMsg, runId, transactionId, "DOC_DUPLICATE_CHECK", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                }
                                continue;
                            }

                            // Check bounded retry / backoff state before calling Taxilla/SAP
                            var retryCheck = CheckRetryEligibility(retryStatePath, transactionId, DateTime.UtcNow, maxRetryAttempts);
                            string safeLastError = SanitizeLastErrorForLog(retryCheck.LastError);
                            TenXLogger.Step("TaxillaSync", runId, transactionId, transactionId, "DOC_RETRY_CHECK",
                                $"attempt={retryCheck.AttemptCount}, nextAttempt={retryCheck.NextAttemptNumber}, inBackoff={retryCheck.IsInBackoff}, permanentlyFailed={retryCheck.IsPermanentlyFailed}, nextRetryUtc={(retryCheck.NextRetryUtc > DateTime.MinValue ? retryCheck.NextRetryUtc.ToString("yyyy-MM-dd HH:mm:ss") : "-")}, lastError={safeLastError}");

                            if (retryCheck.IsPermanentlyFailed)
                            {
                                totalExhausted++;
                                permanentlyFailedDocs.Add((transactionId, retryCheck.LastError));
                                docSw.Stop();
                                string exhaustedMsg = $"Skipping {transactionId} - Permanently failed after {retryCheck.AttemptCount}/{maxRetryAttempts} attempts. LastError: {retryCheck.LastError}";
                                TenXLogger.Info("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT", $"outcome=EXHAUSTED, lastError={safeLastError}, elapsedMs={docSw.ElapsedMilliseconds}");
                                WriteLogToFileAsync(transactionId, "INFO", exhaustedMsg, runId, transactionId, "DOC_RETRY_CHECK", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                continue;
                            }
                            if (retryCheck.IsInBackoff)
                            {
                                totalDeferred++;
                                docSw.Stop();
                                string deferMsg = $"Deferring {transactionId} (Attempt {retryCheck.AttemptCount}/{maxRetryAttempts}) until {retryCheck.NextRetryUtc:yyyy-MM-dd HH:mm:ss} UTC. LastError: {retryCheck.LastError}";
                                TenXLogger.Step("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT", $"outcome=DEFERRED, lastError={safeLastError}, elapsedMs={docSw.ElapsedMilliseconds}");
                                WriteLogToFileAsync(transactionId, "INFO", deferMsg, runId, transactionId, "DOC_RETRY_CHECK", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                continue;
                            }
                            currentAttempt = retryCheck.NextAttemptNumber;

                            // 2. Retrieve Current Status
                            DocumentStatusResult statusResult = GetDocumentStatus(transactionId, ref accessToken, config, runId);

                            // 3. Check if we successfully got the FlowTransactionId before proceeding
                            if (string.IsNullOrEmpty(statusResult.FlowTransactionId))
                            {
                                var failEntry = RecordRetryFailure(retryStatePath, transactionId, null, $"Missing FlowTransactionId (Status: {statusResult.Status})", DateTime.UtcNow, maxRetryAttempts, retryBaseMinutes, retryMaxBackoffMinutes);
                                totalFailed++;
                                docSw.Stop();
                                TenXLogger.Warn("TaxillaSync", runId, transactionId, transactionId, "DOC_RETRY_RECORDED",
                                    $"attempt={failEntry.AttemptCount}, max={maxRetryAttempts}, nextRetryUtc={(failEntry.NextRetryUtc > DateTime.MinValue ? failEntry.NextRetryUtc.ToString("yyyy-MM-dd HH:mm:ss") : "-")}, permanentlyFailed={failEntry.PermanentlyFailed}");
                                TenXLogger.Error("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT", $"outcome=FAILED (Missing FlowTransactionId), elapsedMs={docSw.ElapsedMilliseconds}");
                                WriteLogToFileAsync(transactionId, "ERROR", $"Attempt {failEntry.AttemptCount}/{maxRetryAttempts} failed for {transactionId}: Missing FlowTransactionId (Status: {statusResult.Status}).", runId, transactionId, "DOC_STATUS_FETCH", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                continue;
                            }

                            if (processedIdentifiers.Contains(statusResult.FlowTransactionId))
                            {
                                continue;
                            }
                            processedIdentifiers.Add(statusResult.FlowTransactionId);

                            bool flowTxDup = false;
                            if (batchDups != null)
                            {
                                flowTxDup = batchDups.TryGetValue(statusResult.FlowTransactionId, out matchedKey);
                            }
                            else
                            {
                                var hsw = System.Diagnostics.Stopwatch.StartNew();
                                flowTxDup = _transport.IsDocumentDuplicate(statusResult.FlowTransactionId, runId, out matchedKey);
                                hsw.Stop();
                                _totalHanaQueryMs += hsw.ElapsedMilliseconds;
                            }

                            if (flowTxDup)
                            {
                                if (!string.Equals(matchedKey, "error-failsafe", StringComparison.OrdinalIgnoreCase))
                                {
                                    ClearRetryState(retryStatePath, transactionId);
                                }
                                pageDuplicatesCount++;
                                totalSkipped++;
                                docSw.Stop();
                                if (logDupDetail)
                                {
                                    string skipMsg = $"Skipping {transactionId} (FlowTx: {statusResult.FlowTransactionId}) - Already exists in SAP UDO (@TNX_INV_HDR).";
                                    TenXLogger.Step("TaxillaSync", runId, transactionId, statusResult.FlowTransactionId, "DOC_RESULT", $"outcome=SKIPPED_DUPLICATE, matchedKey={matchedKey}, elapsedMs={docSw.ElapsedMilliseconds}");
                                    WriteLogToFileAsync(transactionId, "WARNING", skipMsg, runId, transactionId, "DOC_DUPLICATE_CHECK", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                }
                                continue;
                            }

                            // 4. Retrieve Complete Document XML
                            string xmlData = GetDocumentXmlStream(transactionId, statusResult.FlowTransactionId, ref accessToken, config, runId);

                            if (string.IsNullOrEmpty(xmlData))
                            {
                                var failEntry = RecordRetryFailure(retryStatePath, transactionId, statusResult.FlowTransactionId, "Empty XML stream returned from Taxilla.", DateTime.UtcNow, maxRetryAttempts, retryBaseMinutes, retryMaxBackoffMinutes);
                                totalFailed++;
                                docSw.Stop();
                                TenXLogger.Warn("TaxillaSync", runId, transactionId, statusResult.FlowTransactionId, "DOC_RETRY_RECORDED",
                                    $"attempt={failEntry.AttemptCount}, max={maxRetryAttempts}, nextRetryUtc={(failEntry.NextRetryUtc > DateTime.MinValue ? failEntry.NextRetryUtc.ToString("yyyy-MM-dd HH:mm:ss") : "-")}, permanentlyFailed={failEntry.PermanentlyFailed}");
                                TenXLogger.Error("TaxillaSync", runId, transactionId, statusResult.FlowTransactionId, "DOC_RESULT", $"outcome=FAILED (Empty XML), elapsedMs={docSw.ElapsedMilliseconds}");
                                WriteLogToFileAsync(transactionId, "ERROR", $"Attempt {failEntry.AttemptCount}/{maxRetryAttempts} failed for {transactionId} (FlowTx: {statusResult.FlowTransactionId}): Empty XML stream.", runId, transactionId, "DOC_XML_FETCH", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                                continue;
                            }

                            // 5. Parse XML & Store Everything into UDO
                            bool saved = ParseAndSaveComprehensiveDataToUDO(xmlData, statusResult.FlowTransactionId, statusResult.Status, currentAttempt, config, runId, transactionId).GetAwaiter().GetResult();
                            docSw.Stop();
                            if (saved)
                            {
                                ClearRetryState(retryStatePath, transactionId);
                                totalProcessed++;
                                TenXLogger.Step("TaxillaSync", runId, transactionId, statusResult.FlowTransactionId, "DOC_RESULT", $"outcome=PROCESSED, elapsedMs={docSw.ElapsedMilliseconds}");
                            }
                            else
                            {
                                ClearRetryState(retryStatePath, transactionId);
                                totalSkipped++;
                                TenXLogger.Step("TaxillaSync", runId, transactionId, statusResult.FlowTransactionId, "DOC_RESULT", $"outcome=SKIPPED_DUPLICATE, elapsedMs={docSw.ElapsedMilliseconds}");
                            }
                        }
                        catch (ServiceLayerConfigException slEx)
                        {
                            docSw.Stop();
                            LastFailureStage = slEx.Stage;
                            LastException = slEx;
                            TenXLogger.Error("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT",
                                $"outcome=CONFIG_ERROR, stage={slEx.Stage}, udoUrl={slEx.UdoUrl}, companyDb={slEx.CompanyDb}, sapCode={slEx.SapCode}. Hint: verify UDO code in OUDO; restart/refresh Service Layer; check tenant udoEndpoint.", slEx);
                            WriteLogToFileAsync(transactionId, "ERROR",
                                $"Service Layer configuration error: {slEx.Message}. Hint: verify UDO code in OUDO; restart/refresh Service Layer; check tenant udoEndpoint.",
                                runId, transactionId, "SL_CONFIG_ERROR", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                            throw;
                        }
                        catch (TaxillaApiException taxEx) when (taxEx.StatusCode == 401)
                        {
                            throw;
                        }
                        catch (Exception docEx)
                        {
                            totalFailed++;
                            docSw.Stop();
                            var failEntry = RecordRetryFailure(retryStatePath, transactionId, null, docEx.Message, DateTime.UtcNow, maxRetryAttempts, retryBaseMinutes, retryMaxBackoffMinutes);
                            TenXLogger.Warn("TaxillaSync", runId, transactionId, transactionId, "DOC_RETRY_RECORDED",
                                $"attempt={failEntry.AttemptCount}, max={maxRetryAttempts}, nextRetryUtc={(failEntry.NextRetryUtc > DateTime.MinValue ? failEntry.NextRetryUtc.ToString("yyyy-MM-dd HH:mm:ss") : "-")}, permanentlyFailed={failEntry.PermanentlyFailed}");
                            TenXLogger.Error("TaxillaSync", runId, transactionId, transactionId, "DOC_RESULT", $"outcome=FAILED, elapsedMs={docSw.ElapsedMilliseconds}", docEx);

                            string retryStatus = failEntry.PermanentlyFailed
                                ? $"Max retries reached ({failEntry.AttemptCount}/{maxRetryAttempts}); flagged as permanently failed."
                                : $"Attempt {failEntry.AttemptCount}/{maxRetryAttempts}; next retry after {failEntry.NextRetryUtc:yyyy-MM-dd HH:mm:ss} UTC.";
                            string docErrMsg = $"Error on {transactionId} ({retryStatus}): {docEx.Message}";
                            WriteLogToFileAsync(transactionId, "ERROR", docErrMsg, runId, transactionId, "DOC_RESULT", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                        }
                    }

                    if (!logDupDetail && pageDuplicatesCount > 0)
                    {
                        TenXLogger.Info("TaxillaSync", runId, "-", "-", "PAGE_DUPLICATES_SUMMARY",
                            $"page={pagingState}, itemsOnPage={itemCount}, skippedDuplicates={pageDuplicatesCount}");
                    }

                    TenXLogger.Step("TaxillaSync", runId, "PAGE_END",
                        $"page={pagingState}, processed={totalProcessed}, failed={totalFailed}, skipped={totalSkipped}, deferred={totalDeferred}, exhausted={totalExhausted}");

                    if (canceledBetweenDocs || cancellationToken.IsCancellationRequested)
                    {
                        hasMorePages = false;
                        break;
                    }

                    if (items.Count < fetchSize)
                    {
                        hasMorePages = false;
                    }
                    else
                    {
                        pagingState += 1;
                    }
                }

                if (totalSkippedUnsupportedType > 0)
                {
                    TenXLogger.Info("TaxillaSync", runId, "-", "-", "DOC_TYPE_FILTER_SUMMARY",
                        $"outcome=SKIPPED_UNSUPPORTED_TYPE, count={totalSkippedUnsupportedType}");
                }

                if (permanentlyFailedDocs.Count > 0)
                {
                    var top3 = permanentlyFailedDocs.Take(3).Select(d =>
                    {
                        string err = d.LastError ?? "";
                        if (err.Length > 200) err = err.Substring(0, 200) + "...";
                        return $"{d.Id}: {err}";
                    });
                    TenXLogger.Warn("TaxillaSync", runId, "-", "-", "PERMANENTLY_FAILED_SUMMARY",
                        $"count={permanentlyFailedDocs.Count}, samples=[{string.Join("; ", top3)}]");
                }

                runSw.Stop();
                string summaryText = FormatSyncSummary(startDate, endDate, totalProcessed, totalFailed, totalSkipped, totalDeferred, totalExhausted);
                string logLevel = totalFailed > 0 ? "ERROR" : (totalExhausted > 0 && totalProcessed == 0 ? "WARNING" : "SUCCESS");
                string tenXFinalLevel = totalFailed > 0 ? "ERROR" : (totalExhausted > 0 && totalProcessed == 0 ? "WARNING" : "INFO");
                TenXLogger.Step("TaxillaSync", runId, "RUN_END",
                    $"Processed={totalProcessed}, Failed={totalFailed}, Skipped={totalSkipped}, Deferred={totalDeferred}, PermanentlyFailed={totalExhausted}, elapsedMs={runSw.ElapsedMilliseconds}, finalLevel={tenXFinalLevel}");
                WriteLogToFileAsync("GENERAL", logLevel, summaryText, runId, "-", "RUN_END", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return $"[{logLevel}] {summaryText}";
            }
            catch (Exception ex)
            {
                runSw.Stop();
                LastException = LastException ?? ex;
                if (ex is ServiceLayerConfigException slConfigEx)
                {
                    LastFailureStage = slConfigEx.Stage;
                }
                else if (ex is TaxillaApiException taxEx && taxEx.StatusCode == 401)
                {
                    LastFailureStage = "Authentication";
                }
                LastFailureStage = LastFailureStage ?? "SyncExecution";
                string stage = LastFailureStage;
                string globalErrMsg = $"[{stage}] Sync Error: {ex.Message}";
                TenXLogger.Error("TaxillaSync", runId, "-", "-", stage.ToUpperInvariant(), $"Sync failed at stage '{stage}' (elapsedMs={runSw.ElapsedMilliseconds})", ex);
                WriteLogToFileAsync("GENERAL", "ERROR", globalErrMsg, runId, "-", stage.ToUpperInvariant(), alreadyLoggedToTenX: true, databaseName: activeDb).GetAwaiter().GetResult();
                TenXLogger.Step("TaxillaSync", runId, "RUN_END",
                    $"Processed={totalProcessed}, Failed={totalFailed}, Skipped={totalSkipped}, Deferred={totalDeferred}, PermanentlyFailed={totalExhausted}, elapsedMs={runSw.ElapsedMilliseconds}, finalLevel=ERROR");
                return $"[ERROR] {globalErrMsg}";
            }
            finally
            {
                // Logout from Service Layer if an active session was established
                if (_hasActiveSession && _sessionCookieContainer != null)
                {
                    bool logoutOk = TryLogoutServiceLayer(_sessionServiceLayerUrl, _sessionCookieContainer);
                    TenXLogger.Step("TaxillaSync", runId, "-", "-", "SL_LOGOUT", $"status={(logoutOk ? "ok" : "failed")}");
                    _hasActiveSession = false;
                    _sessionCookieContainer = null;
                }

                // Log session reuse savings if posts occurred
                if (_slPostCount > 0 && _slLoginCount > 0)
                {
                    long avgLoginMs = _totalSlLoginMs / _slLoginCount;
                    long timeSavedMs = Math.Max(0, (_slPostCount - _slLoginCount) * avgLoginMs);
                    TenXLogger.Info("TaxillaSync", runId, "-", "-", "SL_SESSION_SUMMARY",
                        $"Reused SL session for {_slPostCount} posts. Total logins: {_slLoginCount} ({_totalSlLoginMs}ms). Estimated time saved: {timeSavedMs}ms.");
                }

                // Single-line TENANT_PERF_SUMMARY INFO line per tenant
                TenXLogger.Info("TaxillaSync", runId, "-", "-", "TENANT_PERF_SUMMARY",
                    $"durationMs={runSw.ElapsedMilliseconds}, docsFound={totalDocsFound}, docsProcessed={totalProcessed}, docsDuplicate={totalSkipped}, slPosts={_slPostCount}, slLoginMs={_totalSlLoginMs}, hanaQueryMs={_totalHanaQueryMs}");

                dbScope?.Dispose();
                tenantScope?.Dispose();
                syncSem.Release();
            }
        }

        public class DocumentStatusResult
        {
            public string Status { get; set; } // Holds the status or message
            public string FlowTransactionId { get; set; } // Required to download the XML
        }

        private static string FormatConfigSources(TaxillaConfig config)
        {
            if (config?.Sources == null || config.Sources.Count == 0) return string.Empty;
            var sourceEntries = config.Sources
                .OrderBy(kvp => kvp.Key, StringComparer.Ordinal)
                .Select(kvp => $"{kvp.Key} from {kvp.Value}");
            return string.Join("; ", sourceEntries);
        }

        private DocumentStatusResult GetDocumentStatus(string instanceId, string token, TaxillaConfig config, string runId)
        {
            string currentToken = token;
            return GetDocumentStatus(instanceId, ref currentToken, config, runId);
        }

        private DocumentStatusResult GetDocumentStatus(string instanceId, ref string token, TaxillaConfig config, string runId)
        {
            var result = new DocumentStatusResult
            {
                Status = "UNKNOWN",
                FlowTransactionId = ""
            };

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string statusUrl = $"{config.BaseUrl}/accesspoint/v1/transactions/INBOUND/{instanceId}";
                string jsonResponse = ExecuteGetWithAuthRetry(statusUrl, ref token, config, runId, instanceId, instanceId);

                if (!string.IsNullOrEmpty(jsonResponse))
                {
                    JObject parsed = JObject.Parse(jsonResponse);
                    JArray flowArray = (JArray)parsed.SelectToken("response.transactionDetailFlow");

                    if (flowArray != null && flowArray.Count > 0)
                    {
                        foreach (JObject trans in flowArray)
                        {
                            if (trans["transmissionType"]?.ToString().ToLower() == "inbound")
                            {
                                result.FlowTransactionId = trans["transactionId"]?.ToString();
                                result.Status = trans["status"]?.ToString();
                                break;
                            }
                        }
                    }
                    else
                    {
                        result.Status = "No transaction details found in response.";
                    }
                }
                sw.Stop();
                TenXLogger.Step("TaxillaSync", runId, instanceId, result.FlowTransactionId, "DOC_STATUS_FETCH",
                    $"flowTxId={result.FlowTransactionId}, status={result.Status}, elapsedMs={sw.ElapsedMilliseconds}");
            }
            catch (TaxillaApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                sw.Stop();
                result.Status = "FAILED: " + ex.Message;
                TenXLogger.Error("TaxillaSync", runId, instanceId, instanceId, "DOC_STATUS_FETCH", $"GetDocumentStatus failed (elapsedMs={sw.ElapsedMilliseconds})", ex);
                WriteLogToFileAsync(instanceId, "ERROR", "GetDocumentStatus Failed: " + ex.Message, runId, instanceId, "DOC_STATUS_FETCH", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
            }

            return result;
        }

        private string GetDocumentXmlStream(string docRef, string transactionId, string token, TaxillaConfig config, string runId)
        {
            string currentToken = token;
            return GetDocumentXmlStream(docRef, transactionId, ref currentToken, config, runId);
        }

        private string GetDocumentXmlStream(string docRef, string transactionId, ref string token, TaxillaConfig config, string runId)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string streamUrl = $"{config.BaseUrl}/accesspoint/v1/artifacts/transaction-stream?transactionId={transactionId}";
            string xml = ExecuteGetWithAuthRetry(streamUrl, ref token, config, runId, docRef, transactionId);
            sw.Stop();
            TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "DOC_XML_FETCH",
                $"xmlLength={(xml != null ? xml.Length : 0)}, elapsedMs={sw.ElapsedMilliseconds}");
            return xml;
        }

        private string ExecuteGetWithAuthRetry(
            string url,
            ref string currentToken,
            TaxillaConfig config,
            string runId,
            string docRef,
            string txId)
        {
            try
            {
                return _transport.CallGetApi(url, currentToken, runId, docRef, txId);
            }
            catch (TaxillaApiException firstEx) when (firstEx.StatusCode == 401)
            {
                string cacheKey = (config.ClientId ?? "") + ":" + (config.TokenUrl ?? "");
                _tokenCache.TryRemove(cacheKey, out _);

                TenXLogger.Warn("TaxillaSync", runId, docRef, txId, "TAXILLA_AUTH_REFRESH",
                    $"Received HTTP 401 from Taxilla for URL {url}. Evicted cached token and refreshing access token for client '{config.ClientId}'.");
                WriteLogToFileAsync("AUTH", "WARNING", "Received HTTP 401. Evicted cached token and refreshing access token.", runId, docRef, "TAXILLA_AUTH_REFRESH", alreadyLoggedToTenX: true).GetAwaiter().GetResult();

                string newToken = _transport.GetAuthToken(config, runId);
                if (string.IsNullOrEmpty(newToken))
                {
                    LastFailureStage = "Authentication";
                    TenXLogger.Error("TaxillaSync", runId, docRef, txId, "TAXILLA_AUTH_FAIL",
                        $"Taxilla token acquisition returned empty token after 401 refresh for client '{config.ClientId}'.");
                    WriteLogToFileAsync("AUTH", "ERROR", "Taxilla token acquisition returned empty token after 401 refresh.", runId, docRef, "TAXILLA_AUTH_FAIL", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                    throw new TaxillaApiException(401, "Taxilla token acquisition returned empty token after 401 refresh.", firstEx);
                }

                currentToken = newToken;

                try
                {
                    return _transport.CallGetApi(url, currentToken, runId, docRef, txId);
                }
                catch (TaxillaApiException retryEx) when (retryEx.StatusCode == 401)
                {
                    LastFailureStage = "Authentication";
                    TenXLogger.Error("TaxillaSync", runId, docRef, txId, "TAXILLA_AUTH_FAIL",
                        $"Taxilla GET request still unauthorized (HTTP 401) after token refresh for URL {url}.", retryEx);
                    WriteLogToFileAsync("AUTH", "ERROR", $"Taxilla GET request still unauthorized (HTTP 401) after token refresh for URL {url}.", runId, docRef, "TAXILLA_AUTH_FAIL", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                    throw;
                }
            }
        }

        private string CallGetApi(string url, string token, string runId, string docRef, string txId)
        {
            LastApiCallFailed = false;
            LastApiErrorMessage = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                ApplyHttpTimeouts(request);
                request.Method = "GET";
                request.Headers.Add("Authorization", "Bearer " + token);
                request.Accept = "application/json";

                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    string body = reader.ReadToEnd();
                    sw.Stop();
                    TenXLogger.Step("TaxillaSync", runId, docRef, txId, "TAXILLA_HTTP_GET",
                        $"GET {url} -> HTTP {(int)response.StatusCode} {response.StatusCode}, responseLength={body?.Length ?? 0}, elapsedMs={sw.ElapsedMilliseconds}");
                    return body;
                }
            }
            catch (WebException wex)
            {
                sw.Stop();
                int statusCode = wex.Response is HttpWebResponse httpResp ? (int)httpResp.StatusCode : 0;
                if (statusCode == 401)
                {
                    throw new TaxillaApiException(401, $"HTTP 401 Unauthorized for URL {url}", wex);
                }
                LastApiCallFailed = true;
                LastApiErrorMessage = $"HTTP {statusCode}: {wex.Message}";
                TenXLogger.Error("TaxillaSync", runId, docRef, txId, "TAXILLA_HTTP_GET",
                    $"GET {url} failed (HTTP {statusCode}, elapsedMs={sw.ElapsedMilliseconds})", wex);
                WriteLogToFileAsync("API", "ERROR", $"API Call Failed for URL {url}: {wex.Message}", runId, docRef, "TAXILLA_HTTP_GET", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return string.Empty;
            }
            catch (Exception ex)
            {
                sw.Stop();
                LastApiCallFailed = true;
                LastApiErrorMessage = ex.Message;
                TenXLogger.Error("TaxillaSync", runId, docRef, txId, "TAXILLA_HTTP_GET",
                    $"GET {url} failed (elapsedMs={sw.ElapsedMilliseconds})", ex);
                WriteLogToFileAsync("API", "ERROR", $"API Call Failed for URL {url}: {ex.Message}", runId, docRef, "TAXILLA_HTTP_GET", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return string.Empty;
            }
        }

        public bool IsDocumentDuplicate(string documentId)
        {
            string matchedKey;
            return IsDocumentDuplicateInternal(documentId, "-", out matchedKey);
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
            return System.Configuration.ConfigurationManager.ConnectionStrings["HanaConnection"]?.ConnectionString;
        }

        internal Dictionary<string, string> BatchCheckDuplicatesInternal(IEnumerable<string> documentIds, string runId)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var ids = documentIds?.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim().ToUpperInvariant()).Distinct().ToList();
            if (ids == null || ids.Count == 0) return result;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string connStr = GetEffectiveHanaConnectionString();
                if (string.IsNullOrWhiteSpace(connStr))
                {
                    throw new InvalidOperationException("HanaConnection connection string is missing.");
                }

                using (IDbConnection conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string liveSchema = TryReadHanaCurrentSchema(conn);
                    using (IDisposable hanaDbScope = !string.IsNullOrWhiteSpace(liveSchema) ? TenXLogger.BeginDatabaseScope(liveSchema) : null)
                    {
                        var inPlaceholders = string.Join(", ", ids.Select((_, idx) => "?"));
                        string query = $@"SELECT ""U_InstId"" FROM ""@TNX_INV_HDR"" 
                                         WHERE ""U_TYPE"" = 'AP' AND UPPER(TRIM(""U_InstId"")) IN ({inPlaceholders})";

                        using (IDbCommand cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                            for (int i = 0; i < ids.Count; i++)
                            {
                                HanaConnectionFactory.AddParameter(cmd, "pInst" + i, ids[i]);
                            }

                            using (var reader = cmd.ExecuteReader())
                            {
                                while (reader.Read())
                                {
                                    string dbInst = reader.IsDBNull(0) ? string.Empty : reader.GetString(0)?.Trim();
                                    if (!string.IsNullOrEmpty(dbInst))
                                    {
                                        result[dbInst] = "U_InstId";
                                    }
                                }
                            }
                        }
                    }
                }
                sw.Stop();
                _totalHanaQueryMs += sw.ElapsedMilliseconds;
                int distinctFoundDuplicates = ids.Count(id => result.ContainsKey(id));
                TenXLogger.Step("TaxillaSync", runId, "-", "-", "BATCH_DUP_CHECK",
                    $"checkedIds={ids.Count}, foundDuplicates={distinctFoundDuplicates}, elapsedMs={sw.ElapsedMilliseconds}");
                return result;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _totalHanaQueryMs += sw.ElapsedMilliseconds;
                TenXLogger.Warn("TaxillaSync", runId, "-", "-", "BATCH_DUP_FALLBACK",
                    $"Batch duplicate check failed; falling back to per-document check: {ex.Message}");
                return null;
            }
        }

        internal bool IsDocumentDuplicateInternal(string documentId, string runId, out string matchedKey)
        {
            matchedKey = "none";
            if (string.IsNullOrWhiteSpace(documentId)) return false;

            string trimmedId = documentId.Trim().ToUpperInvariant();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                string connStr = GetEffectiveHanaConnectionString();
                if (string.IsNullOrWhiteSpace(connStr))
                {
                    throw new InvalidOperationException("HanaConnection connection string is missing.");
                }

                using (IDbConnection conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string liveSchema = TryReadHanaCurrentSchema(conn);
                    using (IDisposable hanaDbScope = !string.IsNullOrWhiteSpace(liveSchema) ? TenXLogger.BeginDatabaseScope(liveSchema) : null)
                    {
                        // Dedupe on U_InstId only for AP type
                        string query = @"SELECT ""U_InstId"" FROM ""@TNX_INV_HDR"" 
                                         WHERE ""U_TYPE"" = 'AP' AND UPPER(TRIM(""U_InstId"")) = UPPER(?)
                                         LIMIT 1";

                        using (IDbCommand cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                            HanaConnectionFactory.AddParameter(cmd, "p1", trimmedId);

                            using (var reader = cmd.ExecuteReader())
                            {
                                bool isDup = reader.Read();
                                if (isDup)
                                {
                                    matchedKey = "U_InstId";
                                }
                                sw.Stop();
                                TenXLogger.Step("TaxillaSync", runId, trimmedId, trimmedId, "DOC_DUPLICATE_CHECK",
                                    $"isDuplicate={isDup}, matchedKey={matchedKey}, elapsedMs={sw.ElapsedMilliseconds}");
                                return isDup;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                string errorMessage = "Error checking duplicates for ID '" + documentId + "': " + ex.Message;
                TenXLogger.Error("TaxillaSync", runId, trimmedId, trimmedId, "DOC_DUPLICATE_CHECK",
                    $"HANA duplicate check failed (failsafe=true, elapsedMs={sw.ElapsedMilliseconds})", ex);
                WriteLogToFileAsync(documentId, "ERROR", errorMessage, runId, trimmedId, "DOC_DUPLICATE_CHECK", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                matchedKey = "error-failsafe";
                return true; // Failsafe: return true so processing stops if DB check fails
            }
        }

        internal bool IsArDocumentDuplicateInternal(string sapKey, string instId, string transId, string runId, out string matchedKey, string docType = null)
        {
            matchedKey = null;
            string trimmedSapKey = sapKey?.Trim() ?? string.Empty;
            string trimmedInstId = instId?.Trim() ?? string.Empty;
            string trimmedTransId = transId?.Trim() ?? string.Empty;
            string targetDocType = !string.IsNullOrWhiteSpace(docType)
                ? docType.Trim().ToUpperInvariant()
                : (trimmedSapKey.StartsWith("19:") ? "AP" : "AR");

            if (string.IsNullOrWhiteSpace(trimmedSapKey) && string.IsNullOrWhiteSpace(trimmedInstId) && string.IsNullOrWhiteSpace(trimmedTransId))
            {
                return false;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            string logKey = !string.IsNullOrWhiteSpace(trimmedSapKey) ? trimmedSapKey : (!string.IsNullOrWhiteSpace(trimmedInstId) ? trimmedInstId : trimmedTransId);
            try
            {
                string connStr = GetEffectiveHanaConnectionString();
                if (string.IsNullOrWhiteSpace(connStr))
                {
                    throw new InvalidOperationException("HanaConnection connection string is missing.");
                }

                using (IDbConnection conn = HanaConnectionFactory.CreateConnection(connStr))
                {
                    conn.Open();
                    string liveSchema = TryReadHanaCurrentSchema(conn);
                    using (IDisposable hanaDbScope = !string.IsNullOrWhiteSpace(liveSchema) ? TenXLogger.BeginDatabaseScope(liveSchema) : null)
                    {
                        string typeFilter = string.Equals(targetDocType, "AP", StringComparison.OrdinalIgnoreCase)
                            ? @"UPPER(TRIM(""U_TYPE"")) = 'AP'"
                            : @"UPPER(TRIM(""U_TYPE"")) = 'AR'";

                        string query = $@"SELECT ""U_SAPID"", ""U_InstId"", ""U_TransID"" FROM ""@TNX_INV_HDR"" 
                                         WHERE {typeFilter}
                                           AND (UPPER(TRIM(""U_SAPID"")) = UPPER(?) 
                                                OR UPPER(TRIM(""U_InstId"")) = UPPER(?) 
                                                OR UPPER(TRIM(""U_TransID"")) = UPPER(?))
                                         LIMIT 1";

                        using (IDbCommand cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.AdaptSql(conn, query);
                            HanaConnectionFactory.AddParameter(cmd, "p1", trimmedSapKey);
                            HanaConnectionFactory.AddParameter(cmd, "p2", !string.IsNullOrWhiteSpace(trimmedInstId) ? trimmedInstId : "__NO_MATCH__");
                            HanaConnectionFactory.AddParameter(cmd, "p3", !string.IsNullOrWhiteSpace(trimmedTransId) ? trimmedTransId : "__NO_MATCH__");

                            using (var reader = cmd.ExecuteReader())
                            {
                                bool isDup = reader.Read();
                                if (isDup)
                                {
                                    string dbSapId = reader.IsDBNull(0) ? string.Empty : reader.GetString(0)?.Trim();
                                    string dbInstId = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)?.Trim();
                                    string dbTransId = reader.IsDBNull(2) ? string.Empty : reader.GetString(2)?.Trim();

                                    if (!string.IsNullOrWhiteSpace(trimmedSapKey) && string.Equals(dbSapId, trimmedSapKey, StringComparison.OrdinalIgnoreCase))
                                        matchedKey = "U_SAPID";
                                    else if (!string.IsNullOrWhiteSpace(trimmedInstId) && string.Equals(dbInstId, trimmedInstId, StringComparison.OrdinalIgnoreCase))
                                        matchedKey = "U_InstId";
                                    else if (!string.IsNullOrWhiteSpace(trimmedTransId) && string.Equals(dbTransId, trimmedTransId, StringComparison.OrdinalIgnoreCase))
                                        matchedKey = "U_TransID";
                                    else
                                        matchedKey = "U_SAPID";
                                }
                                sw.Stop();
                                TenXLogger.Step("ArDocSync", runId, logKey, logKey, "AR_DOC_DUPLICATE_CHECK",
                                    $"isDuplicate={isDup}, matchedKey={matchedKey}, elapsedMs={sw.ElapsedMilliseconds}");
                                return isDup;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                string errorMessage = $"Error checking AR duplicates for key '{logKey}': {ex.Message}";
                TenXLogger.Error("ArDocSync", runId, logKey, logKey, "AR_DOC_DUPLICATE_CHECK",
                    $"HANA AR duplicate check failed (failsafe=true, elapsedMs={sw.ElapsedMilliseconds})", ex);
                matchedKey = "error-failsafe";
                return true; // Failsafe: return true so processing stops if DB check fails
            }
        }

        public bool IsArDocumentDuplicate(string sapKey, string instId, string transId, string runId, out string matchedKey)
        {
            return IsArDocumentDuplicateInternal(sapKey, instId, transId, runId, out matchedKey);
        }

        public bool IsDocumentDuplicate(string instId, string transId)
        {
            if (!string.IsNullOrWhiteSpace(instId) && IsDocumentDuplicate(instId))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(transId) && IsDocumentDuplicate(transId))
            {
                return true;
            }
            return false;
        }

        internal sealed class MappedUdoPayload
        {
            public JObject Payload { get; set; }
            public string DocumentReference { get; set; }
            public string DocumentType { get; set; }
            public string InstanceId { get; set; }
            public bool IsCreditNote { get; set; }
            public int LineCount { get; set; }
            public List<string> TruncatedFields { get; set; } = new List<string>();
            public string DetectionMethod { get; set; }
            public bool UsedLineFallback { get; set; }
            public bool IncludedProcStatus { get; set; }
            public string Status { get; set; }
            public string DocStatus { get; set; }
        }

        private Task<bool> ParseAndSaveComprehensiveDataToUDO(
           string xmlContent,
           string transactionId,
           string docStatus
       )
        {
            return ParseAndSaveComprehensiveDataToUDO(xmlContent, transactionId, docStatus, 1, _configProvider.LoadConfig(), "-", "-");
        }

        private async Task<bool> ParseAndSaveComprehensiveDataToUDO(
           string xmlContent,
           string transactionId,
           string docStatus,
           int attemptNumber,
           TaxillaConfig config,
           string runId,
           string docRefHint
       )
        {
            try
            {
                string childCollectionName = !string.IsNullOrWhiteSpace(config?.ChildCollection)
                    ? config.ChildCollection
                    : DefaultUdoChildCollection;
                string docTypeCode = !string.IsNullOrWhiteSpace(config?.DocTypeCode)
                    ? config.DocTypeCode
                    : DefaultTaxillaDocTypeCode;
                bool setProcStatus = config != null && config.SetProcStatus;
                int maxXmlLength = GetConfigInt("TaxillaMaxXmlLength", DefaultMaxXmlLength, allowZero: true);

                MappedUdoPayload mapped;
                try
                {
                    mapped = BuildUdoPayloadFromXml(
                        xmlContent,
                        transactionId,
                        docStatus,
                        docTypeCode,
                        childCollectionName,
                        maxXmlLength,
                        setProcStatus
                    );
                }
                catch (Exception parseEx)
                {
                    TenXLogger.Warn("TaxillaSync", runId, docRefHint, transactionId, "DOC_UNPARSEABLE",
                        $"Document '{transactionId}' cannot be recognised or parsed: {parseEx.Message}");
                    await WriteLogToFileAsync(transactionId, "WARNING",
                        $"Document '{transactionId}' cannot be recognised or parsed: {parseEx.Message}. Storing with error status in UDO.",
                        runId, docRefHint, "DOC_UNPARSEABLE", alreadyLoggedToTenX: true);

                    mapped = BuildErrorUdoPayload(xmlContent, transactionId, parseEx.Message, docTypeCode, childCollectionName);
                }

                string docRef = !string.IsNullOrWhiteSpace(mapped.DocumentReference) ? mapped.DocumentReference : docRefHint;
                TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "DOC_KIND_DETECTED",
                    $"kind={(mapped.IsCreditNote ? "CreditNote" : "Invoice")}, detectedBy={mapped.DetectionMethod}");

                if (mapped.UsedLineFallback)
                {
                    TenXLogger.Warn("TaxillaSync", runId, docRef, transactionId, "DOC_MAP",
                        $"Expected line element absent for {mapped.DocumentType}; fell back to alternate line element.");
                }

                if (mapped.TruncatedFields.Count > 0)
                {
                    await WriteLogToFileAsync(
                        transactionId,
                        "WARNING",
                        $"Truncated oversized UDF values for {mapped.DocumentReference} ({mapped.DocumentType}): {string.Join(", ", mapped.TruncatedFields)}",
                        runId,
                        docRef,
                        "DOC_MAP"
                    );
                }

                if (mapped.LineCount == 0)
                {
                    await WriteLogToFileAsync(
                        transactionId,
                        "WARNING",
                        $"Parsed 0 child lines for {mapped.DocumentReference} ({mapped.DocumentType}). Proceeding cautiously.",
                        runId,
                        docRef,
                        "DOC_MAP"
                    );
                }

                string jsonText = mapped.Payload.ToString(Formatting.None);
                TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "DOC_MAP",
                    $"U_TYPE={mapped.Payload["U_TYPE"]}, U_DocType={mapped.Payload["U_DocType"]}, U_InvType={mapped.Payload["U_InvType"]}, U_PROCSTS={(mapped.IncludedProcStatus ? "N" : "omitted")}, lines={mapped.LineCount}, clamped=[{string.Join(", ", mapped.TruncatedFields)}], payloadChars={jsonText.Length}");

                // Pre-POST Safety Assertion: Ensure U_SupName and U_CstName match the XML party blocks
                if (mapped.DocumentType != "Unknown" && !string.Equals(mapped.Payload["U_TYPE"]?.ToString(), "AR", StringComparison.OrdinalIgnoreCase))
                {
                    XDocument parsedXmlForAssert = XDocument.Parse(xmlContent);
                    var assertRoot = parsedXmlForAssert.Root;
                    XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
                    XNamespace cbcNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
                    XNamespace invDocNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
                    XNamespace crnDocNs = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

                    var assertDocEl = mapped.IsCreditNote
                        ? (assertRoot.Element(crnDocNs + "CreditNote") ?? assertRoot)
                        : (assertRoot.Element(invDocNs + "Invoice") ?? assertRoot);

                    string xmlExpectedSupName = assertDocEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyLegalEntity")?.Element(cbcNs + "RegistrationName")?.Value
                        ?? assertDocEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value ?? "";
                    string xmlExpectedCstName = assertDocEl.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyLegalEntity")?.Element(cbcNs + "RegistrationName")?.Value
                        ?? assertDocEl.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party")?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value ?? "";

                    string actualSupName = mapped.Payload["U_SupName"]?.ToString() ?? "";
                    string actualCstName = mapped.Payload["U_CstName"]?.ToString() ?? "";

                    bool supMatches = string.IsNullOrEmpty(xmlExpectedSupName) || string.Equals(actualSupName, xmlExpectedSupName, StringComparison.OrdinalIgnoreCase);
                    bool cstMatches = string.IsNullOrEmpty(xmlExpectedCstName) || string.Equals(actualCstName, xmlExpectedCstName, StringComparison.OrdinalIgnoreCase);

                    if (!supMatches || !cstMatches)
                    {
                        string assertErr = $"PARTY_ASSERT_FAILED: U_SupName ('{actualSupName}') != XML Supplier ('{xmlExpectedSupName}') or U_CstName ('{actualCstName}') != XML Customer ('{xmlExpectedCstName}') for docRef '{docRef}'. Skipping post.";
                        TenXLogger.Error("TaxillaSync", runId, docRef, transactionId, "PARTY_ASSERT_FAILED", assertErr);
                        await WriteLogToFileAsync(transactionId, "ERROR", assertErr, runId, docRef, "PARTY_ASSERT_FAILED", alreadyLoggedToTenX: true);
                        return false;
                    }
                }

                string instId = mapped.InstanceId;
                string createdCode = await _transport.PostUdoAsync(mapped, instId, transactionId, attemptNumber, config, runId);
                return createdCode != null;
            }
            catch (ServiceLayerConfigException)
            {
                throw;
            }
            catch (Exception ex)
            {
                string generalParseErrMsg = "Error mapping comprehensive XML data and posting to SAP Business One Service Layer: " + ex.Message;
                TenXLogger.Error("TaxillaSync", runId, docRefHint, transactionId, "DOC_MAP", generalParseErrMsg, ex);
                await WriteLogToFileAsync(transactionId, "ERROR", generalParseErrMsg, runId, docRefHint, "DOC_MAP", alreadyLoggedToTenX: true);
                throw new Exception(generalParseErrMsg, ex);
            }
        }

        internal CookieContainer EnsureServiceLayerSession(TaxillaConfig config, string runId, string docRef, string transactionId, bool forceRefresh = false)
        {
            if (!forceRefresh && _hasActiveSession && _sessionCookieContainer != null)
            {
                return _sessionCookieContainer;
            }

            ConfigureSecurityProtocols();

            string serviceLayerUrl = NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);
            string loginUrl = serviceLayerUrl + "Login";
            string companyDb = (config.CompanyDb ?? string.Empty).Trim();
            string sapUser = (config.SapUser ?? string.Empty).Trim();
            string sapPassword = (config.SapPassword ?? string.Empty).Trim();
            int passwordLength = sapPassword.Length;
            string configFile = AppDomain.CurrentDomain.SetupInformation?.ConfigurationFile ?? "(unknown)";

            var cookieContainer = new CookieContainer();
            var loginRequest = (HttpWebRequest)WebRequest.Create(loginUrl);
            ApplyHttpTimeouts(loginRequest);
            loginRequest.ContentType = "application/json";
            loginRequest.Method = "POST";
            loginRequest.CookieContainer = cookieContainer;
            loginRequest.ProtocolVersion = HttpVersion.Version10;

            var dicLoginUser = new Dictionary<string, string>
            {
                { "CompanyDB", companyDb },
                { "UserName", sapUser },
                { "Password", sapPassword }
            };

            string loginJsonString = JsonConvert.SerializeObject(dicLoginUser);
            byte[] loginPayloadBytes = Encoding.UTF8.GetBytes(loginJsonString);
            loginRequest.ContentLength = loginPayloadBytes.Length;

            using (var reqStream = loginRequest.GetRequestStream())
            {
                reqStream.Write(loginPayloadBytes, 0, loginPayloadBytes.Length);
            }

            string loginDiag = $"url={loginUrl}, companyDb={companyDb}, sapUser={sapUser}, passwordLength={passwordLength}, configFile={configFile}";
            TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "SL_LOGIN_START", loginDiag);
            var loginSw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using (var loginResponse = (HttpWebResponse)loginRequest.GetResponse())
                {
                    Uri slUri = new Uri(serviceLayerUrl);
                    CaptureServiceLayerCookies(loginResponse, slUri, cookieContainer);
                    var cookies = cookieContainer.GetCookies(slUri);
                    bool hasSession = cookies["B1SESSION"] != null;
                    bool hasRoute = cookies["ROUTEID"] != null;
                    loginSw.Stop();
                    TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "SL_LOGIN_OK",
                        $"HTTP={(int)loginResponse.StatusCode}, elapsedMs={loginSw.ElapsedMilliseconds}, hasB1SESSION={hasSession}, hasROUTEID={hasRoute}");
                }
            }
            catch (WebException ex)
            {
                loginSw.Stop();
                string errRespBody = ReadWebExceptionBody(ex);
                string httpStatus = FormatHttpStatus(ex);
                string sapCode;
                string sapMessage;
                TryParseSapError(errRespBody, out sapCode, out sapMessage);
                string loginErrMsg = $"Service Layer Login Failed ({loginDiag}): {ex.Message} | Response: {errRespBody}";
                TenXLogger.Error("TaxillaSync", runId, docRef, transactionId, "SL_LOGIN_FAIL",
                    $"HTTP={httpStatus}, elapsedMs={loginSw.ElapsedMilliseconds}, {loginDiag}, response={errRespBody}", ex);
                WriteLogToFileAsync(transactionId, "ERROR", loginErrMsg, runId, docRef, "SL_LOGIN_FAIL", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                throw new ServiceLayerConfigException("ServiceLayerLogin", loginUrl, _tenant?.Id, companyDb, sapCode, loginErrMsg, ex);
            }

            _sessionCookieContainer = cookieContainer;
            _sessionServiceLayerUrl = serviceLayerUrl;
            _hasActiveSession = true;
            _slLoginCount++;
            _totalSlLoginMs += loginSw.ElapsedMilliseconds;
            return _sessionCookieContainer;
        }

        internal async Task<string> PostMappedUdoLiveAsync(
            MappedUdoPayload mapped,
            JObject oJson,
            string instId,
            string transactionId,
            int attemptNumber,
            TaxillaConfig config,
            string runId)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            ConvertAndMapUStatus(oJson);
            if (mapped?.Payload != null && !ReferenceEquals(mapped.Payload, oJson))
            {
                ConvertAndMapUStatus(mapped.Payload);
            }
            using (IDisposable slDbScope = TenXLogger.CurrentDatabase == null ? TenXLogger.BeginDatabaseScope(ResolveDatabaseName(config)) : null)
            {
                string docRef = mapped?.DocumentReference ?? instId ?? transactionId;
                string serviceLayerUrl = NormalizeServiceLayerBaseUrl(config.ServiceLayerUrl);
                string udoEndpoint = (!string.IsNullOrWhiteSpace(config.UdoEndpoint) ? config.UdoEndpoint : DefaultUdoEndpoint).TrimStart('/');
                string udoUrl = serviceLayerUrl + udoEndpoint;

                ConfigureSecurityProtocols();
                var cookieContainer = EnsureServiceLayerSession(config, runId, docRef, transactionId);
                ValidateUdoEndpointPreflight(config.ServiceLayerUrl, udoEndpoint, cookieContainer, _tenant?.Id, ResolveDatabaseName(config), runId);

                // SAFETY CHECK: Re-verify right before POSTing (Check InstId and TransID)
                string matchedKey;
                bool recheckDup = (!string.IsNullOrWhiteSpace(instId) && _transport.IsDocumentDuplicate(instId, runId, out matchedKey))
                               || (!string.IsNullOrWhiteSpace(transactionId) && _transport.IsDocumentDuplicate(transactionId, runId, out matchedKey));
                bool logDupDetail = Startup.GetLogDuplicateSkipDetail();
                if (logDupDetail || recheckDup)
                {
                    TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "SL_DUPLICATE_RECHECK", $"isDuplicate={recheckDup}");
                }
                if (recheckDup)
                {
                    string skipMsg = $"Skipping UDO creation for InstId '{instId}', TransID '{transactionId}' - Already exists in SAP UDO (@TNX_INV_HDR).";
                    await WriteLogToFileAsync(transactionId, "WARNING", skipMsg, runId, docRef, "SL_DUPLICATE_RECHECK");
                    return null;
                }

                var udoRequest = (HttpWebRequest)WebRequest.Create(udoUrl);
                ApplyHttpTimeouts(udoRequest);
                udoRequest.ContentType = "application/json";
                udoRequest.Method = "POST";
                udoRequest.CookieContainer = cookieContainer;
                udoRequest.ProtocolVersion = HttpVersion.Version10;

                string jsonText = oJson.ToString(Formatting.None);
                TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "SL_POST_START", $"endpoint={udoUrl}, payloadChars={jsonText.Length}");
                var postSw = System.Diagnostics.Stopwatch.StartNew();

                byte[] udoPayloadBytes = Encoding.UTF8.GetBytes(jsonText);
                udoRequest.ContentLength = udoPayloadBytes.Length;

                using (var reqStream = udoRequest.GetRequestStream())
                {
                    reqStream.Write(udoPayloadBytes, 0, udoPayloadBytes.Length);
                }

                _slPostCount++;
                string responseText = string.Empty;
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
                    if (ex.Response is HttpWebResponse webResp && webResp.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        TenXLogger.Warn("TaxillaSync", runId, docRef, transactionId, "SL_SESSION_REAUTH",
                            "Service Layer session expired (HTTP 401). Re-authenticating and retrying POST...");
                        cookieContainer = EnsureServiceLayerSession(config, runId, docRef, transactionId, forceRefresh: true);
                        var retryUdoReq = (HttpWebRequest)WebRequest.Create(udoUrl);
                        ApplyHttpTimeouts(retryUdoReq);
                        retryUdoReq.ContentType = "application/json";
                        retryUdoReq.Method = "POST";
                        retryUdoReq.CookieContainer = cookieContainer;
                        retryUdoReq.ProtocolVersion = HttpVersion.Version10;
                        retryUdoReq.ContentLength = udoPayloadBytes.Length;
                        using (var reqStream = retryUdoReq.GetRequestStream())
                        {
                            reqStream.Write(udoPayloadBytes, 0, udoPayloadBytes.Length);
                        }
                        try
                        {
                            using (var udoResponse = (HttpWebResponse)retryUdoReq.GetResponse())
                            using (var sr = new StreamReader(udoResponse.GetResponseStream()))
                            {
                                responseText = sr.ReadToEnd();
                            }
                            postSw.Stop();
                        }
                        catch (WebException retryEx)
                        {
                            postSw.Stop();
                            string retryErrResp = ReadWebExceptionBody(retryEx);
                            string retrySapCode, retrySapMsg;
                            TryParseSapError(retryErrResp, out retrySapCode, out retrySapMsg);
                            if (retrySapCode == "-1002")
                            {
                                string tenantId = _tenant?.Id;
                                string companyDb = (config.CompanyDb ?? string.Empty).Trim();
                                throw new ServiceLayerConfigException("UdoEndpoint", udoUrl, tenantId, companyDb, retrySapCode, retrySapMsg ?? "Service Not Found", retryEx);
                            }
                            throw;
                        }
                    }
                    else
                    {
                        postSw.Stop();
                        string errRespBody = ReadWebExceptionBody(ex);
                        string httpStatus = FormatHttpStatus(ex);
                        string sapCode;
                        string sapMessage;
                        TryParseSapError(errRespBody, out sapCode, out sapMessage);
                        string sanitizedPayload = SanitizePayloadForLog(oJson).ToString(Formatting.None);

                        string udoErrMsg = $"Service Layer UDO POST Failed | DocRef: {mapped.DocumentReference} | DocType: {mapped.DocumentType} | TxID: {transactionId} | Attempt: {attemptNumber} | Endpoint: {udoUrl} | HTTP: {httpStatus} | SAPCode: {sapCode} | SAPMessage: {sapMessage} | ResponseBody: {errRespBody} | SanitizedPayload: {sanitizedPayload}";
                        TenXLogger.Error("TaxillaSync", runId, docRef, transactionId, "SL_POST_FAIL", $"{udoErrMsg} | elapsedMs={postSw.ElapsedMilliseconds}", ex);
                        await WriteLogToFileAsync(transactionId, "ERROR", udoErrMsg, runId, docRef, "SL_POST_FAIL", alreadyLoggedToTenX: true);

                        if (sapCode == "-1002")
                        {
                            string tenantId = _tenant?.Id;
                            string companyDb = (config.CompanyDb ?? string.Empty).Trim();
                            throw new ServiceLayerConfigException("UdoEndpoint", udoUrl, tenantId, companyDb, sapCode, sapMessage ?? "Service Not Found", ex);
                        }

                        throw new Exception($"Service Layer UDO POST Failed (HTTP {httpStatus}, SAP {sapCode}: {sapMessage})", ex);
                    }
                }

                JObject responseObject = JObject.Parse(responseText);
                string createdCode = responseObject["DocEntry"]?.ToString()
                                  ?? responseObject["Code"]?.ToString()
                                  ?? responseObject["DocNum"]?.ToString()
                                  ?? "";

                TenXLogger.Step("TaxillaSync", runId, docRef, transactionId, "SL_POST_OK", $"DocEntryOrCode={createdCode}, elapsedMs={postSw.ElapsedMilliseconds}");
                await WriteLogToFileAsync(transactionId, "SUCCESS", $"UDO created successfully. DocEntry/Code: {createdCode}", runId, docRef, "SL_POST_OK", alreadyLoggedToTenX: true);
                await UpdateTransactionStatusInDbAsync(transactionId, "SUCCESS", createdCode);
                return createdCode;
            }
        }

        internal static readonly IReadOnlyDictionary<string, int> HeaderFieldMaxLengths = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "U_TYPE", 15 },
            { "U_SenderId", 100 },
            { "U_SenderSch", 50 },
            { "U_RecvId", 100 },
            { "U_StdType", 100 },
            { "U_TypeVers", 20 },
            { "U_InstId", 100 },
            { "U_DocType", 50 },
            { "U_CrtDate", 50 },
            { "U_CustID", 150 },
            { "U_ProfID", 100 },
            { "U_ProfExec", 50 },
            { "U_InvNo", 100 },
            { "U_UUID", 50 },
            { "U_InvTime", 20 },
            { "U_InvType", 20 },
            { "U_CurrCode", 10 },
            { "U_TaxCurr", 10 },
            { "U_AcctCost", 100 },
            { "U_BuyerRef", 100 },
            { "U_PerDesc", 100 },
            { "U_POref", 100 },
            { "U_SOref", 100 },
            { "U_DespatchRf", 100 },
            { "U_ReceiptRf", 100 },
            { "U_StateRf", 100 },
            { "U_ProjRf", 100 },
            { "U_OrigRf", 100 },
            { "U_ContRf", 100 },
            { "U_SupEndpt", 100 },
            { "U_SupEndSch", 50 },
            { "U_SupId", 100 },
            { "U_SupTradNm", 254 },
            { "U_SupStrt", 150 },
            { "U_SupStrt2", 150 },
            { "U_SupCity", 100 },
            { "U_SupPost", 30 },
            { "U_SupSub", 50 },
            { "U_SupCtry", 10 },
            { "U_SupVAT", 50 },
            { "U_SupTaxSch", 20 },
            { "U_SupName", 254 },
            { "U_SupCmpId", 50 },
            { "U_SupCntNm", 100 },
            { "U_SupCntPh", 50 },
            { "U_SupCntEm", 100 },
            { "U_CstEndpt", 100 },
            { "U_CstEndSch", 50 },
            { "U_CstId", 100 },
            { "U_CstTradNm", 254 },
            { "U_CstStrt", 150 },
            { "U_CstStrt2", 150 },
            { "U_CstCity", 100 },
            { "U_CstPost", 30 },
            { "U_CstSub", 50 },
            { "U_CstCtry", 10 },
            { "U_CstVAT", 50 },
            { "U_CstTaxSch", 20 },
            { "U_CstName", 254 },
            { "U_CstCmpId", 50 },
            { "U_CstCntNm", 100 },
            { "U_CstCntPh", 50 },
            { "U_CstCntEm", 100 },
            { "U_PayeeId", 100 },
            { "U_PayeeName", 254 },
            { "U_PayeeCmpId", 50 },
            { "U_DelLocId", 100 },
            { "U_DelStrt", 150 },
            { "U_DelCity", 100 },
            { "U_DelCtry", 10 },
            { "U_PymtMeansId", 100 },
            { "U_PymtCode", 20 },
            { "U_PymtText", 100 },
            { "U_RemitId", 100 },
            { "U_IBAN", 100 },
            { "U_AccName", 254 },
            { "U_BICBranch", 100 },
            { "U_SrcCurr", 10 },
            { "U_TgtCurr", 10 },
            { "U_Beneficiay", 50 },
            { "U_Principal", 50 },
            { "U_TransID", 100 },
            { "U_RECONSTS", 200 },
            { "U_RECONID", 200 },
            { "U_SAPID", 200 },
            { "U_PROCSTS", 1 },
            { "U_PROCDATE", 20 },
            { "U_PROCMSG", 254 }
        };

        internal static readonly IReadOnlyDictionary<string, int> DetailFieldMaxLengths = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "U_LineID", 50 },
            { "U_LineNote", 254 },
            { "U_UnitCode", 20 },
            { "U_LineAcct", 100 },
            { "U_ItemDesc", 254 },
            { "U_ItemName", 150 },
            { "U_BuyItemC", 100 },
            { "U_ItemCode", 100 },
            { "U_StdItemC", 100 },
            { "U_SrvAcctC", 100 },
            { "U_OriginCt", 10 },
            { "U_NatCode", 50 },
            { "U_ItemClass", 50 },
            { "U_TaxCode", 20 },
            { "U_ExemptCd", 50 }
        };

        internal enum DocumentKind
        {
            Invoice,
            CreditNote
        }

        private sealed class SbdhMetadata
        {
            public string SenderId { get; set; }
            public string SenderSch { get; set; }
            public string ReceiverId { get; set; }
            public string StdType { get; set; }
            public string TypeVers { get; set; }
            public string InstId { get; set; }
            public string SbdhDocType { get; set; }
            public string CrtDate { get; set; }
        }

        internal static MappedUdoPayload BuildUdoPayloadFromXml(
            string xmlContent,
            string transactionId,
            string docStatus,
            string childCollectionName = DefaultUdoChildCollection,
            int maxXmlLength = DefaultMaxXmlLength)
        {
            string docTypeCode = GetConfigString("TaxillaDocTypeCode", DefaultTaxillaDocTypeCode);
            bool setProcStatus = string.Equals(GetConfigString("TaxillaSetProcStatus", "false"), "true", StringComparison.OrdinalIgnoreCase);
            return BuildUdoPayloadFromXml(xmlContent, transactionId, docStatus, docTypeCode, childCollectionName, maxXmlLength, setProcStatus);
        }

        internal static MappedUdoPayload BuildUdoPayloadFromXml(
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode,
            string childCollectionName,
            int maxXmlLength,
            bool setProcStatus = false)
        {
            if (string.IsNullOrWhiteSpace(xmlContent))
            {
                throw new ArgumentException("XML content cannot be empty.", nameof(xmlContent));
            }

            XDocument xdoc = XDocument.Parse(xmlContent);
            string detectionMethod;
            DocumentKind kind = DetectDocumentKind(xdoc, out detectionMethod);

            return kind == DocumentKind.CreditNote
                ? BuildCreditNotePayload(xdoc, xmlContent, transactionId, docStatus, docTypeCode, childCollectionName, maxXmlLength, setProcStatus, detectionMethod)
                : BuildInvoicePayload(xdoc, xmlContent, transactionId, docStatus, docTypeCode, childCollectionName, maxXmlLength, setProcStatus, detectionMethod);
        }

        internal static MappedUdoPayload BuildErrorUdoPayload(
            string xmlContent,
            string transactionId,
            string reason,
            string docTypeCode = DefaultTaxillaDocTypeCode,
            string childCollectionName = DefaultUdoChildCollection)
        {
            if (string.IsNullOrWhiteSpace(childCollectionName))
            {
                childCollectionName = DefaultUdoChildCollection;
            }
            string resolvedDocTypeCode = string.IsNullOrWhiteSpace(docTypeCode) ? DefaultTaxillaDocTypeCode : docTypeCode.Trim().ToUpperInvariant();
            if (resolvedDocTypeCode != "AR" && resolvedDocTypeCode != "AP")
            {
                resolvedDocTypeCode = DefaultTaxillaDocTypeCode;
            }

            var oJson = new JObject
            {
                ["U_DocType"] = "Unknown",
                ["U_DOCSTATUS"] = "ERROR",
                ["U_STATUS"] = "ERROR",
                ["U_STATUS1"] = "ERROR",
                ["U_LASTERR"] = reason != null && reason.Length > 254 ? reason.Substring(0, 254) : (reason ?? "Unparseable XML"),
                ["U_InstId"] = transactionId ?? "",
                ["U_TransID"] = transactionId ?? "",
                ["U_TYPE"] = resolvedDocTypeCode,
                ["U_InvDate"] = DateTime.Today.ToString("yyyy-MM-dd"),
                [childCollectionName] = new JArray()
            };

            if (!string.IsNullOrEmpty(xmlContent))
            {
                oJson["U_XML"] = xmlContent;
            }

            return new MappedUdoPayload
            {
                Payload = oJson,
                DocumentReference = transactionId,
                InstanceId = transactionId,
                DocumentType = "Unknown",
                DetectionMethod = "unparseable-error-fallback",
                IsCreditNote = false,
                LineCount = 0,
                TruncatedFields = new List<string>()
            };
        }

        internal static MappedUdoPayload BuildArUdoPayloadFromXml(
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode,
            string childCollectionName,
            int maxXmlLength,
            bool setProcStatus = false,
            string sapId = null)
        {
            if (string.IsNullOrWhiteSpace(xmlContent))
            {
                throw new ArgumentException("XML content cannot be empty.", nameof(xmlContent));
            }

            XDocument xdoc = XDocument.Parse(xmlContent);
            string detectionMethod;
            DocumentKind kind = DetectDocumentKind(xdoc, out detectionMethod);

            return kind == DocumentKind.CreditNote
                ? BuildArCreditNotePayload(xdoc, xmlContent, transactionId, docStatus, docTypeCode, childCollectionName, maxXmlLength, setProcStatus, detectionMethod, sapId)
                : BuildArInvoicePayload(xdoc, xmlContent, transactionId, docStatus, docTypeCode, childCollectionName, maxXmlLength, setProcStatus, detectionMethod, sapId);
        }

        internal static DocumentKind DetectDocumentKind(XDocument xdoc)
        {
            string method;
            return DetectDocumentKind(xdoc, out method);
        }

        internal static DocumentKind DetectDocumentKind(XDocument xdoc, out string detectionMethod)
        {
            XNamespace sbdhNs = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
            XNamespace invNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
            XNamespace crnNs = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
            var root = xdoc?.Root;
            var sbdhHeader = root?.Element(sbdhNs + "StandardBusinessDocumentHeader");

            // 1. Root/body element local name
            if (root != null)
            {
                if (string.Equals(root.Name.LocalName, "CreditNote", StringComparison.OrdinalIgnoreCase)
                    || root.Elements().Any(e => string.Equals(e.Name.LocalName, "CreditNote", StringComparison.OrdinalIgnoreCase)))
                {
                    detectionMethod = "root/body element (CreditNote)";
                    return DocumentKind.CreditNote;
                }

                if (string.Equals(root.Name.LocalName, "Invoice", StringComparison.OrdinalIgnoreCase)
                    || root.Elements().Any(e => string.Equals(e.Name.LocalName, "Invoice", StringComparison.OrdinalIgnoreCase)))
                {
                    detectionMethod = "root/body element (Invoice)";
                    return DocumentKind.Invoice;
                }

                // 2. UBL namespace (Invoice-2 vs CreditNote-2)
                if (string.Equals(root.Name.NamespaceName, crnNs.NamespaceName, StringComparison.OrdinalIgnoreCase)
                    || root.Elements().Any(e => string.Equals(e.Name.NamespaceName, crnNs.NamespaceName, StringComparison.OrdinalIgnoreCase)))
                {
                    detectionMethod = "UBL namespace (CreditNote-2)";
                    return DocumentKind.CreditNote;
                }

                if (string.Equals(root.Name.NamespaceName, invNs.NamespaceName, StringComparison.OrdinalIgnoreCase)
                    || root.Elements().Any(e => string.Equals(e.Name.NamespaceName, invNs.NamespaceName, StringComparison.OrdinalIgnoreCase)))
                {
                    detectionMethod = "UBL namespace (Invoice-2)";
                    return DocumentKind.Invoice;
                }
            }

            // 3. SBDH DocumentIdentification Type / Standard
            string sbdhType = sbdhHeader?.Element(sbdhNs + "DocumentIdentification")?.Element(sbdhNs + "Type")?.Value;
            if (!string.IsNullOrWhiteSpace(sbdhType))
            {
                if (sbdhType.IndexOf("CreditNote", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    detectionMethod = $"SBDH DocumentIdentification/Type ({sbdhType.Trim()})";
                    return DocumentKind.CreditNote;
                }
                if (sbdhType.IndexOf("Invoice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    detectionMethod = $"SBDH DocumentIdentification/Type ({sbdhType.Trim()})";
                    return DocumentKind.Invoice;
                }
            }

            string sbdhStd = sbdhHeader?.Element(sbdhNs + "DocumentIdentification")?.Element(sbdhNs + "Standard")?.Value;
            if (!string.IsNullOrWhiteSpace(sbdhStd))
            {
                if (sbdhStd.IndexOf("CreditNote", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    detectionMethod = "SBDH DocumentIdentification/Standard (CreditNote)";
                    return DocumentKind.CreditNote;
                }
                if (sbdhStd.IndexOf("Invoice", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    detectionMethod = "SBDH DocumentIdentification/Standard (Invoice)";
                    return DocumentKind.Invoice;
                }
            }

            detectionMethod = "default (Invoice)";
            return DocumentKind.Invoice;
        }

        internal static MappedUdoPayload BuildInvoicePayload(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode = DefaultTaxillaDocTypeCode,
            string childCollectionName = DefaultUdoChildCollection,
            int maxXmlLength = DefaultMaxXmlLength,
            bool setProcStatus = false,
            string detectionMethod = "Invoice")
        {
            return BuildInvoicePayloadInternal(
                xdoc,
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                isOutbound: false,
                sapId: null);
        }

        internal static MappedUdoPayload BuildArInvoicePayload(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode = "AR",
            string childCollectionName = DefaultUdoChildCollection,
            int maxXmlLength = DefaultMaxXmlLength,
            bool setProcStatus = false,
            string detectionMethod = "Invoice",
            string sapId = null)
        {
            return BuildInvoicePayloadInternal(
                xdoc,
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                isOutbound: true,
                sapId: sapId);
        }

        private static MappedUdoPayload BuildInvoicePayloadInternal(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode,
            string childCollectionName,
            int maxXmlLength,
            bool setProcStatus,
            string detectionMethod,
            bool isOutbound,
            string sapId)
        {
            XNamespace sbdhNs = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
            XNamespace cbcNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
            XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            XNamespace invNs = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";

            var root = xdoc.Root;
            var sbdh = ParseSbdhMetadata(root?.Element(sbdhNs + "StandardBusinessDocumentHeader"), sbdhNs);
            var docEl = root?.Element(invNs + "Invoice")
                     ?? (root != null && string.Equals(root.Name.LocalName, "Invoice", StringComparison.OrdinalIgnoreCase) ? root : null)
                     ?? root?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "Invoice", StringComparison.OrdinalIgnoreCase))
                     ?? root;

            string invType = docEl?.Element(cbcNs + "InvoiceTypeCode")?.Value;
            if (string.IsNullOrWhiteSpace(invType))
            {
                invType = docEl?.Element(cbcNs + "CreditNoteTypeCode")?.Value;
            }
            if (string.IsNullOrWhiteSpace(invType))
            {
                invType = "380";
            }
            var lines = docEl != null ? docEl.Elements(cacNs + "InvoiceLine").ToList() : new List<XElement>();
            bool usedLineFallback = false;
            if (lines.Count == 0 && docEl != null)
            {
                var alt = docEl.Elements(cacNs + "CreditNoteLine").ToList();
                if (alt.Count > 0)
                {
                    lines = alt;
                    usedLineFallback = true;
                }
            }

            return BuildCommonDocumentPayload(
                DocumentKind.Invoice,
                sbdh,
                docEl,
                cbcNs,
                cacNs,
                invType,
                lines,
                line => line.Element(cbcNs + "InvoicedQuantity") ?? line.Element(cbcNs + "CreditedQuantity"),
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                usedLineFallback,
                isOutbound,
                sapId);
        }

        internal static MappedUdoPayload BuildCreditNotePayload(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode = DefaultTaxillaDocTypeCode,
            string childCollectionName = DefaultUdoChildCollection,
            int maxXmlLength = DefaultMaxXmlLength,
            bool setProcStatus = false,
            string detectionMethod = "CreditNote")
        {
            return BuildCreditNotePayloadInternal(
                xdoc,
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                isOutbound: false,
                sapId: null);
        }

        internal static MappedUdoPayload BuildArCreditNotePayload(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode = "AR",
            string childCollectionName = DefaultUdoChildCollection,
            int maxXmlLength = DefaultMaxXmlLength,
            bool setProcStatus = false,
            string detectionMethod = "CreditNote",
            string sapId = null)
        {
            return BuildCreditNotePayloadInternal(
                xdoc,
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                isOutbound: true,
                sapId: sapId);
        }

        private static MappedUdoPayload BuildCreditNotePayloadInternal(
            XDocument xdoc,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode,
            string childCollectionName,
            int maxXmlLength,
            bool setProcStatus,
            string detectionMethod,
            bool isOutbound,
            string sapId)
        {
            XNamespace sbdhNs = "http://www.unece.org/cefact/namespaces/StandardBusinessDocumentHeader";
            XNamespace cbcNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
            XNamespace cacNs = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
            XNamespace crnNs = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

            var root = xdoc.Root;
            var sbdh = ParseSbdhMetadata(root?.Element(sbdhNs + "StandardBusinessDocumentHeader"), sbdhNs);
            var docEl = root?.Element(crnNs + "CreditNote")
                     ?? (root != null && string.Equals(root.Name.LocalName, "CreditNote", StringComparison.OrdinalIgnoreCase) ? root : null)
                     ?? root?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, "CreditNote", StringComparison.OrdinalIgnoreCase))
                     ?? root;

            string invType = docEl?.Element(cbcNs + "CreditNoteTypeCode")?.Value;
            if (string.IsNullOrWhiteSpace(invType))
            {
                invType = docEl?.Element(cbcNs + "InvoiceTypeCode")?.Value;
            }
            if (string.IsNullOrWhiteSpace(invType))
            {
                invType = "381";
            }
            var lines = docEl != null ? docEl.Elements(cacNs + "CreditNoteLine").ToList() : new List<XElement>();
            bool usedLineFallback = false;
            if (lines.Count == 0 && docEl != null)
            {
                var alt = docEl.Elements(cacNs + "InvoiceLine").ToList();
                if (alt.Count > 0)
                {
                    lines = alt;
                    usedLineFallback = true;
                }
            }

            return BuildCommonDocumentPayload(
                DocumentKind.CreditNote,
                sbdh,
                docEl,
                cbcNs,
                cacNs,
                invType,
                lines,
                line => line.Element(cbcNs + "CreditedQuantity") ?? line.Element(cbcNs + "InvoicedQuantity"),
                xmlContent,
                transactionId,
                docStatus,
                docTypeCode,
                childCollectionName,
                maxXmlLength,
                setProcStatus,
                detectionMethod,
                usedLineFallback,
                isOutbound,
                sapId);
        }

        internal static string ParseDocumentTypeCode(
            string instId,
            string sbdhDocType,
            DocumentKind kind,
            string fallbackDocTypeCode = null)
        {
            if (!string.IsNullOrWhiteSpace(instId))
            {
                string[] parts = instId.Split('_');
                if (parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    return parts[1].Trim();
                }
                if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]))
                {
                    return parts[0].Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(sbdhDocType))
            {
                return sbdhDocType.Trim();
            }

            if (!string.IsNullOrWhiteSpace(fallbackDocTypeCode))
            {
                return fallbackDocTypeCode.Trim();
            }

            return kind == DocumentKind.CreditNote ? "CreditNote" : "Invoice";
        }

        private static SbdhMetadata ParseSbdhMetadata(XElement sbdhHeader, XNamespace sbdhNs)
        {
            var docIdEl = sbdhHeader?.Element(sbdhNs + "DocumentIdentification");
            return new SbdhMetadata
            {
                SenderId = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Value,
                SenderSch = sbdhHeader?.Element(sbdhNs + "Sender")?.Element(sbdhNs + "Identifier")?.Attribute("Authority")?.Value,
                ReceiverId = sbdhHeader?.Element(sbdhNs + "Receiver")?.Element(sbdhNs + "Identifier")?.Value,
                StdType = docIdEl?.Element(sbdhNs + "Standard")?.Value,
                TypeVers = docIdEl?.Element(sbdhNs + "TypeVersion")?.Value,
                InstId = docIdEl?.Element(sbdhNs + "InstanceIdentifier")?.Value,
                SbdhDocType = docIdEl?.Element(sbdhNs + "Type")?.Value,
                CrtDate = docIdEl?.Element(sbdhNs + "CreationDateAndTime")?.Value
            };
        }

        /// <summary>
        /// Direct party resolution: Supplier node maps to U_Sup* and Customer node maps to U_Cst* regardless of isOutbound.
        /// </summary>
        internal static void ResolveParties_Direct(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound,
            out XElement supPartyNode,
            out XElement cstPartyNode)
        {
            supPartyNode = xmlSupplierPartyNode;
            cstPartyNode = xmlCustomerPartyNode;
        }

        internal static (XElement supPartyNode, XElement cstPartyNode) ResolveParties_Direct(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound = false)
        {
            ResolveParties_Direct(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out var sup, out var cst);
            return (sup, cst);
        }

        /// <summary>
        /// AP No-swap party resolution: supplier stays supplier (U_Sup*), customer stays customer (U_Cst*),
        /// exactly as in the XML. Delegates directly to ResolveParties_Direct.
        /// </summary>
        internal static void ResolveParties_NoSwap(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound,
            out XElement supPartyNode,
            out XElement cstPartyNode)
        {
            ResolveParties_Direct(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out supPartyNode, out cstPartyNode);
        }

        internal static void ResolveParties_NoSwap(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            out XElement supPartyNode,
            out XElement cstPartyNode)
        {
            ResolveParties_NoSwap(xmlSupplierPartyNode, xmlCustomerPartyNode, false, out supPartyNode, out cstPartyNode);
        }

        internal static (XElement supPartyNode, XElement cstPartyNode) ResolveParties_NoSwap(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound = false)
        {
            return ResolveParties_Direct(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound);
        }

        // LEGACY BACKUP – DO NOT USE.
        // Original behavior before 2026-11-19: for inbound AP (isOutbound == false),
        // the Supplier node was mapped to U_Cst* and the Customer node to U_Sup* (swapped).
        // Replaced by ResolveParties_Direct. Kept only so the old behavior can be restored if needed.
        // To restore: call this method instead of ResolveParties_Direct in BuildCommonDocumentPayload.
        internal static void ResolveParties_Swapped_Legacy(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound,
            out XElement supPartyNode,
            out XElement cstPartyNode)
        {
            supPartyNode = isOutbound ? xmlSupplierPartyNode : xmlCustomerPartyNode;
            cstPartyNode = isOutbound ? xmlCustomerPartyNode : xmlSupplierPartyNode;
        }

        internal static (XElement supPartyNode, XElement cstPartyNode) ResolveParties_Swapped_Legacy(
            XElement xmlSupplierPartyNode,
            XElement xmlCustomerPartyNode,
            bool isOutbound = false)
        {
            ResolveParties_Swapped_Legacy(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out var sup, out var cst);
            return (sup, cst);
        }

        private static MappedUdoPayload BuildCommonDocumentPayload(
            DocumentKind kind,
            SbdhMetadata sbdh,
            XElement docEl,
            XNamespace cbcNs,
            XNamespace cacNs,
            string invType,
            IEnumerable<XElement> documentLines,
            Func<XElement, XElement> getQuantityElement,
            string xmlContent,
            string transactionId,
            string docStatus,
            string docTypeCode,
            string childCollectionName,
            int maxXmlLength,
            bool setProcStatus,
            string detectionMethod,
            bool usedLineFallback,
            bool isOutbound = false,
            string sapId = null)
        {
            if (string.IsNullOrWhiteSpace(childCollectionName))
            {
                childCollectionName = DefaultUdoChildCollection;
            }

            string resolvedDocTypeCode = string.IsNullOrWhiteSpace(docTypeCode)
                ? (isOutbound ? "AR" : DefaultTaxillaDocTypeCode)
                : docTypeCode.Trim().ToUpperInvariant();

            if (!isOutbound)
            {
                string currentTenantId = HangfireTemplate.Config.TenantContext.Current?.Id;
                if (!string.IsNullOrWhiteSpace(currentTenantId))
                {
                    string cleanTenant = currentTenantId.Trim();
                    string sId = sbdh.SenderId ?? "";
                    string rId = sbdh.ReceiverId ?? "";
                    bool matchesSender = sId.Equals(cleanTenant, StringComparison.OrdinalIgnoreCase)
                        || sId.EndsWith(":" + cleanTenant, StringComparison.OrdinalIgnoreCase);
                    bool matchesReceiver = rId.Equals(cleanTenant, StringComparison.OrdinalIgnoreCase)
                        || rId.EndsWith(":" + cleanTenant, StringComparison.OrdinalIgnoreCase);

                    if (matchesSender && !matchesReceiver)
                    {
                        resolvedDocTypeCode = "AR";
                    }
                    else if (matchesReceiver && !matchesSender)
                    {
                        resolvedDocTypeCode = "AP";
                    }
                }
            }

            if (resolvedDocTypeCode != "AR" && resolvedDocTypeCode != "AP")
            {
                TenXLogger.Warn("TaxillaSync", "-", "-", transactionId, "DOC_MAP",
                    $"Invalid U_TYPE '{resolvedDocTypeCode}'; falling back to '{(isOutbound ? "AR" : "AP")}'.");
                resolvedDocTypeCode = isOutbound ? "AR" : DefaultTaxillaDocTypeCode;
            }
            bool isCreditNote = kind == DocumentKind.CreditNote;
            string docType = isCreditNote ? "CreditNote" : "Invoice";

            string senderId = sbdh.SenderId;
            string senderSch = sbdh.SenderSch;
            string receiverId = sbdh.ReceiverId;
            string stdType = sbdh.StdType;
            string typeVers = sbdh.TypeVers;
            string instId = sbdh.InstId;
            string crtDate = sbdh.CrtDate;

            string custID = docEl.Element(cbcNs + "CustomizationID")?.Value;
            string profID = docEl.Element(cbcNs + "ProfileID")?.Value;
            string profExec = docEl.Element(cbcNs + "ProfileExecutionID")?.Value;
            string invNo = docEl.Element(cbcNs + "ID")?.Value;
            string uuid = docEl.Element(cbcNs + "UUID")?.Value;

            string uuidDocRef = string.IsNullOrWhiteSpace(instId) ? (invNo ?? "-") : instId;
            if (string.IsNullOrWhiteSpace(uuid))
            {
                TenXLogger.Warn("TaxillaSync", transactionId, uuidDocRef, transactionId, "UUID_MISSING", $"UUID_MISSING docRef={uuidDocRef}");
            }
            else if (!Rfc4122UuidRegex.IsMatch(uuid.Trim()))
            {
                string truncatedVal = uuid.Length > 40 ? uuid.Substring(0, 40) : uuid;
                TenXLogger.Warn("TaxillaSync", transactionId, uuidDocRef, transactionId, "UUID_INVALID_FORMAT", $"UUID_INVALID_FORMAT docRef={uuidDocRef} value={truncatedVal}");
            }

            string invDate = docEl.Element(cbcNs + "IssueDate")?.Value;
            string invTime = docEl.Element(cbcNs + "IssueTime")?.Value;
            string dueDate = docEl.Element(cbcNs + "DueDate")?.Value;
            string note = docEl.Element(cbcNs + "Note")?.Value;
            string taxDate = docEl.Element(cbcNs + "TaxPointDate")?.Value;
            string currCode = docEl.Element(cbcNs + "DocumentCurrencyCode")?.Value;
            string taxCurr = docEl.Element(cbcNs + "TaxCurrencyCode")?.Value;
            string acctCost = docEl.Element(cbcNs + "AccountingCost")?.Value;
            string buyerRef = docEl.Element(cbcNs + "BuyerReference")?.Value;
            string DOCSTATUS1 = "SUCCESS";

            var invPeriod = docEl.Element(cacNs + "InvoicePeriod");
            string perStart = invPeriod?.Element(cbcNs + "StartDate")?.Value;
            string perEnd = invPeriod?.Element(cbcNs + "EndDate")?.Value;
            string perDesc = invPeriod?.Element(cbcNs + "Description")?.Value;

            var orderRef = docEl.Element(cacNs + "OrderReference");
            string poRef = orderRef?.Element(cbcNs + "ID")?.Value;
            string soRef = orderRef?.Element(cbcNs + "SalesOrderID")?.Value;
            string despatchRf = docEl.Element(cacNs + "DespatchDocumentReference")?.Element(cbcNs + "ID")?.Value;
            string receiptRf = docEl.Element(cacNs + "ReceiptDocumentReference")?.Element(cbcNs + "ID")?.Value;
            string stateRf = docEl.Element(cacNs + "StatementDocumentReference")?.Element(cbcNs + "ID")?.Value;
            string projRf = docEl.Element(cacNs + "ProjectReference")?.Element(cbcNs + "ID")?.Value;
            string origRf = docEl.Element(cacNs + "OriginatorDocumentReference")?.Element(cbcNs + "ID")?.Value;
            string contRf = docEl.Element(cacNs + "ContractDocumentReference")?.Element(cbcNs + "ID")?.Value;

            var xmlSupplierPartyNode = docEl.Element(cacNs + "AccountingSupplierParty")?.Element(cacNs + "Party");
            var xmlCustomerPartyNode = docEl.Element(cacNs + "AccountingCustomerParty")?.Element(cacNs + "Party");

            if (xmlCustomerPartyNode == null)
            {
                TenXLogger.Warn("TaxillaSync", sbdh?.InstId ?? "-", "-", "-", "PARTY_CUSTOMER_MISSING",
                    $"Customer party (AccountingCustomerParty) is missing in XML for docRef '{sbdh?.InstId}'. Customer UDF columns will be empty.");
            }
            if (xmlSupplierPartyNode == null)
            {
                TenXLogger.Warn("TaxillaSync", sbdh?.InstId ?? "-", "-", "-", "PARTY_SUPPLIER_MISSING",
                    $"Supplier party (AccountingSupplierParty) is missing in XML for docRef '{sbdh?.InstId}'. Supplier UDF columns will be empty.");
            }

            // Direct party mapping (no-swap): Supplier -> U_Sup* and Customer -> U_Cst* for both AP and AR.
            // SBDH Sender/Receiver, TRNs, tenant identity, and party names NEVER alter the party sides.
            // Switch point: replace ResolveParties_NoSwap with ResolveParties_Swapped_Legacy to restore legacy swapped behavior.
            ResolveParties_NoSwap(xmlSupplierPartyNode, xmlCustomerPartyNode, isOutbound, out var supPartyNode, out var cstPartyNode);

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
            string supTaxSch = supTaxSchElement?.Element(cacNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;
            var supLegal = supPartyNode?.Element(cacNs + "PartyLegalEntity");
            string supName = supLegal?.Element(cbcNs + "RegistrationName")?.Value;
            string supCmpId = supLegal?.Element(cbcNs + "CompanyID")?.Value;
            var supContact = supPartyNode?.Element(cacNs + "Contact");
            string supCntNm = supContact?.Element(cbcNs + "Name")?.Value;
            string supCntPh = supContact?.Element(cbcNs + "Telephone")?.Value;
            string supCntEm = supContact?.Element(cbcNs + "ElectronicMail")?.Value;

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
            string cstTaxSch = cstTaxSchElement?.Element(cacNs + "TaxScheme")?.Element(cbcNs + "ID")?.Value;

            if (!string.IsNullOrWhiteSpace(supVAT) && !string.IsNullOrWhiteSpace(cstVAT) &&
                string.Equals(supVAT.Trim(), cstVAT.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TenXLogger.Warn("TaxillaSync", sbdh?.InstId ?? "-", "-", "-", "PARTY_SAME_TRN",
                    $"Supplier TRN and Customer TRN are identical ({supVAT.Trim()}). Maintaining strict XML node sides without reassigning.");
            }
            var cstLegal = cstPartyNode?.Element(cacNs + "PartyLegalEntity");
            string cstName = cstLegal?.Element(cbcNs + "RegistrationName")?.Value;
            string cstCmpId = cstLegal?.Element(cbcNs + "CompanyID")?.Value;
            var cstContact = cstPartyNode?.Element(cacNs + "Contact");
            string cstCntNm = cstContact?.Element(cbcNs + "Name")?.Value;
            string cstCntPh = cstContact?.Element(cbcNs + "Telephone")?.Value;
            string cstCntEm = cstContact?.Element(cbcNs + "ElectronicMail")?.Value;

            var payeeParty = docEl.Element(cacNs + "PayeeParty");
            string payeeId = payeeParty?.Element(cacNs + "PartyIdentification")?.Element(cbcNs + "ID")?.Value;
            string payeeName = payeeParty?.Element(cacNs + "PartyName")?.Element(cbcNs + "Name")?.Value;
            string payeeCmpId = payeeParty?.Element(cacNs + "PartyLegalEntity")?.Element(cbcNs + "CompanyID")?.Value;

            var delivery = docEl.Element(cacNs + "Delivery");
            string actDelDate = delivery?.Element(cbcNs + "ActualDeliveryDate")?.Value;
            var deliveryLocation = delivery?.Element(cacNs + "DeliveryLocation") ?? delivery?.Element(cbcNs + "DeliveryLocation");
            string delLocId = deliveryLocation?.Element(cbcNs + "ID")?.Value;
            var delAddress = deliveryLocation?.Element(cacNs + "Address");
            string delStrt = delAddress?.Element(cbcNs + "StreetName")?.Value;
            string delCity = delAddress?.Element(cbcNs + "CityName")?.Value;
            string delCtry = delAddress?.Element(cacNs + "Country")?.Element(cbcNs + "IdentificationCode")?.Value;

            var paymentMeans = docEl.Element(cacNs + "PaymentMeans");
            string pymtMeansId = paymentMeans?.Element(cbcNs + "ID")?.Value;
            string pymtCode = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Value;
            string pymtText = paymentMeans?.Element(cbcNs + "PaymentMeansCode")?.Attribute("name")?.Value;
            string remitId = paymentMeans?.Element(cbcNs + "PaymentID")?.Value;
            var payeeAccount = paymentMeans?.Element(cacNs + "PayeeFinancialAccount");
            string iban = payeeAccount?.Element(cbcNs + "ID")?.Value;
            string accName = payeeAccount?.Element(cbcNs + "Name")?.Value;
            var finBranch = payeeAccount?.Element(cacNs + "FinancialInstitutionBranch") ?? payeeAccount?.Element(cbcNs + "FinancialInstitutionBranch");
            string bicBranch = finBranch?.Element(cbcNs + "ID")?.Value;
            string pymtTerms = docEl.Element(cacNs + "PaymentTerms")?.Element(cbcNs + "Note")?.Value;

            var taxEx = docEl.Element(cacNs + "TaxExchangeRate");
            string srcCurr = taxEx?.Element(cbcNs + "SourceCurrencyCode")?.Value;
            string tgtCurr = taxEx?.Element(cbcNs + "TargetCurrencyCode")?.Value;
            double calcRate = ParseInvariantDouble(taxEx?.Element(cbcNs + "CalculationRate")?.Value);

            if (string.IsNullOrWhiteSpace(srcCurr)) srcCurr = "AED";
            if (string.IsNullOrWhiteSpace(tgtCurr)) tgtCurr = "AED";
            if (calcRate == 0.0 && srcCurr.Equals(tgtCurr, StringComparison.OrdinalIgnoreCase))
            {
                calcRate = 1.0;
            }

            string beneficiaryId = docEl.Element(cacNs + "BuyerCustomerParty")?
                                        .Element(cacNs + "Party")?
                                        .Element(cacNs + "PartyIdentification")?
                                        .Element(cbcNs + "ID")?.Value;

            string principalId = docEl.Element(cacNs + "AccountingSupplierParty")?
                                      .Element(cacNs + "Party")?
                                      .Element(cacNs + "PartyIdentification")?
                                      .Element(cbcNs + "ID")?.Value;

            var taxTotalEl = docEl.Element(cacNs + "TaxTotal");
            double taxTotalAmt = ParseInvariantDouble(taxTotalEl?.Element(cbcNs + "TaxAmount")?.Value);

            var monetaryTotal = docEl.Element(cacNs + "LegalMonetaryTotal");
            double lineExt = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "LineExtensionAmount")?.Value);
            double taxExcl = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "TaxExclusiveAmount")?.Value);
            double taxIncl = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "TaxInclusiveAmount")?.Value);
            double allowTot = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "AllowanceTotalAmount")?.Value);
            double chrgTot = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "ChargeTotalAmount")?.Value);
            double prepaid = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "PrepaidAmount")?.Value);
            double rounding = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "PayableRoundingAmount")?.Value);
            double docTotal = ParseInvariantDouble(monetaryTotal?.Element(cbcNs + "PayableAmount")?.Value);

            if (string.IsNullOrWhiteSpace(instId) && !string.IsNullOrWhiteSpace(transactionId))
            {
                instId = transactionId;
            }

            string parsedTypeCode = isOutbound
                ? resolvedDocTypeCode
                : ParseDocumentTypeCode(sbdh?.InstId, sbdh?.SbdhDocType, kind, resolvedDocTypeCode);

            string typeDocRef = !string.IsNullOrWhiteSpace(instId) ? instId : (invNo ?? transactionId);
            TenXLogger.Step("TaxillaSync", transactionId, typeDocRef, transactionId, "DOC_TYPE_PARSED",
                $"parsedType={parsedTypeCode}, instId={instId ?? "-"}, sbdhDocType={sbdh?.SbdhDocType ?? "-"}, fallback={resolvedDocTypeCode}");

            var truncatedFields = new List<string>();
            JObject oJson = new JObject();
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_TYPE", resolvedDocTypeCode, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SenderId", senderId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SenderSch", senderSch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_RecvId", receiverId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_StdType", stdType, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_TypeVers", typeVers, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_InstId", instId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DocType", docType, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CrtDate", crtDate, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CustID", custID, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_ProfID", profID, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_ProfExec", profExec, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_InvNo", invNo, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_UUID", uuid, truncatedFields);

            TrySetDateField(oJson, "U_InvDate", invDate);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_InvTime", invTime, truncatedFields);
            TrySetDateField(oJson, "U_DueDate", dueDate);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_InvType", invType, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_Note", note, truncatedFields);
            TrySetDateField(oJson, "U_TaxDate", taxDate);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CurrCode", currCode, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_TaxCurr", taxCurr, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_AcctCost", acctCost, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_BuyerRef", buyerRef, truncatedFields);

            TrySetDateField(oJson, "U_PerStart", perStart);
            TrySetDateField(oJson, "U_PerEnd", perEnd);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PerDesc", perDesc, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_POref", poRef, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SOref", soRef, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DespatchRf", despatchRf, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_ReceiptRf", receiptRf, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_StateRf", stateRf, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_ProjRf", projRf, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_OrigRf", origRf, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_ContRf", contRf, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupEndpt", supEndpt, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupEndSch", supEndSch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupId", supId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupTradNm", supTradNm, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupStrt", supStrt, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupStrt2", supStrt2, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCity", supCity, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupPost", supPost, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupSub", supSub, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCtry", supCtry, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupVAT", supVAT, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupTaxSch", supTaxSch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupName", supName, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCmpId", supCmpId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCntNm", supCntNm, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCntPh", supCntPh, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SupCntEm", supCntEm, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstEndpt", cstEndpt, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstEndSch", cstEndSch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstId", cstId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstTradNm", cstTradNm, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstStrt", cstStrt, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstStrt2", cstStrt2, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCity", cstCity, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstPost", cstPost, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstSub", cstSub, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCtry", cstCtry, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstVAT", cstVAT, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstTaxSch", cstTaxSch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstName", cstName, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCmpId", cstCmpId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCntNm", cstCntNm, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCntPh", cstCntPh, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_CstCntEm", cstCntEm, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PayeeId", payeeId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PayeeName", payeeName, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PayeeCmpId", payeeCmpId, truncatedFields);

            TrySetDateField(oJson, "U_ActDelDate", actDelDate);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DelLocId", delLocId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DelStrt", delStrt, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DelCity", delCity, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DelCtry", delCtry, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PymtMeansId", pymtMeansId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PymtCode", pymtCode, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PymtText", pymtText, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_RemitId", remitId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_IBAN", iban, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_AccName", accName, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_BICBranch", bicBranch, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_PymtTerms", pymtTerms, truncatedFields);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_SrcCurr", srcCurr, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_TgtCurr", tgtCurr, truncatedFields);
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

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_TransID", transactionId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_STATUS", docStatus, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_DOCSTATUS", DOCSTATUS1, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_XML", xmlContent, truncatedFields, maxXmlLength);

            SetClampedString(oJson, HeaderFieldMaxLengths, "U_Beneficiay", beneficiaryId, truncatedFields);
            SetClampedString(oJson, HeaderFieldMaxLengths, "U_Principal", principalId, truncatedFields);
            if (!string.IsNullOrWhiteSpace(sapId))
            {
                SetClampedString(oJson, HeaderFieldMaxLengths, "U_SAPID", sapId, truncatedFields);
            }
            if (setProcStatus)
            {
                oJson["U_PROCSTS"] = "N";
            }

            JArray childLines = new JArray();
            foreach (var line in documentLines)
            {
                JObject lineJson = new JObject();

                string lineId = line.Element(cbcNs + "ID")?.Value;
                string lineNote = line.Element(cbcNs + "Note")?.Value;
                var quantityElement = getQuantityElement(line);
                double quantity = ParseInvariantDouble(quantityElement?.Value);
                string unitCode = quantityElement?.Attribute("unitCode")?.Value;

                double lineTotal = ParseInvariantDouble(line.Element(cbcNs + "LineExtensionAmount")?.Value);
                string lineAcct = line.Element(cbcNs + "AccountingCost")?.Value;

                var lineTaxEl = line.Element(cacNs + "ItemPriceExtension")?.Element(cacNs + "TaxTotal");
                decimal lineTaxAmount = ParseInvariantDecimal(lineTaxEl?.Element(cbcNs + "TaxAmount")?.Value);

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
                double taxPct = ParseInvariantDouble(taxCategory?.Element(cbcNs + "Percent")?.Value);
                string exemptCd = taxCategory?.Element(cbcNs + "TaxExemptionReasonCode")?.Value;
                string exemptTxt = taxCategory?.Element(cbcNs + "TaxExemptionReason")?.Value;

                var priceElement = line.Element(cacNs + "Price");
                double price = ParseInvariantDouble(priceElement?.Element(cbcNs + "PriceAmount")?.Value);
                var baseQtyElement = priceElement?.Element(cbcNs + "BaseQuantity") ?? priceElement?.Element(cacNs + "BaseQuantity");
                double baseQty = ParseInvariantDouble(baseQtyElement?.Value);

                var priceAllow = priceElement?.Element(cacNs + "AllowanceCharge");
                double discAmt = ParseInvariantDouble(priceAllow?.Element(cbcNs + "Amount")?.Value);
                double grossPr = ParseInvariantDouble(priceAllow?.Element(cbcNs + "BaseAmount")?.Value);

                SetClampedString(lineJson, DetailFieldMaxLengths, "U_LineID", lineId, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_LineNote", lineNote, truncatedFields);
                lineJson["U_Quantity"] = quantity;
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_UnitCode", unitCode, truncatedFields);
                lineJson["U_LineTotal"] = lineTotal;
                lineJson["U_LineTax"] = new JValue(lineTaxAmount);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_LineAcct", lineAcct, truncatedFields);

                TrySetDateField(lineJson, "U_LinePerSt", linePerSt);
                TrySetDateField(lineJson, "U_LinePerEn", linePerEn);

                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ItemDesc", itemDesc, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ItemName", itemName, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_BuyItemC", buyItemC, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ItemCode", itemCode, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_StdItemC", stdItemC, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_SrvAcctC", srvAcctC, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_OriginCt", originCt, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_NatCode", natCode, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ItemClass", itemClass, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_TaxCode", taxCode, truncatedFields);
                lineJson["U_TaxPct"] = taxPct;
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ExemptCd", exemptCd, truncatedFields);
                SetClampedString(lineJson, DetailFieldMaxLengths, "U_ExemptTxt", exemptTxt, truncatedFields);
                lineJson["U_Price"] = price;
                lineJson["U_BaseQty"] = baseQty;
                lineJson["U_DiscAmt"] = discAmt;
                lineJson["U_GrossPr"] = grossPr;

                childLines.Add(lineJson);
            }

            oJson[childCollectionName] = childLines;

            string docRef = !string.IsNullOrWhiteSpace(invNo) ? invNo : (!string.IsNullOrWhiteSpace(instId) ? instId : transactionId);
            return new MappedUdoPayload
            {
                Payload = oJson,
                DocumentReference = docRef,
                DocumentType = docType,
                InstanceId = instId,
                IsCreditNote = isCreditNote,
                LineCount = childLines.Count,
                TruncatedFields = truncatedFields,
                DetectionMethod = detectionMethod,
                UsedLineFallback = usedLineFallback,
                IncludedProcStatus = setProcStatus,
                Status = docStatus,
                DocStatus = DOCSTATUS1
            };
        }

        private static void SetClampedString(
            JObject target,
            IReadOnlyDictionary<string, int> maxLengths,
            string key,
            string value,
            List<string> truncatedFields,
            int? overrideMaxLength = null)
        {
            string normalized = string.IsNullOrEmpty(value) ? "" : value;
            int maxLen;
            if (overrideMaxLength.HasValue)
            {
                maxLen = overrideMaxLength.Value;
            }
            else if (!maxLengths.TryGetValue(key, out maxLen))
            {
                target[key] = normalized;
                return;
            }

            if (maxLen > 0 && normalized.Length > maxLen)
            {
                truncatedFields?.Add($"{key} ({normalized.Length}->{maxLen})");
                normalized = normalized.Substring(0, maxLen);
            }

            target[key] = normalized;
        }

        private static void TrySetDateField(JObject target, string key, string rawDate)
        {
            if (string.IsNullOrWhiteSpace(rawDate)) return;
            DateTime parsedDate;
            if (DateTime.TryParse(rawDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate))
            {
                target[key] = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }

        private static double ParseInvariantDouble(string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue)) return 0.0;
            double result;
            if (double.TryParse(rawValue.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out result)
                && !double.IsNaN(result)
                && !double.IsInfinity(result))
            {
                return result;
            }
            return 0.0;
        }

        private static decimal ParseInvariantDecimal(string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue)) return 0m;
            decimal result;
            if (decimal.TryParse(rawValue.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }
            return 0m;
        }

        /// <summary>
        /// Converts and maps U_STATUS to valid SAP UDO header field U_DOCSTATUS,
        /// handling null/empty fallbacks safely and omitting the invalid raw "U_STATUS" property
        /// so SAP Business One Service Layer /b1s/v1/TNX_INV_UDO accepts the payload without rejection.
        /// </summary>
        internal static void ConvertAndMapUStatus(JObject payload)
        {
            if (payload == null) return;

            string status = null;
            if (payload.TryGetValue("U_STATUS", out JToken statusToken) && statusToken != null)
            {
                status = statusToken.ToString();
            }

            string existingDocStatus = null;
            if (payload.TryGetValue("U_DOCSTATUS", out JToken docStatusToken) && docStatusToken != null)
            {
                existingDocStatus = docStatusToken.ToString();
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                payload["U_DOCSTATUS"] = status;
            }
            else if (string.IsNullOrWhiteSpace(existingDocStatus))
            {
                payload["U_DOCSTATUS"] = "SUCCESS";
            }

            payload.Remove("U_STATUS");
        }

        internal static JObject SanitizePayloadForLog(JObject payload)
        {
            var copy = payload != null ? (JObject)payload.DeepClone() : new JObject();
            ConvertAndMapUStatus(copy);
            string[] sensitiveKeys = { "Password", "ClientSecret", "AccessToken", "B1SESSION", "ROUTEID", "Authorization" };
            foreach (string key in sensitiveKeys)
            {
                if (copy[key] != null)
                {
                    copy[key] = "***REDACTED***";
                }
            }

            if (copy["U_XML"] != null)
            {
                string xmlValue = copy["U_XML"].ToString();
                copy["U_XML"] = $"<omitted from log; length={xmlValue.Length}>";
            }

            return copy;
        }

        internal static string NormalizeServiceLayerBaseUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            string trimmed = url.Trim().TrimEnd('/');
            int schemeIdx = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (schemeIdx >= 0)
            {
                string prefix = trimmed.Substring(0, schemeIdx + 3);
                string rest = trimmed.Substring(schemeIdx + 3);
                while (rest.Contains("//"))
                {
                    rest = rest.Replace("//", "/");
                }
                trimmed = prefix + rest;
            }
            return trimmed + "/";
        }

        internal static void CaptureServiceLayerCookies(HttpWebResponse response, Uri baseUri, CookieContainer container)
        {
            if (response == null || container == null) return;
            for (int i = 0; i < response.Headers.Count; i++)
            {
                string headerKey = response.Headers.GetKey(i);
                if (!string.Equals(headerKey, "Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;

                string[] values = response.Headers.GetValues(i) ?? new string[0];
                foreach (string headerVal in values)
                {
                    if (string.IsNullOrWhiteSpace(headerVal)) continue;
                    string firstPair = headerVal.Split(';')[0].Trim();
                    int eqIdx = firstPair.IndexOf('=');
                    if (eqIdx <= 0) continue;

                    string name = firstPair.Substring(0, eqIdx).Trim();
                    string val = firstPair.Substring(eqIdx + 1).Trim();
                    if (string.Equals(name, "B1SESSION", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "ROUTEID", StringComparison.OrdinalIgnoreCase))
                    {
                        container.Add(baseUri, new Cookie(name, val));
                    }
                }
            }
        }

        internal static string ReadWebExceptionBody(WebException ex)
        {
            if (ex?.Response == null) return string.Empty;
            try
            {
                using (var sr = new StreamReader(ex.Response.GetResponseStream()))
                {
                    return sr.ReadToEnd();
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        internal static string FormatHttpStatus(WebException ex)
        {
            if (ex?.Response is HttpWebResponse httpResp)
            {
                return $"{(int)httpResp.StatusCode} {httpResp.StatusDescription}";
            }
            return ex?.Status.ToString() ?? "Unknown";
        }

        internal static void TryParseSapError(string responseBody, out string sapCode, out string sapMessage)
        {
            sapCode = "N/A";
            sapMessage = "N/A";
            if (string.IsNullOrWhiteSpace(responseBody)) return;
            try
            {
                JObject errObj = JObject.Parse(responseBody);
                var err = errObj["error"];
                if (err != null)
                {
                    sapCode = err["code"]?.ToString() ?? "N/A";
                    sapMessage = err["message"]?["value"]?.ToString() ?? err["message"]?.ToString() ?? "N/A";
                }
            }
            catch
            {
                // Non-JSON response body
            }
        }

        internal static void ConfigureSecurityProtocols()
        {
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

            bool allowAny = true;
            string allowAnyStr = ConfigurationManager.AppSettings["TaxillaAllowAnyServerCertificate"];
            if (!string.IsNullOrWhiteSpace(allowAnyStr) && bool.TryParse(allowAnyStr, out bool parsedAllow))
            {
                allowAny = parsedAllow;
            }

            if (allowAny)
            {
                ServicePointManager.ServerCertificateValidationCallback = (sender, cert, chain, sslPolicyErrors) => true;
            }
        }

        internal static void ApplyHttpTimeouts(HttpWebRequest request)
        {
            if (request == null) return;
            int timeoutSec = 100;
            string tStr = ConfigurationManager.AppSettings["TaxillaHttpTimeoutSeconds"];
            if (int.TryParse(tStr, out int tVal) && tVal > 0) timeoutSec = tVal;

            int rwTimeoutSec = 300;
            string rwStr = ConfigurationManager.AppSettings["TaxillaHttpReadWriteTimeoutSeconds"];
            if (int.TryParse(rwStr, out int rwVal) && rwVal > 0) rwTimeoutSec = rwVal;

            request.Timeout = timeoutSec * 1000;
            request.ReadWriteTimeout = rwTimeoutSec * 1000;
        }

        internal static bool TryLogoutServiceLayer(string serviceLayerUrl, CookieContainer cookieContainer)
        {
            try
            {
                var logoutRequest = (HttpWebRequest)WebRequest.Create(serviceLayerUrl + "Logout");
                ApplyHttpTimeouts(logoutRequest);
                logoutRequest.Method = "POST";
                logoutRequest.ContentType = "application/json";
                logoutRequest.ContentLength = 0;
                logoutRequest.CookieContainer = cookieContainer;
                logoutRequest.ProtocolVersion = HttpVersion.Version10;
                using (var resp = (HttpWebResponse)logoutRequest.GetResponse()) { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal sealed class RetryStateEntry
        {
            public string DocumentId { get; set; }
            public string FlowTransactionId { get; set; }
            public int AttemptCount { get; set; }
            public DateTime FirstAttemptUtc { get; set; }
            public DateTime LastAttemptUtc { get; set; }
            public DateTime NextRetryUtc { get; set; }
            public bool PermanentlyFailed { get; set; }
            public string LastError { get; set; }
        }

        internal sealed class RetryEligibilityResult
        {
            public int AttemptCount { get; set; }
            public int NextAttemptNumber { get; set; }
            public bool IsInBackoff { get; set; }
            public bool IsPermanentlyFailed { get; set; }
            public DateTime NextRetryUtc { get; set; }
            public string LastError { get; set; }
        }

        private string GetRetryStateFilePath()
        {
            if (_tenant != null)
            {
                return _tenant.ResolveRetryStateFilePath();
            }
            string baseDir = !string.IsNullOrWhiteSpace(LogBaseDirectoryOverride)
                ? Path.Combine(LogBaseDirectoryOverride, "App_Data")
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            if (!Directory.Exists(baseDir)) Directory.CreateDirectory(baseDir);
            return Path.Combine(baseDir, "TaxillaRetryState.json");
        }

        internal static RetryEligibilityResult CheckRetryEligibility(
            string stateFilePath,
            string documentId,
            DateTime utcNow,
            int maxRetryAttempts)
        {
            object rLock = GetRetryLock(stateFilePath);
            lock (rLock)
            {
                var states = LoadRetryStatesUnsafe(stateFilePath);
                RetryStateEntry entry;
                if (!states.TryGetValue(documentId, out entry))
                {
                    return new RetryEligibilityResult
                    {
                        AttemptCount = 0,
                        NextAttemptNumber = 1
                    };
                }

                bool permanentlyFailed = entry.PermanentlyFailed || entry.AttemptCount >= maxRetryAttempts;
                bool inBackoff = !permanentlyFailed && entry.NextRetryUtc > utcNow;
                return new RetryEligibilityResult
                {
                    AttemptCount = entry.AttemptCount,
                    NextAttemptNumber = entry.AttemptCount + 1,
                    IsInBackoff = inBackoff,
                    IsPermanentlyFailed = permanentlyFailed,
                    NextRetryUtc = entry.NextRetryUtc,
                    LastError = entry.LastError
                };
            }
        }

        internal static RetryStateEntry RecordRetryFailure(
            string stateFilePath,
            string documentId,
            string flowTransactionId,
            string errorMessage,
            DateTime utcNow,
            int maxRetryAttempts,
            int baseBackoffMinutes,
            int maxBackoffMinutes)
        {
            object rLock = GetRetryLock(stateFilePath);
            lock (rLock)
            {
                var states = LoadRetryStatesUnsafe(stateFilePath);
                RetryStateEntry entry;
                if (!states.TryGetValue(documentId, out entry))
                {
                    entry = new RetryStateEntry
                    {
                        DocumentId = documentId,
                        FirstAttemptUtc = utcNow
                    };
                    states[documentId] = entry;
                }

                if (!string.IsNullOrWhiteSpace(flowTransactionId))
                {
                    entry.FlowTransactionId = flowTransactionId;
                }

                entry.AttemptCount += 1;
                entry.LastAttemptUtc = utcNow;
                entry.LastError = errorMessage != null && errorMessage.Length > 500
                    ? errorMessage.Substring(0, 500)
                    : errorMessage;

                if (entry.AttemptCount >= maxRetryAttempts)
                {
                    entry.PermanentlyFailed = true;
                    entry.NextRetryUtc = DateTime.MaxValue;
                }
                else
                {
                    double multiplier = Math.Pow(2, entry.AttemptCount - 1);
                    double delayMinutes = Math.Min(maxBackoffMinutes, baseBackoffMinutes * multiplier);
                    entry.PermanentlyFailed = false;
                    entry.NextRetryUtc = utcNow.AddMinutes(delayMinutes);
                }

                SaveRetryStatesUnsafe(stateFilePath, states);
                return entry;
            }
        }

        internal static void ClearRetryState(string stateFilePath, string documentId)
        {
            if (string.IsNullOrWhiteSpace(documentId)) return;
            object rLock = GetRetryLock(stateFilePath);
            lock (rLock)
            {
                var states = LoadRetryStatesUnsafe(stateFilePath);
                if (states.Remove(documentId))
                {
                    SaveRetryStatesUnsafe(stateFilePath, states);
                }
            }
        }

        internal static string ExtractDocTypeCode(string instanceIdentifier)
        {
            if (string.IsNullOrWhiteSpace(instanceIdentifier)) return string.Empty;
            var parts = instanceIdentifier.Trim().Split('_');
            if (parts.Length >= 3)
            {
                return parts[1].Trim();
            }
            else if (parts.Length == 2)
            {
                return parts[0].Trim();
            }
            return string.Empty;
        }

        private static readonly ConcurrentDictionary<string, (DateTime ExpiryUtc, bool IsValid)> _udoPreflightCache =
            new ConcurrentDictionary<string, (DateTime ExpiryUtc, bool IsValid)>(StringComparer.OrdinalIgnoreCase);

        internal static void ClearUdoPreflightCacheForTesting()
        {
            _udoPreflightCache.Clear();
        }

        internal static bool ValidateUdoEndpointPreflight(
            string serviceLayerUrl,
            string udoEndpoint,
            CookieContainer cookieContainer,
            string tenantId,
            string companyDb,
            string runId)
        {
            string cleanEndpoint = (!string.IsNullOrWhiteSpace(udoEndpoint) ? udoEndpoint : DefaultUdoEndpoint).Trim().TrimStart('/');
            string normalizedBaseUrl = NormalizeServiceLayerBaseUrl(serviceLayerUrl);
            string cacheKey = $"{(tenantId ?? string.Empty).Trim()}:{(companyDb ?? string.Empty).Trim()}:{cleanEndpoint}";

            if (_udoPreflightCache.TryGetValue(cacheKey, out var entry))
            {
                if (DateTime.UtcNow < entry.ExpiryUtc && entry.IsValid)
                {
                    return true;
                }
            }

            string checkUrl = $"{normalizedBaseUrl}UserObjectsMD('{cleanEndpoint}')";
            ConfigureSecurityProtocols();
            var checkRequest = (HttpWebRequest)WebRequest.Create(checkUrl);
            ApplyHttpTimeouts(checkRequest);
            checkRequest.Method = "GET";
            checkRequest.CookieContainer = cookieContainer;
            checkRequest.ProtocolVersion = HttpVersion.Version10;

            TenXLogger.Step("TaxillaSync", runId, "-", "-", "SL_PREFLIGHT_START", $"endpoint={cleanEndpoint}, checkUrl={checkUrl}");
            var sw = Stopwatch.StartNew();
            try
            {
                using (var response = (HttpWebResponse)checkRequest.GetResponse())
                using (var sr = new StreamReader(response.GetResponseStream()))
                {
                    string body = sr.ReadToEnd();
                    sw.Stop();
                    TenXLogger.Step("TaxillaSync", runId, "-", "-", "SL_PREFLIGHT_OK", $"HTTP={(int)response.StatusCode}, elapsedMs={sw.ElapsedMilliseconds}");
                    _udoPreflightCache[cacheKey] = (DateTime.UtcNow.AddMinutes(10), true);
                    return true;
                }
            }
            catch (WebException ex)
            {
                sw.Stop();
                string errRespBody = ReadWebExceptionBody(ex);
                string httpStatus = FormatHttpStatus(ex);
                string sapCode;
                string sapMessage;
                TryParseSapError(errRespBody, out sapCode, out sapMessage);

                int statusCode = 0;
                if (ex.Response is HttpWebResponse webResp)
                {
                    statusCode = (int)webResp.StatusCode;
                }

                if (sapCode == "-1002" || statusCode == 404)
                {
                    TenXLogger.Error("TaxillaSync", runId, "-", "-", "SL_PREFLIGHT_FAIL",
                        $"UDO endpoint '{cleanEndpoint}' not exposed in Service Layer. HTTP={httpStatus}, SAPCode={sapCode}, msg={sapMessage}. elapsedMs={sw.ElapsedMilliseconds}");
                    throw new ServiceLayerConfigException("UdoEndpoint", checkUrl, tenantId, companyDb, sapCode ?? "-1002", sapMessage ?? "Service Not Found", ex);
                }

                TenXLogger.Warn("TaxillaSync", runId, "-", "-", "SL_PREFLIGHT_WARN",
                    $"UDO preflight check returned HTTP {httpStatus}, SAP {sapCode}: {sapMessage}");
                return false;
            }
        }

        internal static string SanitizeLastErrorForLog(string rawError)
        {
            if (string.IsNullOrWhiteSpace(rawError)) return "-";
            string clean = rawError.Trim();
            clean = System.Text.RegularExpressions.Regex.Replace(clean, @"(?i)(password|pwd|secret|token|authorization)\s*[:=]\s*[^\s;,]+", "$1=[REDACTED]");
            if (clean.Length > 200)
            {
                clean = clean.Substring(0, 197) + "...";
            }
            return clean;
        }

        public class RetryResetResult
        {
            public string DocumentId { get; set; }
            public int Attempts { get; set; }
            public string LastError { get; set; }
            public DateTime NextRetryUtc { get; set; }
            public string Action { get; set; }
        }

        internal static List<RetryResetResult> ResetRetryStates(
            string stateFilePath,
            string targetDocId = null,
            bool onlyFailed = false,
            bool dryRun = true)
        {
            var results = new List<RetryResetResult>();
            if (string.IsNullOrWhiteSpace(stateFilePath) || !File.Exists(stateFilePath))
            {
                return results;
            }

            object rLock = GetRetryLock(stateFilePath);
            lock (rLock)
            {
                var states = LoadRetryStatesUnsafe(stateFilePath);
                var toRemove = new List<string>();

                foreach (var kv in states)
                {
                    string docId = kv.Key;
                    var entry = kv.Value;

                    bool matchesDoc = string.IsNullOrWhiteSpace(targetDocId)
                        || string.Equals(docId, targetDocId, StringComparison.OrdinalIgnoreCase);

                    if (!matchesDoc) continue;

                    bool isFailed = entry.PermanentlyFailed || entry.AttemptCount > 0;
                    if (onlyFailed && !isFailed)
                    {
                        results.Add(new RetryResetResult
                        {
                            DocumentId = docId,
                            Attempts = entry.AttemptCount,
                            LastError = entry.LastError,
                            NextRetryUtc = entry.NextRetryUtc,
                            Action = "SKIPPED_NOT_FAILED"
                        });
                        continue;
                    }

                    results.Add(new RetryResetResult
                    {
                        DocumentId = docId,
                        Attempts = entry.AttemptCount,
                        LastError = entry.LastError,
                        NextRetryUtc = entry.NextRetryUtc,
                        Action = dryRun ? "WOULD_RESET" : "RESET"
                    });

                    toRemove.Add(docId);
                }

                if (!dryRun && toRemove.Count > 0)
                {
                    string backupPath = $"{stateFilePath}.bak.{DateTime.UtcNow:yyyyMMddHHmmss}";
                    File.Copy(stateFilePath, backupPath, overwrite: true);

                    foreach (var docId in toRemove)
                    {
                        states.Remove(docId);
                    }
                    SaveRetryStatesUnsafe(stateFilePath, states);
                }
            }

            return results;
        }

        internal static Dictionary<string, RetryStateEntry> LoadRetryStatesUnsafe(string stateFilePath)
        {
            try
            {
                if (!File.Exists(stateFilePath))
                {
                    return new Dictionary<string, RetryStateEntry>(StringComparer.OrdinalIgnoreCase);
                }
                string json = File.ReadAllText(stateFilePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new Dictionary<string, RetryStateEntry>(StringComparer.OrdinalIgnoreCase);
                }
                var parsed = JsonConvert.DeserializeObject<Dictionary<string, RetryStateEntry>>(json);
                return parsed != null
                    ? new Dictionary<string, RetryStateEntry>(parsed, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, RetryStateEntry>(StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                return new Dictionary<string, RetryStateEntry>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static readonly ConcurrentDictionary<string, CachedToken> _tokenCache =
            new ConcurrentDictionary<string, CachedToken>(StringComparer.OrdinalIgnoreCase);

        internal class CachedToken
        {
            public string Token { get; set; }
            public DateTime ExpiryUtc { get; set; }
        }

        internal static void ClearTokenCache()
        {
            _tokenCache.Clear();
        }

        internal static CachedToken GetCachedToken(string cacheKey)
        {
            return _tokenCache.TryGetValue(cacheKey, out CachedToken t) ? t : null;
        }

        internal static void SetCachedToken(string cacheKey, string token, DateTime expiryUtc)
        {
            _tokenCache[cacheKey] = new CachedToken { Token = token, ExpiryUtc = expiryUtc };
        }

        internal static void SaveRetryStatesUnsafe(string stateFilePath, Dictionary<string, RetryStateEntry> states)
        {
            try
            {
                string dir = Path.GetDirectoryName(stateFilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tempPath = stateFilePath + ".tmp." + Guid.NewGuid().ToString("N");
                string json = JsonConvert.SerializeObject(states, Formatting.Indented);
                File.WriteAllText(tempPath, json);
                if (File.Exists(stateFilePath))
                {
                    File.Delete(stateFilePath);
                }
                File.Move(tempPath, stateFilePath);
            }
            catch
            {
                // Suppress state persistence errors to avoid crashing the sync job
            }
        }

        internal static string FormatSyncSummary(
            string startDate,
            string endDate,
            int totalProcessed,
            int totalFailed,
            int totalSkipped,
            int totalDeferred,
            int totalExhausted)
        {
            string statusPhrase = totalFailed > 0 ? "Completed with failures" : "Completed";
            return $"Document Sync {statusPhrase} for range {startDate} to {endDate}. Processed: {totalProcessed}, Failed: {totalFailed}, Skipped (Duplicates): {totalSkipped}, Deferred (Backoff): {totalDeferred}, Permanently Failed: {totalExhausted}.";
        }

        private static string GetConfigString(string key, string fallback)
        {
            string val = ConfigurationManager.AppSettings[key];
            return string.IsNullOrWhiteSpace(val) ? fallback : val.Trim();
        }

        private static int GetConfigInt(string key, int fallback, bool allowZero = false)
        {
            string raw = ConfigurationManager.AppSettings[key];
            int parsed;
            if (int.TryParse(raw, out parsed) && (parsed > 0 || (allowZero && parsed == 0)))
            {
                return parsed;
            }
            return fallback;
        }

        /// <summary>
        /// Logs transaction messages to local text/log files asynchronously.
        /// Writes to App_Data/APInvoiceSyncLogs.txt (for UI dashboard) and Logs/APINVOICE_SYNC_&lt;DATABASE&gt;_&lt;YYYYMMDD&gt;.log (database-wise daily archive).
        /// </summary>
        internal Task WriteLogToFileAsync(
            string transactionId,
            string status,
            string message,
            string runId = "-",
            string docRef = "-",
            string step = "SYNC_LOG",
            bool alreadyLoggedToTenX = false,
            string databaseName = null)
        {
            string resolvedDb = !string.IsNullOrWhiteSpace(databaseName)
                ? databaseName.Trim()
                : (TenXLogger.CurrentDatabase ?? "UNKNOWN");

            using (IDisposable tempScope = TenXLogger.CurrentDatabase == null ? TenXLogger.BeginDatabaseScope(resolvedDb) : null)
            {
                if (!alreadyLoggedToTenX)
                {
                    if (string.Equals(status, "ERROR", StringComparison.OrdinalIgnoreCase))
                    {
                        TenXLogger.Error("TaxillaSync", runId, docRef, transactionId, step, message);
                    }
                    else if (string.Equals(status, "WARNING", StringComparison.OrdinalIgnoreCase))
                    {
                        TenXLogger.Warn("TaxillaSync", runId, docRef, transactionId, step, message);
                    }
                    else
                    {
                        TenXLogger.Info("TaxillaSync", runId, docRef, transactionId, step, message);
                    }
                }

                try
                {
                    string baseDir = !string.IsNullOrWhiteSpace(LogBaseDirectoryOverride)
                        ? LogBaseDirectoryOverride
                        : AppDomain.CurrentDomain.BaseDirectory;
                    DateTime now = NowProvider != null ? NowProvider() : DateTime.Now;
                    string timestamp = now.ToString("yyyy-MM-dd HH:mm:ss");
                    string safeMsg = TenXLogger.Redact(message);
                    string logEntry = $"[{timestamp}] [DATABASE: {resolvedDb}] [TxID: {transactionId}] [{status}] {safeMsg}{Environment.NewLine}";

                    // 1. Write to App_Data/APInvoiceSyncLogs.txt (or per-tenant dashboard log)
                    string appDataLogPath = _tenant != null
                        ? _tenant.ResolveDashboardLogFilePath()
                        : Path.Combine(Path.Combine(baseDir, "App_Data"), "APInvoiceSyncLogs.txt");
                    string logDir = Path.GetDirectoryName(appDataLogPath);
                    if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                    AppendLineThreadSafe(appDataLogPath, logEntry);

                    // 2. Write to Logs/APINVOICE_SYNC_<DATABASE_NAME>_<YYYYMMDD>.log
                    string logDirectory = Path.Combine(baseDir, "Logs");
                    if (!Directory.Exists(logDirectory)) Directory.CreateDirectory(logDirectory);
                    string dbLogFilePath = Path.Combine(logDirectory, BuildDatabaseLogFileName(resolvedDb, now));
                    AppendLineThreadSafe(dbLogFilePath, logEntry);
                }
                catch (Exception logEx)
                {
                    TenXLogger.Error("TaxillaSync", runId, docRef, transactionId, "LEGACY_LOG_FAIL", "Failed writing database-wise sync log file.", logEx);
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Placeholder to update database tables/fields or secondary UDO logs via Service Layer.
        /// </summary>
        private async Task UpdateTransactionStatusInDbAsync(string transactionId, string status, string udoCode)
        {
            // Add your custom table or record status update call here (e.g., PATCH request)
            await Task.CompletedTask;
        }

        /// <summary>
        /// Generates OAuth2 bearer token from Taxilla using Client Credentials.
        /// </summary>
        // csharp
        private string GetTaxillaAuthToken()
        {
            return GetTaxillaAuthToken(_configProvider.LoadConfig(), "-");
        }

        internal string GetTaxillaAuthToken(TaxillaConfig config, string runId)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            string cacheKey = (config.ClientId ?? "") + ":" + (config.TokenUrl ?? "");
            if (_tokenCache.TryGetValue(cacheKey, out CachedToken cached))
            {
                if (DateTime.UtcNow < cached.ExpiryUtc.AddMinutes(-5))
                {
                    TenXLogger.Step("TaxillaSync", runId, "-", "-", "TAXILLA_AUTH_CACHED",
                        $"Reusing cached token for client '{config.ClientId}', valid until {cached.ExpiryUtc:yyyy-MM-dd HH:mm:ss} UTC");
                    return cached.Token;
                }
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                ConfigureSecurityProtocols();

                string tokenUrl = config.TokenUrl;
                TenXLogger.Step("TaxillaSync", runId, "-", "-", "TAXILLA_AUTH_START", $"tokenUrl={tokenUrl}");

                var tokenRequest = (HttpWebRequest)WebRequest.Create(tokenUrl);
                ApplyHttpTimeouts(tokenRequest);
                tokenRequest.Method = "POST";
                tokenRequest.ContentType = "application/x-www-form-urlencoded";
                tokenRequest.Accept = "application/json";
                tokenRequest.ProtocolVersion = HttpVersion.Version11;

                string authString = config.ClientId + ":" + config.ClientSecret;
                string authBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(authString));
                tokenRequest.Headers.Add("Authorization", "Basic " + authBase64);

                string postData = "grant_type=client_credentials";
                byte[] dataBytes = Encoding.UTF8.GetBytes(postData);
                tokenRequest.ContentLength = dataBytes.Length;

                using (var requestStream = tokenRequest.GetRequestStream())
                {
                    requestStream.Write(dataBytes, 0, dataBytes.Length);
                }

                using (var tokenResponse = (HttpWebResponse)tokenRequest.GetResponse())
                using (var reader = new StreamReader(tokenResponse.GetResponseStream()))
                {
                    string tokenResult = reader.ReadToEnd();
                    JObject tokenJson = JObject.Parse(tokenResult);
                    string token = tokenJson["access_token"]?.ToString() ?? "";
                    int expiresIn = tokenJson["expires_in"] != null && int.TryParse(tokenJson["expires_in"].ToString(), out int exp) ? exp : 3600;
                    if (!string.IsNullOrEmpty(token))
                    {
                        _tokenCache[cacheKey] = new CachedToken
                        {
                            Token = token,
                            ExpiryUtc = DateTime.UtcNow.AddSeconds(expiresIn)
                        };
                    }
                    sw.Stop();
                    TenXLogger.Step("TaxillaSync", runId, "-", "-", "TAXILLA_AUTH_OK",
                        $"HTTP={(int)tokenResponse.StatusCode}, tokenPresent={!string.IsNullOrEmpty(token)}, expiresIn={expiresIn}s, elapsedMs={sw.ElapsedMilliseconds}");
                    return token;
                }
            }
            catch (WebException wex)
            {
                sw.Stop();
                _lastAuthException = wex;
                string respBody = "";
                string respHeaders = "";
                int statusCode = 0;
                if (wex.Response is HttpWebResponse httpResp)
                {
                    statusCode = (int)httpResp.StatusCode;
                    respHeaders = $"Status: {statusCode} {httpResp.StatusDescription}\n";
                    respHeaders += string.Join("\n", httpResp.Headers.Cast<string>().Select(k => $"{k}: {httpResp.Headers[k]}"));
                    try
                    {
                        using (var sr = new StreamReader(httpResp.GetResponseStream()))
                        {
                            respBody = sr.ReadToEnd();
                        }
                    }
                    catch { /* ignore read errors */ }
                }
                TenXLogger.Error("TaxillaSync", runId, "-", "AUTH", "TAXILLA_AUTH_FAIL",
                    $"HTTP={statusCode}, elapsedMs={sw.ElapsedMilliseconds}, body={respBody}", wex);
                WriteLogToFileAsync("AUTH", "ERROR", $"Taxilla Token Acquisition Failed: {wex.Message} | ResponseHeaders: {respHeaders} | Body: {respBody}", runId, "-", "TAXILLA_AUTH_FAIL", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return "";
            }
            catch (Exception ex)
            {
                sw.Stop();
                _lastAuthException = ex;
                TenXLogger.Error("TaxillaSync", runId, "-", "AUTH", "TAXILLA_AUTH_FAIL",
                    $"Taxilla Token Acquisition Failed (elapsedMs={sw.ElapsedMilliseconds})", ex);
                WriteLogToFileAsync("AUTH", "ERROR", "Taxilla Token Acquisition Failed: " + ex.Message, runId, "-", "TAXILLA_AUTH_FAIL", alreadyLoggedToTenX: true).GetAwaiter().GetResult();
                return "";
            }
        }
    }
}