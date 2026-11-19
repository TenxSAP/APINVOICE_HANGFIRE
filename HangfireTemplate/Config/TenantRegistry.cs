using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Hosting;
using HangfireTemplate.Services;

namespace HangfireTemplate.Config
{
    public static class TenantRegistry
    {
        private static readonly object _syncLock = new object();
        private static DateTime _lastLoggedParseErrorWriteTime = DateTime.MinValue;
        private static DateTime _lastLoadedFileWriteTime = DateTime.MinValue;
        private static IReadOnlyList<TenantContext> _lastKnownGoodTenants = null;
        private static string _lastConfigErrorBanner = null;

        public static IReadOnlyList<TenantContext> LastKnownGoodTenants
        {
            get { lock (_syncLock) { return _lastKnownGoodTenants; } }
        }

        public static string LastConfigErrorBanner
        {
            get { lock (_syncLock) { return _lastConfigErrorBanner; } }
        }

        public static void ResetForTesting()
        {
            lock (_syncLock)
            {
                _lastLoadedFileWriteTime = DateTime.MinValue;
                _lastLoggedParseErrorWriteTime = DateTime.MinValue;
                _lastKnownGoodTenants = null;
                _lastConfigErrorBanner = null;
            }
        }

        public static bool IsTenantLoopEnabled
        {
            get
            {
                string loopEnabledRaw = ConfigurationManager.AppSettings["TenantLoopEnabled"];
                return string.IsNullOrWhiteSpace(loopEnabledRaw)
                    || !bool.TryParse(loopEnabledRaw, out bool parsed)
                    || parsed;
            }
        }

