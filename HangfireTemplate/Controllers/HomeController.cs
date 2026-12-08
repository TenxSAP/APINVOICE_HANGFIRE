using System;
using System.IO;
using System.Linq;
using System.Web.Hosting;
using System.Web.Mvc;
using Hangfire;
using Hangfire.Storage;
using HangfireTemplate.Models;
//intial push
namespace HangfireTemplate.Controllers
{
    public class HomeController : Controller
    {
        // GET: / (AP Invoice Synchronization & Hangfire Dashboard)
        public ActionResult Index()
        {
            var model = new APInvoiceDashboardViewModel();

            // Read the AP Invoice sync log file from App_Data/APInvoiceSyncLogs.txt
            string appDataPath = HostingEnvironment.MapPath("~/App_Data") 
                ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
            string apLogFilePath = Path.Combine(appDataPath, "APInvoiceSyncLogs.txt");
            model.APSyncLogFilePath = apLogFilePath;

            if (FileExists(apLogFilePath))
            {
                model.APSyncLogFileContent = ReadFileWithRetry(apLogFilePath);
            }
            else
            {
                model.APSyncLogFileContent = "AP Invoice sync log file has not been created yet. It will be generated when the Hangfire job runs.";
            }

            // Read persistent operator desired state
            var state = Services.ServiceStateManager.GetState();
            model.IsStopped = string.Equals(state.DesiredState, "stopped", StringComparison.OrdinalIgnoreCase);
            model.ChangedBy = state.ChangedBy;
            model.ChangedAtUtc = state.ChangedAtUtc;
            model.IsLocalRequest = Request.IsLocal;
            model.TenantLimitExceeded = Config.TenantRegistry.TenantLimitExceeded;
            model.ConfiguredEnabledTenantCount = Config.TenantRegistry.ConfiguredEnabledTenantCount;
            model.MaxTenants = Config.TenantRegistry.MaxTenants;

            try
            {
                string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
                var loadedTenants = Config.TenantRegistry.LoadAllTenants();
                var tenantStates = !string.IsNullOrWhiteSpace(connStr)
                    ? Services.SyncControlService.GetAllTenantStates(connStr)
                    : new System.Collections.Generic.Dictionary<string, Services.TenantControlStatus>();

                if (loadedTenants != null)
                {
                    foreach (var t in loadedTenants)
                    {
                        bool tPaused = tenantStates.TryGetValue(t.Id, out var tState) && tState.IsPaused;
                        var lastRun = Services.TenantRunHistoryTracker.GetLastRun(t.Id);

                        model.Tenants.Add(new TenantStatusRowViewModel
                        {
                            TenantId = t.Id,
                            CompanyDb = t.CompanyDb,
                            Enabled = t.Enabled,
                            ArSyncEnabled = t.ArSyncEnabled,
                            IsPaused = tPaused,
                            IsReady = t.IsReady,
                            NotReadyReason = t.NotReadyReason,
                            LastRunTime = lastRun != null ? lastRun.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "Never",
                            LastRunStatus = lastRun?.Status ?? "N/A",
                            LastRunDurationMs = lastRun?.DurationMs ?? 0,
                            DocsProcessed = lastRun?.DocsProcessed ?? 0,
                            Message = lastRun?.Message ?? string.Empty
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Services.TenXLogger.Warn("HomeController", "-", "-", "-", "TENANTS_VIEW_LOAD_FAIL", $"Failed loading tenants for Index view: {ex.Message}");
            }

            return View(model);
        }

        // GET: /Home/Health (Lightweight warm-up and monitoring endpoint: no DB/network calls)
        [HttpGet]
        public ActionResult Health()
        {
            string dbTag = Services.TenXLogger.DatabaseTag;
            TimeSpan uptime = DateTime.UtcNow - Services.HeartbeatTracker.StartedUtc;
            return Content($"OK | db={dbTag} | uptime={uptime.TotalMinutes:F1}m | timeUtc={DateTime.UtcNow:O}", "text/plain");
        }

        // GET: /Home/Heartbeat (Evaluates operational health: uptime > 15m, 2.5x threshold, paused flag check)
        [HttpGet]
        public ActionResult Heartbeat()
        {
            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            bool isPaused = !string.IsNullOrWhiteSpace(connStr) && Services.SyncControlService.IsPaused(connStr);
            int tenantCount = 0;
            try
            {
                var list = Config.TenantRegistry.LoadTenants();
                tenantCount = list != null ? list.Count : 0;
            }
            catch { }

            var ctx = new Services.HeartbeatContext
            {
                UtcNow = DateTime.UtcNow,
                StartedUtc = Services.HeartbeatTracker.StartedUtc,
                IsPaused = isPaused,
                TenantsLoaded = tenantCount,
                LastApCycleEndUtc = Services.HeartbeatTracker.LastApCycleEndUtc,
                LastApCycleResult = Services.HeartbeatTracker.LastApCycleResult,
                LastArCycleEndUtc = Services.HeartbeatTracker.LastArCycleEndUtc,
                LastArCycleResult = Services.HeartbeatTracker.LastArCycleResult,
                EffectiveApSchedule = Startup.GetEffectiveApSchedule(),
                EffectiveArSchedule = Startup.GetEffectiveArSchedule()
            };

            var result = Services.HeartbeatEvaluator.Evaluate(ctx);
            Response.StatusCode = result.StatusCode;
            return Json(result, JsonRequestBehavior.AllowGet);
        }

        // GET: /Home/SyncControl (Dashboard UI to Stop / Start the recurring sync and view per-tenant status)
        [HttpGet]
        public ActionResult SyncControl()
        {
            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            var status = Services.SyncControlService.GetStatus(connStr);
            var model = new SyncControlViewModel
            {
                DatabaseTag = Services.TenXLogger.DatabaseTag,
                ServerName = $"{Environment.MachineName}:{Services.TenXLogger.DatabaseTag}:{System.Diagnostics.Process.GetCurrentProcess().Id}",
                IsPaused = status.IsPaused,
                ChangedBy = status.ChangedBy,
                ChangedAtUtc = status.ChangedAtUtc,
                Note = status.Note,
                IsLocalRequest = Request.IsLocal,
                ApCronSchedule = Startup.GetEffectiveApSchedule(),
                ArCronSchedule = Startup.GetEffectiveArSchedule(),
                CycleBudgetSeconds = Startup.GetEffectiveCycleBudgetSeconds(),
                ConfigErrorBanner = Config.TenantRegistry.LastConfigErrorBanner,
                TenantLimitExceeded = Config.TenantRegistry.TenantLimitExceeded,
                ConfiguredEnabledTenantCount = Config.TenantRegistry.ConfiguredEnabledTenantCount,
                MaxTenants = Config.TenantRegistry.MaxTenants
            };

            try
            {
                using (var conn = JobStorage.Current?.GetConnection())
                {
                    var recurring = conn?.GetRecurringJobs()?.Find(r => r.Id == Startup.RecurringJobId);
                    if (recurring != null)
                    {
                        model.LastRunTime = recurring.LastExecution?.ToString("yyyy-MM-dd HH:mm:ss") ?? "Never";
                        model.NextRunTime = recurring.NextExecution?.ToString("yyyy-MM-dd HH:mm:ss") ?? "Not scheduled";
                        model.LastRunResult = string.IsNullOrWhiteSpace(recurring.LastJobId) ? "N/A" : $"Job #{recurring.LastJobId} ({recurring.LastJobState})";
                    }
                    else
                    {
                        model.LastRunTime = "N/A";
                        model.NextRunTime = status.IsPaused ? "PAUSED (Not registered in Hangfire)" : "Unknown";
                        model.LastRunResult = "No recurring job found in storage.";
                    }
                }
            }
            catch (Exception ex)
            {
                model.LastRunResult = "Error querying Hangfire storage: " + ex.Message;
            }

            try
            {
                var loadedTenants = Config.TenantRegistry.LoadAllTenants();
                var tenantStates = Services.SyncControlService.GetAllTenantStates(connStr);
                if (loadedTenants != null)
                {
                    foreach (var t in loadedTenants)
                    {
                        bool tPaused = tenantStates.TryGetValue(t.Id, out var tState) && tState.IsPaused;
                        var lastRun = Services.TenantRunHistoryTracker.GetLastRun(t.Id);

                        model.Tenants.Add(new TenantStatusRowViewModel
                        {
                            TenantId = t.Id,
                            CompanyDb = t.CompanyDb,
                            Enabled = t.Enabled,
                            ArSyncEnabled = t.ArSyncEnabled,
                            IsPaused = tPaused,
                            IsReady = t.IsReady,
                            NotReadyReason = t.NotReadyReason,
                            LastRunTime = lastRun != null ? lastRun.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC" : "Never",
                            LastRunStatus = lastRun?.Status ?? "N/A",
                            LastRunDurationMs = lastRun?.DurationMs ?? 0,
                            DocsProcessed = lastRun?.DocsProcessed ?? 0,
                            Message = lastRun?.Message ?? string.Empty
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Services.TenXLogger.Warn("HomeController", "-", "-", "-", "TENANTS_VIEW_LOAD_FAIL", $"Failed loading tenants for SyncControl view: {ex.Message}");
            }

            return View(model);
        }

        // POST: /Home/StopService (Graceful Stop: operator stops all tenant syncs until Start is pressed)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult StopService()
        {
            if (!Request.IsLocal && (!User.Identity.IsAuthenticated))
            {
                return new HttpStatusCodeResult(403, "Access restricted to local administrators or authenticated users.");
            }

            string user = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(user))
            {
                user = Request.IsLocal ? "LocalAdmin" : (Request.UserHostAddress ?? "UnknownUser");
            }

            Services.ServiceStateManager.SetState("stopped", user, "Stopped from dashboard");
            try
            {
                RecurringJob.RemoveIfExists(Startup.RecurringJobId);
                RecurringJob.RemoveIfExists(Startup.ArRecurringJobId);
            }
            catch (Exception ex)
            {
                Services.TenXLogger.Warn("HomeController", "-", "-", "-", "RECURRING_JOB_REMOVE_FAIL", $"Failed removing recurring job: {ex.Message}");
            }

            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                Services.SyncControlService.SetState(connStr, pause: true, user: user, note: "Stopped from dashboard");
            }

            Services.TenXLogger.Warn("Hangfire", "-", "-", "-", "SERVICE_STOPPED_BY_OPERATOR", $"SERVICE_STOPPED_BY_OPERATOR user={user}");
            TempData["SuccessMessage"] = "Sync service has been STOPPED by operator. Running tenant batch will finish, then no new cycles will run.";
            return RedirectToAction("Index");
        }

        // GET: /Home/StopService (Reject GET - Security requirement)
        [HttpGet]
        public ActionResult StopService(string dummy = null)
        {
            return new HttpStatusCodeResult(405, "GET method not allowed on service control endpoints. Use POST.");
        }

        // POST: /Home/StartService (Resume sync service: registers recurring jobs and sets desiredState=running)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult StartService()
        {
            if (!Request.IsLocal && (!User.Identity.IsAuthenticated))
            {
                return new HttpStatusCodeResult(403, "Access restricted to local administrators or authenticated users.");
            }

            string user = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(user))
            {
                user = Request.IsLocal ? "LocalAdmin" : (Request.UserHostAddress ?? "UnknownUser");
            }

            Services.ServiceStateManager.SetState("running", user, "Started from dashboard");

            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                Services.SyncControlService.SetState(connStr, pause: false, user: user, note: "Started from dashboard");
            }

            try
            {
                string apSchedule = Startup.GetEffectiveApSchedule();
                RecurringJob.AddOrUpdate<Services.APInvoiceSyncJob>(
                    Startup.RecurringJobId,
                    job => job.SyncAllIncomingDocuments(),
                    apSchedule
                );

                bool arEnabled = false;
                try
                {
                    var loadedTenants = Config.TenantRegistry.LoadTenants();
                    arEnabled = loadedTenants != null && loadedTenants.Any(t => t.Enabled && t.ArSyncEnabled);
                }
                catch { }
                if (arEnabled)
                {
                    string arSchedule = Startup.GetEffectiveArSchedule();
                    RecurringJob.AddOrUpdate<Services.ARInvoiceSyncJob>(
                        Startup.ArRecurringJobId,
                        job => job.SyncAllArDocuments(),
                        arSchedule
                    );
                }
            }
            catch (Exception ex)
            {
                Services.TenXLogger.Warn("HomeController", "-", "-", "-", "RECURRING_JOB_ADD_FAIL", $"Failed registering recurring job: {ex.Message}");
            }

            Services.TenXLogger.Info("Hangfire", "-", "-", "-", "SERVICE_STARTED_BY_OPERATOR", $"SERVICE_STARTED_BY_OPERATOR user={user}");
            TempData["SuccessMessage"] = "Sync service has been STARTED by operator. Recurring jobs re-registered.";
            return RedirectToAction("Index");
        }

        // GET: /Home/StartService (Reject GET - Security requirement)
        [HttpGet]
        public ActionResult StartService(string dummy = null)
        {
            return new HttpStatusCodeResult(405, "GET method not allowed on service control endpoints. Use POST.");
        }

        // POST: /Home/ToggleTenantSyncState (Pauses or Resumes an individual tenant)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ToggleTenantSyncState(string tenantId, bool pause)
        {
            if (!Request.IsLocal && (!User.Identity.IsAuthenticated))
            {
                return new HttpStatusCodeResult(403, "Access restricted to local administrators or authenticated users.");
            }

            string user = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(user))
            {
                user = Request.IsLocal ? "LocalAdmin" : (Request.UserHostAddress ?? "UnknownUser");
            }

            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            bool success = Services.SyncControlService.SetTenantState(connStr, tenantId, pause, user, pause ? "Paused per-tenant from dashboard" : "Resumed per-tenant from dashboard");

            if (success)
            {
                TempData["SuccessMessage"] = $"Tenant '{tenantId}' sync state set to {(pause ? "PAUSED" : "RUNNING")}.";
            }
            else
            {
                TempData["ErrorMessage"] = $"Failed to update sync state for tenant '{tenantId}'.";
            }

            return RedirectToAction("SyncControl");
        }

        // POST: /Home/ToggleSyncState (Pauses or Resumes AP Invoice sync with confirmation and anti-forgery token)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public ActionResult ToggleSyncState(bool pause)
        {
            // Restrict remote access if not authenticated or not local
            if (!Request.IsLocal && (!User.Identity.IsAuthenticated))
            {
                return new HttpStatusCodeResult(403, "Access restricted to local administrators or authenticated users.");
            }

            string user = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(user))
            {
                user = Request.IsLocal ? "LocalAdmin" : (Request.UserHostAddress ?? "UnknownUser");
            }

            string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
            bool success = Services.SyncControlService.SetState(connStr, pause, user, pause ? "Paused from dashboard" : "Resumed from dashboard");

            if (success)
            {
                if (pause)
                {
                    RecurringJob.RemoveIfExists(Startup.RecurringJobId);
                    TempData["SuccessMessage"] = $"AP Invoice sync has been PAUSED for database '{Services.TenXLogger.DatabaseTag}'. Recurring job removed.";
                }
                else
                {
                    RecurringJob.AddOrUpdate<Services.APInvoiceSyncJob>(
                        Startup.RecurringJobId,
                        job => job.SyncAllIncomingDocuments(),
                        Startup.CronExpression
                    );

                    // Also resume AR sync job if enabled on any tenant
                    bool arEnabled = false;
                    try
                    {
                        var loadedTenants = Config.TenantRegistry.LoadTenants();
                        arEnabled = loadedTenants != null && loadedTenants.Any(t => t.Enabled && t.ArSyncEnabled);
                    }
                    catch { }
                    if (!arEnabled)
                    {
                        string arEnabledSetting = System.Configuration.ConfigurationManager.AppSettings["TaxillaArSyncEnabled"];
                        arEnabled = bool.TryParse(arEnabledSetting, out bool parsedAr) && parsedAr;
                    }
                    if (arEnabled)
                    {
                        RecurringJob.AddOrUpdate<Services.ARInvoiceSyncJob>(
                            Startup.ArRecurringJobId,
                            job => job.SyncAllArDocuments(),
                            Startup.CronExpression
                        );
                    }

                    TempData["SuccessMessage"] = $"AP Invoice sync has been RESUMED for database '{Services.TenXLogger.DatabaseTag}'. Recurring job registered (*/5 * * * *).";
                }
            }
            else
            {
                TempData["ErrorMessage"] = "Failed to update sync control state in database.";
            }

            return RedirectToAction("SyncControl");
        }

        // POST: /Home/TriggerAPSyncNow (Allows instant manual execution of the AP Invoice sync Hangfire job)
        [HttpPost]
        public ActionResult TriggerAPSyncNow()
        {
            try
            {
                string connStr = System.Configuration.ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
                if (!string.IsNullOrWhiteSpace(connStr) && Services.SyncControlService.IsPaused(connStr))
                {
                    TempData["ErrorMessage"] = $"Cannot trigger AP Invoice sync: the sync is currently PAUSED for database '{Services.TenXLogger.DatabaseTag}'. Resume it first.";
                    return RedirectToAction("Index");
                }

                // Triggers the AP Invoice incoming sync recurring job on-demand
                RecurringJob.TriggerJob(Startup.RecurringJobId);
                TempData["SuccessMessage"] = $"Hangfire job '{Startup.RecurringJobId}' triggered immediately! The AP Invoice log will update shortly.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error triggering AP Invoice sync job: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // POST: /Home/TriggerTronStrideInvoices (Instant manual sync of TronStride AP Invoices - Type 380)
        [HttpPost]
        public ActionResult TriggerTronStrideInvoices()
        {
            try
            {
                BackgroundJob.Enqueue<Services.APInvoiceSyncJob>(job => job.SyncTronStrideAPInvoices(null, null));
                TempData["SuccessMessage"] = "TronStride AP Invoices (Type 380) sync enqueued successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error triggering TronStride AP Invoices sync: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // POST: /Home/TriggerTronStrideCreditMemos (Instant manual sync of TronStride AP Credit Memos - Type 381)
        [HttpPost]
        public ActionResult TriggerTronStrideCreditMemos()
        {
            try
            {
                BackgroundJob.Enqueue<Services.APInvoiceSyncJob>(job => job.SyncTronStrideAPCreditMemos(null, null));
                TempData["SuccessMessage"] = "TronStride AP Credit Memos (Type 381) sync enqueued successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error triggering TronStride AP Credit Memos sync: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // POST: /Home/TriggerTronStrideARInvoices (Instant manual sync & reconciliation of TronStride AR Invoices)
        [HttpPost]
        public ActionResult TriggerTronStrideARInvoices()
        {
            try
            {
                BackgroundJob.Enqueue<Services.APInvoiceSyncJob>(job => job.SyncTronStrideARInvoices(null, null));
                TempData["SuccessMessage"] = "TronStride AR Invoices reconciliation enqueued successfully!";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error triggering TronStride AR Invoices sync: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // POST: /Home/TriggerByDocEntry (Triggers synchronization routed by DocEntry query)
        [HttpPost]
        public ActionResult TriggerByDocEntry(int docEntry)
        {
            try
            {
                BackgroundJob.Enqueue<Services.APInvoiceSyncJob>(job => job.SyncAllIncomingDocuments(docEntry));
                TempData["SuccessMessage"] = $"Sync enqueued for DocEntry {docEntry} (routed via U_TY query: 1=TronStride, else=Taxilla).";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = $"Error triggering sync for DocEntry {docEntry}: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // POST: /Home/ClearAPSyncLogs (Clears AP Invoice sync log file)
        [HttpPost]
        public ActionResult ClearAPSyncLogs()
        {
            try
            {
                string appDataPath = HostingEnvironment.MapPath("~/App_Data") 
                    ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data");
                string logFilePath = Path.Combine(appDataPath, "APInvoiceSyncLogs.txt");

                if (FileExists(logFilePath))
                {
                    System.IO.File.WriteAllText(logFilePath, string.Empty);
                }

                TempData["SuccessMessage"] = "AP Invoice sync log file cleared successfully.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error clearing AP sync log file: " + ex.Message;
            }

            return RedirectToAction("Index");
        }

        // GET: /Home/TenantCheck (Lightweight diagnostic endpoint to test tenant connectivity and configuration)
        [HttpGet]
        public ActionResult TenantCheck(string tenant = null, Func<Config.TenantsSection> sectionProvider = null)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine("           SAP HANA MULTI-TENANT DIAGNOSTIC & CONNECTIVITY CHECK                ");
            sb.AppendLine("================================================================================");
            sb.AppendLine($"Timestamp (UTC) : {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"Process Bitness : {(Environment.Is64BitProcess ? "64-bit" : "32-bit")}");
            sb.AppendLine($"AppPool Identity: {System.Security.Principal.WindowsIdentity.GetCurrent()?.Name ?? Environment.UserName}");
            sb.AppendLine($"Machine Name    : {Environment.MachineName}");
            sb.AppendLine();

            var drivers64 = Services.HanaConnectionFactory.GetInstalledOdbcDrivers(true);
            var drivers32 = Services.HanaConnectionFactory.GetInstalledOdbcDrivers(false);
            sb.AppendLine("Installed ODBC Drivers (64-bit): " + (drivers64.Count > 0 ? string.Join(", ", drivers64) : "None found"));
            sb.AppendLine("Installed ODBC Drivers (32-bit): " + (drivers32.Count > 0 ? string.Join(", ", drivers32) : "None found"));
            sb.AppendLine();

            var allTenants = Config.TenantRegistry.LoadAllTenants(sectionProvider: sectionProvider);
            var targets = allTenants.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(tenant))
            {
                targets = targets.Where(t => string.Equals(t.Id, tenant.Trim(), StringComparison.OrdinalIgnoreCase));
            }

            var targetList = targets.ToList();
            if (targetList.Count == 0)
            {
                sb.AppendLine($"[WARN] No tenant found matching filter: '{(tenant ?? "ALL")}'");
                return Content(sb.ToString(), "text/plain");
            }

            foreach (var t in targetList)
            {
                sb.AppendLine("--------------------------------------------------------------------------------");
                sb.AppendLine($"TENANT ID: {t.Id} (Enabled: {t.Enabled}, CompanyDb: {t.CompanyDb})");
                sb.AppendLine($"HANA Source: {t.HanaConnectionSource}");
                sb.AppendLine($"Connection : {Services.HanaConnectionFactory.Mask(t.HanaConnection)}");

                if (!t.Enabled)
                {
                    sb.AppendLine("STATUS: [SKIPPED] Tenant is disabled in tenants.config.");
                    sb.AppendLine();
                    continue;
                }

                // Check configuration validity
                if (!t.IsReady)
                {
                    sb.AppendLine($"CONFIG CHECK: [FAIL] notReadyReason = {t.NotReadyReason}");
                    string parsedSchema = Services.HanaConnectionFactory.ParseSchema(t.HanaConnection);
                    if (!string.Equals(parsedSchema, t.CompanyDb, StringComparison.OrdinalIgnoreCase))
                    {
                        sb.AppendLine($"  -> SCHEMA MISMATCH: Connection string CS='{parsedSchema}' != companyDb='{t.CompanyDb}'. They MUST match!");
                    }
                }
                else
                {
                    sb.AppendLine("CONFIG CHECK: [PASS] Configuration is valid.");
                }

                // TCP connectivity test
                Services.HanaConnectionFactory.ParseServerHost(t.HanaConnection, out string host, out int port);
                string tcpResult = Services.HanaConnectionFactory.TestTcpConnection(host, port, 2000);
                sb.AppendLine($"TCP SOCKET  : Host '{host}:{port}' -> {tcpResult}");

                var dialect = Services.HanaConnectionFactory.DetectDatabaseDialect(t.HanaConnection, t.DbType);
                sb.AppendLine($"DB DIALECT  : {dialect}");

                // Driver check
                bool isOdbc = Services.HanaConnectionFactory.IsOdbc(t.HanaConnection);
                if (isOdbc)
                {
                    string cfgDriver = Services.HanaConnectionFactory.ParseDriverName(t.HanaConnection);
                    var installed = Services.HanaConnectionFactory.GetInstalledOdbcDrivers(Environment.Is64BitProcess);
                    string effDriver = Services.HanaConnectionFactory.ResolveEffectiveDriver(cfgDriver, Environment.Is64BitProcess, installed);
                    bool match = installed.Any(d => string.Equals(d, effDriver, StringComparison.OrdinalIgnoreCase));
                    sb.AppendLine($"ODBC DRIVER : Configured='{cfgDriver}', Effective='{effDriver}' (Installed in {(Environment.Is64BitProcess ? "64" : "32")}-bit: {match})");
                    if (!match)
                    {
                        sb.AppendLine($"  -> DRIVER ERROR: Neither '{cfgDriver}' nor '{effDriver}' is registered in {(Environment.Is64BitProcess ? "64-bit" : "32-bit")} ODBC Drivers registry!");
                        if (Environment.Is64BitProcess)
                        {
                            string hint = dialect == Services.DatabaseDialect.SqlServer
                                ? "Enable 32-bit applications on the IIS Application Pool, or install 64-bit ODBC Driver for SQL Server."
                                : "Enable 32-bit applications on the IIS Application Pool, or install 64-bit SAP HANA Client (HDBODBC).";
                            sb.AppendLine($"  -> RESOLUTION: {hint}");
                        }
                    }
                }

                // DB Open test
                try
                {
                    using (var conn = Services.HanaConnectionFactory.CreateConnection(t.HanaConnection))
                    {
                        conn.Open();
                        string actualSchema = null;
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.CommandText = Services.HanaConnectionFactory.GetCurrentSchemaQuery(conn);
                            actualSchema = cmd.ExecuteScalar()?.ToString()?.Trim();
                        }
                        string schemaLabel = dialect == Services.DatabaseDialect.SqlServer ? "DB_NAME()" : "CURRENT_SCHEMA";
                        sb.AppendLine($"DB CONNECT  : [PASS] Connected successfully! {schemaLabel} = '{actualSchema}'");
                        if (!string.Equals(actualSchema, t.CompanyDb, StringComparison.OrdinalIgnoreCase))
                        {
                            sb.AppendLine($"  -> WARNING: Connected {schemaLabel} ('{actualSchema}') != configured companyDb ('{t.CompanyDb}')!");
                        }
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"DB CONNECT  : [FAIL] {ex.GetType().FullName}: {ex.Message}");
                    if (ex is System.Data.Odbc.OdbcException odbcEx && odbcEx.Errors != null)
                    {
                        foreach (System.Data.Odbc.OdbcError err in odbcEx.Errors)
                        {
                            sb.AppendLine($"  -> ODBC Error: SQLSTATE={err.SQLState}, NativeError={err.NativeError}, Message={err.Message}");
                        }
                    }
                    if (ex is System.Data.SqlClient.SqlException sqlEx && sqlEx.Errors != null)
                    {
                        foreach (System.Data.SqlClient.SqlError err in sqlEx.Errors)
                        {
                            sb.AppendLine($"  -> SQL Error: Number={err.Number}, State={err.State}, Message={err.Message}");
                        }
                    }
                    if (ex.InnerException != null)
                    {
                        sb.AppendLine($"  -> Inner: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}");
                    }
                }

                sb.AppendLine();
            }

            sb.AppendLine("================================================================================");
            sb.AppendLine("END OF DIAGNOSTIC REPORT");
            sb.AppendLine("================================================================================");

            return Content(sb.ToString(), "text/plain");
        }

        private bool FileExists(string path)
        {
            return System.IO.File.Exists(path);
        }

        private string ReadFileWithRetry(string path)
        {
            return Services.TenXLogger.ReadLogFileTail(path, 2 * 1024 * 1024);
        }
    }
}