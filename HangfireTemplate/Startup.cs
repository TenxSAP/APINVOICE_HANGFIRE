using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data.SqlClient;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Hosting;
using Hangfire;
using Hangfire.Dashboard;
using Hangfire.Logging;
using Hangfire.SqlServer;
using Hangfire.Storage;
using HangfireTemplate.Config;
using HangfireTemplate.Services;
using Microsoft.Owin;
using Owin;

[assembly: OwinStartup(typeof(HangfireTemplate.Startup))]

namespace HangfireTemplate
{
    public class Startup
    {
        public const string RecurringJobId = "sync-all-incoming-ap-documents";
        public const string ArRecurringJobId = "sync-all-ar-documents";
        public const string CronExpression = "*/10 * * * *";

        public const string DefaultApCronSchedule = "*/10 * * * *";
        public const string DefaultArCronSchedule = "5-59/10 * * * *";
        public const int DefaultCycleBudgetSeconds = 540;

        private static Timer _heartbeatTimer;
        private static int _exceptionHooksRegistered;

        public static int GetEffectiveSyncIntervalMinutes()
        {
            return TenantRegistry.GetSyncIntervalMinutes();
        }

        public static string GetEffectiveApSchedule()
        {
            string cfg = ConfigurationManager.AppSettings["APInvoiceSyncSchedule"];
            if (!string.IsNullOrWhiteSpace(cfg)) return cfg.Trim();
            int interval = GetEffectiveSyncIntervalMinutes();
            return $"*/{interval} * * * *";
        }

        public static string GetEffectiveArSchedule()
        {
            string cfg = ConfigurationManager.AppSettings["ARInvoiceSyncSchedule"];
            if (!string.IsNullOrWhiteSpace(cfg)) return cfg.Trim();
            int interval = GetEffectiveSyncIntervalMinutes();
            int offset = Math.Max(1, interval / 2);
            return $"{offset}-59/{interval} * * * *";
        }

        public static int GetEffectiveCycleBudgetSeconds()
        {
            string cfg = ConfigurationManager.AppSettings["CycleBudgetSeconds"];
            if (int.TryParse(cfg, out int val) && val > 0)
            {
                return val;
            }
            return DefaultCycleBudgetSeconds;
        }

        public static bool GetLogDuplicateSkipDetail()
        {
            string cfg = ConfigurationManager.AppSettings["LogDuplicateSkipDetail"];
            if (bool.TryParse(cfg, out bool val))
            {
                return val;
            }
            return true;
        }

        public void Configuration(IAppBuilder app)
        {
            // 1. Get SQL Server Connection String from Web.config and derive DatabaseTag BEFORE any logging
            string connectionString = ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString ?? string.Empty;
            string dbTag = "UNKNOWN";
            try
            {
                var scsb = new SqlConnectionStringBuilder(connectionString);
                dbTag = !string.IsNullOrWhiteSpace(scsb.InitialCatalog) ? scsb.InitialCatalog : "UNKNOWN";
            }
            catch
            {
                dbTag = "UNKNOWN";
            }
            TenXLogger.DatabaseTag = dbTag;

            // 0. Route Hangfire internal logs and job lifecycle events to C:\10XLogs\Hangfire
            LogProvider.SetCurrentLogProvider(new TenXHangfireLogProvider());
            GlobalJobFilters.Filters.Add(new TenXHangfireJobFilter());
            RegisterGlobalExceptionLogging();

            // Step 2 & 6: Log Effective Schedule Configurations
            string apSched = GetEffectiveApSchedule();
            string arSched = GetEffectiveArSchedule();
            int budgetSec = GetEffectiveCycleBudgetSeconds();
            bool logDupDetail = GetLogDuplicateSkipDetail();
            TenXLogger.Info("Hangfire", "-", "-", "-", "SCHEDULE_CONFIG",
                $"Effective schedules: AP='{apSched}', AR='{arSched}', Budget={budgetSec}s, LogDuplicateSkipDetail={logDupDetail}");

            // Step 6: Startup Resilience: Probe SQL Server connection before initializing Hangfire storage
            if (TestSqlConnection(connectionString, out Exception sqlEx))
            {
                InitializeHangfireServer(app, connectionString, dbTag, registerDashboard: true);
            }
            else
            {
                string errMsg = sqlEx?.Message ?? "Connection probe failed";
                TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_WAIT",
                    $"SQL Server storage not ready ({errMsg}); launching background resilience retry loop...");
                Task.Run(() => StartStorageResilienceLoop(app, connectionString, dbTag));
            }

