using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Reporting;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class ServerRunCommand
    {
        public class ServerRunResult
        {
            public ConfigCheckCommand.ConfigCheckResult ConfigCheck { get; set; }
            public List<TenantServerRunResult> TenantResults { get; set; } = new List<TenantServerRunResult>();
        }

        public class TenantServerRunResult
        {
            public string TenantId { get; set; }
            public string CompanyDb { get; set; }
            public bool IsReady { get; set; }
            public bool FailedFast { get; set; }
            public string FailFastReason { get; set; }

            public HealthCommand.TenantHealthReport Health { get; set; }
            public PreflightCommand.PreflightResult Preflight { get; set; }
            public ReconcileCommand.ReconcileResult Reconcile { get; set; }
        }

        public ServerRunResult Execute(IEnumerable<TenantContext> tenants, DiagnosticsReportWriter writer, int maxDocs = 25)
        {
            var result = new ServerRunResult();
            var sb = new StringBuilder();

            sb.AppendLine("# Server Run Comprehensive Diagnostic Report");
            sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local) | Preflight Max Docs: {maxDocs}");
            sb.AppendLine();

            // 1. Config Check
            Console.WriteLine("[SERVERRUN] 1. Executing Config Check...");
            var ccCmd = new ConfigCheckCommand();
            result.ConfigCheck = ccCmd.Execute(writer);

            sb.AppendLine("## 1. Configuration Validation");
            sb.AppendLine($"- Valid Configuration: **{result.ConfigCheck.IsValid}**");
            sb.AppendLine($"- Total Configured Tenants: **{result.ConfigCheck.Tenants.Count}**");
            sb.AppendLine($"- Risk Warnings: **{result.ConfigCheck.RiskWarnings.Count}**");
            sb.AppendLine($"- Configuration Errors: **{result.ConfigCheck.Errors.Count}**");
            sb.AppendLine();

            // 2. Process each tenant with Fail-Fast evaluation
            Console.WriteLine("[SERVERRUN] 2. Evaluating Tenants (Health -> Fail-Fast -> Preflight -> Reconcile)...");
            var healthCmd = new HealthCommand();
            var preflightCmd = new PreflightCommand();
            var reconcileCmd = new ReconcileCommand();

            foreach (var tenant in tenants)
            {
                var tr = new TenantServerRunResult
                {
                    TenantId = tenant.Id,
                    CompanyDb = tenant.CompanyDb
                };
                result.TenantResults.Add(tr);

                Console.WriteLine($"\n--- Processing Tenant: {tenant.Id} (DB: {tenant.CompanyDb}) ---");

                if (!tenant.Enabled)
                {
                    tr.FailedFast = true;
                    tr.FailFastReason = "Tenant disabled in configuration.";
                    Console.WriteLine($"  [SKIPPED] {tr.FailFastReason}");
                    AppendTenantMarkdown(sb, tr);
                    continue;
                }

                if (tenant.HasPlaceholderCredentials)
                {
                    tr.FailedFast = true;
                    tr.FailFastReason = "Tenant contains placeholder credentials ('CHANGE_ME').";
                    Console.WriteLine($"  [SKIPPED] {tr.FailFastReason}");
                    AppendTenantMarkdown(sb, tr);
                    continue;
                }

                // A. Health Check
                var hResult = healthCmd.Execute(new[] { tenant }, tenant.Id, writer);
                tr.Health = hResult.TenantReports.FirstOrDefault();

                bool hanaOk = tr.Health != null && tr.Health.HanaConnected;
                bool slOk = tr.Health != null && tr.Health.ServiceLayerConnected;

                // B. FAIL-FAST: If HANA or Service Layer cannot be reached, STOP and report immediately
                if (!hanaOk || !slOk)
                {
                    tr.FailedFast = true;
                    string reason = "";
                    if (!hanaOk && !slOk) reason = $"Both HANA ({tr.Health?.HanaError ?? "unreachable"}) and Service Layer ({tr.Health?.ServiceLayerError ?? "unreachable"}) failed to connect.";
                    else if (!hanaOk) reason = $"HANA connection failed: {tr.Health?.HanaError ?? "unreachable"}.";
                    else reason = $"Service Layer login failed: {tr.Health?.ServiceLayerError ?? "unreachable"}.";

                    tr.FailFastReason = $"FAIL-FAST: Tenant skipped for preflight & reconcile because {reason}";
                    Console.WriteLine($"  [FAIL-FAST] {tr.FailFastReason}");
                    AppendTenantMarkdown(sb, tr);
                    continue;
                }

                tr.IsReady = true;
                Console.WriteLine($"  [CONNECTIVITY OK] HANA Schema: {tr.Health.HanaCurrentSchema}, Service Layer Status: {tr.Health.ServiceLayerStatusCode}");

                // C. Preflight Dry Run (Max 25 docs, AP + AR)
                Console.WriteLine($"  Running Preflight Dry Run (max={maxDocs})...");
                tr.Preflight = preflightCmd.Execute(tenant, runAp: true, runAr: true, maxDocs: maxDocs, writer);
                Console.WriteLine($"    [AP] Evaluated: {tr.Preflight.ApEvaluatedCount}, WouldPost: {tr.Preflight.ApWouldPost}, WouldSkipDuplicate: {tr.Preflight.ApWouldSkipDuplicate}, WouldFail: {tr.Preflight.ApWouldFail}");
                Console.WriteLine($"    [AR] Evaluated: {tr.Preflight.ArEvaluatedCount}, WouldPost: {tr.Preflight.ArWouldPost}, WouldSkipDuplicate: {tr.Preflight.ArWouldSkipDuplicate}, WouldFail: {tr.Preflight.ArWouldFail}");

                // D. Reconcile
                Console.WriteLine($"  Running Reconciliation...");
                tr.Reconcile = reconcileCmd.Execute(tenant, writer);
                Console.WriteLine($"    [RECONCILE] AR Flagged Y Missing in UDO: {tr.Reconcile.ArFlaggedYMissingInUdo}, In UDO Flag Not Y: {tr.Reconcile.ArInUdoFlagNotY}, Stuck Pending: {tr.Reconcile.ArStuckPendingCount}");
                Console.WriteLine($"    [RECONCILE] AP Missing Child Lines: {tr.Reconcile.ApMissingChildLinesCount}, Duplicate Keys: {tr.Reconcile.ApDuplicateKeysCount}");

                AppendTenantMarkdown(sb, tr);
            }

            writer.SaveReport("serverrun", result, sb.ToString());
            return result;
        }

        private static void AppendTenantMarkdown(StringBuilder sb, TenantServerRunResult tr)
        {
            sb.AppendLine($"## Tenant: `{tr.TenantId}` (DB: `{tr.CompanyDb}`)");
            sb.AppendLine($"- Status: **{(tr.IsReady ? "READY & EVALUATED" : (tr.FailedFast ? "FAIL-FAST / SKIPPED" : "NOT READY"))}**");

            if (tr.FailedFast)
            {
                sb.AppendLine($"> [!CAUTION] {tr.FailFastReason}");
                sb.AppendLine();
                return;
            }

            if (tr.Health != null)
            {
                sb.AppendLine("### Connectivity & Schema Health");
                sb.AppendLine($"- HANA Connected: {tr.Health.HanaConnected} ({tr.Health.HanaRoundTripMs} ms) | Schema: `{tr.Health.HanaCurrentSchema}` | Version: `{tr.Health.HanaVersion}`");
                sb.AppendLine($"- Service Layer: Status {tr.Health.ServiceLayerStatusCode} ({tr.Health.ServiceLayerRoundTripMs} ms) | Session DB: `{tr.Health.ServiceLayerSessionDb}`");
                sb.AppendLine($"- UDO TNX_INV_UDO Exists: {tr.Health.UdoExists}");
                sb.AppendLine($"- CUFD Sync Fields: @TNX_INV_HDR: {tr.Health.TnxInvHdrUdfCount}/2, OINV: {tr.Health.OinvArUdfCount}/3, ORIN: {tr.Health.OrinArUdfCount}/3");
                if (tr.Health.MissingUdfs.Count > 0)
                {
                    sb.AppendLine($"- Missing CUFD Fields: `{string.Join(", ", tr.Health.MissingUdfs)}`");
                }
            }

            if (tr.Preflight != null)
            {
                sb.AppendLine("### Preflight Dry-Run Results");
                sb.AppendLine($"- AP Inbound: Evaluated: **{tr.Preflight.ApEvaluatedCount}**, Would Post: **{tr.Preflight.ApWouldPost}**, Duplicates: **{tr.Preflight.ApWouldSkipDuplicate}**, Failed: **{tr.Preflight.ApWouldFail}**");
                sb.AppendLine($"- AR Outbound: Evaluated: **{tr.Preflight.ArEvaluatedCount}**, Would Post: **{tr.Preflight.ArWouldPost}**, Duplicates: **{tr.Preflight.ArWouldSkipDuplicate}**, Failed: **{tr.Preflight.ArWouldFail}**");
            }

            if (tr.Reconcile != null)
            {
                sb.AppendLine("### Reconciliation Discrepancies");
                sb.AppendLine($"- AR Flagged Y but Missing in UDO: **{tr.Reconcile.ArFlaggedYMissingInUdo}**");
                sb.AppendLine($"- AR In UDO but Flag Not Y: **{tr.Reconcile.ArInUdoFlagNotY}**");
                sb.AppendLine($"- AR Failed (Flag F): **{tr.Reconcile.ArFlaggedFCount}** | Duplicates (Flag D): **{tr.Reconcile.ArFlaggedDCount}** | Stuck Pending: **{tr.Reconcile.ArStuckPendingCount}**");
                sb.AppendLine($"- AP Missing Child Lines: **{tr.Reconcile.ApMissingChildLinesCount}** | Duplicate Keys: **{tr.Reconcile.ApDuplicateKeysCount}** | Missing XML: **{tr.Reconcile.ApMissingXmlCount}**");
            }

            sb.AppendLine();
        }
    }
}