        public static IReadOnlyList<TenantContext> LoadTenants(
            Func<TenantsSection> sectionProvider = null,
            Func<string, string> appSettingReader = null,
            Func<string, string> connectionStringReader = null)
        {
            Func<string, string> readSetting = appSettingReader ?? (key => ConfigurationManager.AppSettings[key]);
            Func<string, string> readConn = connectionStringReader ?? (key => ConfigurationManager.ConnectionStrings[key]?.ConnectionString);

            string loopEnabledRaw = readSetting("TenantLoopEnabled");
            bool loopEnabled = string.IsNullOrWhiteSpace(loopEnabledRaw)
                || !bool.TryParse(loopEnabledRaw, out bool parsed)
                || parsed;

            if (!loopEnabled)
            {
                TenXLogger.Info("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                    "TenantLoopEnabled is false; using legacy single-tenant configuration.");
                return new List<TenantContext> { BuildLegacyTenant(readSetting, readConn) };
            }

            string configFilePath = FindTenantsConfigPath(null);
            DateTime currentWriteTime = DateTime.MinValue;
            try
            {
                if (!string.IsNullOrEmpty(configFilePath) && File.Exists(configFilePath))
                {
                    currentWriteTime = File.GetLastWriteTimeUtc(configFilePath);
                }
            }
            catch { }

            lock (_syncLock)
            {
                if (currentWriteTime != DateTime.MinValue && currentWriteTime != _lastLoadedFileWriteTime && sectionProvider == null)
                {
                    try
                    {
                        ConfigurationManager.RefreshSection("tenants");
                    }
                    catch { }
                }
            }

            TenantsSection section = null;
            try
            {
                section = sectionProvider != null
                    ? sectionProvider()
                    : ConfigurationManager.GetSection("tenants") as TenantsSection;
            }
            catch (Exception ex)
            {
                string errPath = FindTenantsConfigPath(ex);
                LogConfigParseException(errPath, ex);
                lock (_syncLock)
                {
                    _lastConfigErrorBanner = ExtractErrorMessage(errPath, ex);
                    if (_lastKnownGoodTenants != null && _lastKnownGoodTenants.Count > 0)
                    {
                        TenXLogger.Warn("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                            $"tenants.config has syntax/parse errors; keeping and using {_lastKnownGoodTenants.Count} last known good tenant(s).");
                        return _lastKnownGoodTenants;
                    }
                }
                return new List<TenantContext>();
            }

            if (section == null || section.Tenants == null || section.Tenants.Count == 0)
            {
                lock (_syncLock)
                {
                    if (_lastKnownGoodTenants != null && _lastKnownGoodTenants.Count > 0)
                    {
                        TenXLogger.Warn("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                            $"No <tenants> section configured or section is empty; keeping {_lastKnownGoodTenants.Count} last known good tenant(s).");
                        return _lastKnownGoodTenants;
                    }
                }
                TenXLogger.Warn("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                    "No <tenants> section configured or section is empty; skipping cycle.");
                return new List<TenantContext>();
            }

            var validTenants = new List<TenantContext>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenCompanyDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int defaultTimeout = GetIntSetting(readSetting, "TenantDefaultTimeoutMin", 4);
            int defaultLookback = GetIntSetting(readSetting, "TaxillaSyncLookbackDays", 30);
            int defaultBatchSize = GetIntSetting(readSetting, "TaxillaArSyncBatchSize", 50);

            for (int i = 0; i < section.Tenants.Count; i++)
            {
                TenantElement el = section.Tenants[i];
                string tenantId = el.Id?.Trim();
                if (string.IsNullOrWhiteSpace(tenantId))
                {
                    TenXLogger.Error("TenantRegistry", "-", "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant at index {i}: Missing required id attribute.");
                    continue;
                }

                if (!Regex.IsMatch(tenantId, "^[A-Za-z0-9]+$"))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': ID must contain letters and digits only.");
                    continue;
                }

                if (seenIds.Contains(tenantId))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Duplicate tenant ID.");
                    continue;
                }

                string companyDb = el.CompanyDb?.Trim();

                if (!el.Enabled)
                {
                    seenIds.Add(tenantId);
                    if (!string.IsNullOrWhiteSpace(companyDb))
                    {
                        seenCompanyDbs.Add(companyDb);
                    }

                    var disabledTenant = new TenantContext(
                        id: tenantId,
                        enabled: false,
                        companyDb: companyDb ?? string.Empty,
                        hanaConnection: el.HanaConnection ?? string.Empty,
                        serviceLayerUrl: el.ServiceLayerUrl ?? string.Empty,
                        sapUser: el.SapUser ?? string.Empty,
                        sapPassword: el.SapPassword ?? string.Empty,
                        docTypeCode: !string.IsNullOrWhiteSpace(el.DocTypeCode) ? el.DocTypeCode.Trim().ToUpperInvariant() : "AP",
                        arSyncEnabled: el.ArSyncEnabled,
                        lookbackDays: el.LookbackDays ?? defaultLookback,
                        batchSize: el.BatchSize ?? defaultBatchSize,
                        timeoutMinutes: el.TimeoutMinutes ?? defaultTimeout,
                        udoEndpoint: !string.IsNullOrWhiteSpace(el.UdoEndpoint) ? el.UdoEndpoint.Trim() : "TNX_INV_UDO",
                        childCollection: !string.IsNullOrWhiteSpace(el.ChildCollection) ? el.ChildCollection.Trim() : "TNX_INV_DTLCollection",
                        setProcStatus: el.SetProcStatus,
                        isLegacy: false,
                        hanaConnectionSource: "disabled"
                    );

                    validTenants.Add(disabledTenant);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(companyDb))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required companyDb attribute.");
                    continue;
                }

                if (seenCompanyDbs.Contains(companyDb))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Duplicate companyDb '{companyDb}'.");
                    continue;
                }

                string rawHanaConn = el.HanaConnection?.Trim();
                if (string.IsNullOrWhiteSpace(rawHanaConn))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required 'hanaConnection' attribute.");
                    continue;
                }

                string hanaConn = rawHanaConn;
                if (!HanaConnectionFactory.IsOdbc(hanaConn))
                {
                    hanaConn = NormalizeHanaConnectionString(hanaConn);
                }

                string connSource = "tenants.config";

                // Support both ODBC (DRIVER= or SERVERNODE=) and native (Sap.Data.Hana) connection strings
                string schema = HanaConnectionFactory.ParseSchema(hanaConn);
                HanaConnectionFactory.ParseServerHost(hanaConn, out string host, out int port);

                if (string.IsNullOrWhiteSpace(host))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': hanaConnection must specify Server or SERVERNODE (format: Server=host:30015;... or SERVERNODE=host:30015;...).");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(schema))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': hanaConnection must specify CurrentSchema or CS (format: ...CurrentSchema=... or ...CS={{...}}...).");
                    continue;
                }
                if (!string.Equals(schema.Trim(), companyDb, StringComparison.OrdinalIgnoreCase))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': hanaConnection schema '{schema}' does not match companyDb '{companyDb}'.");
                    continue;
                }