            // 6. Log OWIN shutdown when app pool recycles or stops
            object tokenObj;
            if (app.Properties != null && app.Properties.TryGetValue("host.OnAppDisposing", out tokenObj) && tokenObj is CancellationToken ct)
            {
                ct.Register(() =>
                {
                    string reason = "OWIN host.OnAppDisposing";
                    try { reason += $" ({HostingEnvironment.ShutdownReason})"; } catch { }
                    _heartbeatTimer?.Dispose();
                    TenXLogger.Warn("Hangfire", "-", "-", "-", "SHUTDOWN_REQUESTED", $"Application stopping: {reason} | dbTag={dbTag}");
                });
            }
        }

        private static void RegisterGlobalExceptionLogging()
        {
            if (Interlocked.Exchange(ref _exceptionHooksRegistered, 1) != 0) return;

            AppDomain.CurrentDomain.UnhandledException += (sender, args) =>
            {
                try
                {
                    var ex = args?.ExceptionObject as Exception;
                    string msg = ex != null ? ex.Message : (args?.ExceptionObject?.ToString() ?? "Unknown unhandled exception");
                    TenXLogger.Fatal("Hangfire", "-", "-", "-", "APP_UNHANDLED_EXCEPTION",
                        $"AppDomain unhandled exception (isTerminating={args?.IsTerminating}): {msg}", ex);
                }
                catch { }
            };

            TaskScheduler.UnobservedTaskException += (sender, args) =>
            {
                try
                {
                    TenXLogger.Error("Hangfire", "-", "-", "-", "UNOBSERVED_TASK_EXCEPTION",
                        $"Unobserved background task exception: {args?.Exception?.Message}", args?.Exception);
                }
                catch { }
            };
        }

        private static bool TestSqlConnection(string connStr, out Exception error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(connStr)) return false;
            try
            {
                using (var conn = new SqlConnection(connStr))
                {
                    conn.Open();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT 1";
                        cmd.CommandTimeout = 5;
                        cmd.ExecuteScalar();
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                return false;
            }
        }

