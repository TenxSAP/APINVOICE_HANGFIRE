using System;
using System.Text.RegularExpressions;

namespace HangfireTemplate.Services
{
    public sealed class HeartbeatContext
    {
        public DateTime UtcNow { get; set; }
        public DateTime StartedUtc { get; set; }
        public bool IsPaused { get; set; }
        public int TenantsLoaded { get; set; }
        public DateTime? LastApCycleEndUtc { get; set; }
        public string LastApCycleResult { get; set; }
        public DateTime? LastArCycleEndUtc { get; set; }
        public string LastArCycleResult { get; set; }
        public string EffectiveApSchedule { get; set; }
        public string EffectiveArSchedule { get; set; }
    }

    public sealed class HeartbeatResult
    {
        public int StatusCode { get; set; }
        public bool IsHealthy => StatusCode == 200;
        public string Status => IsHealthy ? "OK" : "DEGRADED";
        public DateTime StartedUtc { get; set; }
        public double UptimeMinutes { get; set; }
        public bool IsPaused { get; set; }
        public int TenantsLoaded { get; set; }
        public string LastApCycleEndUtc { get; set; }
        public string LastApCycleResult { get; set; }
        public string LastArCycleEndUtc { get; set; }
        public string LastArCycleResult { get; set; }
        public string EffectiveApSchedule { get; set; }
        public string EffectiveArSchedule { get; set; }
        public string Reason { get; set; }
    }

    public static class HeartbeatTracker
    {
        private static DateTime _startedUtc = DateTime.UtcNow;
        private static DateTime? _lastApCycleEndUtc;
        private static string _lastApCycleResult = "N/A";
        private static long _lastApDurationMs;
        private static int _lastApOkCount;
        private static int _lastApFailCount;
        private static int _lastApSkipCount;

        private static DateTime? _lastArCycleEndUtc;
        private static string _lastArCycleResult = "N/A";
        private static long _lastArDurationMs;
        private static int _lastArOkCount;
        private static int _lastArFailCount;
        private static int _lastArSkipCount;

        public static DateTime StartedUtc
        {
            get => _startedUtc;
            set => _startedUtc = value;
        }

        public static DateTime? LastApCycleEndUtc => _lastApCycleEndUtc;
        public static string LastApCycleResult => _lastApCycleResult;
        public static long LastApDurationMs => _lastApDurationMs;
        public static int LastApOkCount => _lastApOkCount;
        public static int LastApFailCount => _lastApFailCount;
        public static int LastApSkipCount => _lastApSkipCount;

        public static DateTime? LastArCycleEndUtc => _lastArCycleEndUtc;
        public static string LastArCycleResult => _lastArCycleResult;
        public static long LastArDurationMs => _lastArDurationMs;
        public static int LastArOkCount => _lastArOkCount;
        public static int LastArFailCount => _lastArFailCount;
        public static int LastArSkipCount => _lastArSkipCount;

        public static void RecordApCycleEnd(DateTime endUtc, string result, long durationMs, int okCount = 0, int failCount = 0, int skipCount = 0)
        {
            _lastApCycleEndUtc = endUtc;
            _lastApCycleResult = result;
            _lastApDurationMs = durationMs;
            _lastApOkCount = okCount;
            _lastApFailCount = failCount;
            _lastApSkipCount = skipCount;
        }

        public static void RecordArCycleEnd(DateTime endUtc, string result, long durationMs, int okCount = 0, int failCount = 0, int skipCount = 0)
        {
            _lastArCycleEndUtc = endUtc;
            _lastArCycleResult = result;
            _lastArDurationMs = durationMs;
            _lastArOkCount = okCount;
            _lastArFailCount = failCount;
            _lastArSkipCount = skipCount;
        }

        public static void ResetForTesting(DateTime? startedUtc = null)
        {
            _startedUtc = startedUtc ?? DateTime.UtcNow;
            _lastApCycleEndUtc = null;
            _lastApCycleResult = "N/A";
            _lastApDurationMs = 0;
            _lastApOkCount = 0;
            _lastApFailCount = 0;
            _lastApSkipCount = 0;

            _lastArCycleEndUtc = null;
            _lastArCycleResult = "N/A";
            _lastArDurationMs = 0;
            _lastArOkCount = 0;
            _lastArFailCount = 0;
            _lastArSkipCount = 0;
        }
    }

