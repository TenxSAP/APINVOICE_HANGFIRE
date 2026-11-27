using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HangfireTemplate.Config;
using HangfireTemplate.Services;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class RetryResetCommand
    {
        public class CommandResult
        {
            public string TenantId { get; set; }
            public string StateFilePath { get; set; }
            public bool FileExists { get; set; }
            public bool IsDryRun { get; set; }
            public List<TaxillaSyncManager.RetryResetResult> Entries { get; set; } = new List<TaxillaSyncManager.RetryResetResult>();
        }

        public CommandResult Execute(TenantContext tenant, string docFilter = null, bool onlyFailed = false, bool dryRun = true)
        {
            if (tenant == null) throw new ArgumentNullException(nameof(tenant));

            string stateFilePath = tenant.ResolveRetryStateFilePath();
            var result = new CommandResult
            {
                TenantId = tenant.Id,
                StateFilePath = stateFilePath,
                FileExists = File.Exists(stateFilePath),
                IsDryRun = dryRun
            };

            if (!result.FileExists)
            {
                Console.WriteLine($"[RETRY_RESET] No retry state file found for tenant '{tenant.Id}' at path: {stateFilePath}");
                return result;
            }

            result.Entries = TaxillaSyncManager.ResetRetryStates(stateFilePath, docFilter, onlyFailed, dryRun);

            Console.WriteLine($"\n[RETRY_RESET SUMMARY] Tenant='{tenant.Id}', DryRun={dryRun}, TotalMatched={result.Entries.Count}");
            Console.WriteLine(new string('-', 115));
            Console.WriteLine(string.Format("{0,-35} | {1,8} | {2,-30} | {3,-20} | {4,-14}",
                "docId", "attempts", "lastError", "nextRetryUtc", "action"));
            Console.WriteLine(new string('-', 115));

            foreach (var e in result.Entries)
            {
                string safeErr = (e.LastError ?? "-").Trim();
                if (safeErr.Length > 28) safeErr = safeErr.Substring(0, 25) + "...";
                string nextRetry = e.NextRetryUtc > DateTime.MinValue && e.NextRetryUtc < DateTime.MaxValue
                    ? e.NextRetryUtc.ToString("yyyy-MM-dd HH:mm:ss")
                    : "-";

                Console.WriteLine(string.Format("{0,-35} | {1,8} | {2,-30} | {3,-20} | {4,-14}",
                    e.DocumentId, e.Attempts, safeErr, nextRetry, e.Action));
            }
            Console.WriteLine(new string('-', 115));

            return result;
        }
    }
}
