using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;

namespace HangfireTemplate.Services
{
    public sealed class SyncControlStatus
    {
        public bool IsPaused { get; set; }
        public string ChangedBy { get; set; }
        public DateTime? ChangedAtUtc { get; set; }
        public string Note { get; set; }
    }

    public sealed class TenantControlStatus
    {
        public string TenantId { get; set; }
        public bool IsPaused { get; set; }
        public string ChangedBy { get; set; }
        public DateTime? ChangedAtUtc { get; set; }
        public string Note { get; set; }
    }

    public sealed class TenantRunRecord
    {
        public string TenantId { get; set; }
        public string JobType { get; set; }
        public string Status { get; set; }
        public long DurationMs { get; set; }
        public string Message { get; set; }
        public int DocsProcessed { get; set; }
        public DateTime TimestampUtc { get; set; }
    }

    public static class TenantRunHistoryTracker
    {
        private static readonly ConcurrentDictionary<string, ConcurrentQueue<TenantRunRecord>> _runsByTenant =
            new ConcurrentDictionary<string, ConcurrentQueue<TenantRunRecord>>(StringComparer.OrdinalIgnoreCase);
        private const int MaxRunsPerTenant = 50;

        public static void RecordRun(string tenantId, string jobType, string status, long durationMs, string message, int docsProcessed = 0)
        {
            string key = string.IsNullOrWhiteSpace(tenantId) ? "-" : tenantId.Trim();
            var record = new TenantRunRecord
            {
                TenantId = key,
                JobType = jobType,
                Status = status,
                DurationMs = durationMs,
                Message = message,
                DocsProcessed = docsProcessed,
                TimestampUtc = DateTime.UtcNow
            };

            var q = _runsByTenant.GetOrAdd(key, _ => new ConcurrentQueue<TenantRunRecord>());
            q.Enqueue(record);
            while (q.Count > MaxRunsPerTenant && q.TryDequeue(out _)) { }
        }

        public static TenantRunRecord GetLastRun(string tenantId)
        {
            string key = string.IsNullOrWhiteSpace(tenantId) ? "-" : tenantId.Trim();
            if (_runsByTenant.TryGetValue(key, out var q))
            {
                return q.ToArray().LastOrDefault();
            }
            return null;
        }

        public static IReadOnlyList<TenantRunRecord> GetRecentRuns(string tenantId = null, int limit = 50)
        {
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                if (_runsByTenant.TryGetValue(tenantId.Trim(), out var q))
                {
                    return q.ToArray().Reverse().Take(limit).ToList();
                }
                return new List<TenantRunRecord>();
            }

            var all = new List<TenantRunRecord>();
            foreach (var kvp in _runsByTenant)
            {
                all.AddRange(kvp.Value.ToArray());
            }
            return all.OrderByDescending(r => r.TimestampUtc).Take(limit).ToList();
        }

