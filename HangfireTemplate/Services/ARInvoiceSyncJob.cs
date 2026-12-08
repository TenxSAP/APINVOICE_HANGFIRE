using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hangfire;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Hangfire Recurring Job for AR Document Sync:
    /// Runs automatically on scheduled intervals (e.g., every 10 minutes, offset by 5m).
    /// Loops through all configured and enabled tenants where ArSyncEnabled == true,
    /// sequentially syncing pending A/R Invoices (OINV) and A/R Credit Memos (ORIN) to TNX_INV_UDO
    /// with cycle budget enforcement, fairness rotation, per-tenant caps, and summary logging.
    /// </summary>
    public class ARInvoiceSyncJob
    {
        private readonly Func<IReadOnlyList<TenantContext>> _tenantsProvider;
        private readonly Func<TenantContext, ARInvoiceSyncManager> _serviceFactory;
        private readonly Func<TenantContext, CancellationToken, string> _tronStrideArSyncFactory;

        public ARInvoiceSyncJob()
            : this(null, null, null)
        {
        }

        public ARInvoiceSyncJob(
            Func<IReadOnlyList<TenantContext>> tenantsProvider = null,
            Func<TenantContext, ARInvoiceSyncManager> serviceFactory = null)
            : this(tenantsProvider, serviceFactory, null)
        {
        }

        internal ARInvoiceSyncJob(
            Func<IReadOnlyList<TenantContext>> tenantsProvider,
            Func<TenantContext, ARInvoiceSyncManager> serviceFactory,
            Func<TenantContext, CancellationToken, string> tronStrideArSyncFactory)
        {
            _tenantsProvider = tenantsProvider ?? (() => TenantRegistry.LoadTenants());
            _serviceFactory = serviceFactory ?? (tenant => new ARInvoiceSyncManager(tenant));
            _tronStrideArSyncFactory = tronStrideArSyncFactory;
        }

        [DisableConcurrentExecution(timeoutInSeconds: 0)]
        [AutomaticRetry(Attempts = 0)]
        public void SyncAllArDocuments()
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
                TenXLogger.Warn("Hangfire", "-", "-", "-", "JOB_PAUSED", $"[DATABASE: {dbTag}] SKIPPED AR Sync - sync paused/stopped by administrator via SyncControl.");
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
                TenXLogger.Error("Hangfire", "-", "-", "-", "JOB_NO_TENANTS", "No tenants loaded for AR sync; configuration invalid or empty.");
                throw new InvalidOperationException("AR sync failed: No valid tenants configured or tenants.config failed to parse.");
            }

            var arTenants = rawTenants.Where(t => t.Enabled && t.ArSyncEnabled).ToList();
            if (arTenants.Count == 0)
            {
                totalJobSw.Stop();
                TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                    $"pauseCheckMs={pauseCheckMs}, lockAcquireMs=0, lockReleaseMs=0, finalizationMs=0, totalJobMs={totalJobSw.ElapsedMilliseconds}");
                TenXLogger.Info("Hangfire", "-", "-", "-", "AR_CYCLE", "No enabled tenants have ArSyncEnabled=true. Skipping AR cycle.");
                return;
            }

            int cycleBudgetSeconds = Startup.GetEffectiveCycleBudgetSeconds();
            int cycleTimeoutSec = TenantCycleLock.CalculateTimeoutSeconds(arTenants, cycleBudgetSeconds);
            string lockKey = "ar-invoice-sync:" + dbTag;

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
                    $"CYCLE_SKIPPED reason=previous_running | [AR-Invoice-Sync] [DATABASE: {dbTag}] previous AR run still in progress (running for {elapsedRunning.TotalSeconds:F1}s). Lock timeout is {cycleTimeoutSec}s.");
                return;
            }

            // Apply fairness rotation
            int usedStartIndex;
            List<TenantContext> tenants = TenantRotationManager.GetRotatedTenants("AR", arTenants, out usedStartIndex);

            bool stopOnFirstError = false;
            string stopOnErrorCfg = ConfigurationManager.AppSettings["TenantStopOnFirstError"];
            if (!string.IsNullOrWhiteSpace(stopOnErrorCfg) && bool.TryParse(stopOnErrorCfg, out bool parsedStop))
            {
                stopOnFirstError = parsedStop;
            }

            var cycleSw = Stopwatch.StartNew();
            var summaries = new List<APInvoiceSyncJob.TenantExecutionSummary>();
            long lockReleaseMs = 0;
            int enabledCount = tenants.Count;
            int processedCount = 0;

            try
            {
                TenXLogger.Info("Hangfire", "-", "-", "-", "CYCLE_START",
                    $"Starting AR invoice sync cycle for {enabledCount} AR-enabled tenants (startIndex={usedStartIndex}, budget={cycleBudgetSeconds}s, lockTimeout={cycleTimeoutSec}s).");

                for (int i = 0; i < tenants.Count; i++)
                {
                    TenantContext tenant = tenants[i];

                    // Check if operator pressed STOP on dashboard
                    if (ServiceStateManager.IsStopped())
                    {
                        TenXLogger.Info("Hangfire", "-", "-", "-", "SERVICE_STOPPED_COMPLETED",
                            "Graceful stop: operator pressed STOP; stopping AR sync cycle.");
                        break;
                    }

                    if (!tenant.IsReady)
                    {
                        summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "NOT READY",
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
                        var notReached = tenants.Skip(i).Select(t => t.Id).ToList();
                        TenXLogger.Warn("Hangfire", "-", "-", "-", "CYCLE_DEADLINE",
                            $"Cycle budget of {cycleBudgetSeconds}s reached after {elapsedCycleSec:F1}s. Stopping AR cycle. Tenants not reached in this cycle: [{string.Join(", ", notReached)}].");

                        foreach (var rem in tenants.Skip(i))
                        {
                            summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                            {
                                TenantId = rem.Id,
                                CompanyDb = rem.CompanyDb,
                                Status = "NOT REACHED",
                                DurationMs = 0,
                                Message = $"Cycle budget of {cycleBudgetSeconds}s reached before tenant could execute."
                            });
                        }
                        break;
                    }

                    if (tenant.HasPlaceholderCredentials)
                    {
                        TenXLogger.Error("TenantRegistry", tenant.Id, "-", "-", "TENANT_CONFIG_ERROR",
                            $"Tenant '{tenant.Id}' is enabled for AR sync but contains placeholder credentials ('CHANGE_ME'). Skipping unconfigured tenant.");
                        summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "NOT CONFIGURED",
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
                        summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "PAUSED",
                            DurationMs = 0,
                            Message = "Tenant sync paused by administrator"
                        });
                        processedCount++;
                        continue;
                    }

                    if (TenantFailureTracker.ShouldSkipTenant(tenant.Id, out string skipMessage))
                    {
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_BACKOFF_SKIP", $"Tenant '{tenant.Id}' {skipMessage}");
                        summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                        {
                            TenantId = tenant.Id,
                            CompanyDb = tenant.CompanyDb,
                            Status = "BACKOFF",
                            DurationMs = 0,
                            Message = skipMessage
                        });
                        processedCount++;
                        continue;
                    }

                    var tSw = Stopwatch.StartNew();
                    string status = "UNKNOWN";
                    string message = "";

                    TenantContext.Current = tenant;
                    try
                    {
                        // Per-tenant cap: min(configuredTimeout, remainingBudget)
                        int defaultTimeoutSec = TenantRegistry.GetTenantTimeoutSeconds();
                        int tenantTimeoutSec = tenant.TimeoutMinutes > 0 ? tenant.TimeoutMinutes * 60 : defaultTimeoutSec;
                        int remainingBudgetSec = Math.Max(1, (int)(cycleBudgetSeconds - cycleSw.Elapsed.TotalSeconds));
                        int effectiveTimeoutSec = Math.Min(tenantTimeoutSec, remainingBudgetSec);

                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(effectiveTimeoutSec)))
                        {
                            bool isTronStrideTenant = string.Equals(TronStrideSyncManager.GetRoutingType(null), "1", StringComparison.Ordinal);
                            var service = isTronStrideTenant ? null : _serviceFactory(tenant);

                            if (service == null && !isTronStrideTenant)
                            {
                                status = "SUCCESS";
                                message = "No service configured";
                            }
                            else
                            {
                                string result = (!isTronStrideTenant && service != null)
                                    ? service.SyncAllArDocuments(cts.Token)
                                    : null;
                                string tronResult = null;
                                if (isTronStrideTenant && !cts.IsCancellationRequested)
                                {
                                    tronResult = _tronStrideArSyncFactory != null
                                        ? _tronStrideArSyncFactory(tenant, cts.Token)
                                        : new TronStrideSyncManager().SyncARInvoices(null, null, cts.Token);
                                }
                                tSw.Stop();

                                bool arFailed = result != null && (result.StartsWith("ABORTED", StringComparison.OrdinalIgnoreCase) || result.StartsWith("FAILED", StringComparison.OrdinalIgnoreCase));
                                bool arNotReady = result != null && result.StartsWith("NOT_READY", StringComparison.OrdinalIgnoreCase);
                                bool tronFailed = tronResult != null && tronResult.StartsWith("[ERROR]", StringComparison.OrdinalIgnoreCase);

                                message = string.IsNullOrEmpty(tronResult)
                                    ? result
                                    : (string.IsNullOrEmpty(result) ? tronResult : $"{result} | TronStride: {tronResult}");

                                if (cts.IsCancellationRequested)
                                {
                                    bool partialSuccess = !arFailed && !tronFailed &&
                                        ((tronResult != null && tronResult.StartsWith("[SUCCESS]", StringComparison.OrdinalIgnoreCase)) ||
                                         (result != null && result.StartsWith("AR Sync Run completed", StringComparison.OrdinalIgnoreCase)));
                                    if (partialSuccess)
                                    {
                                        status = "WARNING";
                                        message = $"TENANT_TIMEOUT_COOPERATIVE tenant={tenant.Id} - Reached timeout cap of {effectiveTimeoutSec}s (remaining cycle budget: {remainingBudgetSec}s); completed batch stopped cooperatively. " + message;
                                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                                    }
                                    else
                                    {
                                        status = "TIMEOUT";
                                        message = $"TENANT_TIMEOUT tenant={tenant.Id} - Exceeded timeout cap of {effectiveTimeoutSec}s (remaining cycle budget: {remainingBudgetSec}s); current document completed and AR sync stopped cooperatively. " + message;
                                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                                        TenantFailureTracker.RecordFailure(tenant.Id, new TimeoutException(message), "AR_SYNC");
                                    }
                                }
                                else if (arFailed || tronFailed)
                                {
                                    status = "ERROR";
                                    TenantFailureTracker.RecordFailure(tenant.Id, new Exception(message), "AR_SYNC");
                                }
                                else if (arNotReady && string.IsNullOrEmpty(tronResult))
                                {
                                    status = "SKIPPED";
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
                        message = $"TENANT_TIMEOUT tenant={tenant.Id} - Operation timed out/canceled cooperatively: {oce.Message}";
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "TENANT_TIMEOUT", message);
                        TenantFailureTracker.RecordFailure(tenant.Id, oce, "AR_SYNC");
                    }
                    catch (AggregateException ae)
                    {
                        tSw.Stop();
                        status = "ERROR";
                        Exception inner = ae.Flatten().InnerException ?? ae;
                        message = inner.Message;
                        TenantFailureTracker.RecordFailure(tenant.Id, inner, "AR_SYNC");
                    }
                    catch (Exception ex)
                    {
                        tSw.Stop();
                        status = "ERROR";
                        message = ex.Message;
                        TenantFailureTracker.RecordFailure(tenant.Id, ex, "AR_SYNC");
                    }
                    finally
                    {
                        TenantContext.Current = null;
                    }

                    processedCount++;
                    summaries.Add(new APInvoiceSyncJob.TenantExecutionSummary
                    {
                        TenantId = tenant.Id,
                        CompanyDb = tenant.CompanyDb,
                        Status = status,
                        DurationMs = tSw.ElapsedMilliseconds,
                        Message = message
                    });

                    // Record run history for SyncControl status view
                    TenantRunHistoryTracker.RecordRun(tenant.Id, "AR", status, tSw.ElapsedMilliseconds, message);

                    if (stopOnFirstError && status == "ERROR")
                    {
                        TenXLogger.Warn("Hangfire", tenant.Id, "-", "-", "CYCLE_ABORT",
                            $"TenantStopOnFirstError is true; stopping AR cycle after tenant '{tenant.Id}' failed.");
                        break;
                    }
                }

                cycleSw.Stop();

                // Update rotation manager with how many tenants were processed
                TenantRotationManager.RecordCycleCompletion("AR", processedCount, enabledCount);

                string summaryTable = APInvoiceSyncJob.FormatSummaryTable("AR Sync Cycle", summaries, cycleSw.ElapsedMilliseconds);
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
            HeartbeatTracker.RecordArCycleEnd(DateTime.UtcNow, cycleOverallResult, cycleSw.ElapsedMilliseconds, okCount, failCount, skipCount);

            finalizationSw.Stop();
            long finalizationMs = finalizationSw.ElapsedMilliseconds;
            totalJobSw.Stop();
            long totalJobMs = totalJobSw.ElapsedMilliseconds;

            TenXLogger.Info("Hangfire", "-", "-", "-", "JOB_OVERHEAD",
                $"pauseCheckMs={pauseCheckMs}, lockAcquireMs={lockAcquireMs}, lockReleaseMs={lockReleaseMs}, finalizationMs={finalizationMs}, totalJobMs={totalJobMs}");

            if (!hasSuccess && allFailed)
            {
                int totalFailures = activeSummaries.Count(s => 
                    s.Status == "ERROR" || 
                    s.Status == "FAILED" || 
                    s.Status == "TIMEOUT" || 
                    s.Status == "BACKOFF" || 
                    s.Status == "NOT CONFIGURED");
                throw new InvalidOperationException($"AR sync cycle failed: Every AR-enabled tenant failed in this cycle (total failed: {totalFailures}).");
            }
        }
    }
}
