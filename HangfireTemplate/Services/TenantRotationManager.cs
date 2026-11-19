using System;
using System.Collections.Generic;
using System.Linq;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Thread-safe in-memory rotation manager that ensures fairness across tenant cycles.
    /// If a cycle ends before all tenants can be processed (e.g. deadline reached),
    /// the next cycle begins with the first tenant that did not run in the previous cycle.
    /// </summary>
    public static class TenantRotationManager
    {
        private static int _apNextStartIndex = 0;
        private static int _arNextStartIndex = 0;
        private static readonly object _apLock = new object();
        private static readonly object _arLock = new object();

        public static List<TenantContext> GetRotatedTenants(string jobType, IReadOnlyList<TenantContext> tenants, out int usedStartIndex)
        {
            if (tenants == null || tenants.Count == 0)
            {
                usedStartIndex = 0;
                return new List<TenantContext>();
            }

            var enabled = tenants.Where(t => t.Enabled).ToList();
            var disabled = tenants.Where(t => !t.Enabled).ToList();

            if (enabled.Count <= 1)
            {
                usedStartIndex = 0;
                return tenants.ToList();
            }

            bool isAr = string.Equals(jobType, "AR", StringComparison.OrdinalIgnoreCase);
            object syncLock = isAr ? _arLock : _apLock;

            lock (syncLock)
            {
                int nextIdx = isAr ? _arNextStartIndex : _apNextStartIndex;
                if (nextIdx >= enabled.Count || nextIdx < 0)
                {
                    nextIdx = 0;
                }
                usedStartIndex = nextIdx;

                var rotatedEnabled = enabled.Skip(nextIdx).Concat(enabled.Take(nextIdx)).ToList();
                var result = new List<TenantContext>(rotatedEnabled);
                result.AddRange(disabled);
                return result;
            }
        }

        public static void RecordCycleCompletion(string jobType, int tenantsProcessedCount, int totalEnabledCount)
        {
            if (totalEnabledCount <= 0) return;

            bool isAr = string.Equals(jobType, "AR", StringComparison.OrdinalIgnoreCase);
            object syncLock = isAr ? _arLock : _apLock;

            lock (syncLock)
            {
                if (isAr)
                {
                    _arNextStartIndex = (_arNextStartIndex + tenantsProcessedCount) % totalEnabledCount;
                }
                else
                {
                    _apNextStartIndex = (_apNextStartIndex + tenantsProcessedCount) % totalEnabledCount;
                }
            }
        }

        public static int GetCurrentStartIndex(string jobType)
        {
            bool isAr = string.Equals(jobType, "AR", StringComparison.OrdinalIgnoreCase);
            object syncLock = isAr ? _arLock : _apLock;
            lock (syncLock)
            {
                return isAr ? _arNextStartIndex : _apNextStartIndex;
            }
        }

        public static void ResetForTesting()
        {
            lock (_apLock) _apNextStartIndex = 0;
            lock (_arLock) _arNextStartIndex = 0;
        }
    }
}
