using System;
using System.Collections.Concurrent;
using System.Data.Odbc;
using System.Data.SqlClient;
using System.Net;
using System.Net.Sockets;

namespace HangfireTemplate.Services
{
    /// <summary>
    /// Centralized failure tracking:
    /// 1. Connect-failure backoff (1, 2, 4, 8, max 15 minutes) after connect, DNS, or driver failures.
    /// 2. Error message deduplication and repeat count logging.
    /// Resets automatically on tenant success.
    /// </summary>
    public static class TenantFailureTracker
    {
        private static readonly ConcurrentDictionary<string, int> _backoffMinutes =
            new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, DateTime> _nextRetryUtc =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, string> _lastErrorMessage =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, DateTime> _firstOccurrenceUtc =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, int> _repeatCount =
            new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, Exception> _lastException =
            new ConcurrentDictionary<string, Exception>(StringComparer.OrdinalIgnoreCase);

        public static Exception GetLastException(string tenantId)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return null;
            _lastException.TryGetValue(tenantId, out Exception ex);
            return ex;
        }

        public static bool ShouldSkipTenant(string tenantId)
        {
            return ShouldSkipTenant(tenantId, out _);
        }

        /// <summary>
        /// Checks if a tenant is currently in connect-failure backoff.
        /// </summary>
        public static bool ShouldSkipTenant(string tenantId, out string skipMessage)
        {
            skipMessage = null;
            if (string.IsNullOrWhiteSpace(tenantId)) return false;

            if (_nextRetryUtc.TryGetValue(tenantId, out DateTime nextRetry))
            {
                DateTime now = DateTime.UtcNow;
                if (now < nextRetry)
                {
                    skipMessage = $"skipped, retry at {nextRetry.ToLocalTime():yyyy-MM-dd HH:mm:ss}";
                    return true;
                }
            }

            return false;
        }

        public static void RecordFailure(string tenantId, string errorMessage, string operation = "SYNC")
        {
            RecordFailure(tenantId, new InvalidOperationException(errorMessage ?? string.Empty), operation);
        }

        /// <summary>
        /// Records an exception for a tenant, advancing backoff if it is a connect/DNS/driver failure,
        /// and compressing repeated identical error messages.
        /// </summary>
        public static void RecordFailure(string tenantId, Exception ex, string operation = "SYNC")
        {
            if (string.IsNullOrWhiteSpace(tenantId) || ex == null) return;

            _lastException[tenantId] = ex;
            string msg = ex.Message ?? string.Empty;

            // Check if connection, DNS, or driver failure
            if (IsConnectDnsOrDriverFailure(ex))
            {
                int currentBackoff = _backoffMinutes.GetOrAdd(tenantId, 0);
                int nextBackoff;
                if (currentBackoff <= 0) nextBackoff = 1;
                else if (currentBackoff == 1) nextBackoff = 2;
                else if (currentBackoff == 2) nextBackoff = 4;
                else if (currentBackoff == 4) nextBackoff = 8;
                else nextBackoff = 15;

                _backoffMinutes[tenantId] = nextBackoff;
                DateTime retryTime = DateTime.UtcNow.AddMinutes(nextBackoff);
                _nextRetryUtc[tenantId] = retryTime;

                TenXLogger.Warn("TenantFailureTracker", tenantId, "-", "-", "CONNECT_BACKOFF",
                    $"Tenant '{tenantId}' connect/DNS/driver failure. Next retry backed off by {nextBackoff}m (retry at {retryTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}): {msg}");
            }

            // Error compression: full exception first time, then one line for repeated identical errors
            string lastMsg;
            if (_lastErrorMessage.TryGetValue(tenantId, out lastMsg) && string.Equals(lastMsg, msg, StringComparison.Ordinal))
            {
                int count = _repeatCount.AddOrUpdate(tenantId, 2, (_, c) => c + 1);
                _firstOccurrenceUtc.TryGetValue(tenantId, out DateTime firstTime);
                TenXLogger.Warn("Hangfire", tenantId, "-", "-", "REPEAT_ERROR",
                    $"Tenant '{tenantId}' same error repeated {count} times since {firstTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            }
            else
            {
                _lastErrorMessage[tenantId] = msg;
                _firstOccurrenceUtc[tenantId] = DateTime.UtcNow;
                _repeatCount[tenantId] = 1;
                TenXLogger.Error("Hangfire", tenantId, "-", "-", "TENANT_EXEC_FAIL", $"Tenant '{tenantId}' failed: {msg}", ex);
            }
        }

        /// <summary>
        /// Clears all backoff and error tracking for a tenant on successful run.
        /// </summary>
        public static void RecordSuccess(string tenantId)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return;

            _backoffMinutes.TryRemove(tenantId, out _);
            _nextRetryUtc.TryRemove(tenantId, out _);
            _lastErrorMessage.TryRemove(tenantId, out _);
            _firstOccurrenceUtc.TryRemove(tenantId, out _);
            _repeatCount.TryRemove(tenantId, out _);
            _lastException.TryRemove(tenantId, out _);
        }

        public static int GetRepeatCount(string tenantId)
        {
            return _repeatCount.TryGetValue(tenantId, out int c) ? c : 0;
        }

        public static int GetCurrentBackoffMinutes(string tenantId)
        {
            return _backoffMinutes.TryGetValue(tenantId, out int b) ? b : 0;
        }

        public static void ResetAll()
        {
            _backoffMinutes.Clear();
            _nextRetryUtc.Clear();
            _lastErrorMessage.Clear();
            _firstOccurrenceUtc.Clear();
            _repeatCount.Clear();
            _lastException.Clear();
        }

        public static bool IsConnectDnsOrDriverFailure(Exception ex)
        {
            if (ex == null) return false;

            Exception cur = ex;
            while (cur != null)
            {
                if (cur is SocketException) return true;
                if (cur is WebException we && (we.Status == WebExceptionStatus.NameResolutionFailure ||
                                               we.Status == WebExceptionStatus.ConnectFailure ||
                                               we.Status == WebExceptionStatus.Timeout))
                {
                    return true;
                }
                if (cur is OdbcException odbcEx)
                {
                    foreach (OdbcError err in odbcEx.Errors)
                    {
                        if (string.Equals(err.SQLState, "IM002", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(err.SQLState, "IM014", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(err.SQLState, "08S01", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(err.SQLState, "08001", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
                if (cur is SqlException sqlEx)
                {
                    foreach (SqlError err in sqlEx.Errors)
                    {
                        switch (err.Number)
                        {
                            case -2:    // Timeout expired
                            case -1:    // Connection broken / transport error
                            case 2:     // Network path / instance not found
                            case 53:    // Named pipes / TCP connection error
                            case 233:   // No process is on the other end of the pipe
                            case 4060:  // Cannot open database requested by the login
                            case 10053: // Software caused connection abort
                            case 10054: // Connection reset by peer
                            case 10060: // Connection timed out
                            case 10061: // Connection refused
                            case 10928: // Resource limit reached
                            case 10929: // Resource limit reached
                            case 11001: // Host not found
                            case 18456: // Login failed
                            case 40197: // Service encountered an error processing request
                            case 40501: // Service is currently busy
                            case 40613: // Database currently unavailable
                                return true;
                        }
                    }
                }

                string msg = cur.Message ?? string.Empty;
                if (msg.IndexOf("IM002", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("IM014", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("No such host is known", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("NameResolutionFailure", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("Connection refused", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("driver failure", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("Cannot connect", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                cur = cur.InnerException;
            }

            return false;
        }
    }
}
