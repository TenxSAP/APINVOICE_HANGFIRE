using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;
using System.Web.Hosting;
using System.Web.Mvc;
using System.Web.Optimization;
using System.Web.Routing;
using HangfireTemplate.Services;

namespace HangfireTemplate
{
    public class MvcApplication : System.Web.HttpApplication
    {
        protected void Application_Start()
        {
            AreaRegistration.RegisterAllAreas();
            FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);
            RouteConfig.RegisterRoutes(RouteTable.Routes);
            BundleConfig.RegisterBundles(BundleTable.Bundles);

            try
            {
                int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                TenXLogger.Info("Hangfire", "-", "-", "-", "APP_START",
                    $"MVC Application starting | machine={Environment.MachineName} | pid={pid} | site={HostingEnvironment.SiteName ?? "-"} | appVPath={HostingEnvironment.ApplicationVirtualPath ?? "-"}");
            }
            catch { }
        }

        protected void Application_Error(object sender, EventArgs e)
        {
            try
            {
                Exception ex = Server.GetLastError();
                if (ex != null)
                {
                    TenXLogger.Error("Hangfire", "-", "-", "-", "APP_UNHANDLED_HTTP_ERROR",
                        $"Unhandled ASP.NET HTTP exception: {ex.Message}", ex);
                }
            }
            catch { }
        }

        protected void Application_End()
        {
            string reason = "Application_End";
            try
            {
                reason += $" ({HostingEnvironment.ShutdownReason})";
            }
            catch { }
            TenXLogger.Warn("Hangfire", "-", "-", "-", "SHUTDOWN", $"MVC Application ending: {reason}");
        }
    }
}
