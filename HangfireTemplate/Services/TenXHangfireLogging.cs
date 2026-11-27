using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Hangfire.Common;
using Hangfire.Logging;
using Hangfire.Server;
using Hangfire.States;

namespace HangfireTemplate.Services
{
    internal sealed class TenXHangfireLogProvider : ILogProvider
    {
        public ILog GetLogger(string name)
        {
            return new TenXHangfireLog(name);
        }

        private sealed class TenXHangfireLog : ILog
        {
            private readonly string _name;

            public TenXHangfireLog(string name)
            {
                _name = string.IsNullOrWhiteSpace(name) ? "Hangfire" : name;
            }

            public bool Log(LogLevel logLevel, Func<string> messageFunc, Exception exception = null)
            {
                if (logLevel < LogLevel.Info)
                {
                    return false;
                }

                if (messageFunc == null && exception == null)
                {
                    return true;
                }

                string msg = messageFunc != null ? messageFunc() : string.Empty;
                string fullMsg = $"[{_name}] {msg}";

                switch (logLevel)
                {
                    case LogLevel.Warn:
                        TenXLogger.Warn("Hangfire", "-", "-", "-", "HF_LOG", fullMsg);
                        break;
                    case LogLevel.Error:
                        TenXLogger.Error("Hangfire", "-", "-", "-", "HF_LOG", fullMsg, exception);
                        break;
                    case LogLevel.Fatal:
                        TenXLogger.Fatal("Hangfire", "-", "-", "-", "HF_LOG", fullMsg, exception);
                        break;
                    default:
                        TenXLogger.Info("Hangfire", "-", "-", "-", "HF_LOG", fullMsg);
                        break;
                }

                return true;
            }
        }
    }

    internal sealed class TenXHangfireJobFilter : JobFilterAttribute, IServerFilter, IElectStateFilter
    {
        private const string StopwatchKey = "TenX_JobStopwatch";
        public static readonly System.Threading.AsyncLocal<string> CurrentJobId = new System.Threading.AsyncLocal<string>();

        public static string JobId => CurrentJobId.Value ?? "-";

        public void OnPerforming(PerformingContext filterContext)
        {
            if (filterContext == null) return;
            try
            {
                filterContext.Items[StopwatchKey] = Stopwatch.StartNew();

                string jobId = filterContext.BackgroundJob?.Id ?? "-";
                CurrentJobId.Value = jobId;
                string typeMethod = FormatJobMethod(filterContext.BackgroundJob?.Job);
                string recurringId = TryGetRecurringJobId(filterContext);
                string args = FormatArguments(filterContext.BackgroundJob?.Job);

                TenXLogger.Info(
                    "Hangfire",
                    "-",
                    "-",
                    jobId,
                    "JOB_START",
                    $"Performing jobId={jobId}, method={typeMethod}, recurringJobId={recurringId}, args=[{args}]");
            }
            catch
            {
                // Never break job execution from logging filter
            }
        }

        public void OnPerformed(PerformedContext filterContext)
        {
            if (filterContext == null) return;
            try
            {
                CurrentJobId.Value = null;
                long elapsedMs = 0;
                if (filterContext.Items.ContainsKey(StopwatchKey) && filterContext.Items[StopwatchKey] is Stopwatch sw)
                {
                    sw.Stop();
                    elapsedMs = sw.ElapsedMilliseconds;
                }

                string jobId = filterContext.BackgroundJob?.Id ?? "-";
                string typeMethod = FormatJobMethod(filterContext.BackgroundJob?.Job);

                if (filterContext.Exception != null)
                {
                    TenXLogger.Error(
                        "Hangfire",
                        "-",
                        "-",
                        jobId,
                        "JOB_END",
                        $"Job failed jobId={jobId}, method={typeMethod}, elapsedMs={elapsedMs}",
                        filterContext.Exception);
                }
                else
                {
                    TenXLogger.Info(
                        "Hangfire",
                        "-",
                        "-",
                        jobId,
                        "JOB_END",
                        $"Job completed jobId={jobId}, method={typeMethod}, elapsedMs={elapsedMs}");
                }
            }
            catch
            {
                // Never break job execution from logging filter
            }
        }

        public void OnStateElection(ElectStateContext context)
        {
            if (context == null) return;
            try
            {
                string jobId = context.BackgroundJob?.Id ?? "-";
                string typeMethod = FormatJobMethod(context.BackgroundJob?.Job);
                IState state = context.CandidateState;
                string stateName = state?.Name ?? "Unknown";

                if (state is FailedState failedState)
                {
                    TenXLogger.Error(
                        "Hangfire",
                        "-",
                        "-",
                        jobId,
                        "JOB_STATE",
                        $"State={stateName}, jobId={jobId}, method={typeMethod}, reason={failedState.Reason}",
                        failedState.Exception);
                    return;
                }

                if (state is ScheduledState scheduledState)
                {
                    string retryCount = "-";
                    try
                    {
                        retryCount = context.GetJobParameter<string>("RetryCount") ?? "-";
                    }
                    catch { }

                    TenXLogger.Warn(
                        "Hangfire",
                        "-",
                        "-",
                        jobId,
                        "JOB_STATE",
                        $"State={stateName}, jobId={jobId}, method={typeMethod}, attempt={retryCount}, enqueueAtUtc={scheduledState.EnqueueAt:yyyy-MM-dd HH:mm:ss}, reason={scheduledState.Reason}");
                    return;
                }

                TenXLogger.Info(
                    "Hangfire",
                    "-",
                    "-",
                    jobId,
                    "JOB_STATE",
                    $"State={stateName}, jobId={jobId}, method={typeMethod}, reason={state?.Reason}");
            }
            catch
            {
                // Never break state transitions from logging filter
            }
        }

        private static string FormatJobMethod(Job job)
        {
            if (job == null) return "-";
            return $"{job.Type?.Name}.{job.Method?.Name}";
        }

        private static string FormatArguments(Job job)
        {
            if (job?.Args == null || job.Args.Count == 0) return string.Empty;
            return string.Join(", ", job.Args.Select(a => TenXLogger.Redact(Convert.ToString(a, CultureInfo.InvariantCulture) ?? "null")));
        }

        private static string TryGetRecurringJobId(PerformingContext context)
        {
            try
            {
                string id = context.GetJobParameter<string>("RecurringJobId");
                return string.IsNullOrWhiteSpace(id) ? "-" : id;
            }
            catch
            {
                return "-";
            }
        }
    }
}
