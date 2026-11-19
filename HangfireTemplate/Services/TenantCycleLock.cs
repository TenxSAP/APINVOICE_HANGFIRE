using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using HangfireTemplate.Config;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Dynamic tenant-cycle lock that derives its timeout from CycleBudgetSeconds + 300s buffer (e.g. 540s + 300s = 840s).
    /// Prevents overlapping runs without blocking Hangfire workers.
    /// </summary>
    public sealed class TenantCycleLock : IDisposable
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _cycleLocks =
            new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, DateTime> _cycleStartTimes =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private readonly string _key;
        private readonly int _timeoutSeconds;
        private SemaphoreSlim _sem;
        private bool _acquired;

        public bool IsAcquired => _acquired;
        public int TimeoutSeconds => _timeoutSeconds;

        public TenantCycleLock(string key, int timeoutSeconds)
        {
            _key = string.IsNullOrWhiteSpace(key) ? "GLOBAL_CYCLE" : key.Trim();
            _timeoutSeconds = timeoutSeconds > 0 ? timeoutSeconds : 840;
        }

        public static int CalculateTimeoutSeconds(IEnumerable<TenantContext> tenants)
        {
            if (tenants == null) return 1800;
            int sumMinutes = 0;
            foreach (var t in tenants)
            {
                if (t != null && t.Enabled)
                {
                    sumMinutes += t.TimeoutMinutes > 0 ? t.TimeoutMinutes : 4;
                }
            }
            sumMinutes += 5; // plus 5 minutes buffer
            int totalSeconds = sumMinutes * 60;
            return Math.Max(totalSeconds, 1800); // minimum 1800 seconds
        }

        public static int CalculateTimeoutSeconds(IEnumerable<TenantContext> tenants, int cycleBudgetSeconds)
        {
            if (cycleBudgetSeconds > 0)
            {
                return cycleBudgetSeconds + 300;
            }
            return CalculateTimeoutSeconds(tenants);
        }

        public bool TryAcquire()
        {
            _sem = _cycleLocks.GetOrAdd(_key, _ => new SemaphoreSlim(1, 1));
            _acquired = _sem.Wait(0);
            if (_acquired)
            {
                _cycleStartTimes[_key] = DateTime.UtcNow;
            }
            return _acquired;
        }

        public static TimeSpan GetRunningCycleElapsed(string key)
        {
            string k = string.IsNullOrWhiteSpace(key) ? "GLOBAL_CYCLE" : key.Trim();
            if (_cycleStartTimes.TryGetValue(k, out DateTime start))
            {
                return DateTime.UtcNow - start;
            }
            return TimeSpan.Zero;
        }

        public void Dispose()
        {
            if (_acquired && _sem != null)
            {
                _acquired = false;
                _cycleStartTimes.TryRemove(_key, out _);
                _sem.Release();
            }
        }
    }
}