        public static void ResetForTesting()
        {
            _runsByTenant.Clear();
        }
    }

    public static class SyncControlService
    {
        private static readonly object _tableInitLock = new object();
        private static bool _tableInitialized = false;

        private static readonly object _cacheLock = new object();
        private static bool? _cachedIsPaused = null;
        private static DateTime _cacheExpiryUtc = DateTime.MinValue;
        private static bool _lastKnownIsPaused = false; // default: running (false)
        private static DateTime _lastWarningLoggedUtc = DateTime.MinValue;

        private static readonly ConcurrentDictionary<string, (bool IsPaused, DateTime ExpiryUtc)> _tenantPauseCache =
            new ConcurrentDictionary<string, (bool IsPaused, DateTime ExpiryUtc)>(StringComparer.OrdinalIgnoreCase);

        public static void InvalidateCache()
        {
            lock (_cacheLock)
            {
                _cachedIsPaused = null;
                _cacheExpiryUtc = DateTime.MinValue;
            }
            _tenantPauseCache.Clear();
        }

        private static string GetFastReadConnectionString(string rawConnStr)
        {
            if (string.IsNullOrWhiteSpace(rawConnStr)) return rawConnStr;
            try
            {
                var csb = new SqlConnectionStringBuilder(rawConnStr);
                csb.Pooling = true;
                if (csb.ConnectTimeout > 5 || csb.ConnectTimeout == 15)
                {
                    csb.ConnectTimeout = 5;
                }
                return csb.ConnectionString;
            }
            catch
            {
                return rawConnStr;
            }
        }

        public static void EnsureSchema(string connectionString)
        {
            if (_tableInitialized || string.IsNullOrWhiteSpace(connectionString)) return;
            lock (_tableInitLock)
            {
                if (_tableInitialized) return;
                try
                {
                    using (var conn = new SqlConnection(connectionString))
                    {
                        conn.Open();
                        string sql = @"
IF NOT EXISTS (SELECT * FROM sys.schemas WHERE name = 'Hangfire')
BEGIN
    EXEC('CREATE SCHEMA [Hangfire]');
END;

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[Hangfire].[TNX_SyncControl]') AND type in (N'U'))
BEGIN
    CREATE TABLE [Hangfire].[TNX_SyncControl] (
        [Id] INT NOT NULL PRIMARY KEY,
        [IsPaused] BIT NOT NULL CONSTRAINT [DF_TNX_SyncControl_IsPaused] DEFAULT (0),
        [ChangedBy] NVARCHAR(100) NULL,
        [ChangedAtUtc] DATETIME2(7) NOT NULL CONSTRAINT [DF_TNX_SyncControl_ChangedAtUtc] DEFAULT (SYSUTCDATETIME()),
        [Note] NVARCHAR(254) NULL
    );

    INSERT INTO [Hangfire].[TNX_SyncControl] ([Id], [IsPaused], [ChangedBy], [ChangedAtUtc], [Note])
    VALUES (1, 0, 'System', SYSUTCDATETIME(), 'Initial state: running');
END;

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[Hangfire].[TNX_TenantControl]') AND type in (N'U'))
BEGIN
    CREATE TABLE [Hangfire].[TNX_TenantControl] (
        [TenantId] NVARCHAR(50) NOT NULL PRIMARY KEY,
        [IsPaused] BIT NOT NULL CONSTRAINT [DF_TNX_TenantControl_IsPaused] DEFAULT (0),
        [ChangedBy] NVARCHAR(100) NULL,
        [ChangedAtUtc] DATETIME2(7) NOT NULL CONSTRAINT [DF_TNX_TenantControl_ChangedAtUtc] DEFAULT (SYSUTCDATETIME()),
        [Note] NVARCHAR(254) NULL
    );
END;";
                        using (var cmd = new SqlCommand(sql, conn))
                        {
                            cmd.ExecuteNonQuery();
                        }
                    }
                    _tableInitialized = true;
                }
                catch (Exception ex)
                {
                    TenXLogger.Error("Hangfire", "-", "-", "-", "SYNC_CONTROL_INIT", "Failed initializing [Hangfire].[TNX_SyncControl] table", ex);
                }
            }
        }

        public static bool IsPaused(string connectionString)
        {
            DateTime now = DateTime.UtcNow;
            lock (_cacheLock)
            {
                if (_cachedIsPaused.HasValue && now < _cacheExpiryUtc)
                {
                    return _cachedIsPaused.Value;
                }
            }

            try
            {
                var status = GetStatus(connectionString, throwOnDbError: true);
                lock (_cacheLock)
                {
                    _cachedIsPaused = status.IsPaused;
                    _cacheExpiryUtc = DateTime.UtcNow.AddSeconds(60);
                    _lastKnownIsPaused = status.IsPaused;
                }
                return status.IsPaused;
            }
            catch (Exception ex)
            {
                bool fallback;
                lock (_cacheLock)
                {
                    fallback = _lastKnownIsPaused;
                    if ((DateTime.UtcNow - _lastWarningLoggedUtc).TotalHours >= 1.0)
                    {
                        _lastWarningLoggedUtc = DateTime.UtcNow;
                        TenXLogger.Warn("Hangfire", "-", "-", "-", "SYNC_CONTROL_UNREADABLE",
                            $"Database unreadable when checking sync control pause status; using last known state ({(fallback ? "PAUSED" : "RUNNING")}). Error: {ex.Message}");
                    }
                    _cachedIsPaused = fallback;
                    _cacheExpiryUtc = DateTime.UtcNow.AddSeconds(15);
                }
                return fallback;
            }
        }

        public static SyncControlStatus GetStatus(string connectionString)
        {
            return GetStatus(connectionString, throwOnDbError: false);
        }

        public static SyncControlStatus GetStatus(string connectionString, bool throwOnDbError)
        {
            EnsureSchema(connectionString);
            var status = new SyncControlStatus { IsPaused = false, ChangedBy = "Default", ChangedAtUtc = DateTime.UtcNow, Note = "Default running" };
            if (string.IsNullOrWhiteSpace(connectionString)) return status;

            string fastConn = GetFastReadConnectionString(connectionString);
            try
            {
                using (var conn = new SqlConnection(fastConn))
                {
                    conn.Open();
                    string query = "SELECT TOP 1 [IsPaused], [ChangedBy], [ChangedAtUtc], [Note] FROM [Hangfire].[TNX_SyncControl] WHERE [Id] = 1;";
                    using (var cmd = new SqlCommand(query, conn))
                    {
                        cmd.CommandTimeout = 5;
                        using (var reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                status.IsPaused = !reader.IsDBNull(0) && reader.GetBoolean(0);
                                status.ChangedBy = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                                status.ChangedAtUtc = reader.IsDBNull(2) ? (DateTime?)null : reader.GetDateTime(2);
                                status.Note = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (throwOnDbError)
                {
                    throw;
                }
                TenXLogger.Error("Hangfire", "-", "-", "-", "SYNC_CONTROL_READ", "Failed reading sync control status; assuming unpaused", ex);
            }

            return status;
        }

        public static bool SetState(string connectionString, bool pause, string user, string note = null)
        {
            EnsureSchema(connectionString);
            try
            {
                using (var conn = new SqlConnection(connectionString))
                {
                    conn.Open();
                    string update = @"
UPDATE [Hangfire].[TNX_SyncControl]
SET [IsPaused] = @isPaused,
    [ChangedBy] = @changedBy,
    [ChangedAtUtc] = SYSUTCDATETIME(),
    [Note] = @note
WHERE [Id] = 1;
IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO [Hangfire].[TNX_SyncControl] ([Id], [IsPaused], [ChangedBy], [ChangedAtUtc], [Note])
    VALUES (1, @isPaused, @changedBy, SYSUTCDATETIME(), @note);
END;";
                    using (var cmd = new SqlCommand(update, conn))
                    {
                        cmd.Parameters.Add(new SqlParameter("@isPaused", SqlDbType.Bit) { Value = pause });
                        cmd.Parameters.Add(new SqlParameter("@changedBy", SqlDbType.NVarChar, 100) { Value = (object)user ?? DBNull.Value });
                        cmd.Parameters.Add(new SqlParameter("@note", SqlDbType.NVarChar, 254) { Value = (object)note ?? DBNull.Value });
                        cmd.ExecuteNonQuery();
                    }
                }

                lock (_cacheLock)
                {
                    _cachedIsPaused = pause;
                    _cacheExpiryUtc = DateTime.UtcNow.AddSeconds(60);
                    _lastKnownIsPaused = pause;
                }

                TenXLogger.Warn("Hangfire", "-", "-", "-", "SYNC_CONTROL_CHANGE", $"Sync state changed to {(pause ? "PAUSED" : "RUNNING")} by user '{user}'. Note: {note}");
                return true;
            }
            catch (Exception ex)
            {
                TenXLogger.Error("Hangfire", "-", "-", "-", "SYNC_CONTROL_WRITE", $"Failed setting sync state to {(pause ? "PAUSED" : "RUNNING")}", ex);
                return false;
            }
        }

        #region Tenant Level Control

        public static bool IsTenantPaused(string connectionString, string tenantId)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return false;
            string key = tenantId.Trim();
            DateTime now = DateTime.UtcNow;

            if (_tenantPauseCache.TryGetValue(key, out var cached) && now < cached.ExpiryUtc)
            {
                return cached.IsPaused;
            }

            if (string.IsNullOrWhiteSpace(connectionString)) return false;

            EnsureSchema(connectionString);
            string fastConn = GetFastReadConnectionString(connectionString);
            bool isPaused = false;
            try
            {
                using (var conn = new SqlConnection(fastConn))
                {
                    conn.Open();
                    string sql = "SELECT TOP 1 [IsPaused] FROM [Hangfire].[TNX_TenantControl] WHERE [TenantId] = @tenantId;";
                    using (var cmd = new SqlCommand(sql, conn))
                    {
                        cmd.CommandTimeout = 5;
                        cmd.Parameters.Add(new SqlParameter("@tenantId", SqlDbType.NVarChar, 50) { Value = key });
                        object val = cmd.ExecuteScalar();
                        if (val != null && val != DBNull.Value)
                        {
                            isPaused = Convert.ToBoolean(val);
                        }
                    }
                }
                _tenantPauseCache[key] = (isPaused, DateTime.UtcNow.AddSeconds(30));
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("Hangfire", key, "-", "-", "TENANT_CONTROL_READ_FAIL", $"Failed reading tenant pause state: {ex.Message}");
                if (cached.ExpiryUtc > DateTime.MinValue)
                {
                    isPaused = cached.IsPaused;
                }
            }

            return isPaused;
        }

        public static bool SetTenantState(string connectionString, string tenantId, bool pause, string user, string note = null)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return false;
            string key = tenantId.Trim();
            EnsureSchema(connectionString);

            try
            {
                using (var conn = new SqlConnection(connectionString))
                {
                    conn.Open();
                    string sql = @"
UPDATE [Hangfire].[TNX_TenantControl]
SET [IsPaused] = @isPaused,
    [ChangedBy] = @changedBy,
    [ChangedAtUtc] = SYSUTCDATETIME(),
    [Note] = @note
WHERE [TenantId] = @tenantId;
IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO [Hangfire].[TNX_TenantControl] ([TenantId], [IsPaused], [ChangedBy], [ChangedAtUtc], [Note])
    VALUES (@tenantId, @isPaused, @changedBy, SYSUTCDATETIME(), @note);
END;";
                    using (var cmd = new SqlCommand(sql, conn))
                    {
                        cmd.Parameters.Add(new SqlParameter("@tenantId", SqlDbType.NVarChar, 50) { Value = key });
                        cmd.Parameters.Add(new SqlParameter("@isPaused", SqlDbType.Bit) { Value = pause });
                        cmd.Parameters.Add(new SqlParameter("@changedBy", SqlDbType.NVarChar, 100) { Value = (object)user ?? DBNull.Value });
                        cmd.Parameters.Add(new SqlParameter("@note", SqlDbType.NVarChar, 254) { Value = (object)note ?? DBNull.Value });
                        cmd.ExecuteNonQuery();
                    }
                }

                _tenantPauseCache[key] = (pause, DateTime.UtcNow.AddSeconds(30));
                TenXLogger.Warn("Hangfire", key, "-", "-", "SYNC_CONTROL_CHANGE", $"Tenant '{key}' sync state changed to {(pause ? "PAUSED" : "RUNNING")} by user '{user}'. Note: {note}");
                return true;
            }
            catch (Exception ex)
            {
                TenXLogger.Error("Hangfire", key, "-", "-", "SYNC_CONTROL_WRITE", $"Failed setting tenant '{key}' sync state to {(pause ? "PAUSED" : "RUNNING")}", ex);
                return false;
            }
        }

        public static Dictionary<string, TenantControlStatus> GetAllTenantStates(string connectionString)
        {
            var result = new Dictionary<string, TenantControlStatus>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(connectionString)) return result;

            EnsureSchema(connectionString);
            string fastConn = GetFastReadConnectionString(connectionString);
            try
            {
                using (var conn = new SqlConnection(fastConn))
                {
                    conn.Open();
                    string sql = "SELECT [TenantId], [IsPaused], [ChangedBy], [ChangedAtUtc], [Note] FROM [Hangfire].[TNX_TenantControl];";
                    using (var cmd = new SqlCommand(sql, conn))
                    {
                        cmd.CommandTimeout = 5;
                        using (var reader = cmd.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                string tId = reader.IsDBNull(0) ? "" : reader.GetString(0);
                                bool isPaused = !reader.IsDBNull(1) && reader.GetBoolean(1);
                                string changedBy = reader.IsDBNull(2) ? "" : reader.GetString(2);
                                DateTime? changedAt = reader.IsDBNull(3) ? (DateTime?)null : reader.GetDateTime(3);
                                string note = reader.IsDBNull(4) ? "" : reader.GetString(4);

                                result[tId] = new TenantControlStatus
                                {
                                    TenantId = tId,
                                    IsPaused = isPaused,
                                    ChangedBy = changedBy,
                                    ChangedAtUtc = changedAt,
                                    Note = note
                                };

                                _tenantPauseCache[tId] = (isPaused, DateTime.UtcNow.AddSeconds(30));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("Hangfire", "-", "-", "-", "TENANT_CONTROL_READ_ALL_FAIL", $"Failed reading all tenant states: {ex.Message}");
            }
            return result;
        }

        #endregion

        #region Testing Hooks

        internal static void ResetCacheForTesting()
        {
            lock (_cacheLock)
            {
                _cachedIsPaused = null;
                _cacheExpiryUtc = DateTime.MinValue;
                _lastKnownIsPaused = false;
                _lastWarningLoggedUtc = DateTime.MinValue;
            }
            _tenantPauseCache.Clear();
            TenantRunHistoryTracker.ResetForTesting();
        }

        internal static void SetCacheForTesting(bool isPaused, TimeSpan duration, bool? lastKnown = null)
        {
            lock (_cacheLock)
            {
                _cachedIsPaused = isPaused;
                _cacheExpiryUtc = DateTime.UtcNow.Add(duration);
                if (lastKnown.HasValue)
                {
                    _lastKnownIsPaused = lastKnown.Value;
                }
            }
        }

        internal static bool HasActiveCache()
        {
            lock (_cacheLock)
            {
                return _cachedIsPaused.HasValue && DateTime.UtcNow < _cacheExpiryUtc;
            }
        }

        internal static bool GetLastKnownIsPaused()
        {
            lock (_cacheLock)
            {
                return _lastKnownIsPaused;
            }
        }

        internal static DateTime GetLastWarningLoggedUtc()
        {
            lock (_cacheLock)
            {
                return _lastWarningLoggedUtc;
            }
        }

        #endregion
    }
}
