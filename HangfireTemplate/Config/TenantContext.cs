using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Hosting;

namespace HangfireTemplate.Config
{
    public sealed class TenantContext
    {
        public string Id { get; }
        public bool Enabled { get; }
        public string CompanyDb { get; }
        public string HanaConnection { get; }
        public string ServiceLayerUrl { get; }
        public string SapUser { get; }
        public string SapPassword { get; }
        public string DocTypeCode { get; }
        public bool ArSyncEnabled { get; }
        public int LookbackDays { get; }
        public int BatchSize { get; }
        public int TimeoutMinutes { get; }
        public string UdoEndpoint { get; }
        public string ChildCollection { get; }
        public bool SetProcStatus { get; }
        public bool IsLegacy { get; }
        public string HanaConnectionSource { get; }
        public string Provider { get; }
        public string RoutingType { get; }
        public string TronStrideCompanyId { get; }
        public string TronStrideBaseUrl { get; }
        public string TronStrideApiKey { get; }
        public string DbType { get; }
        public bool IsReady { get; set; }
        public string NotReadyReason { get; set; }
        public bool HasPlaceholderCredentials =>
            (!string.IsNullOrEmpty(HanaConnection) && (HanaConnection.IndexOf("CHANGE_ME", StringComparison.OrdinalIgnoreCase) >= 0 || HanaConnection.IndexOf("[REDACTED]", StringComparison.OrdinalIgnoreCase) >= 0)) ||
            (!string.IsNullOrEmpty(SapPassword) && (SapPassword.IndexOf("CHANGE_ME", StringComparison.OrdinalIgnoreCase) >= 0 || SapPassword.IndexOf("[REDACTED]", StringComparison.OrdinalIgnoreCase) >= 0));

        private static readonly System.Threading.AsyncLocal<TenantContext> _current = new System.Threading.AsyncLocal<TenantContext>();

        public static TenantContext Current
        {
            get => _current.Value;
            set => _current.Value = value;
        }

        public TenantContext Tenant => this;

        public TenantContext(
            string id,
            bool enabled,
            string companyDb,
            string hanaConnection,
            string serviceLayerUrl,
            string sapUser,
            string sapPassword,
            string docTypeCode,
            bool arSyncEnabled,
            int lookbackDays,
            int batchSize,
            int timeoutMinutes,
            string udoEndpoint = "TNX_INV_UDO",
            string childCollection = "TNX_INV_DTLCollection",
            bool setProcStatus = false,
            bool isLegacy = false,
            string hanaConnectionSource = "tenants.config",
            bool isReady = true,
            string notReadyReason = null,
            string provider = null,
            string routingType = null,
            string tronStrideCompanyId = null,
            string tronStrideBaseUrl = null,
            string tronStrideApiKey = null,
            string dbType = null)
        {
            Id = id ?? string.Empty;
            Enabled = enabled;
            CompanyDb = companyDb ?? string.Empty;
            HanaConnection = hanaConnection ?? string.Empty;
            ServiceLayerUrl = serviceLayerUrl ?? string.Empty;
            SapUser = sapUser ?? string.Empty;
            SapPassword = sapPassword ?? string.Empty;
            DocTypeCode = docTypeCode ?? "AP";
            ArSyncEnabled = arSyncEnabled;
            LookbackDays = lookbackDays > 0 ? lookbackDays : 30;
            BatchSize = batchSize > 0 ? batchSize : 50;
            TimeoutMinutes = timeoutMinutes > 0 ? timeoutMinutes : 4;
            UdoEndpoint = !string.IsNullOrWhiteSpace(udoEndpoint) ? udoEndpoint.Trim().TrimStart('/') : "TNX_INV_UDO";
            ChildCollection = !string.IsNullOrWhiteSpace(childCollection) ? childCollection.Trim() : "TNX_INV_DTLCollection";
            SetProcStatus = setProcStatus;
            IsLegacy = isLegacy;
            HanaConnectionSource = string.IsNullOrWhiteSpace(hanaConnectionSource) ? "tenants.config" : hanaConnectionSource.Trim();
            Provider = string.IsNullOrWhiteSpace(provider) ? null : provider.Trim();
            RoutingType = string.IsNullOrWhiteSpace(routingType) ? null : routingType.Trim();
            TronStrideCompanyId = string.IsNullOrWhiteSpace(tronStrideCompanyId) ? null : tronStrideCompanyId.Trim();
            TronStrideBaseUrl = string.IsNullOrWhiteSpace(tronStrideBaseUrl) ? null : tronStrideBaseUrl.Trim().TrimEnd('/');
            TronStrideApiKey = string.IsNullOrWhiteSpace(tronStrideApiKey) ? null : tronStrideApiKey.Trim();
            DbType = string.IsNullOrWhiteSpace(dbType) ? null : dbType.Trim();
            IsReady = isReady;
            NotReadyReason = notReadyReason;
        }

        public string SafeDb => SanitizeDatabaseName(CompanyDb);

        public static string SanitizeDatabaseName(string databaseName)
        {
            if (string.IsNullOrWhiteSpace(databaseName)) return "UNKNOWN";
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

        public string ResolveDashboardLogFilePath()
        {
            string baseDir = HostingEnvironment.MapPath("~/App_Data")
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");

            if (IsLegacy)
            {
                return Path.Combine(baseDir, "APInvoiceSyncLogs.txt");
            }

            string tenantDir = Path.Combine(baseDir, Id);
            if (!Directory.Exists(tenantDir))
            {
                Directory.CreateDirectory(tenantDir);
            }
            return Path.Combine(tenantDir, "APInvoiceSyncLogs.txt");
        }

        public string ResolveRetryStateFilePath()
        {
            string baseDir = HostingEnvironment.MapPath("~/App_Data")
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");

            if (IsLegacy)
            {
                return Path.Combine(baseDir, "TaxillaRetryState.json");
            }

            string tenantDir = Path.Combine(baseDir, Id);
            if (!Directory.Exists(tenantDir))
            {
                Directory.CreateDirectory(tenantDir);
            }
            return Path.Combine(tenantDir, "TaxillaRetryState.json");
        }

        public string ResolveTenantLogDirectory(string logRoot)
        {
            if (string.IsNullOrWhiteSpace(logRoot)) logRoot = @"C:\10XLogs\Hangfire";
            if (IsLegacy)
            {
                return logRoot;
            }
            string dir = Path.Combine(logRoot, Id);
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            return dir;
        }

        public string ResolveTenantLogFileName(string dbTag, string area, DateTime date)
        {
            string prefix = string.IsNullOrWhiteSpace(dbTag) ? "UNKNOWN" : dbTag;
            return $"{prefix}_{area}_{SafeDb}_{date:yyyyMMdd}.log";
        }

        public override string ToString()
        {
            return $"[Tenant: {Id}, DB: {CompanyDb}, Enabled: {Enabled}, AR: {ArSyncEnabled}, Timeout: {TimeoutMinutes}m]";
        }
    }
}
