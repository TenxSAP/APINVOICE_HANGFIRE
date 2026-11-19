using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Text;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Reporting;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class ConfigCheckCommand
    {
        public class ConfigCheckResult
        {
            public bool IsValid { get; set; }
            public List<TenantRosterItem> Tenants { get; set; } = new List<TenantRosterItem>();
            public List<string> RiskWarnings { get; set; } = new List<string>();
            public List<string> Errors { get; set; } = new List<string>();
            public Dictionary<string, string> GlobalSettings { get; set; } = new Dictionary<string, string>();
        }

        public class TenantRosterItem
        {
            public string Id { get; set; }
            public string CompanyDb { get; set; }
            public bool Enabled { get; set; }
            public string DocTypeCode { get; set; }
            public bool ArSyncEnabled { get; set; }
            public string Status { get; set; }
            public string RetryPath { get; set; }
            public string LogDir { get; set; }
            public int TimeoutMin { get; set; }
            public int LookbackDays { get; set; }
            public int BatchSize { get; set; }
        }

        public ConfigCheckResult Execute(DiagnosticsReportWriter writer)
        {
            var result = new ConfigCheckResult { IsValid = true };
            var sb = new StringBuilder();

            sb.AppendLine("# Configuration Audit & Tenant Roster Report");
            sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local)");
            sb.AppendLine();

            // 1. Audit Global Web.config Settings
            sb.AppendLine("## 1. Global Application Settings & Risk Flags");
            sb.AppendLine();
            sb.AppendLine("| Setting | Value | Risk Evaluation |");
            sb.AppendLine("|---|---|---|");

            void AuditSetting(string key, string expectedSafe, string riskExplanation)
            {
                string val = ConfigurationManager.AppSettings[key];
                result.GlobalSettings[key] = val ?? "(null)";
                string risk = "OK";
                if (key == "TaxillaAllowAnyServerCertificate" && string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                {
                    risk = "FLAGGED: Certificate validation bypassed globally";
                    result.RiskWarnings.Add(riskExplanation);
                }
                else if (key == "TenantStopOnFirstError" && string.Equals(val, "true", StringComparison.OrdinalIgnoreCase))
                {
                    risk = "FLAGGED: One tenant failure will abort entire sync loop";
                    result.RiskWarnings.Add(riskExplanation);
                }
                else if (key == "TaxillaSyncLookbackDays" && int.TryParse(val, out int lb) && lb > 60)
                {
                    risk = $"FLAGGED: High lookback ({lb} days) increases Taxilla fetch overhead";
                    result.RiskWarnings.Add(riskExplanation);
                }
                else if (key == "TaxillaArSyncBatchSize" && int.TryParse(val, out int bs) && bs > 100)
                {
                    risk = $"FLAGGED: Large batch size ({bs}) may increase memory and timeout risks";
                    result.RiskWarnings.Add(riskExplanation);
                }
                sb.AppendLine($"| `{key}` | `{val ?? "-"}` | {risk} |");
            }

            AuditSetting("TaxillaAllowAnyServerCertificate", "false", "TaxillaAllowAnyServerCertificate=true bypasses SSL/TLS server certificate validation.");
            AuditSetting("TenantStopOnFirstError", "false", "TenantStopOnFirstError=true causes remaining tenants to be skipped if one tenant fails.");
            AuditSetting("TaxillaSyncLookbackDays", "30", "TaxillaSyncLookbackDays > 60 may cause large data volume on each poll.");
            AuditSetting("TaxillaArSyncBatchSize", "50", "TaxillaArSyncBatchSize > 100 can cause long-running Service Layer transactions.");
            AuditSetting("TenantDefaultTimeoutMin", "4", "TenantDefaultTimeoutMin sets default tenant timeout.");
            AuditSetting("TaxillaHttpTimeoutSeconds", "100", "TaxillaHttpTimeoutSeconds controls HTTP request timeout.");

            sb.AppendLine();

            // 2. Load and Validate Tenants
            sb.AppendLine("## 2. Tenant Roster & Validation");
            sb.AppendLine();

            IReadOnlyList<TenantContext> tenants;
            try
            {
                tenants = TenantRegistry.LoadTenants();
            }
            catch (Exception ex)
            {
                result.IsValid = false;
                result.Errors.Add($"Failed loading tenants via TenantRegistry: {ex.Message}");
                sb.AppendLine($"> [!CAUTION] TenantRegistry load error: {ex.Message}");
                tenants = new List<TenantContext>();
            }

            sb.AppendLine("| Tenant ID | Company DB | Enabled | AP Sync | AR Sync | Status | Timeout | Retry Path Collision |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");

            var seenSchemas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenRetryPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var seenLogDirs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string logRoot = ConfigurationManager.AppSettings["TenXLogRoot"] ?? @"C:\10XLogs";

            foreach (var t in tenants)
            {
                string status = "CONFIGURED";
                if (!t.Enabled) status = "DISABLED";
                else if (t.HasPlaceholderCredentials) status = "NOT CONFIGURED (CHANGE_ME)";

                string retryPath = t.ResolveRetryStateFilePath();
                string logDir = t.ResolveTenantLogDirectory(logRoot);

                string collisionNote = "None";
                if (seenRetryPaths.TryGetValue(retryPath, out string prevTenantRetry))
                {
                    collisionNote = $"COLLISION with {prevTenantRetry}";
                    result.Errors.Add($"Retry state path collision between tenant '{t.Id}' and '{prevTenantRetry}': {retryPath}");
                    result.IsValid = false;
                }
                else
                {
                    seenRetryPaths[retryPath] = t.Id;
                }

                if (seenSchemas.TryGetValue(t.CompanyDb, out string prevTenantSchema))
                {
                    result.Errors.Add($"Duplicate schema '{t.CompanyDb}' used by tenant '{t.Id}' and '{prevTenantSchema}'");
                    result.IsValid = false;
                }
                else if (!string.IsNullOrWhiteSpace(t.CompanyDb))
                {
                    seenSchemas[t.CompanyDb] = t.Id;
                }

                var item = new TenantRosterItem
                {
                    Id = t.Id,
                    CompanyDb = t.CompanyDb,
                    Enabled = t.Enabled,
                    DocTypeCode = t.DocTypeCode,
                    ArSyncEnabled = t.ArSyncEnabled,
                    Status = status,
                    RetryPath = retryPath,
                    LogDir = logDir,
                    TimeoutMin = t.TimeoutMinutes,
                    LookbackDays = t.LookbackDays,
                    BatchSize = t.BatchSize
                };
                result.Tenants.Add(item);

                sb.AppendLine($"| `{t.Id}` | `{t.CompanyDb}` | `{t.Enabled}` | `{t.DocTypeCode}` | `{t.ArSyncEnabled}` | **{status}** | {t.TimeoutMinutes}m | {collisionNote} |");
            }

            sb.AppendLine();
            if (result.RiskWarnings.Count > 0)
            {
                sb.AppendLine("## 3. Risk Warnings");
                foreach (var rw in result.RiskWarnings)
                {
                    sb.AppendLine($"- [WARNING] {rw}");
                }
                sb.AppendLine();
            }

            if (result.Errors.Count > 0)
            {
                sb.AppendLine("## 4. Configuration Errors");
                foreach (var err in result.Errors)
                {
                    sb.AppendLine($"- [ERROR] {err}");
                }
                sb.AppendLine();
            }

            writer.SaveReport("config_check", result, sb.ToString());
            return result;
        }
    }
}
