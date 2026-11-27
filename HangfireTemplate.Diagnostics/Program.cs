using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using HangfireTemplate.Config;
using HangfireTemplate.Diagnostics.Commands;
using HangfireTemplate.Diagnostics.Reporting;

namespace HangfireTemplate.Diagnostics
{
    public class Program
    {
        public static int Main(string[] args)
        {
            Console.WriteLine("================================================================================");
            Console.WriteLine("   HANGFIRE TEMPLATE DIAGNOSTIC & DRY-RUN TOOL (SAP HANA & SERVICE LAYER)");
            Console.WriteLine("   Safety: READ-ONLY ENFORCED (SELECT-only queries, no data POST/PATCH)");
            Console.WriteLine("================================================================================");

            if (args == null || args.Length == 0)
            {
                PrintUsage();
                return 1;
            }

            string command = args[0].ToLowerInvariant().TrimStart('-', '/');

            // Parse options
            string tenantFilter = GetOption(args, "--tenant");
            bool runAllTenants = HasFlag(args, "--all");
            bool runAp = HasFlag(args, "--ap");
            bool runAr = HasFlag(args, "--ar");
            int maxDocs = GetIntOption(args, "--max", 50);
            int days = GetIntOption(args, "--days", 30);
            string customPath = GetOption(args, "--path");
            string errorsFilter = GetOption(args, "--errors");

            // If neither --ap nor --ar is specified for preflight, default to both
            if (!runAp && !runAr)
            {
                runAp = true;
                runAr = true;
            }

            var writer = new DiagnosticsReportWriter();
            Console.WriteLine($"[DIAGNOSTICS] Reports will be written to: {writer.OutputDirectory}\n");

            try
            {
                IReadOnlyList<TenantContext> tenants = TenantRegistry.LoadTenants();

                switch (command)
                {
                    case "config-check":
                    case "configcheck":
                        Console.WriteLine("--> Running Config Check...");
                        var cc = new ConfigCheckCommand();
                        var ccRes = cc.Execute(writer);
                        Console.WriteLine($"[CONFIG_CHECK DONE] Valid: {ccRes.IsValid}, Tenants: {ccRes.Tenants.Count}, Risk Warnings: {ccRes.RiskWarnings.Count}, Errors: {ccRes.Errors.Count}");
                        break;

                    case "health":
                        Console.WriteLine("--> Running Health Checks...");
                        var hc = new HealthCommand();
                        var hcRes = hc.Execute(tenants, tenantFilter, writer);
                        Console.WriteLine($"[HEALTH DONE] Evaluated {hcRes.TenantReports.Count} tenant(s).");
                        foreach (var tr in hcRes.TenantReports)
                        {
                            Console.WriteLine($"  - Tenant {tr.TenantId} ({tr.CompanyDb}): Reachable={tr.Reachable}, HANA={(tr.HanaConnected ? "OK" : "FAIL")}, SL={(tr.ServiceLayerConnected ? "OK" : "FAIL")}, UDO={(tr.UdoExists ? "YES" : "NO")}");
                        }
                        break;

                    case "preflight":
                        Console.WriteLine($"--> Running Preflight Dry Run (maxDocs={maxDocs}, AP={runAp}, AR={runAr})...");
                        var pc = new PreflightCommand();
                        var targetTenants = FilterTenants(tenants, tenantFilter);
                        foreach (var t in targetTenants)
                        {
                            Console.WriteLine($"\nEvaluating Preflight for Tenant: {t.Id} ({t.CompanyDb})...");
                            var pRes = pc.Execute(t, runAp, runAr, maxDocs, writer);
                            if (runAp) Console.WriteLine($"  [AP] Evaluated={pRes.ApEvaluatedCount}, WouldPost={pRes.ApWouldPost}, WouldSkipDuplicate={pRes.ApWouldSkipDuplicate}, WouldFail={pRes.ApWouldFail}");
                            if (runAr) Console.WriteLine($"  [AR] Evaluated={pRes.ArEvaluatedCount}, WouldPost={pRes.ArWouldPost}, WouldSkipDuplicate={pRes.ArWouldSkipDuplicate}, WouldFail={pRes.ArWouldFail}");
                        }
                        break;

                    case "reconcile":
                        Console.WriteLine($"--> Running Reconciliation...");
                        var rc = new ReconcileCommand();
                        var recTenants = FilterTenants(tenants, tenantFilter);
                        foreach (var t in recTenants)
                        {
                            Console.WriteLine($"\nReconciling Documents for Tenant: {t.Id} ({t.CompanyDb})...");
                            var rRes = rc.Execute(t, writer);
                            Console.WriteLine($"  [AR] Flagged Y Missing in UDO: {rRes.ArFlaggedYMissingInUdo}, In UDO Flag Not Y: {rRes.ArInUdoFlagNotY}, Flag F: {rRes.ArFlaggedFCount}, Flag D: {rRes.ArFlaggedDCount}, Stuck Pending: {rRes.ArStuckPendingCount}");
                            Console.WriteLine($"  [AP] Missing Child Lines: {rRes.ApMissingChildLinesCount}, Missing XML: {rRes.ApMissingXmlCount}, Duplicate Keys: {rRes.ApDuplicateKeysCount}, Empty Key Fields: {rRes.ApEmptyKeyFieldsCount}");
                        }
                        break;

                    case "logs":
                        Console.WriteLine($"--> Parsing Historical Logs (days={days})...");
                        var lc = new LogsCommand();
                        var paths = GetLogSearchPaths(customPath);
                        var lRes = lc.Execute(paths, days, writer);
                        Console.WriteLine($"[LOGS DONE] Scanned {lRes.TotalFilesScanned} files ({lRes.TotalLinesScanned:N0} lines).");
                        Console.WriteLine($"  - Cross-DB Contamination Findings: {lRes.ContaminationFindings.Count}");
                        Console.WriteLine($"  - Unredacted Secrets Findings: {lRes.SecretsFindings.Count}");
                        Console.WriteLine($"  - Schedule Gaps (>6m): {lRes.ScheduleGaps.Count}");
                        Console.WriteLine($"  - Unfinished Runs: {lRes.UnfinishedRuns.Count}");
                        foreach (var kv in lRes.DatabaseStats)
                        {
                            Console.WriteLine($"  - DB '{kv.Key}': Total Runs={kv.Value.RunsPerDay.Values.Sum()}, Processed={kv.Value.DocsProcessed}, Failed={kv.Value.DocsFailed}, Skipped={kv.Value.DocsSkipped}, p50={kv.Value.DurationP50Ms}ms, p95={kv.Value.DurationP95Ms}ms");
                        }

                        if (!string.IsNullOrWhiteSpace(errorsFilter) || lRes.Sap206Reports.Count > 0)
                        {
                            Console.WriteLine("\n[SERVICE LAYER LOGIN FAILURES (SAP ERROR 206)]");
                            if (lRes.Sap206Reports.Count == 0)
                            {
                                Console.WriteLine("  Zero Service Layer login failures (Error 206) found in scanned logs.");
                            }
                            else
                            {
                                int total206 = lRes.Sap206Reports.Sum(r => r.FailureCount);
                                Console.WriteLine($"  Total Error 206 Failures: {total206} across {lRes.Sap206Reports.Count} database/tenant scope(s).");
                                foreach (var r in lRes.Sap206Reports)
                                {
                                    Console.WriteLine($"  - Database: {r.Database} | Tenant: {r.TenantId} | Count: {r.FailureCount} | First: {r.FirstSeen} | Last: {r.LastSeen}");
                                    foreach (var occ in r.Occurrences.Take(10))
                                    {
                                        Console.WriteLine($"      [{occ.Timestamp}] RunId: {occ.RunId}, DocRef: {occ.DocRef}, TxId: {occ.TxId} -> {occ.Summary}");
                                    }
                                }
                            }
                        }
                        break;

                    case "serverrun":
                        Console.WriteLine("--> Running ServerRun (ConfigCheck -> Health -> Fail-Fast -> Preflight max=25 -> Reconcile)...");
                        var sRun = new ServerRunCommand();
                        var sTenants = FilterTenants(tenants, tenantFilter);
                        var srRes = sRun.Execute(sTenants, writer, maxDocs: 25);
                        Console.WriteLine($"\n[SERVERRUN COMPLETE] Processed {srRes.TenantResults.Count} tenant(s).");
                        foreach (var tr in srRes.TenantResults)
                        {
                            Console.WriteLine($"  - Tenant {tr.TenantId} ({tr.CompanyDb}): Ready={tr.IsReady}, FailedFast={tr.FailedFast} ({tr.FailFastReason ?? "None"})");
                        }
                        break;

                    case "ar-query-check":
                    case "arquerycheck":
                        Console.WriteLine("--> Running AR Query Check (SELECT limit 1 with read-only wrapper)...");
                        var arCheck = new ArQueryCheckCommand();
                        var arResults = arCheck.Execute(tenants, tenantFilter);
                        Console.WriteLine($"\n[AR_QUERY_CHECK COMPLETE] Evaluated {arResults.Count} tenant(s).");
                        foreach (var r in arResults)
                        {
                            if (r.OverallSuccess)
                            {
                                Console.WriteLine($"  - Tenant {r.TenantId} ({r.CompanyDb}): OK [OINV: {r.OinvMessage}, ORIN: {r.OrinMessage}]");
                            }
                            else
                            {
                                Console.WriteLine($"  - Tenant {r.TenantId} ({r.CompanyDb}): FAILED [OINV: {r.OinvMessage} | ORIN: {r.OrinMessage}]");
                            }
                        }
                        break;

                    case "retry-reset":
                    case "retryreset":
                        if (string.IsNullOrWhiteSpace(tenantFilter))
                        {
                            Console.Error.WriteLine("Error: --tenant <id> is required for retry-reset.");
                            return 1;
                        }
                        var rrTargets = FilterTenants(tenants, tenantFilter).ToList();
                        if (rrTargets.Count == 0)
                        {
                            Console.Error.WriteLine($"Error: Tenant '{tenantFilter}' not found in configuration.");
                            return 1;
                        }
                        string rrDoc = GetOption(args, "--doc");
                        bool rrOnlyFailed = HasFlag(args, "--only-failed");
                        bool rrDryRun = !HasFlag(args, "--apply") && !HasFlag(args, "--force");
                        var rrCmd = new RetryResetCommand();
                        foreach (var t in rrTargets)
                        {
                            rrCmd.Execute(t, rrDoc, rrOnlyFailed, rrDryRun);
                        }
                        break;

                    case "all":
                        Console.WriteLine("--> Running Full Diagnostic Suite (config-check, health, preflight, reconcile, logs)...");
                        new ConfigCheckCommand().Execute(writer);

                        var hAll = new HealthCommand();
                        hAll.Execute(tenants, tenantFilter, writer);

                        var pAll = new PreflightCommand();
                        var rAll = new ReconcileCommand();
                        var readyTenants = FilterTenants(tenants, tenantFilter).Where(t => !t.HasPlaceholderCredentials).ToList();

                        foreach (var t in readyTenants)
                        {
                            pAll.Execute(t, runAp, runAr, maxDocs, writer);
                            rAll.Execute(t, writer);
                        }

                        var lAll = new LogsCommand();
                        var allLogPaths = GetLogSearchPaths(customPath);
                        lAll.Execute(allLogPaths, days, writer);

                        Console.WriteLine("\n[ALL DIAGNOSTICS COMPLETE] Reports successfully generated in:");
                        Console.WriteLine(writer.OutputDirectory);
                        break;

                    default:
                        Console.Error.WriteLine($"Unknown command: {command}");
                        PrintUsage();
                        return 1;
                }

                Console.WriteLine($"\n[SUCCESS] Diagnostic reports saved in: {writer.OutputDirectory}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"\n[FATAL ERROR] {ex.Message}");
                Console.Error.WriteLine(ex.StackTrace);
                return 2;
            }
        }

        private static IEnumerable<TenantContext> FilterTenants(IReadOnlyList<TenantContext> tenants, string filter)
        {
            if (string.Equals(filter, "LEGACY", StringComparison.OrdinalIgnoreCase))
            {
                return new[] { TenantRegistry.BuildLegacyTenant() };
            }
            if (string.IsNullOrWhiteSpace(filter) || filter.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return tenants;
            }
            return tenants.Where(t => string.Equals(t.Id, filter.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private static List<string> GetLogSearchPaths(string customPath)
        {
            var paths = new List<string>();
            if (!string.IsNullOrWhiteSpace(customPath))
            {
                paths.AddRange(customPath.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()));
                return paths;
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            paths.Add(@"C:\10XLogs");
            paths.Add(Path.Combine(baseDir, "Logs"));
            paths.Add(Path.Combine(baseDir, "App_Data"));

            string appData = Path.Combine(baseDir, @"..\HangfireTemplate\App_Data");
            if (Directory.Exists(appData)) paths.Add(Path.GetFullPath(appData));

            return paths;
        }

        private static string GetOption(string[] args, string flag)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static int GetIntOption(string[] args, string flag, int fallback)
        {
            string val = GetOption(args, flag);
            return int.TryParse(val, out int res) && res > 0 ? res : fallback;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            return args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        }

        private static void PrintUsage()
        {
            Console.WriteLine("Usage: HangfireTemplate.Diagnostics.exe <command> [options]");
            Console.WriteLine();
            Console.WriteLine("Commands:");
            Console.WriteLine("  config-check                  Validates tenants.config and Web.config settings.");
            Console.WriteLine("  health [--all | --tenant ID]  Checks HANA, Service Layer, Taxilla connectivity and CUFD.");
            Console.WriteLine("  preflight [--tenant ID]       Dry run of AP/AR sync pipeline without writing any data.");
            Console.WriteLine("            [--ap] [--ar] [--max N]");
            Console.WriteLine("  reconcile [--tenant ID]       Reconciles OINV/ORIN vs @TNX_INV_HDR and checks AP integrity.");
            Console.WriteLine("  serverrun [--tenant ID]       Fail-fast runner: config-check, health, preflight max 25, reconcile.");
            Console.WriteLine("  ar-query-check [--tenant ID]  Read-only dry run of AR OINV/ORIN queries (limit 1 row).");
            Console.WriteLine("  retry-reset --tenant ID       Reset retry state entries for a tenant (default: dry-run).");
            Console.WriteLine("              [--doc ID] [--only-failed] [--apply]");
            Console.WriteLine("  logs [--path <folders>]       Parses historical logs, calculates statistics and audit checks.");
            Console.WriteLine("       [--days N] [--errors 206]");
            Console.WriteLine("  all [--tenant ID] [--max N]   Runs config-check, health, preflight, reconcile, and logs.");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  --tenant ID                   Filter execution to a specific tenant ID (e.g. SAMPLE1 or LEGACY).");
            Console.WriteLine("  --all                         Execute for all tenants.");
            Console.WriteLine("  --ap                          Include AP sync evaluation in preflight.");
            Console.WriteLine("  --ar                          Include AR sync evaluation in preflight.");
            Console.WriteLine("  --max N                       Maximum documents to evaluate in preflight (default: 50).");
            Console.WriteLine("  --days N                      Lookback days for historical log analysis (default: 30).");
            Console.WriteLine("  --errors CODE                 Filter/inspect error code occurrences (e.g. 206).");
            Console.WriteLine("  --path <dirs>                 Comma-separated folder paths to search for log files.");
        }
    }
}