                string slUrl = el.ServiceLayerUrl?.Trim();
                if (string.IsNullOrWhiteSpace(slUrl))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required serviceLayerUrl attribute.");
                    continue;
                }

                if (!Uri.TryCreate(slUrl, UriKind.Absolute, out Uri parsedUri) ||
                    (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Invalid absolute serviceLayerUrl '{slUrl}'.");
                    continue;
                }

                string normalizedSlUrl = slUrl.TrimEnd('/') + "/";
                if (!normalizedSlUrl.EndsWith("/b1s/v1/", StringComparison.OrdinalIgnoreCase))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': serviceLayerUrl must end with '/b1s/v1/' (received '{slUrl}').");
                    continue;
                }

                string sapUser = el.SapUser?.Trim();
                if (string.IsNullOrWhiteSpace(sapUser))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required sapUser attribute.");
                    continue;
                }

                string sapPassword = el.SapPassword?.Trim();
                if (string.IsNullOrWhiteSpace(sapPassword))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required sapPassword attribute.");
                    continue;
                }

                string docType = el.DocTypeCode?.Trim();
                if (string.IsNullOrWhiteSpace(docType))
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Missing required docTypeCode attribute (must be 'AP' or 'AR').");
                    continue;
                }

                string upperDocType = docType.ToUpperInvariant();
                if (upperDocType != "AP" && upperDocType != "AR")
                {
                    TenXLogger.Error("TenantRegistry", tenantId, "-", "-", "TENANT_VALIDATE",
                        $"Skipping tenant '{tenantId}': Invalid docTypeCode '{docType}'. Must be exactly 'AP' or 'AR' (composite values like 'AP,AR' are invalid; use docTypeCode=\"AP\" with arSyncEnabled=\"true\" to run both AP inbound and AR outbound).");
                    continue;
                }

                if (upperDocType == "AR")
                {
                    TenXLogger.Warn("TenantRegistry", tenantId, "-", "-", "TENANT_CONFIG_WARN",
                        $"Tenant '{tenantId}' has docTypeCode='AR'. Inbound Taxilla rows will be saved with U_TYPE='AR' and may mix with OINV/ORIN outbound rows.");
                }

                seenIds.Add(tenantId);
                seenCompanyDbs.Add(companyDb);

                var tenant = new TenantContext(
                    id: tenantId,
                    enabled: el.Enabled,
                    companyDb: companyDb,
                    hanaConnection: hanaConn,
                    serviceLayerUrl: normalizedSlUrl,
                    sapUser: sapUser,
                    sapPassword: sapPassword,
                    docTypeCode: upperDocType,
                    arSyncEnabled: el.ArSyncEnabled,
                    lookbackDays: el.LookbackDays ?? defaultLookback,
                    batchSize: el.BatchSize ?? defaultBatchSize,
                    timeoutMinutes: el.TimeoutMinutes ?? defaultTimeout,
                    udoEndpoint: !string.IsNullOrWhiteSpace(el.UdoEndpoint) ? el.UdoEndpoint.Trim() : "TNX_INV_UDO",
                    childCollection: !string.IsNullOrWhiteSpace(el.ChildCollection) ? el.ChildCollection.Trim() : "TNX_INV_DTLCollection",
                    setProcStatus: el.SetProcStatus,
                    isLegacy: false,
                    hanaConnectionSource: connSource
                );

                validTenants.Add(tenant);
            }

            if (validTenants.Count == 0)
            {
                lock (_syncLock)
                {
                    if (_lastKnownGoodTenants != null && _lastKnownGoodTenants.Count > 0)
                    {
                        TenXLogger.Warn("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                            $"No valid tenants parsed; keeping {_lastKnownGoodTenants.Count} last known good tenant(s).");
                        return _lastKnownGoodTenants;
                    }
                }
                TenXLogger.Error("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                    "No valid tenants found in <tenants> section; skipping cycle.");
                return validTenants;
            }

            lock (_syncLock)
            {
                if (_lastKnownGoodTenants != null)
                {
                    var oldIds = new HashSet<string>(_lastKnownGoodTenants.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                    var newIds = new HashSet<string>(validTenants.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
                    var added = newIds.Except(oldIds).ToList();
                    var removed = oldIds.Except(newIds).ToList();

                    if (added.Count > 0 || removed.Count > 0)
                    {
                        TenXLogger.Info("TenantRegistry", "-", "-", "-", "TENANTS_RELOADED",
                            $"Reloaded tenants.config. Active tenants: {validTenants.Count}. Added: [{string.Join(", ", added)}], Removed: [{string.Join(", ", removed)}].");
                    }
                }

                _lastKnownGoodTenants = validTenants;
                _lastLoadedFileWriteTime = currentWriteTime;
                _lastConfigErrorBanner = null;
            }

            TenXLogger.Info("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                $"Successfully loaded {validTenants.Count} valid tenant(s) from <tenants> section.");
            return validTenants;
        }

        private static string ExtractErrorMessage(string configFilePath, Exception ex)
        {
            int line = 0;
            int col = 0;
            string cleanMsg = ex.Message;

            if (ex is ConfigurationErrorsException ce)
            {
                line = ce.Line;
                if (ce.InnerException is System.Xml.XmlException xe)
                {
                    col = xe.LinePosition;
                    cleanMsg = xe.Message;
                }
            }
            else if (ex is System.Xml.XmlException xmlEx)
            {
                line = xmlEx.LineNumber;
                col = xmlEx.LinePosition;
                cleanMsg = xmlEx.Message;
            }

            string loc = line > 0 ? $" (Line {line}, Col {col})" : "";
            return $"Configuration Error in tenants.config{loc}: {cleanMsg}";
        }

        private static string FindTenantsConfigPath(Exception ex)
        {
            if (ex is ConfigurationErrorsException ce && !string.IsNullOrWhiteSpace(ce.Filename))
            {
                return ce.Filename;
            }

            try
            {
                string webPath = HostingEnvironment.MapPath("~/tenants.config");
                if (!string.IsNullOrWhiteSpace(webPath) && File.Exists(webPath)) return webPath;
            }
            catch { }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string directPath = Path.Combine(baseDir, "tenants.config");
            if (File.Exists(directPath)) return directPath;

            string siblingPath = Path.Combine(baseDir, "..", "..", "..", "HangfireTemplate", "tenants.config");
            if (File.Exists(siblingPath)) return Path.GetFullPath(siblingPath);

            return "tenants.config";
        }

        private static void LogConfigParseException(string configFilePath, Exception ex)
        {
            DateTime lastWrite = DateTime.MinValue;
            try
            {
                if (!string.IsNullOrEmpty(configFilePath) && File.Exists(configFilePath))
                {
                    lastWrite = File.GetLastWriteTimeUtc(configFilePath);
                }
            }
            catch { }

            if (lastWrite != DateTime.MinValue && lastWrite == _lastLoggedParseErrorWriteTime)
            {
                return;
            }
            _lastLoggedParseErrorWriteTime = lastWrite;

            int line = 0;
            int col = 0;
            string cleanMsg = ex.Message;

            if (ex is ConfigurationErrorsException ce)
            {
                line = ce.Line;
                if (ce.InnerException is System.Xml.XmlException xe)
                {
                    col = xe.LinePosition;
                    cleanMsg = xe.Message;
                }
            }
            else if (ex is System.Xml.XmlException xmlEx)
            {
                line = xmlEx.LineNumber;
                col = xmlEx.LinePosition;
                cleanMsg = xmlEx.Message;
            }

            string loc = line > 0 ? $" at line {line}, position {col}" : "";
            TenXLogger.Error("TenantRegistry", "-", "-", "-", "CONFIG_PARSE_ERROR",
                $"tenants.config failed to load or parse: '{configFilePath}'{loc}: {cleanMsg}");
        }

        public static TenantContext BuildLegacyTenant(
            Func<string, string> appSettingReader = null,
            Func<string, string> connectionStringReader = null)
        {
            Func<string, string> readSetting = appSettingReader ?? (key => ConfigurationManager.AppSettings[key]);
            Func<string, string> readConn = connectionStringReader ?? (key => ConfigurationManager.ConnectionStrings[key]?.ConnectionString);

            string connStr = readConn("HanaConnection") ?? string.Empty;
            string companyDb = readSetting("TaxillaSapCompanyDb") ?? "UNKNOWN";
            string slUrl = readSetting("TaxillaServiceLayerUrl") ?? "https://saphana:50000/b1s/v1/";
            string sapUser = readSetting("TaxillaSapUser") ?? "manager";
            string sapPassword = readSetting("TaxillaSapPassword") ?? "";
            string docType = readSetting("TaxillaDocTypeCode") ?? "AP";
            bool arEnabled = bool.TryParse(readSetting("TaxillaArSyncEnabled"), out bool ar) && ar;
            int lookback = int.TryParse(readSetting("TaxillaSyncLookbackDays"), out int lb) ? lb : 30;
            int batchSize = int.TryParse(readSetting("TaxillaArSyncBatchSize"), out int bs) ? bs : 50;
            int timeout = int.TryParse(readSetting("TenantDefaultTimeoutMin"), out int tm) ? tm : 4;
            string udo = readSetting("TaxillaUdoEndpoint") ?? "TNX_INV_UDO";
            string childColl = readSetting("TaxillaUdoChildCollection") ?? "TNX_INV_DTLCollection";
            bool setProc = bool.TryParse(readSetting("TaxillaSetProcStatus"), out bool sp) && sp;

            return new TenantContext(
                id: "LEGACY",
                enabled: true,
                companyDb: companyDb,
                hanaConnection: connStr,
                serviceLayerUrl: slUrl,
                sapUser: sapUser,
                sapPassword: sapPassword,
                docTypeCode: docType,
                arSyncEnabled: arEnabled,
                lookbackDays: lookback,
                batchSize: batchSize,
                timeoutMinutes: timeout,
                udoEndpoint: udo,
                childCollection: childColl,
                setProcStatus: setProc,
                isLegacy: true,
                hanaConnectionSource: "web.config:HanaConnection"
            );
        }

        public static string NormalizeHanaConnectionString(string connStr)
        {
            if (string.IsNullOrWhiteSpace(connStr)) return string.Empty;
            string trimmed = connStr.Trim();
            // Replace CurrentSchema= with Current Schema= for Sap.Data.Hana.HanaConnectionStringBuilder compatibility
            trimmed = Regex.Replace(trimmed, @"\bCurrentSchema\s*=", "Current Schema=", RegexOptions.IgnoreCase);
            return trimmed;
        }

        private static int GetIntSetting(Func<string, string> reader, string key, int fallback)
        {
            string raw = reader(key);
            return int.TryParse(raw, out int parsed) && parsed > 0 ? parsed : fallback;
        }
    }
}
