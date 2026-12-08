using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Sap.Data.Hana;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Reporting;
using HangfireTemplate.Diagnostics.Safety;
using HangfireTemplate.Services;
using HanaConnectionFactory = HangfireTemplate.Services.HanaConnectionFactory;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class HealthCommand
    {
        public class HealthCheckResult
        {
            public List<TenantHealthReport> TenantReports { get; set; } = new List<TenantHealthReport>();
        }

        public class TenantHealthReport
        {
            public string TenantId { get; set; }
            public string CompanyDb { get; set; }
            public bool Reachable { get; set; }

            // HANA Health
            public bool HanaConnected { get; set; }
            public long HanaRoundTripMs { get; set; }
            public string HanaVersion { get; set; }
            public string HanaCurrentSchema { get; set; }
            public string HanaError { get; set; }

            // Service Layer Health
            public bool ServiceLayerConnected { get; set; }
            public long ServiceLayerRoundTripMs { get; set; }
            public int ServiceLayerStatusCode { get; set; }
            public string ServiceLayerSessionDb { get; set; }
            public string ServiceLayerError { get; set; }

            // Taxilla Token Health
            public bool TaxillaTokenOk { get; set; }
            public string TaxillaTokenStatus { get; set; }

            // UDO & CUFD Health
            public bool UdoExists { get; set; }
            public int TnxInvHdrUdfCount { get; set; }
            public int OinvArUdfCount { get; set; }
            public int OrinArUdfCount { get; set; }
            public List<string> MissingUdfs { get; set; } = new List<string>();

            // Header Statistics
            public Dictionary<string, int> RowsByType { get; set; } = new Dictionary<string, int>();
            public Dictionary<string, int> RowsByStatus { get; set; } = new Dictionary<string, int>();
            public int RowsMissingType { get; set; }
            public List<HeaderSummaryItem> LastHeaders { get; set; } = new List<HeaderSummaryItem>();
        }

        public class HeaderSummaryItem
        {
            public int DocEntry { get; set; }
            public string InstId { get; set; }
            public string TransId { get; set; }
            public string Type { get; set; }
            public string SapId { get; set; }
            public string CreateDate { get; set; }
        }

        public HealthCheckResult Execute(IReadOnlyList<TenantContext> tenants, string tenantIdFilter, DiagnosticsReportWriter writer)
        {
            var result = new HealthCheckResult();
            var sb = new StringBuilder();

            sb.AppendLine("# Tenant Health & Connectivity Diagnostic Report");
            sb.AppendLine($"Executed: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local)");
            sb.AppendLine();

            var targetTenants = tenants;
            if (string.Equals(tenantIdFilter, "LEGACY", StringComparison.OrdinalIgnoreCase))
            {
                targetTenants = new List<TenantContext> { TenantRegistry.BuildLegacyTenant() };
            }
            else if (!string.IsNullOrWhiteSpace(tenantIdFilter))
            {
                targetTenants = new List<TenantContext>(
                    tenants.Where(t => string.Equals(t.Id, tenantIdFilter.Trim(), StringComparison.OrdinalIgnoreCase)));
            }

            foreach (var tenant in targetTenants)
            {
                var report = CheckSingleTenant(tenant);
                result.TenantReports.Add(report);

                sb.AppendLine($"## Tenant: `{tenant.Id}` (DB: `{tenant.CompanyDb}`)");
                sb.AppendLine();
                sb.AppendLine($"- **Status**: {(report.Reachable ? "ONLINE / REACHABLE" : "UNREACHABLE / ERROR")}");
                sb.AppendLine($"- **HANA Connection**: {(report.HanaConnected ? $"Connected in {report.HanaRoundTripMs} ms (Schema: `{report.HanaCurrentSchema}`, Version: `{report.HanaVersion}`)" : $"FAILED: {report.HanaError}")}");
                sb.AppendLine($"- **Service Layer**: {(report.ServiceLayerConnected ? $"Login OK in {report.ServiceLayerRoundTripMs} ms (Session DB: `{report.ServiceLayerSessionDb}`)" : $"FAILED: {report.ServiceLayerError}")}");
                sb.AppendLine($"- **Taxilla Auth**: {report.TaxillaTokenStatus}");
                sb.AppendLine($"- **UDO TNX_INV_UDO Exists**: {(report.UdoExists ? "YES" : "NO / UNKNOWN")}");
                sb.AppendLine($"- **CUFD Sync Fields**: @TNX_INV_HDR: {report.TnxInvHdrUdfCount}/2, OINV: {report.OinvArUdfCount}/3, ORIN: {report.OrinArUdfCount}/3");
                if (report.MissingUdfs.Count > 0)
                {
                    sb.AppendLine($"  - **Missing UDFs**: {string.Join(", ", report.MissingUdfs)}");
                }

                sb.AppendLine($"- **@TNX_INV_HDR Rows by U_TYPE**: {string.Join(", ", report.RowsByType.Select(kv => $"{kv.Key}: {kv.Value}"))}");
                sb.AppendLine($"- **@TNX_INV_HDR Rows missing U_TYPE**: {report.RowsMissingType}");
                sb.AppendLine($"- **@TNX_INV_HDR Rows by Status**: {string.Join(", ", report.RowsByStatus.Select(kv => $"{kv.Key}: {kv.Value}"))}");

                if (report.LastHeaders.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("### Last 10 Inserted Headers in @TNX_INV_HDR");
                    sb.AppendLine("| DocEntry | Type | InstId | TransId | SAPID | Date |");
                    sb.AppendLine("|---|---|---|---|---|---|");
                    foreach (var h in report.LastHeaders)
                    {
                        sb.AppendLine($"| {h.DocEntry} | {h.Type ?? "-"} | {h.InstId ?? "-"} | {h.TransId ?? "-"} | {h.SapId ?? "-"} | {h.CreateDate ?? "-"} |");
                    }
                }
                sb.AppendLine();
            }

            writer.SaveReport("health", result, sb.ToString());
            return result;
        }

        private TenantHealthReport CheckSingleTenant(TenantContext tenant)
        {
            var report = new TenantHealthReport
            {
                TenantId = tenant.Id,
                CompanyDb = tenant.CompanyDb,
                TaxillaTokenStatus = "SKIPPED"
            };

            if (tenant.HasPlaceholderCredentials)
            {
                report.HanaError = "Tenant contains placeholder credentials (CHANGE_ME). Skipped.";
                report.ServiceLayerError = "Placeholder credentials. Skipped.";
                return report;
            }

            // 1. HANA Check using ReadOnlyHanaConnection
            CheckHana(tenant, report);

            // 2. Service Layer Check
            CheckServiceLayer(tenant, report);

            // 3. Taxilla Token Check
            CheckTaxilla(tenant, report);

            report.Reachable = report.HanaConnected || report.ServiceLayerConnected;
            return report;
        }

        private void CheckHana(TenantContext tenant, TenantHealthReport report)
        {
            string connStr = tenant.HanaConnection;
            if (string.IsNullOrWhiteSpace(connStr))
            {
                report.HanaError = "HANA connection string is empty.";
                return;
            }

            var sw = Stopwatch.StartNew();
            try
            {
                using (var rawConn = HanaConnectionFactory.CreateConnection(connStr))
                using (var roConn = new ReadOnlyHanaConnection(rawConn))
                {
                    roConn.Open();
                    sw.Stop();
                    report.HanaConnected = true;
                    report.HanaRoundTripMs = sw.ElapsedMilliseconds;

                    // Validate schema matches companyDb
                    using (var cmd = roConn.CreateCommand())
                    {
                        cmd.CommandText = HanaConnectionFactory.GetCurrentSchemaQuery(roConn);
                        report.HanaCurrentSchema = cmd.ExecuteScalar()?.ToString()?.Trim();
                    }

                    // Version
                    try
                    {
                        using (var cmd = roConn.CreateCommand())
                        {
                            cmd.CommandText = HanaConnectionFactory.GetServerVersionQuery(roConn);
                            report.HanaVersion = cmd.ExecuteScalar()?.ToString()?.Trim();
                        }
                    }
                    catch
                    {
                        report.HanaVersion = "DB version query unavailable";
                    }

                    // CUFD check
                    CheckCufdFields(roConn, report);

                    // Row counts
                    CheckHeaderCounts(roConn, report);
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                report.HanaConnected = false;
                report.HanaRoundTripMs = sw.ElapsedMilliseconds;
                report.HanaError = RedactSecrets(ex.Message);
            }
        }

        private void CheckCufdFields(IDbConnection roConn, TenantHealthReport report)
        {
            try
            {
                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT \"TableID\", \"AliasID\" FROM CUFD WHERE \"TableID\" IN ('@TNX_INV_HDR', 'OINV', 'ORIN') AND \"AliasID\" IN ('TYPE', 'SAPID', 'ARSYNC', 'ARSYNCDT', 'ARSYNCMSG')");
                    using (var reader = cmd.ExecuteReader())
                    {
                        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        while (reader.Read())
                        {
                            string table = reader.GetString(0)?.Trim();
                            string alias = reader.GetString(1)?.Trim();
                            found.Add($"{table}:{alias}");
                        }

                        report.TnxInvHdrUdfCount = (found.Contains("@TNX_INV_HDR:TYPE") ? 1 : 0) + (found.Contains("@TNX_INV_HDR:SAPID") ? 1 : 0);
                        report.OinvArUdfCount = (found.Contains("OINV:ARSYNC") ? 1 : 0) + (found.Contains("OINV:ARSYNCDT") ? 1 : 0) + (found.Contains("OINV:ARSYNCMSG") ? 1 : 0);
                        report.OrinArUdfCount = (found.Contains("ORIN:ARSYNC") ? 1 : 0) + (found.Contains("ORIN:ARSYNCDT") ? 1 : 0) + (found.Contains("ORIN:ARSYNCMSG") ? 1 : 0);

                        if (!found.Contains("@TNX_INV_HDR:TYPE")) report.MissingUdfs.Add("@TNX_INV_HDR.U_TYPE");
                        if (!found.Contains("@TNX_INV_HDR:SAPID")) report.MissingUdfs.Add("@TNX_INV_HDR.U_SAPID");
                        if (!found.Contains("OINV:ARSYNC")) report.MissingUdfs.Add("OINV.U_ARSYNC");
                        if (!found.Contains("OINV:ARSYNCDT")) report.MissingUdfs.Add("OINV.U_ARSYNCDT");
                        if (!found.Contains("OINV:ARSYNCMSG")) report.MissingUdfs.Add("OINV.U_ARSYNCMSG");
                        if (!found.Contains("ORIN:ARSYNC")) report.MissingUdfs.Add("ORIN.U_ARSYNC");
                        if (!found.Contains("ORIN:ARSYNCDT")) report.MissingUdfs.Add("ORIN.U_ARSYNCDT");
                        if (!found.Contains("ORIN:ARSYNCMSG")) report.MissingUdfs.Add("ORIN.U_ARSYNCMSG");
                    }
                }
            }
            catch (Exception ex)
            {
                report.MissingUdfs.Add($"CUFD query failed: {RedactSecrets(ex.Message)}");
            }
        }

        private void CheckHeaderCounts(IDbConnection roConn, TenantHealthReport report)
        {
            try
            {
                // Counts by U_TYPE
                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT IFNULL(\"U_TYPE\", '(empty)'), COUNT(*) FROM \"@TNX_INV_HDR\" GROUP BY IFNULL(\"U_TYPE\", '(empty)')");
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string type = reader.GetString(0);
                            int cnt = reader.GetInt32(1);
                            report.RowsByType[type] = cnt;
                        }
                    }
                }

                // Missing U_TYPE
                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT COUNT(*) FROM \"@TNX_INV_HDR\" WHERE \"U_TYPE\" IS NULL OR TRIM(\"U_TYPE\") = ''");
                    report.RowsMissingType = Convert.ToInt32(cmd.ExecuteScalar());
                }

                // Counts by status
                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT IFNULL(\"U_STATUS\", '(null)'), COUNT(*) FROM \"@TNX_INV_HDR\" GROUP BY IFNULL(\"U_STATUS\", '(null)')");
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            string st = reader.GetString(0);
                            int cnt = reader.GetInt32(1);
                            report.RowsByStatus[st] = cnt;
                        }
                    }
                }

                // Last 10 headers
                using (var cmd = roConn.CreateCommand())
                {
                    cmd.CommandText = HanaConnectionFactory.AdaptSql(roConn, "SELECT \"DocEntry\", \"U_InstId\", \"U_TransID\", \"U_TYPE\", \"U_SAPID\", IFNULL(CAST(\"CreateDate\" AS NVARCHAR(30)), '') FROM \"@TNX_INV_HDR\" ORDER BY \"DocEntry\" DESC LIMIT 10");
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            report.LastHeaders.Add(new HeaderSummaryItem
                            {
                                DocEntry = reader.GetInt32(0),
                                InstId = reader.IsDBNull(1) ? null : reader.GetString(1),
                                TransId = reader.IsDBNull(2) ? null : reader.GetString(2),
                                Type = reader.IsDBNull(3) ? null : reader.GetString(3),
                                SapId = reader.IsDBNull(4) ? null : reader.GetString(4),
                                CreateDate = reader.IsDBNull(5) ? null : reader.GetString(5)
                            });
                        }
                    }
                }
            }
            catch
            {
                // @TNX_INV_HDR might not exist yet
            }
        }

        private void CheckServiceLayer(TenantContext tenant, TenantHealthReport report)
        {
            string slUrl = tenant.ServiceLayerUrl;
            if (string.IsNullOrWhiteSpace(slUrl))
            {
                report.ServiceLayerError = "ServiceLayerUrl is empty.";
                return;
            }

            string normalizedUrl = TaxillaSyncManager.NormalizeServiceLayerBaseUrl(slUrl);
            string loginUrl = normalizedUrl + "Login";

            var sw = Stopwatch.StartNew();
            CookieContainer cookies = new CookieContainer();
            try
            {
                ReadOnlyHttpTransport.ValidateRequestAllowed("POST", loginUrl);

                var req = (HttpWebRequest)WebRequest.Create(loginUrl);
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.CookieContainer = cookies;
                req.ProtocolVersion = HttpVersion.Version10;

                var payload = new Dictionary<string, string>
                {
                    { "CompanyDB", tenant.CompanyDb },
                    { "UserName", tenant.SapUser },
                    { "Password", tenant.SapPassword }
                };
                byte[] bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload));
                req.ContentLength = bytes.Length;

                using (var s = req.GetRequestStream())
                {
                    s.Write(bytes, 0, bytes.Length);
                }

                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    sw.Stop();
                    report.ServiceLayerConnected = true;
                    report.ServiceLayerRoundTripMs = sw.ElapsedMilliseconds;
                    report.ServiceLayerStatusCode = (int)resp.StatusCode;
                    report.ServiceLayerSessionDb = tenant.CompanyDb;
                }

                // Check UDO existence
                try
                {
                    string udoUrl = normalizedUrl + "UserObjectsMD('" + (tenant.UdoEndpoint ?? "TNX_INV_UDO") + "')";
                    ReadOnlyHttpTransport.ValidateRequestAllowed("GET", udoUrl);
                    var udoReq = (HttpWebRequest)WebRequest.Create(udoUrl);
                    udoReq.Method = "GET";
                    udoReq.CookieContainer = cookies;
                    udoReq.Timeout = 10000;
                    using (var udoResp = (HttpWebResponse)udoReq.GetResponse())
                    {
                        report.UdoExists = (int)udoResp.StatusCode == 200;
                    }
                }
                catch
                {
                    report.UdoExists = false;
                }

                // Logout safely
                TaxillaSyncManager.TryLogoutServiceLayer(normalizedUrl, cookies);
            }
            catch (Exception ex)
            {
                sw.Stop();
                report.ServiceLayerConnected = false;
                report.ServiceLayerRoundTripMs = sw.ElapsedMilliseconds;
                report.ServiceLayerError = RedactSecrets(ex.Message);
            }
        }

        private void CheckTaxilla(TenantContext tenant, TenantHealthReport report)
        {
            try
            {
                var cfg = new TenantTaxillaConfigProvider(tenant).LoadConfig();
                if (!string.IsNullOrWhiteSpace(cfg.TokenUrl) && !string.IsNullOrWhiteSpace(cfg.ClientId))
                {
                    var mgr = new TaxillaSyncManager(new TenantTaxillaConfigProvider(tenant), null, tenant);
                    string token = mgr.GetTaxillaAuthToken(cfg, "DIAG_HEALTH");
                    report.TaxillaTokenOk = !string.IsNullOrWhiteSpace(token);
                    report.TaxillaTokenStatus = report.TaxillaTokenOk ? "TOKEN_SUCCESS" : "TOKEN_FAILED";
                }
                else
                {
                    report.TaxillaTokenStatus = "SKIPPED (no Taxilla credentials configured)";
                }
            }
            catch (Exception ex)
            {
                report.TaxillaTokenOk = false;
                report.TaxillaTokenStatus = $"TOKEN_ERROR: {RedactSecrets(ex.Message)}";
            }
        }

        private static string RedactSecrets(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;
            return Regex.Replace(input, @"(Password|PWD|Secret)=[^;,\s]+", "$1=***", RegexOptions.IgnoreCase);
        }
    }
}
