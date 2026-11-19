using System;
using System.IO;
using System.Linq;
using System.Web.Hosting;
using System.Web.Mvc;
using Hangfire;
using Hangfire.Storage;
using HangfireTemplate.Models;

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
                ConfigErrorBanner = Config.TenantRegistry.LastConfigErrorBanner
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
                var loadedTenants = Config.TenantRegistry.LoadTenants();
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