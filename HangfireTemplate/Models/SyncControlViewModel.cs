using System;
using System.Collections.Generic;

namespace HangfireTemplate.Models
{
    public class SyncControlViewModel
    {
        public string DatabaseTag { get; set; }
        public string ServerName { get; set; }
        public bool IsPaused { get; set; }
        public string ChangedBy { get; set; }
        public DateTime? ChangedAtUtc { get; set; }
        public string Note { get; set; }
        public string LastRunResult { get; set; }
        public string LastRunTime { get; set; }
        public string NextRunTime { get; set; }
        public bool IsLocalRequest { get; set; }

        public string ApCronSchedule { get; set; }
        public string ArCronSchedule { get; set; }
        public int CycleBudgetSeconds { get; set; }
        public string ConfigErrorBanner { get; set; }
        public bool TenantLimitExceeded { get; set; }
        public int ConfiguredEnabledTenantCount { get; set; }
        public int MaxTenants { get; set; } = 20;

        public List<TenantStatusRowViewModel> Tenants { get; set; } = new List<TenantStatusRowViewModel>();
    }

    public class TenantStatusRowViewModel
    {
        public string TenantId { get; set; }
        public string CompanyDb { get; set; }
        public bool Enabled { get; set; }
        public bool ArSyncEnabled { get; set; }
        public bool IsPaused { get; set; }
        public bool IsReady { get; set; } = true;
        public string NotReadyReason { get; set; }
        public string LastRunTime { get; set; }
        public string LastRunStatus { get; set; }
        public long LastRunDurationMs { get; set; }
        public int DocsProcessed { get; set; }
        public string Message { get; set; }
    }
}
