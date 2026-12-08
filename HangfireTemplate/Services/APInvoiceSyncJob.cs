using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Hosting;
using Hangfire;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Hangfire Recurring Job:
    /// Runs automatically on scheduled intervals (e.g., every 10 minutes).
    /// Loops through all configured and enabled tenants sequentially, executing AP document sync
    /// with per-tenant isolation, timeouts, readiness checks, cycle budget enforcement,
    /// fairness rotation, and summary logging.
    /// </summary>
    public class APInvoiceSyncJob
    {
        private readonly Func<IReadOnlyList<TenantContext>> _tenantsProvider;
        private readonly Func<TenantContext, IAPInvoiceService> _serviceFactory;

        public APInvoiceSyncJob()
            : this(null, null)
        {
        }

        public APInvoiceSyncJob(
            Func<IReadOnlyList<TenantContext>> tenantsProvider = null,
            Func<TenantContext, IAPInvoiceService> serviceFactory = null)
        {
            _tenantsProvider = tenantsProvider ?? (() => TenantRegistry.LoadTenants());
            _serviceFactory = serviceFactory ?? (tenant => new TaxillaSyncManager(tenant));
        }

        public class TenantExecutionSummary
        {
            public string TenantId { get; set; }
            public string CompanyDb { get; set; }
            public string Status { get; set; }
            public long DurationMs { get; set; }
            public string Message { get; set; }
            public Exception Exception { get; set; }
            public string Stage { get; set; }
        }

        [DisableConcurrentExecution(timeoutInSeconds: 0)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncAllIncomingDocuments()
        {
            var totalJobSw = Stopwatch.StartNew();
            var pauseSw = Stopwatch.StartNew();
            string dbTag = TenXLogger.DatabaseTag;
            string connStr = ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            bool isPaused = (!string.IsNullOrWhiteSpace(connStr) && SyncControlService.IsPaused(connStr)) || ServiceStateManager.IsStopped();
            pauseSw.Stop();
            long pauseCheckMs = pauseSw.ElapsedMilliseconds;

            if (isPaused)
            {
                TenXLogger.Warn("Hangfire", "-", "-", "-", "JOB_PAUSED", $"[DATABASE: {dbTag}] SKIPPED - sync paused/stopped by administrator via SyncControl.");
                totalJobSw.Stop();
                TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                    $"pauseCheckMs={pauseCheckMs}, lockAcquireMs=0, lockReleaseMs=0, finalizationMs=0, totalJobMs={totalJobSw.ElapsedMilliseconds}");
                return;
            }

            IReadOnlyList<TenantContext> rawTenants = _tenantsProvider();
            if (rawTenants == null || rawTenants.Count == 0)
            {
                totalJobSw.Stop();
                TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                    $"pauseCheckMs={pauseCheckMs}, lockAcquireMs=0, lockReleaseMs=0, finalizationMs=0, totalJobMs={totalJobSw.ElapsedMilliseconds}");
                TenXLogger.Error("Hangfire", "-", "-", "-", "JOB_NO_TENANTS", "No tenants loaded for AP sync; configuration invalid or empty.");
                throw new InvalidOperationException("AP sync failed: No valid tenants configured or tenants.config failed to parse.");
            }

            int cycleBudgetSeconds = Startup.GetEffectiveCycleBudgetSeconds();
            int cycleTimeoutSec = TenantCycleLock.CalculateTimeoutSeconds(rawTenants, cycleBudgetSeconds);
            string lockKey = "ap-invoice-sync:" + dbTag;

            var lockAcquireSw = Stopwatch.StartNew();
            var cycleLock = new TenantCycleLock(lockKey, cycleTimeoutSec);
            bool lockAcquired = cycleLock.TryAcquire();
            lockAcquireSw.Stop();
            long lockAcquireMs = lockAcquireSw.ElapsedMilliseconds;

            if (!lockAcquired)
            {
                var elapsedRunning = TenantCycleLock.GetRunningCycleElapsed(lockKey);
                cycleLock.Dispose();
                totalJobSw.Stop();
                TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                    $"pauseCheckMs={pauseCheckMs}, lockAcquireMs={lockAcquireMs}, lockReleaseMs=0, finalizationMs=0, totalJobMs={totalJobSw.ElapsedMilliseconds}");
                TenXLogger.Warn("Hangfire", "-", "-", "-", "CYCLE_SKIPPED",
                    $"CYCLE_SKIPPED reason=previous_running | [AP-Invoice-Sync] [DATABASE: {dbTag}] previous run still in progress (running for {elapsedRunning.TotalSeconds:F1}s). Lock timeout is {cycleTimeoutSec}s.");
                return;
            }

            // Apply fairness rotation
            int usedStartIndex;
            List<TenantContext> tenants = TenantRotationManager.GetRotatedTenants("AP", rawTenants, out usedStartIndex);

            bool stopOnFirstError = false;
            string stopOnErrorCfg = ConfigurationManager.AppSettings["TenantStopOnFirstError"];
            if (!string.IsNullOrWhiteSpace(stopOnErrorCfg) && bool.TryParse(stopOnErrorCfg, out bool parsedStop))
            {
                stopOnFirstError = parsedStop;
            }

            var cycleSw = Stopwatch.StartNew();
            var summaries = new List<TenantExecutionSummary>();
            long lockReleaseMs = 0;
            int enabledCount = tenants.Count(t => t.Enabled);
            int processedCount = 0;

            try
            {
                TenXLogger.Info("Hangfire", "-", "-", "-", "CYCLE_START",
                    $"Starting AP invoice sync cycle for {enabledCount} enabled tenants (startIndex={usedStartIndex}, budget={cycleBudgetSeconds}s, lockTimeout={cycleTimeoutSec}s).");

                for (int i = 0; i < tenants.Count; i++)
                {
                    TenantContext tenant = tenants[i];

                    // Check if operator pressed STOP on dashboard
                    if (ServiceStateManager.IsStopped())
                    {
                        TenXLogger.Info("Hangfire", "-", "-", "-", "SERVICE_STOPPED_COMPLETED",
                            "Graceful stop: operator pressed STOP; stopping AP sync cycle.");
                        break;
                    }

                    if (!tenant.Enabled)
                    {
                        summaries.Add(new TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "DISABLED",
                            DurationMs = 0,
                            Message = "Tenant disabled in configuration"
                        });
                        continue;
                    }

                    // Check readiness from load-time configuration validation
                    if (!tenant.IsReady)
                    {
                        summaries.Add(new TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "NOT READY",
                            Stage = "Readiness",
                            DurationMs = 0,
                            Message = tenant.NotReadyReason ?? "Tenant configuration missing or invalid"
                        });
                        processedCount++;
                        continue;
                    }

                    // Cooperative Deadline Check before starting this tenant
                    double elapsedCycleSec = cycleSw.Elapsed.TotalSeconds;
                    if (elapsedCycleSec >= cycleBudgetSeconds)
                    {
                        var notReached = tenants.Skip(i).Where(t => t.Enabled).Select(t => t.Id).ToList();
                        TenXLogger.Warn("Hangfire", "-", "-", "-", "CYCLE_DEADLINE",
                            $"Cycle budget of {cycleBudgetSeconds}s reached after {elapsedCycleSec:F1}s. Stopping cycle. Tenants not reached in this cycle: [{string.Join(", ", notReached)}].");

                        foreach (var rem in tenants.Skip(i).Where(t => t.Enabled))
                        {
                            summaries.Add(new TenantExecutionSummary
                            {
                                TenantId = rem.Id,
                                CompanyDb = rem.CompanyDb,
                                Status = "NOT REACHED",
                                Stage = "Deadline",
                                DurationMs = 0,
                                Message = $"Cycle budget of {cycleBudgetSeconds}s reached before tenant could execute."
                            });
                        }
                        break;
                    }

                    if (tenant.HasPlaceholderCredentials)
                    {
                        TenXLogger.Error("TenantRegistry", tenant.Id, "-", "-", "TENANT_CONFIG_ERROR",
                            $"Tenant '{tenant.Id}' is enabled but contains placeholder credentials ('CHANGE_ME'). Skipping unconfigured tenant.");
                        summaries.Add(new TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "NOT CONFIGURED",
                            Stage = "Configuration",
                            DurationMs = 0,
                            Message = "Tenant contains placeholder credentials ('CHANGE_ME')"
                        });
                        processedCount++;
                        continue;
                    }

                    // Check per-tenant administrative pause
                    if (!string.IsNullOrWhiteSpace(connStr) && SyncControlService.IsTenantPaused(connStr, tenant.Id))
                    {
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_PAUSED",
                            $"Tenant '{tenant.Id}' sync is paused by administrator via SyncControl.");
                        summaries.Add(new TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "PAUSED",
                            Stage = "Control",
                            DurationMs = 0,
                            Message = "Tenant sync paused by administrator"
                        });
                        processedCount++;
                        continue;
                    }

                    if (TenantFailureTracker.ShouldSkipTenant(tenant.Id, out string skipMessage))
                    {
                        Exception backoffEx = TenantFailureTracker.GetLastException(tenant.Id);
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_BACKOFF_SKIP", $"Tenant '{tenant.Id}' {skipMessage}");
                        summaries.Add(new TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "BACKOFF",
                            Stage = "Backoff",
                            Exception = backoffEx,
                            DurationMs = 0,
                            Message = skipMessage
                        });
                        processedCount++;
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    string status = "UNKNOWN";
                    string message = "";
                    string summaryStage = null;
                    Exception summaryEx = null;

                    TenantContext.Current = tenant;
                    TenXLogger.Info("Hangfire", tenant.Id, "-", "-", "TENANT_START",
                        $"[DATABASE: {tenant.SafeDb}] [TENANT: {tenant.Id}] Starting AP sync processing.");
                    TenXLogger.Info("Hangfire", tenant.Id, "-", "-", "AP_PARTY_MODE", $"AP_PARTY_MODE tenant={tenant.Id} mode=no_swap");
                    try
                    {
                        // Per-tenant cap: min(configuredTimeout, remainingBudget)
                        int defaultTimeoutSec = TenantRegistry.GetTenantTimeoutSeconds();
                        int tenantTimeoutSec = tenant.TimeoutMinutes > 0 ? tenant.TimeoutMinutes * 60 : defaultTimeoutSec;
                        int remainingBudgetSec = Math.Max(1, (int)(cycleBudgetSeconds - cycleSw.Elapsed.TotalSeconds));
                        int effectiveTimeoutSec = Math.Min(tenantTimeoutSec, remainingBudgetSec);

                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(effectiveTimeoutSec)))
                        {
                            var service = _serviceFactory(tenant);
                            if (service == null)
                            {
                                status = "SUCCESS";
                                message = "No service configured";
                            }
                            else
                            {
                                string result = service.SyncAllIncomingDocuments(cts.Token);
                                tSw.Stop();

                                message = result;

                                Exception tenantEx = null;
                                string diagStage = null;
                                if (service is IDiagnosticAPInvoiceService diagService)
                                {
                                    tenantEx = diagService.LastException;
                                    diagStage = diagService.LastFailureStage;
                                }

                                if (cts.IsCancellationRequested)
                                {
                                    bool partialSuccess = result != null && result.StartsWith("[SUCCESS]", StringComparison.OrdinalIgnoreCase);
                                    if (partialSuccess)
                                    {
                                        status = "WARNING";
                                        summaryStage = "Timeout";
                                        message = $"TENANT_TIMEOUT_COOPERATIVE tenant={tenant.Id} - Reached timeout cap of {effectiveTimeoutSec}s (remaining cycle budget: {remainingBudgetSec}s); completed batch stopped cooperatively. " + result;
                                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                                    }
                                    else
                                    {
                                        status = "TIMEOUT";
                                        summaryStage = "Timeout";
                                        message = $"TENANT_TIMEOUT tenant={tenant.Id} - Exceeded timeout cap of {effectiveTimeoutSec}s (remaining cycle budget: {remainingBudgetSec}s); current document completed and sync stopped cooperatively. " + result;
                                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                                        summaryEx = new TimeoutException(message);
                                        TenantFailureTracker.RecordFailure(tenant.Id, summaryEx, "AP_SYNC");
                                    }
                                }
                                else if (result != null && result.StartsWith("[ERROR]", StringComparison.OrdinalIgnoreCase))
                                {
                                    status = "ERROR";
                                    summaryStage = diagStage ?? "SyncExecution";
                                    summaryEx = tenantEx ?? new Exception(result);
                                    TenantFailureTracker.RecordFailure(tenant.Id, summaryEx, "AP_SYNC");
                                }
                                else if (result != null && result.StartsWith("[SKIPPED]", StringComparison.OrdinalIgnoreCase))
                                {
                                    status = "SKIPPED";
                                    summaryStage = diagStage;
                                }
                                else if (result != null && result.StartsWith("[WARNING]", StringComparison.OrdinalIgnoreCase))
                                {
                                    status = "WARNING";
                                    summaryStage = diagStage;
                                }
                                else
                                {
                                    status = "SUCCESS";
                                    TenantFailureTracker.RecordSuccess(tenant.Id);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException oce)
                    {
                        tSw.Stop();
                        status = "TIMEOUT";
                        summaryStage = "Timeout";
                        summaryEx = oce;
                        message = $"TENANT_TIMEOUT tenant={tenant.Id} - Operation timed out/canceled cooperatively: {oce.Message}";
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                        TenantFailureTracker.RecordFailure(tenant.Id, oce, "AP_SYNC");
                    }
                    catch (AggregateException ae)
                    {
                        tSw.Stop();
                        status = "ERROR";
                        summaryStage = "SyncExecution";
                        Exception inner = ae.Flatten().InnerException ?? ae;
                        summaryEx = inner;
                        message = inner.Message;
                        TenantFailureTracker.RecordFailure(tenant.Id, inner, "AP_SYNC");
                    }
                    catch (Exception ex)
                    {
                        tSw.Stop();
                        status = "ERROR";
                        summaryStage = "SyncExecution";
                        summaryEx = ex;
                        message = ex.Message;
                        TenantFailureTracker.RecordFailure(tenant.Id, ex, "AP_SYNC");
                    }
                    finally
                    {
                        TenantContext.Current = null;
                    }

                    processedCount++;
                    summaries.Add(new TenantExecutionSummary
                    {
                        TenantId = tenant.Id,
                        CompanyDb = tenant.CompanyDb,
                        Status = status,
                        DurationMs = tSw.ElapsedMilliseconds,
                        Stage = summaryStage,
                        Exception = summaryEx,
                        Message = message
                    });

                    TenXLogger.Info("Hangfire", tenant.Id, "-", "-", "TENANT_END",
                        $"[DATABASE: {tenant.SafeDb}] [TENANT: {tenant.Id}] Finished AP sync processing. Status: {status}, Stage: {summaryStage ?? "-"}, Duration: {tSw.ElapsedMilliseconds}ms, Message: {message}");

                    // Record run history for SyncControl status view
                    TenantRunHistoryTracker.RecordRun(tenant.Id, "AP", status, tSw.ElapsedMilliseconds, message);

                    // Write per-tenant dashboard log
                    try
                    {
                        string dashboardLogPath = tenant.ResolveDashboardLogFilePath();
                        string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        string logLine = $"[{timestamp}] [DATABASE: {tenant.SafeDb}] [STATUS: {status}] {message}{Environment.NewLine}";
                        File.AppendAllText(dashboardLogPath, logLine);
                    }
                    catch (Exception logEx)
                    {
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "LOG_FAIL", $"Failed writing tenant dashboard log: {logEx.Message}");
                    }

                    if (stopOnFirstError && status == "ERROR")
                    {
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "CYCLE_ABORT",
                            $"TenantStopOnFirstError is true; stopping cycle after tenant '{tenant.Id}' failed.");
                        break;
                    }
                }

                cycleSw.Stop();

                // Update rotation manager with how many tenants were processed
                TenantRotationManager.RecordCycleCompletion("AP", processedCount, enabledCount);

                // Log cycle summary table
                string summaryTable = FormatSummaryTable("AP Sync Cycle", summaries, cycleSw.ElapsedMilliseconds);
                TenXLogger.Info("Hangfire", "-", "-", "-", "CYCLE_END", summaryTable);
            }
            finally
            {
                var lockReleaseSw = Stopwatch.StartNew();
                cycleLock.Dispose();
                lockReleaseSw.Stop();
                lockReleaseMs = lockReleaseSw.ElapsedMilliseconds;
            }

            var finalizationSw = Stopwatch.StartNew();
            var activeSummaries = summaries.Where(s => s.Status != "DISABLED").ToList();
            bool hasSuccess = activeSummaries.Any(s => s.Status == "SUCCESS" || s.Status == "WARNING");
            bool allFailed = activeSummaries.Count > 0 && activeSummaries.All(s => 
                s.Status == "ERROR" || 
                s.Status == "FAILED" || 
                s.Status == "TIMEOUT" || 
                s.Status == "BACKOFF" || 
                s.Status == "NOT CONFIGURED");

            // Record cycle in HeartbeatTracker
            int okCount = summaries.Count(s => s.Status == "SUCCESS");
            int failCount = summaries.Count(s => s.Status == "ERROR" || s.Status == "FAILED" || s.Status == "TIMEOUT");
            int skipCount = summaries.Count(s => s.Status == "SKIPPED" || s.Status == "BACKOFF" || s.Status == "PAUSED" || s.Status == "NOT REACHED");
            string cycleOverallResult = hasSuccess ? "OK" : (allFailed ? "FAILED" : "PARTIAL");
            HeartbeatTracker.RecordApCycleEnd(DateTime.UtcNow, cycleOverallResult, cycleSw.ElapsedMilliseconds, okCount, failCount, skipCount);

            finalizationSw.Stop();
            long finalizationMs = finalizationSw.ElapsedMilliseconds;
            totalJobSw.Stop();
            long totalJobMs = totalJobSw.ElapsedMilliseconds;

            TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                $"pauseCheckMs={pauseCheckMs}, lockAcquireMs={lockAcquireMs}, lockReleaseMs={lockReleaseMs}, finalizationMs={finalizationMs}, totalJobMs={totalJobMs}");

            if (!hasSuccess && allFailed)
            {
                var failedSummaries = activeSummaries.Where(s => 
                    s.Status == "ERROR" || 
                    s.Status == "FAILED" || 
                    s.Status == "TIMEOUT" || 
                    s.Status == "BACKOFF" || 
                    s.Status == "NOT CONFIGURED").ToList();

                int totalFailures = failedSummaries.Count;

                var sb = new StringBuilder();
                sb.AppendLine($"AP sync cycle failed: Every enabled tenant failed in this cycle (total failed: {totalFailures}).");
                sb.AppendLine("Tenant Failure Details:");
                foreach (var s in failedSummaries)
                {
                    string stagePart = !string.IsNullOrWhiteSpace(s.Stage) ? $" | Stage: {s.Stage}" : "";
                    string exPart = s.Exception != null 
                        ? $" | Exception: {s.Exception.GetType().FullName}: {s.Exception.Message}" 
                        : "";
                    sb.AppendLine($"  - Tenant '{s.TenantId}' (DB: '{s.CompanyDb}'{stagePart}) [{s.Status}]: {s.Message}{exPart}");
                }
                string detailedMessage = sb.ToString().TrimEnd();

                var failedExceptions = failedSummaries
                    .Where(s => s.Exception != null)
                    .Select(s => s.Exception)
                    .ToList();

                Exception inner = failedExceptions.Count == 1 
                    ? failedExceptions[0] 
                    : (failedExceptions.Count > 1 
                        ? new AggregateException("Multiple tenant failures occurred in this cycle.", failedExceptions) 
                        : null);

                TenXLogger.Error("Hangfire", "-", "-", "-", "CYCLE_FAILED", detailedMessage, inner);
                throw new InvalidOperationException(detailedMessage, inner);
            }
        }

        internal static string FormatSummaryTable(string title, List<TenantExecutionSummary> summaries, long totalMs)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{title} Summary (Total Elapsed: {totalMs} ms):");
            sb.AppendLine("Tenant ID   | Company DB          | Status   | Duration (ms) | Message");
            sb.AppendLine("------------|---------------------|----------|---------------|-----------------------------");
            foreach (var s in summaries)
            {
                string tId = (s.TenantId ?? "-").PadRight(11);
                string cDb = (s.CompanyDb ?? "-").PadRight(19);
                string st = (s.Status ?? "-").PadRight(8);
                string dur = s.DurationMs.ToString().PadRight(13);
                string msg = s.Message ?? string.Empty;
                if (msg.Length > 80) msg = msg.Substring(0, 77) + "...";
                sb.AppendLine($"{tId} | {cDb} | {st} | {dur} | {msg}");
            }
            return sb.ToString();
        }

        #region TronStride and Single Document Jobs

        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncAllIncomingDocuments(int? docEntry)
        {
            if (!docEntry.HasValue || docEntry.Value <= 0)
            {
                SyncAllIncomingDocuments();
                return;
            }

            try
            {
                IReadOnlyList<TenantContext> tenants = _tenantsProvider();
                var primaryTenant = tenants?.FirstOrDefault(t => t.Enabled && t.IsReady) ?? tenants?.FirstOrDefault();

                string routing;
                var prevContext = TenantContext.Current;
                if (primaryTenant != null) TenantContext.Current = primaryTenant;
                try
                {
                    routing = TronStrideSyncManager.GetRoutingType(docEntry.Value);
                    if (routing == "1")
                    {
                        var tronManager = new TronStrideSyncManager();
                        string res = tronManager.SyncSingleDocument(docEntry.Value);
                        AppendJobLog(res);
                        return;
                    }
                }
                finally
                {
                    TenantContext.Current = prevContext;
                }

                if (primaryTenant != null)
                {
                    var service = _serviceFactory(primaryTenant);
                    string res = service.SyncAllIncomingDocuments(docEntry);
                    AppendJobLog(res);
                }
                else
                {
                    AppendJobLog($"[WARNING] No active tenant found to execute Taxilla sync for DocEntry {docEntry.Value}.");
                }
            }
            catch (Exception ex)
            {
                AppendJobLog($"[HANGFIRE ERROR] Single document sync failed for DocEntry {docEntry}: {ex.Message}");
            }
        }

        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncTronStrideAPInvoices(string startDate = null, string endDate = null)
        {
            RunManualTronStrideForEnabledTenants("AP Invoice Sync", mgr => mgr.SyncAPInvoices(startDate, endDate));
        }

        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncTronStrideAPCreditMemos(string startDate = null, string endDate = null)
        {
            RunManualTronStrideForEnabledTenants("AP Credit Memo Sync", mgr => mgr.SyncAPCreditMemos(startDate, endDate));
        }

        [DisableConcurrentExecution(timeoutInSeconds: 1800)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncTronStrideARInvoices(string startDate = null, string endDate = null)
        {
            RunManualTronStrideForEnabledTenants("AR Invoices Sync", mgr => mgr.SyncARInvoices(startDate, endDate));
        }

        private void RunManualTronStrideForEnabledTenants(string label, Func<TronStrideSyncManager, string> action)
        {
            try
            {
                var tenants = _tenantsProvider()?
                    .Where(t => t != null && t.Enabled &&
                                (string.Equals(t.Provider, "TronStride", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(t.RoutingType, "1", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (tenants != null && tenants.Count > 0)
                {
                    foreach (var tenant in tenants)
                    {
                        var prev = TenantContext.Current;
                        TenantContext.Current = tenant;
                        try
                        {
                            string result = action(new TronStrideSyncManager());
                            AppendJobLog($"[{tenant.Id} / {tenant.CompanyDb}] {result}");
                        }
                        finally
                        {
                            TenantContext.Current = prev;
                        }
                    }
                    return;
                }

                string fallbackResult = action(new TronStrideSyncManager());
                AppendJobLog(fallbackResult);
            }
            catch (Exception ex)
            {
                AppendJobLog($"[HANGFIRE ERROR] TronStride {label} failed: {ex.Message}");
            }
        }

        private static void AppendJobLog(string message)
        {
            try
            {
                string baseDir = HostingEnvironment.MapPath("~/App_Data") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
                if (!Directory.Exists(baseDir)) Directory.CreateDirectory(baseDir);
                string path = Path.Combine(baseDir, "APInvoiceSyncLogs.txt");
                string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}";
                File.AppendAllText(path, entry);
            }
            catch { }
        }

        #endregion
    }
}