        private static async Task StartStorageResilienceLoop(IAppBuilder app, string connectionString, string dbTag)
        {
            int[] backoffSeconds = new int[] { 5, 10, 30, 60 };
            int attempt = 0;

            while (true)
            {
                attempt++;
                int delaySec = backoffSeconds[Math.Min(attempt - 1, backoffSeconds.Length - 1)];
                await Task.Delay(TimeSpan.FromSeconds(delaySec)).ConfigureAwait(false);

                if (TestSqlConnection(connectionString, out Exception probeEx))
                {
                    TenXLogger.Info("Hangfire", "-", "-", "-", "STORAGE_READY",
                        $"SQL Server storage connected successfully after {attempt} attempts. Starting Hangfire server...");
                    InitializeHangfireServer(app, connectionString, dbTag, registerDashboard: false);
                    break;
                }
                else
                {
                    string errMsg = probeEx?.Message ?? "Unreachable";
                    TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_WAIT",
                        $"SQL Server storage not ready (attempt {attempt}, error: {errMsg}); retrying in {delaySec}s...");
                }
            }
        }

        public static async Task<bool> RunStorageResilienceRetryLoopAsync(
            Func<bool> connectionProbe,
            Action onConnected,
            Action<string, int> onWait,
            CancellationToken token,
            int maxAttempts = 5)
        {
            int[] backoff = new int[] { 5, 10, 30, 60 };
            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                if (token.IsCancellationRequested) return false;
                if (connectionProbe())
                {
                    onConnected?.Invoke();
                    return true;
                }
                int delay = backoff[Math.Min(attempt - 1, backoff.Length - 1)];
                onWait?.Invoke($"Attempt {attempt} failed", delay);
                await Task.Delay(10, token).ConfigureAwait(false); // short delay in test mode
            }
            return false;
        }

        private static void InitializeHangfireServer(IAppBuilder app, string connectionString, string dbTag, bool registerDashboard = true)
        {
            try
            {
                // 2. Configure Hangfire to store jobs in SQL Server with robust queue polling & batching options
                var sqlOptions = new SqlServerStorageOptions
                {
                    QueuePollInterval = TimeSpan.FromSeconds(15),
                    CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                    SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5)
                };
                GlobalConfiguration.Configuration
                    .UseSqlServerStorage(connectionString, sqlOptions);

                // Measure Hangfire storage latency in background without blocking startup
                if (!string.IsNullOrWhiteSpace(connectionString))
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            var latencies = new List<long>();
                            using (var conn = new SqlConnection(connectionString))
                            {
                                conn.Open();
                                for (int i = 0; i < 3; i++)
                                {
                                    var sw = Stopwatch.StartNew();
                                    using (var cmd = conn.CreateCommand())
                                    {
                                        cmd.CommandText = "SELECT 1";
                                        cmd.ExecuteScalar();
                                    }
                                    sw.Stop();
                                    latencies.Add(sw.ElapsedMilliseconds);
                                }
                            }

                            if (latencies.Count > 0)
                            {
                                long min = latencies.Min();
                                long max = latencies.Max();
                                double avg = latencies.Average();
                                TenXLogger.Info("Hangfire", "-", "-", "-", "STORAGE_LATENCY",
                                    $"min={min}ms, avg={avg:F1}ms, max={max}ms (sampled 3 roundtrips to Hangfire storage)");

                                if (avg > 300.0)
                                {
                                    TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_LATENCY_WARN",
                                        $"High Hangfire storage latency detected (avg={avg:F1}ms > 300ms). For optimal performance, a local SQL Server is recommended for Hangfire job storage.");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_LATENCY_FAIL", $"Failed sampling storage latency: {ex.Message}");
                        }
                    });
                }

                // 2b. Add Live Navigation link to Hangfire Dashboard
                try
                {
                    NavigationMenu.Items.Add(page =>
                    {
                        string conn = ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
                        bool paused = !string.IsNullOrWhiteSpace(conn) && SyncControlService.IsPaused(conn);
                        string label = paused ? "AP Sync: PAUSED" : "AP Sync: RUNNING";
                        string vpath = HostingEnvironment.ApplicationVirtualPath ?? "/";
                        if (!vpath.EndsWith("/")) vpath += "/";
                        return new MenuItem(label, vpath + "Home/SyncControl");
                    });
                }
                catch { }

                // 3. Enable Hangfire Dashboard at http://localhost:PORT/hangfire (only during synchronous OWIN startup)
                if (registerDashboard && app != null)
                {
                    app.UseHangfireDashboard("/hangfire");
                }

                // 4. Start Background Job Processing Server with deterministic server identity
                int pid = Process.GetCurrentProcess().Id;
                string machineName = Environment.MachineName;
                string serverName = $"{machineName}:{dbTag}:{pid}";

                int workerCount = 4;
                string workerCfg = ConfigurationManager.AppSettings["HangfireWorkerCount"];
                if (!string.IsNullOrWhiteSpace(workerCfg) && int.TryParse(workerCfg, out int parsedWorkers))
                {
                    workerCount = Math.Max(1, Math.Min(20, parsedWorkers));
                }

                var serverOptions = new BackgroundJobServerOptions
                {
                    ServerName = serverName,
                    WorkerCount = workerCount,
                    ShutdownTimeout = TimeSpan.FromSeconds(15)
                };

                var bgServer = new BackgroundJobServer(serverOptions);
                HangfireAppLifecycleManager.Register(bgServer);

                // Ensure sync control table exists in Hangfire SQL database
                SyncControlService.EnsureSchema(connectionString);
                var serviceState = ServiceStateManager.GetState();
                bool isOperatorStopped = string.Equals(serviceState.DesiredState, "stopped", StringComparison.OrdinalIgnoreCase);
                bool isPaused = (!string.IsNullOrWhiteSpace(connectionString) && SyncControlService.IsPaused(connectionString)) || isOperatorStopped;

                string apSchedule = GetEffectiveApSchedule();
                string arSchedule = GetEffectiveArSchedule();

                // 5. RECURRING JOB: Sync all incoming Peppol AP documents (only if NOT paused / stopped)
                if (!isPaused)
                {
                    try
                    {
                        RecurringJob.AddOrUpdate<APInvoiceSyncJob>(
                            RecurringJobId,
                            job => job.SyncAllIncomingDocuments(),
                            apSchedule
                        );
                        TenXLogger.Info("Hangfire", "-", "-", "-", "RECURRING_REG", $"Registered recurring job '{RecurringJobId}' ({apSchedule}).");
                    }
                    catch (Exception ex)
                    {
                        TenXLogger.Error("Hangfire", "-", "-", "-", "RECURRING_REG_FAIL", $"Failed registering recurring job '{RecurringJobId}': {ex.Message}", ex);
                    }

                    // 5b. RECURRING JOB: Sync all outgoing AR documents (only if at least one tenant has AR enabled and not paused)
                    bool arEnabled = false;
                    IReadOnlyList<TenantContext> loadedTenants = null;
                    try
                    {
                        loadedTenants = TenantRegistry.LoadTenants();
                    }
                    catch (Exception ex)
                    {
                        TenXLogger.Error("Hangfire", "-", "-", "-", "TENANTS_LOAD_FAIL", $"Failed loading tenants at startup: {ex.Message}", ex);
                    }

                    int tenantsEnabled = loadedTenants != null ? loadedTenants.Count(t => t.Enabled && t.IsReady) : 0;
                    int intervalMinutes = GetEffectiveSyncIntervalMinutes();
                    TenXLogger.Info("Hangfire", "-", "-", "-", "SERVICE_STARTED",
                        $"SERVICE_STARTED desiredState=running tenantsEnabled={tenantsEnabled} interval={intervalMinutes}");

                    if (loadedTenants != null && loadedTenants.Count > 0)
                    {
                        var statusLines = new StringBuilder();
                        string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                        statusLines.AppendLine($"[{timestamp}] [TENANT_ROSTER] Configured Tenants ({loadedTenants.Count}):");
                        foreach (var t in loadedTenants)
                        {
                            if (t.Enabled && t.HasPlaceholderCredentials)
                            {
                                TenXLogger.Error("TenantRegistry", t.Id, "-", "-", "TENANT_CONFIG_ERROR",
                                    $"Tenant '{t.Id}' is enabled but contains placeholder credentials ('CHANGE_ME'). Skipping unconfigured tenant.");
                                statusLines.AppendLine($"  - [{t.Id}] (DB: {t.CompanyDb}) NOT CONFIGURED");
                            }
                            else
                            {
                                string statusMsg = $"Tenant ID: {t.Id} | DB: {t.CompanyDb} | Source: {t.HanaConnectionSource} | Enabled: {t.Enabled} | Inbound AP: {t.DocTypeCode} | Outbound AR: {t.ArSyncEnabled}";
                                TenXLogger.Info("Hangfire", t.Id, "-", "-", "TENANT_STATUS", statusMsg);
                                statusLines.AppendLine($"  - [{t.Id}] (DB: {t.CompanyDb}) Enabled={t.Enabled}, Inbound AP={t.DocTypeCode}, Outbound AR={t.ArSyncEnabled}");
                            }
                        }

                        try
                        {
                            string appDataPath = HostingEnvironment.MapPath("~/App_Data") 
                                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
                            if (!Directory.Exists(appDataPath)) Directory.CreateDirectory(appDataPath);
                            string dashboardLog = Path.Combine(appDataPath, "APInvoiceSyncLogs.txt");
                            File.AppendAllText(dashboardLog, statusLines.ToString());
                        }
                        catch { }

                        // HANA Driver & Bitness Check + Host DNS Check + Startup Connection Self-Test
                        try
                        {
                            HanaConnectionFactory.LogStartupBitnessAndDriverChecks(loadedTenants);
                            HanaConnectionFactory.RunStartupTenantSelfTest(loadedTenants);
                        }
                        catch { }

                        arEnabled = loadedTenants.Any(t => t.Enabled && t.ArSyncEnabled);
                    }
                    else
                    {
                        string arEnabledSetting = ConfigurationManager.AppSettings["TaxillaArSyncEnabled"];
                        if (!string.IsNullOrWhiteSpace(arEnabledSetting) && bool.TryParse(arEnabledSetting, out bool parsedAr))
                        {
                            arEnabled = parsedAr;
                        }
                    }

                    if (arEnabled)
                    {
                        try
                        {
                            RecurringJob.AddOrUpdate<ARInvoiceSyncJob>(
                                ArRecurringJobId,
                                job => job.SyncAllArDocuments(),
                                arSchedule
                            );
                            TenXLogger.Info("Hangfire", "-", "-", "-", "RECURRING_REG", $"Registered recurring job '{ArRecurringJobId}' ({arSchedule}).");
                        }
                        catch (Exception ex)
                        {
                            TenXLogger.Error("Hangfire", "-", "-", "-", "RECURRING_REG_FAIL", $"Failed registering recurring job '{ArRecurringJobId}': {ex.Message}", ex);
                        }
                    }
                    else
                    {
                        try
                        {
                            RecurringJob.RemoveIfExists(ArRecurringJobId);
                            TenXLogger.Info("Hangfire", "-", "-", "-", "RECURRING_REG", $"No tenants have AR sync enabled; recurring job '{ArRecurringJobId}' not active.");
                        }
                        catch (Exception ex)
                        {
                            TenXLogger.Warn("Hangfire", "-", "-", "-", "RECURRING_REMOVE_FAIL", $"Could not remove recurring job '{ArRecurringJobId}': {ex.Message}");
                        }
                    }
                }
                else
                {
                    try
                    {
                        RecurringJob.RemoveIfExists(RecurringJobId);
                        RecurringJob.RemoveIfExists(ArRecurringJobId);
                        if (isOperatorStopped)
                        {
                            TenXLogger.Warn("Hangfire", "-", "-", "-", "SERVICE_START_SKIPPED", "SERVICE_START_SKIPPED reason=operator_stopped");
                        }
                        else
                        {
                            TenXLogger.Warn("Hangfire", "-", "-", "-", "RECURRING_REG", $"SYNC PAUSED - not registering recurring jobs '{RecurringJobId}' or '{ArRecurringJobId}'.");
                        }
                    }
                    catch (Exception ex)
                    {
                        TenXLogger.Warn("Hangfire", "-", "-", "-", "RECURRING_REMOVE_FAIL", $"Could not remove recurring jobs while paused: {ex.Message}");
                    }
                }

                Assembly asm = typeof(Startup).Assembly;
                string appVersion = asm.GetName().Version?.ToString() ?? "unknown";
                string buildDateUtc = "unknown";
                try
                {
                    if (!string.IsNullOrEmpty(asm.Location) && File.Exists(asm.Location))
                    {
                        buildDateUtc = File.GetLastWriteTimeUtc(asm.Location).ToString("yyyy-MM-dd HH:mm:ss");
                    }
                }
                catch { }

                string queues = serverOptions.Queues != null ? string.Join(",", serverOptions.Queues) : "default";
                string siteInfo = $"site={HostingEnvironment.SiteName ?? "-"}, appVPath={HostingEnvironment.ApplicationVirtualPath ?? "-"}";

                TenXLogger.Info(
                    "Hangfire",
                    "-",
                    "-",
                    "-",
                    "STARTUP",
                    $"Hangfire server started | serverName={serverName} | dbTag={dbTag} | {siteInfo} | workers={serverOptions.WorkerCount} | queues={queues} | recurringJob={RecurringJobId} ({apSchedule}, paused={isPaused}) | arJob={ArRecurringJobId} ({arSchedule}) | logRoot={TenXLogger.GetEffectiveLogRoot()} | retentionDays={TenXLogger.GetRetentionDays()} | version={appVersion} | buildUtc={buildDateUtc}");

                string buildInfoMsg = $"BUILD_INFO version={appVersion} built={buildDateUtc} apPartyMode={TaxillaSyncManager.APPartyMode}";
                TenXLogger.Info("Hangfire", "-", "-", "-", "BUILD_INFO", buildInfoMsg);
                TenXLogger.Info("Hangfire", "-", "-", "-", "AP_PARTY_MODE", $"AP_PARTY_MODE apPartyMode={TaxillaSyncManager.APPartyMode}");

                LogStorageRecoveryStats();

                // Start periodic 1-hour heartbeat logging
                StartHeartbeatTimer();
            }
            catch (Exception ex)
            {
                TenXLogger.Error("Hangfire", "-", "-", "-", "SERVER_START_FAIL", $"Failed starting Hangfire server: {ex.Message}", ex);
            }
        }

        private static void LogStorageRecoveryStats()
        {
            try
            {
                var monitor = JobStorage.Current?.GetMonitoringApi();
                if (monitor == null) return;

                var stats = monitor.GetStatistics();
                int recurringCount = 0;
                try
                {
                    using (var conn = JobStorage.Current.GetConnection())
                    {
                        recurringCount = conn.GetRecurringJobs()?.Count ?? 0;
                    }
                }
                catch { }

                TenXLogger.Info("Hangfire", "-", "-", "-", "STORAGE_RECOVERY",
                    $"Hangfire storage recovery check | recurringJobs={recurringCount} | enqueued={stats.Enqueued} | processing={stats.Processing} | scheduled={stats.Scheduled} | failed={stats.Failed} | servers={stats.Servers}");
                TenXLogger.Info("Hangfire", "-", "-", "-", "RECURRING_SCHEDULER_STARTED",
                    $"Recurring scheduler active with {recurringCount} registered recurring job(s).");
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("Hangfire", "-", "-", "-", "STORAGE_RECOVERY_WARN",
                    $"Could not read Hangfire storage recovery stats at startup: {ex.Message}");
            }
        }

        private static void StartHeartbeatTimer()
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = new Timer(_ =>
            {
                try
                {
                    var proc = Process.GetCurrentProcess();
                    double wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                    int threads = proc.Threads.Count;
                    TimeSpan uptime = DateTime.UtcNow - HeartbeatTracker.StartedUtc;

                    double freeDiskPct = 0;
                    try
                    {
                        string driveRoot = Path.GetPathRoot(TenXLogger.GetEffectiveLogRoot());
                        if (!string.IsNullOrEmpty(driveRoot))
                        {
                            var di = new DriveInfo(driveRoot);
                            if (di.IsReady)
                            {
                                freeDiskPct = (di.AvailableFreeSpace * 100.0) / di.TotalSize;
                            }
                        }
                    }
                    catch { }

                    string lastAp = HeartbeatTracker.LastApCycleEndUtc.HasValue
                        ? $"{HeartbeatTracker.LastApCycleResult} ({HeartbeatTracker.LastApDurationMs}ms at {HeartbeatTracker.LastApCycleEndUtc.Value:yyyy-MM-dd HH:mm:ss})"
                        : "Never";
                    string lastAr = HeartbeatTracker.LastArCycleEndUtc.HasValue
                        ? $"{HeartbeatTracker.LastArCycleResult} ({HeartbeatTracker.LastArDurationMs}ms at {HeartbeatTracker.LastArCycleEndUtc.Value:yyyy-MM-dd HH:mm:ss})"
                        : "Never";

                    TenXLogger.Info("Hangfire", "-", "-", "-", "HEARTBEAT",
                        $"uptime={uptime.TotalHours:F1}h, workingSetMb={wsMb:F1}, threads={threads}, freeDiskPct={freeDiskPct:F1}%, lastAp={lastAp}, lastAr={lastAr}");
                }
                catch (Exception ex)
                {
                    TenXLogger.Warn("Hangfire", "-", "-", "-", "HEARTBEAT_FAIL", $"Failed logging periodic heartbeat: {ex.Message}");
                }
            }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        }
    }
}
