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
