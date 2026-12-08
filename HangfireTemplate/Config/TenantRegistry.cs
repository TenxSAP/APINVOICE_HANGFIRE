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
        public const int MaxTenants = 20;

        private static readonly object _syncLock = new object();
        private static DateTime _lastLoggedParseErrorWriteTime = DateTime.MinValue;
        private static DateTime _lastLoadedFileWriteTime = DateTime.MinValue;
        private static IReadOnlyList<TenantContext> _lastKnownGoodTenants = null;
        private static IReadOnlyList<TenantContext> _lastLoadedAllTenants = null;
        private static string _lastConfigErrorBanner = null;
        private static bool _tenantLimitExceeded = false;
        private static int _configuredEnabledTenantCount = 0;

        private static DateTime _lastTenantsLoadLogUtc = DateTime.MinValue;
        private static DateTime _lastLoggedConfigFileWriteTime = DateTime.MinValue;
        private static int _lastLoggedTenantCount = -1;

        public static bool TenantLimitExceeded
        {
            get { lock (_syncLock) { return _tenantLimitExceeded; } }
            internal set { lock (_syncLock) { _tenantLimitExceeded = value; } }
        }

        public static int ConfiguredEnabledTenantCount
        {
            get { lock (_syncLock) { return _configuredEnabledTenantCount; } }
            internal set { lock (_syncLock) { _configuredEnabledTenantCount = value; } }
        }

        public static IReadOnlyList<TenantContext> LastKnownGoodTenants
        {
            get { lock (_syncLock) { return _lastKnownGoodTenants; } }
        }

        public static IReadOnlyList<TenantContext> LastLoadedAllTenants
        {
            get { lock (_syncLock) { return _lastLoadedAllTenants; } }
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
                _lastLoadedAllTenants = null;
                _lastConfigErrorBanner = null;
                _tenantLimitExceeded = false;
                _configuredEnabledTenantCount = 0;
                _lastTenantsLoadLogUtc = DateTime.MinValue;
                _lastLoggedConfigFileWriteTime = DateTime.MinValue;
                _lastLoggedTenantCount = -1;
            }
        }

        private static bool ShouldLogTenantsLoad(DateTime fileWriteTime, int tenantCount)
        {
            DateTime now = DateTime.UtcNow;
            if (fileWriteTime != _lastLoggedConfigFileWriteTime || tenantCount != _lastLoggedTenantCount)
            {
                _lastLoggedConfigFileWriteTime = fileWriteTime;
                _lastLoggedTenantCount = tenantCount;
                _lastTenantsLoadLogUtc = now;
                return true;
            }
            if ((now - _lastTenantsLoadLogUtc).TotalSeconds >= 60)
            {
                _lastTenantsLoadLogUtc = now;
                return true;
            }
            return false;
        }

        public static int GetSyncIntervalMinutes(Func<string, string> readSetting = null)
        {
            readSetting = readSetting ?? (k => ConfigurationManager.AppSettings[k]);
            string raw = readSetting("SyncIntervalMinutes");
            if (string.IsNullOrWhiteSpace(raw)) return 10;
            if (int.TryParse(raw, out int val) && val > 0) return val;
            TenXLogger.Warn("Hangfire", "-", "-", "-", "CONFIG_DEFAULT_USED", "WARN CONFIG_DEFAULT_USED key=SyncIntervalMinutes");
            return 10;
        }

        public static int GetTenantParallelism(Func<string, string> readSetting = null)
        {
            readSetting = readSetting ?? (k => ConfigurationManager.AppSettings[k]);
            string raw = readSetting("TenantParallelism");
            if (string.IsNullOrWhiteSpace(raw)) return 1;
            if (int.TryParse(raw, out int val) && val > 0)
            {
                return Math.Min(val, 3);
            }
            TenXLogger.Warn("Hangfire", "-", "-", "-", "CONFIG_DEFAULT_USED", "WARN CONFIG_DEFAULT_USED key=TenantParallelism");
            return 1;
        }

        public static int GetTenantTimeoutSeconds(Func<string, string> readSetting = null)
        {
            readSetting = readSetting ?? (k => ConfigurationManager.AppSettings[k]);
            string raw = readSetting("TenantTimeoutSeconds");
            if (string.IsNullOrWhiteSpace(raw)) return 240;
            if (int.TryParse(raw, out int val) && val > 0) return val;
            TenXLogger.Warn("Hangfire", "-", "-", "-", "CONFIG_DEFAULT_USED", "WARN CONFIG_DEFAULT_USED key=TenantTimeoutSeconds");
            return 240;
        }

        public static int GetCycleBudgetSeconds(Func<string, string> readSetting = null)
        {
            readSetting = readSetting ?? (k => ConfigurationManager.AppSettings[k]);
            string raw = readSetting("CycleBudgetSeconds");
            if (string.IsNullOrWhiteSpace(raw)) return 540;
            if (int.TryParse(raw, out int val) && val > 0) return val;
            TenXLogger.Warn("Hangfire", "-", "-", "-", "CONFIG_DEFAULT_USED", "WARN CONFIG_DEFAULT_USED key=CycleBudgetSeconds");
            return 540;
        }

        public static bool IsPlaceholder(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return true;
            string trimmed = val.Trim();
            if (trimmed.IndexOf("CHANGE_ME", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (trimmed.IndexOf("[REDACTED]", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static bool IsExampleHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return true;
            string trimmed = host.Trim();
            return string.Equals(trimmed, "example.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "your-host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "your-server", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "sample-host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "example", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ValidateTenantConfig(TenantElement el, out string notReadyReason)
        {
            return ValidateTenantConfig(el, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase), out notReadyReason);
        }

        public static bool ValidateTenantConfig(
            TenantElement el,
            HashSet<string> seenIds,
            HashSet<string> seenDbSchemas,
            out string notReadyReason)
        {
            notReadyReason = null;
            if (el == null)
            {
                notReadyReason = "id_missing";
                return false;
            }

            // 1. id
            string id = el.Id?.Trim();
            if (string.IsNullOrWhiteSpace(id) || IsPlaceholder(id))
            {
                notReadyReason = "id_missing";
                return false;
            }
            if (!Regex.IsMatch(id, "^[A-Za-z0-9]+$"))
            {
                notReadyReason = "id_invalid";
                return false;
            }
            if (seenIds != null && seenIds.Contains(id))
            {
                notReadyReason = "duplicate_tenant";
                return false;
            }

            // 2. companyDb
            string companyDb = el.CompanyDb?.Trim();
            if (string.IsNullOrWhiteSpace(companyDb) || IsPlaceholder(companyDb))
            {
                notReadyReason = "companyDb_missing";
                return false;
            }
            if (companyDb.Any(c => char.IsWhiteSpace(c) || Path.GetInvalidFileNameChars().Contains(c)))
            {
                notReadyReason = "companyDb_invalid";
                return false;
            }

            // 3. hanaConnection
            string rawHanaConn = el.HanaConnection?.Trim();
            if (string.IsNullOrWhiteSpace(rawHanaConn) || IsPlaceholder(rawHanaConn))
            {
                notReadyReason = "hanaConnection_missing";
                return false;
            }

            string hanaConn = rawHanaConn;
            var dialect = HanaConnectionFactory.DetectDatabaseDialect(hanaConn, el.DbType);
            if (dialect == DatabaseDialect.Hana && !HanaConnectionFactory.IsOdbc(hanaConn))
            {
                hanaConn = NormalizeHanaConnectionString(hanaConn);
            }

            HanaConnectionFactory.ParseServerHost(hanaConn, out string host, out int port);
            string schema = HanaConnectionFactory.ParseSchema(hanaConn);

            if (string.IsNullOrWhiteSpace(host) || IsExampleHost(host))
            {
                notReadyReason = "hanaConnection_missing";
                return false;
            }
            if (string.IsNullOrWhiteSpace(schema) || IsPlaceholder(schema))
            {
                notReadyReason = "hanaConnection_missing";
                return false;
            }
            if (!string.Equals(schema.Trim(), companyDb, StringComparison.OrdinalIgnoreCase))
            {
                notReadyReason = "hanaConnection_invalid";
                return false;
            }

            // Check duplicate database and schema
            string dbKey = (host ?? "").Trim().ToLowerInvariant() + ":" + (schema ?? "").Trim().ToLowerInvariant();
            if (seenDbSchemas != null && seenDbSchemas.Contains(dbKey))
            {
                notReadyReason = "duplicate_tenant";
                return false;
            }

            // 4. serviceLayerUrl
            string slUrl = el.ServiceLayerUrl?.Trim();
            if (string.IsNullOrWhiteSpace(slUrl) || IsPlaceholder(slUrl))
            {
                notReadyReason = "serviceLayerUrl_missing";
                return false;
            }
            if (!Uri.TryCreate(slUrl, UriKind.Absolute, out Uri parsedUri) ||
                (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps))
            {
                notReadyReason = "serviceLayerUrl_invalid";
                return false;
            }
            if (IsExampleHost(parsedUri.Host))
            {
                notReadyReason = "serviceLayerUrl_missing";
                return false;
            }
            string normalizedSlUrl = slUrl.TrimEnd('/') + "/";
            if (!normalizedSlUrl.EndsWith("/b1s/v1/", StringComparison.OrdinalIgnoreCase))
            {
                notReadyReason = "serviceLayerUrl_invalid";
                return false;
            }

            // 5. sapUser
            string sapUser = el.SapUser?.Trim();
            if (string.IsNullOrWhiteSpace(sapUser) || IsPlaceholder(sapUser))
            {
                notReadyReason = "sapUser_missing";
                return false;
            }

            // 6. sapPassword
            string sapPassword = el.SapPassword?.Trim();
            if (string.IsNullOrWhiteSpace(sapPassword) || IsPlaceholder(sapPassword))
            {
                notReadyReason = "sapPassword_missing";
                return false;
            }

            // 7. docTypeCode
            string docType = el.DocTypeCode?.Trim();
            if (string.IsNullOrWhiteSpace(docType) || IsPlaceholder(docType))
            {
                notReadyReason = "docTypeCode_missing";
                return false;
            }
            string upperDocType = docType.ToUpperInvariant();
            if (upperDocType != "AP" && upperDocType != "AR")
            {
                notReadyReason = "docTypeCode_invalid";
                return false;
            }

            return true;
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

        public static IReadOnlyList<TenantContext> LoadAllTenants(
            Func<TenantsSection> sectionProvider = null,
            Func<string, string> appSettingReader = null,
            Func<string, string> connectionStringReader = null)
        {
            return LoadTenants(sectionProvider, appSettingReader, connectionStringReader, includeNotReady: true);
        }

        public static IReadOnlyList<TenantContext> LoadTenants(
            Func<TenantsSection> sectionProvider = null,
            Func<string, string> appSettingReader = null,
            Func<string, string> connectionStringReader = null,
            bool includeNotReady = false)
        {
            Func<string, string> readSetting = appSettingReader ?? (key => ConfigurationManager.AppSettings[key]);
            Func<string, string> readConn = connectionStringReader ?? (key => ConfigurationManager.ConnectionStrings[key]?.ConnectionString);

            // Validate global settings once
            GetSyncIntervalMinutes(readSetting);
            GetTenantParallelism(readSetting);
            GetTenantTimeoutSeconds(readSetting);
            GetCycleBudgetSeconds(readSetting);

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
            var allConfiguredTenants = new List<TenantContext>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenDbSchemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int defaultTimeout = GetIntSetting(readSetting, "TenantDefaultTimeoutMin", 4);
            int defaultLookback = GetIntSetting(readSetting, "TaxillaSyncLookbackDays", 30);
            int defaultBatchSize = GetIntSetting(readSetting, "TaxillaArSyncBatchSize", 50);

            for (int i = 0; i < section.Tenants.Count; i++)
            {
                TenantElement el = section.Tenants[i];
                string rawId = el.Id?.Trim();

                if (!el.Enabled)
                {
                    if (!string.IsNullOrWhiteSpace(rawId)) seenIds.Add(rawId);
                    var disabledTenant = new TenantContext(
                        id: rawId ?? string.Empty,
                        enabled: false,
                        companyDb: el.CompanyDb?.Trim() ?? string.Empty,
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
                        hanaConnectionSource: "disabled",
                        isReady: false,
                        notReadyReason: null,
                        provider: el.Provider,
                        routingType: el.RoutingType,
                        tronStrideCompanyId: el.TronStrideCompanyId,
                        tronStrideBaseUrl: el.TronStrideBaseUrl,
                        tronStrideApiKey: el.TronStrideApiKey,
                        dbType: el.DbType
                    );

                    validTenants.Add(disabledTenant);
                    allConfiguredTenants.Add(disabledTenant);
                    continue;
                }

                // Enabled tenant validation
                bool isValid = ValidateTenantConfig(el, seenIds, seenDbSchemas, out string notReadyReason);
                if (!isValid)
                {
                    string tenantIdForLog = !string.IsNullOrWhiteSpace(rawId) ? rawId : $"TENANT_{i + 1}";
                    string detail = string.Empty;
                    if (string.Equals(notReadyReason, "hanaConnection_invalid", StringComparison.OrdinalIgnoreCase))
                    {
                        string parsedSchema = HanaConnectionFactory.ParseSchema(el.HanaConnection);
                        string mismatch = $"schema_mismatch: schema in hanaConnection ('{parsedSchema}') does not match companyDb ('{el.CompanyDb?.Trim()}'). In tenants.config, companyDb attribute and CS= in hanaConnection must be identical.";
                        detail = HanaConnectionFactory.BuildConnectionDiagnostics(tenantIdForLog, el.CompanyDb, el.HanaConnection, null, mismatch);
                    }
                    else if (string.Equals(notReadyReason, "hanaConnection_missing", StringComparison.OrdinalIgnoreCase))
                    {
                        detail = HanaConnectionFactory.BuildConnectionDiagnostics(tenantIdForLog, el.CompanyDb, el.HanaConnection, null, "hana_connection_missing_or_placeholder");
                    }
                    else
                    {
                        detail = $"attribute_validation_failed: {notReadyReason}";
                    }

                    if (HanaConnectionFactory.ShouldLogTenantNotReady(tenantIdForLog))
                    {
                        TenXLogger.Error("TenantGuard", tenantIdForLog, "-", "-", "TENANT_NOT_READY",
                            $"TENANT_NOT_READY tenant={tenantIdForLog} reason={notReadyReason} detail={detail}");
                    }

                    var notReadyTenant = new TenantContext(
                        id: tenantIdForLog,
                        enabled: true,
                        companyDb: el.CompanyDb?.Trim() ?? string.Empty,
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
                        hanaConnectionSource: "tenants.config",
                        isReady: false,
                        notReadyReason: notReadyReason,
                        provider: el.Provider,
                        routingType: el.RoutingType,
                        tronStrideCompanyId: el.TronStrideCompanyId,
                        tronStrideBaseUrl: el.TronStrideBaseUrl,
                        tronStrideApiKey: el.TronStrideApiKey,
                        dbType: el.DbType
                    );

                    allConfiguredTenants.Add(notReadyTenant);
                    if (includeNotReady || notReadyTenant.HasPlaceholderCredentials)
                    {
                        validTenants.Add(notReadyTenant);
                    }
                    continue;
                }

                // Valid enabled tenant
                string tenantId = rawId;
                seenIds.Add(tenantId);

                string hanaConn = el.HanaConnection?.Trim();
                var vDialect = HanaConnectionFactory.DetectDatabaseDialect(hanaConn, el.DbType);
                if (vDialect == DatabaseDialect.Hana && !HanaConnectionFactory.IsOdbc(hanaConn))
                {
                    hanaConn = NormalizeHanaConnectionString(hanaConn);
                }

                HanaConnectionFactory.ParseServerHost(hanaConn, out string vHost, out int vPort);
                string vSchema = HanaConnectionFactory.ParseSchema(hanaConn);
                string dbKey = (vHost ?? "").Trim().ToLowerInvariant() + ":" + (vSchema ?? "").Trim().ToLowerInvariant();
                seenDbSchemas.Add(dbKey);

                string normSlUrl = el.ServiceLayerUrl.Trim().TrimEnd('/') + "/";
                string upperDoc = el.DocTypeCode.Trim().ToUpperInvariant();

                if (upperDoc == "AR")
                {
                    TenXLogger.Warn("TenantRegistry", tenantId, "-", "-", "TENANT_CONFIG_WARN",
                        $"Tenant '{tenantId}' has docTypeCode='AR'. Inbound Taxilla rows will be saved with U_TYPE='AR' and may mix with OINV/ORIN outbound rows.");
                }

                var readyTenant = new TenantContext(
                    id: tenantId,
                    enabled: true,
                    companyDb: el.CompanyDb.Trim(),
                    hanaConnection: hanaConn,
                    serviceLayerUrl: normSlUrl,
                    sapUser: el.SapUser.Trim(),
                    sapPassword: el.SapPassword.Trim(),
                    docTypeCode: upperDoc,
                    arSyncEnabled: el.ArSyncEnabled,
                    lookbackDays: el.LookbackDays ?? defaultLookback,
                    batchSize: el.BatchSize ?? defaultBatchSize,
                    timeoutMinutes: el.TimeoutMinutes ?? defaultTimeout,
                    udoEndpoint: !string.IsNullOrWhiteSpace(el.UdoEndpoint) ? el.UdoEndpoint.Trim() : "TNX_INV_UDO",
                    childCollection: !string.IsNullOrWhiteSpace(el.ChildCollection) ? el.ChildCollection.Trim() : "TNX_INV_DTLCollection",
                    setProcStatus: el.SetProcStatus,
                    isLegacy: false,
                    hanaConnectionSource: "tenants.config",
                    isReady: true,
                    notReadyReason: null,
                    provider: el.Provider,
                    routingType: el.RoutingType,
                    tronStrideCompanyId: el.TronStrideCompanyId,
                    tronStrideBaseUrl: el.TronStrideBaseUrl,
                    tronStrideApiKey: el.TronStrideApiKey,
                    dbType: el.DbType
                );

                validTenants.Add(readyTenant);
                allConfiguredTenants.Add(readyTenant);
            }

            // 20-tenant limit enforcement: load first 20 enabled tenants
            var enabledTenants = validTenants.Where(t => t.Enabled).ToList();
            int totalConfiguredEnabled = allConfiguredTenants.Count(t => t.Enabled);

            lock (_syncLock)
            {
                _configuredEnabledTenantCount = totalConfiguredEnabled;
                if (totalConfiguredEnabled > MaxTenants)
                {
                    _tenantLimitExceeded = true;
                    TenXLogger.Warn("TenantRegistry", "-", "-", "-", "TENANT_LIMIT_EXCEEDED",
                        $"WARN TENANT_LIMIT_EXCEEDED count={totalConfiguredEnabled} max={MaxTenants}");

                    var first20Enabled = enabledTenants.Take(MaxTenants).ToList();
                    var disabledTenants = validTenants.Where(t => !t.Enabled).ToList();
                    validTenants = first20Enabled.Concat(disabledTenants).ToList();
                }
                else
                {
                    _tenantLimitExceeded = false;
                }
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
                _lastLoadedAllTenants = allConfiguredTenants;
                _lastLoadedFileWriteTime = currentWriteTime;
                _lastConfigErrorBanner = null;
            }

            if (ShouldLogTenantsLoad(currentWriteTime, validTenants.Count))
            {
                TenXLogger.Info("TenantRegistry", "-", "-", "-", "TENANTS_LOAD",
                    $"Successfully loaded {validTenants.Count} valid tenant(s) from <tenants> section.");
            }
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
                hanaConnectionSource: "web.config:HanaConnection",
                tronStrideCompanyId: readSetting("TronStrideCompanyId"),
                tronStrideBaseUrl: readSetting("TronStrideBaseUrl"),
                tronStrideApiKey: readSetting("TronStrideApiKey"),
                dbType: readSetting("TaxillaDbType")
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
