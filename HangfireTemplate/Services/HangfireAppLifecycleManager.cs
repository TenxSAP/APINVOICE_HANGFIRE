using System;
using System.Configuration;
using System.Net;
using System.Threading;
using System.Web.Hosting;
using Hangfire;

namespace HangfireTemplate.Services
{
    public sealed class HangfireAppLifecycleManager : IRegisteredObject
    {
        private static readonly object _syncRoot = new object();
        private static HangfireAppLifecycleManager _instance;
        private static CancellationTokenSource _shutdownCts = new CancellationTokenSource();

        public static CancellationToken ShutdownToken => _shutdownCts.Token;

        private readonly BackgroundJobServer _server;
        private readonly Timer _healthKeepAliveTimer;
        private bool _stopping;

        private HangfireAppLifecycleManager(BackgroundJobServer server)
        {
            _server = server;
            HostingEnvironment.RegisterObject(this);

            // 4-minute fallback keep-alive self ping
            _healthKeepAliveTimer = new Timer(OnKeepAliveTick, null, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(4));
        }

        public static void Register(BackgroundJobServer server)
        {
            if (server == null) return;
            lock (_syncRoot)
            {
                if (_instance == null)
                {
                    _instance = new HangfireAppLifecycleManager(server);
                }
            }
        }

        public void Stop(bool immediate)
        {
            lock (_syncRoot)
            {
                if (_stopping) return;
                _stopping = true;
            }

            try
            {
                _healthKeepAliveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                _healthKeepAliveTimer?.Dispose();
            }
            catch { }

            string reason = $"HostingEnvironment.ShutdownReason={HostingEnvironment.ShutdownReason}, immediate={immediate}";
            TenXLogger.Warn("Hangfire", "-", "-", "-", "LIFECYCLE_STOP", $"HangfireAppLifecycleManager.Stop requested: {reason}");

            try
            {
                _shutdownCts.Cancel();
            }
            catch { }

            try
            {
                if (_server != null)
                {
                    if (immediate)
                    {
                        _server.Dispose();
                    }
                    else
                    {
                        // Request stop and allow up to 15 seconds (typical ASP.NET shutdown window)
                        _server.SendStop();
                        _server.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Error("Hangfire", "-", "-", "-", "LIFECYCLE_STOP_ERROR", "Error disposing BackgroundJobServer during shutdown", ex);
            }
            finally
            {
                TenXLogger.Warn("Hangfire", "-", "-", "-", "LIFECYCLE_STOPPED", $"HangfireAppLifecycleManager.Stop completed: {reason}");
                HostingEnvironment.UnregisterObject(this);
            }
        }

        private void OnKeepAliveTick(object state)
        {
            if (_stopping) return;
            try
            {
                string connStr = ConfigurationManager.ConnectionStrings["DBEntities"]?.ConnectionString;
                if (!string.IsNullOrWhiteSpace(connStr) && SyncControlService.IsPaused(connStr))
                {
                    // Sync is paused; skip keep-alive ping
                    return;
                }

                string siteUrl = GetLocalHealthUrl();
                if (string.IsNullOrWhiteSpace(siteUrl)) return;

                var req = (HttpWebRequest)WebRequest.Create(siteUrl);
                req.Method = "GET";
                req.Timeout = 10000;
                req.UserAgent = "Hangfire-Internal-KeepAlive/1.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    // Ping succeeded
                }
            }
            catch
            {
                // Never let keep-alive fail into callers or crash worker
            }
        }

        private static string GetLocalHealthUrl()
        {
            try
            {
                string vpath = HostingEnvironment.ApplicationVirtualPath ?? "/";
                if (!vpath.EndsWith("/")) vpath += "/";
                string port = ConfigurationManager.AppSettings["KeepAlivePort"] ?? "80";
                return $"http://localhost:{port}{vpath}Home/Health";
            }
            catch
            {
                return null;
            }
        }
    }

    public sealed class HangfireProcessPreloadClient : IProcessHostPreloadClient
    {
        public void Preload(string[] parameters)
        {
            try
            {
                TenXLogger.Info("Hangfire", "-", "-", "-", "PRELOAD", $"IProcessHostPreloadClient.Preload called for app {HostingEnvironment.ApplicationVirtualPath}");
            }
            catch { }
        }
    }
}