    public static class HeartbeatEvaluator
    {
        private static int ParseStepField(string field, int defaultStep)
        {
            if (string.IsNullOrWhiteSpace(field)) return defaultStep;
            string f = field.Trim();
            if (f == "*") return 1;

            var mSlash = Regex.Match(f, @"^(?:\*|\d+-\d+)/(\d+)$");
            if (mSlash.Success && int.TryParse(mSlash.Groups[1].Value, out int stepVal) && stepVal > 0)
            {
                return stepVal;
            }

            return defaultStep;
        }

        public static int ParseCronIntervalSeconds(string cron, int defaultIntervalSeconds = 600)
        {
            if (string.IsNullOrWhiteSpace(cron)) return defaultIntervalSeconds;
            string[] parts = cron.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 6)
            {
                if (parts[0] == "*" || parts[0].Contains("/"))
                {
                    return ParseStepField(parts[0], defaultIntervalSeconds);
                }
                if (parts[1] == "*" || parts[1].Contains("/"))
                {
                    return ParseStepField(parts[1], 10) * 60;
                }
                return defaultIntervalSeconds;
            }

            if (parts.Length == 5 && (parts[0] == "*" || parts[0].Contains("/")))
            {
                return ParseStepField(parts[0], 10) * 60;
            }

            return defaultIntervalSeconds;
        }

        public static int ParseCronIntervalMinutes(string cron, int defaultInterval = 10)
        {
            int seconds = ParseCronIntervalSeconds(cron, defaultInterval * 60);
            return Math.Max(1, seconds / 60);
        }

        public static HeartbeatResult Evaluate(HeartbeatContext ctx)
        {
            var result = new HeartbeatResult
            {
                StatusCode = 200,
                StartedUtc = ctx.StartedUtc,
                UptimeMinutes = Math.Round((ctx.UtcNow - ctx.StartedUtc).TotalMinutes, 1),
                IsPaused = ctx.IsPaused,
                TenantsLoaded = ctx.TenantsLoaded,
                LastApCycleEndUtc = ctx.LastApCycleEndUtc.HasValue ? ctx.LastApCycleEndUtc.Value.ToString("yyyy-MM-dd HH:mm:ss") : "Never",
                LastApCycleResult = ctx.LastApCycleResult ?? "N/A",
                LastArCycleEndUtc = ctx.LastArCycleEndUtc.HasValue ? ctx.LastArCycleEndUtc.Value.ToString("yyyy-MM-dd HH:mm:ss") : "Never",
                LastArCycleResult = ctx.LastArCycleResult ?? "N/A",
                EffectiveApSchedule = ctx.EffectiveApSchedule,
                EffectiveArSchedule = ctx.EffectiveArSchedule
            };

            // Rule: Returns 503 when sync is not paused, app has been up for more than 15 minutes,
            // and the last AP cycle ended more than 2.5 times the AP schedule interval ago (minimum 1 minute)
            if (!ctx.IsPaused && (ctx.UtcNow - ctx.StartedUtc).TotalMinutes > 15.0)
            {
                int apIntervalSeconds = ParseCronIntervalSeconds(ctx.EffectiveApSchedule, 600);
                double thresholdMinutes = Math.Max(1.0, (2.5 * apIntervalSeconds) / 60.0);
                string scheduleDesc = apIntervalSeconds < 60
                    ? $"{apIntervalSeconds}s"
                    : $"{Math.Max(1, apIntervalSeconds / 60)}m";

                double minutesSinceLastAp = ctx.LastApCycleEndUtc.HasValue
                    ? (ctx.UtcNow - ctx.LastApCycleEndUtc.Value).TotalMinutes
                    : (ctx.UtcNow - ctx.StartedUtc).TotalMinutes;

                if (minutesSinceLastAp > thresholdMinutes)
                {
                    result.StatusCode = 503;
                    result.Reason = $"Last AP cycle completed {minutesSinceLastAp:F1} minutes ago, exceeding threshold of {thresholdMinutes:F1} minutes (2.5x {scheduleDesc} schedule).";
                    return result;
                }
            }

            result.Reason = "System healthy.";
            return result;
        }
    }
}
