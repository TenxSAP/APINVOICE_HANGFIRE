using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace HangfireTemplate.Services
{
    internal static class TenXLogger
    {
        private const string DefaultLogRoot = @"C:\10XLogs";
        private const int DefaultMaxFileMb = 20;
        private const int DefaultRetentionDays = 30;
        private const string EventLogSource = "10XCompliance";

        private static readonly object _writeLock = new object();
        private static readonly AsyncLocal<string> _databaseContext = new AsyncLocal<string>();
        private static readonly AsyncLocal<string> _tenantContext = new AsyncLocal<string>();
        private static readonly string[] AreaFolders = { "Hangfire", "TaxillaSync", "Errors" };

        private static string _databaseTag = "UNKNOWN";

        internal static string DatabaseTag
        {
            get => _databaseTag;
            set => _databaseTag = string.IsNullOrWhiteSpace(value) ? "UNKNOWN" : SanitizeDatabaseTag(value);
        }

        internal static string SanitizeDatabaseTag(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "UNKNOWN";
            char[] invalidChars = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name.Trim())
            {
                if (char.IsWhiteSpace(ch) || ch == '/' || ch == '\\' || invalidChars.Contains(ch))
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(ch);
                }
            }
            string sanitized = sb.ToString().Trim('_', '.');
            return string.IsNullOrWhiteSpace(sanitized) ? "UNKNOWN" : sanitized;
        }

        private sealed class DatabaseScopeDisposable : IDisposable
        {
            private readonly string _previous;
            private bool _disposed;

            public DatabaseScopeDisposable(string previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _databaseContext.Value = _previous;
            }
        }

        private sealed class TenantScopeDisposable : IDisposable
        {
            private readonly string _prevTenant;
            private readonly string _prevDb;
            private bool _disposed;

            public TenantScopeDisposable(string prevTenant, string prevDb)
            {
                _prevTenant = prevTenant;
                _prevDb = prevDb;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _tenantContext.Value = _prevTenant;
                _databaseContext.Value = _prevDb;
            }
        }

        internal static string CurrentTenantId => string.IsNullOrWhiteSpace(_tenantContext.Value) ? null : _tenantContext.Value;

        internal static string CurrentDatabase => string.IsNullOrWhiteSpace(_databaseContext.Value) ? null : _databaseContext.Value;

        internal static IDisposable BeginTenantScope(string tenantId, string databaseName)
        {
            string prevTenant = _tenantContext.Value;
            string prevDb = _databaseContext.Value;
            _tenantContext.Value = string.IsNullOrWhiteSpace(tenantId) ? "-" : tenantId.Trim();
            _databaseContext.Value = string.IsNullOrWhiteSpace(databaseName) ? "UNKNOWN" : databaseName.Trim();
            return new TenantScopeDisposable(prevTenant, prevDb);
        }

        internal static IDisposable BeginDatabaseScope(string databaseName)
        {
            string previous = _databaseContext.Value;
            _databaseContext.Value = string.IsNullOrWhiteSpace(databaseName) ? "UNKNOWN" : databaseName.Trim();
            return new DatabaseScopeDisposable(previous);
        }

        private static string _overrideLogRoot;
        private static long? _overrideMaxFileBytes;
        private static int? _overrideRetentionDays;
        private static bool _fallbackActive;
        private static bool _fallbackWarningLogged;
        private static DateTime _lastRetentionCheckDate = DateTime.MinValue;

        private static readonly Regex BearerTokenRegex = new Regex(@"(Bearer\s+)[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex BasicTokenRegex = new Regex(@"(Basic\s+)[A-Za-z0-9+/=]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SecretKeyValueRegex = new Regex(@"(""?(?:Password|SapPassword|ClientSecret|AccessToken|access_token|Authorization|B1SESSION|ROUTEID)""?\s*[:=]\s*""?)([^"",\s\}&;]+)(""?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ConnStrPwdRegex = new Regex(@"(;\s*(?:Password|PWD)\s*=\s*)([^;]+)(;?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ConnStrPwdStartRegex = new Regex(@"(\b(?:Password|PWD)\s*=\s*)([^;]+)(;?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal sealed class TimedStepScope : IDisposable
        {
            private readonly string _area;
            private readonly string _runId;
            private readonly string _docRef;
            private readonly string _txId;
            private readonly string _step;
            private readonly string _startMessage;
            private readonly Stopwatch _sw;
            private bool _disposed;

            public TimedStepScope(string area, string runId, string docRef, string txId, string step, string message)
            {
                _area = area;
                _runId = runId;
                _docRef = docRef;
                _txId = txId;
                _step = step;
                _startMessage = message;
                _sw = Stopwatch.StartNew();
                Step(_area, _runId, _docRef, _txId, _step, $"{_startMessage} [START]");
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _sw.Stop();
                Step(_area, _runId, _docRef, _txId, _step, $"{_startMessage} [END elapsedMs={_sw.ElapsedMilliseconds}]");
            }
        }

        internal static void ConfigureForTests(string logRoot, long? maxFileBytes = null, int? retentionDays = null)
        {
            lock (_writeLock)
            {
                _overrideLogRoot = logRoot;
                _overrideMaxFileBytes = maxFileBytes;
                _overrideRetentionDays = retentionDays;
                _fallbackActive = false;
                _fallbackWarningLogged = false;
                _lastRetentionCheckDate = DateTime.MinValue;
            }
        }

        internal static void ResetTestConfiguration()
        {
            ConfigureForTests(null, null, null);
        }

        internal static string GetConfiguredLogRoot()
        {
            if (!string.IsNullOrWhiteSpace(_overrideLogRoot))
            {
                return _overrideLogRoot.Trim();
            }

            string cfg = ConfigurationManager.AppSettings["TenXLogRoot"];
            return string.IsNullOrWhiteSpace(cfg) ? DefaultLogRoot : cfg.Trim();
        }

        internal static string GetFallbackLogRoot()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs", "10XLogs");
        }

        internal static string GetEffectiveLogRoot()
        {
            return _fallbackActive ? GetFallbackLogRoot() : GetConfiguredLogRoot();
        }

        internal static long GetMaxFileBytes()
        {
            if (_overrideMaxFileBytes.HasValue && _overrideMaxFileBytes.Value > 0)
            {
                return _overrideMaxFileBytes.Value;
            }

            int parsed;
            string raw = ConfigurationManager.AppSettings["TenXLogMaxFileMB"];
            int mb = int.TryParse(raw, out parsed) && parsed > 0 ? parsed : DefaultMaxFileMb;
            return mb * 1024L * 1024L;
        }

        internal static int GetRetentionDays()
        {
            if (_overrideRetentionDays.HasValue && _overrideRetentionDays.Value > 0)
            {
                return _overrideRetentionDays.Value;
            }

            int parsed;
            string raw = ConfigurationManager.AppSettings["TenXLogRetentionDays"];
            return int.TryParse(raw, out parsed) && parsed > 0 ? parsed : DefaultRetentionDays;
        }

        internal static void Info(string area, string runId, string docRef, string txId, string step, string message)
        {
            Write("INFO", area, runId, docRef, txId, step, message, null);
        }

        internal static void Warn(string area, string runId, string docRef, string txId, string step, string message)
        {
            Write("WARNING", area, runId, docRef, txId, step, message, null);
        }

        internal static void Error(string area, string runId, string docRef, string txId, string step, string message, Exception ex = null)
        {
            Write("ERROR", area, runId, docRef, txId, step, message, ex);
        }

        internal static void Fatal(string area, string runId, string docRef, string txId, string step, string message, Exception ex = null)
        {
            Write("FATAL", area, runId, docRef, txId, step, message, ex);
        }

        internal static void Step(string area, string runId, string stepName, string message)
        {
            Step(area, runId, "-", "-", stepName, message);
        }

        internal static void Step(string area, string runId, string docRef, string txId, string stepName, string message)
        {
            Write("INFO", area, runId, docRef, txId, stepName, message, null);
        }

        internal static TimedStepScope BeginStep(string area, string runId, string docRef, string txId, string stepName, string message)
        {
            return new TimedStepScope(area, runId, docRef, txId, stepName, message);
        }

        internal static string Redact(string input)
        {
            if (string.IsNullOrEmpty(input)) return string.Empty;

            string redacted = BearerTokenRegex.Replace(input, "$1***REDACTED***");
            redacted = BasicTokenRegex.Replace(redacted, "$1***REDACTED***");
            redacted = SecretKeyValueRegex.Replace(redacted, "$1***REDACTED***$3");
            redacted = ConnStrPwdRegex.Replace(redacted, "$1***REDACTED***$3");
            redacted = ConnStrPwdStartRegex.Replace(redacted, "$1***REDACTED***$3");

            // Ensure raw U_XML payload content is never written to central logs
            if (redacted.IndexOf("<StandardBusinessDocument", StringComparison.OrdinalIgnoreCase) >= 0
                || redacted.IndexOf("<Invoice", StringComparison.OrdinalIgnoreCase) >= 0
                || redacted.IndexOf("<CreditNote", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                redacted = $"<xml-redacted; length={redacted.Length}>";
            }

            return redacted;
        }

        internal static string FormatLine(
            DateTime timestamp,
            string level,
            string area,
            string runId,
            string docRef,
            string txId,
            string step,
            string message)
        {
            string cleanMsg = SanitizeField(Redact(message));
            string db = CurrentDatabase ?? DatabaseTag;
            string tenant = CurrentTenantId;
            if (!string.IsNullOrEmpty(tenant) && tenant != "-")
            {
                cleanMsg = $"[TENANT: {SanitizeField(tenant)}] {cleanMsg}";
            }
            if (!string.IsNullOrEmpty(db))
            {
                cleanMsg = $"[DATABASE: {SanitizeField(db)}] {cleanMsg}";
            }
            return string.Join(" | ",
                timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                SanitizeField(string.IsNullOrWhiteSpace(level) ? "INFO" : level),
                SanitizeField(string.IsNullOrWhiteSpace(area) ? "TaxillaSync" : area),
                SanitizeField(string.IsNullOrWhiteSpace(runId) ? "-" : runId),
                SanitizeField(string.IsNullOrWhiteSpace(docRef) ? "-" : docRef),
                SanitizeField(string.IsNullOrWhiteSpace(txId) ? "-" : txId),
                SanitizeField(string.IsNullOrWhiteSpace(step) ? "-" : step),
                cleanMsg);
        }

        private static string SanitizeField(string value)
        {
            if (string.IsNullOrEmpty(value)) return "-";
            return value
                .Replace("\r\n", " \\n ")
                .Replace("\n", " \\n ")
                .Replace("\r", " \\n ")
                .Replace("|", "/");
        }

        private static void Write(
            string level,
            string area,
            string runId,
            string docRef,
            string txId,
            string step,
            string message,
            Exception ex)
        {
            try
            {
                DateTime now = DateTime.Now;
                string fullMessage = message ?? string.Empty;
                if (ex != null)
                {
                    fullMessage = string.IsNullOrEmpty(fullMessage)
                        ? ex.ToString()
                        : $"{fullMessage} | Exception: {ex}";
                }

                string line = FormatLine(now, level, area, runId, docRef, txId, step, fullMessage);
                string areaFolder = string.Equals(area, "Hangfire", StringComparison.OrdinalIgnoreCase)
                    ? "Hangfire"
                    : "TaxillaSync";
                bool isErrorOrWarn = string.Equals(level, "WARNING", StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(level, "ERROR", StringComparison.OrdinalIgnoreCase)
                                  || string.Equals(level, "FATAL", StringComparison.OrdinalIgnoreCase);

                lock (_writeLock)
                {
                    string root = GetEffectiveLogRoot();
                    try
                    {
                        EnsureFoldersExist(root);
                        RunDailyRetentionIfNeeded(root, now.Date);
                        AppendLineToArea(root, areaFolder, now, line);
                        if (isErrorOrWarn)
                        {
                            AppendLineToArea(root, "Errors", now, line);
                        }
                    }
                    catch (Exception primaryEx)
                    {
                        if (!_fallbackActive)
                        {
                            _fallbackActive = true;
                            string fallbackRoot = GetFallbackLogRoot();
                            try
                            {
                                EnsureFoldersExist(fallbackRoot);
                                if (!_fallbackWarningLogged)
                                {
                                    _fallbackWarningLogged = true;
                                    string warnMsg = $"Primary log root '{root}' is not writable ({primaryEx.Message}). Falling back to '{fallbackRoot}'.";
                                    string warnLine = FormatLine(now, "WARNING", areaFolder, runId, "-", "-", "LOG_FALLBACK", warnMsg);
                                    AppendLineToArea(fallbackRoot, areaFolder, now, warnLine);
                                    AppendLineToArea(fallbackRoot, "Errors", now, warnLine);
                                    TryWriteEventLog(warnMsg, EventLogEntryType.Warning);
                                }
                                AppendLineToArea(fallbackRoot, areaFolder, now, line);
                                if (isErrorOrWarn)
                                {
                                    AppendLineToArea(fallbackRoot, "Errors", now, line);
                                }
                            }
                            catch (Exception fallbackEx)
                            {
                                TryWriteEventLog($"TenXLogger failed on both '{root}' ({primaryEx.Message}) and '{fallbackRoot}' ({fallbackEx.Message}).", EventLogEntryType.Error);
                            }
                        }
                        else
                        {
                            TryWriteEventLog($"TenXLogger failed writing to '{root}': {primaryEx.Message}", EventLogEntryType.Error);
                        }
                    }
                }
            }
            catch
            {
                // Logger must never throw into callers
            }
        }

        private static void EnsureFoldersExist(string root)
        {
            if (!Directory.Exists(root))
            {
                Directory.CreateDirectory(root);
            }
            foreach (string folder in AreaFolders)
            {
                string path = Path.Combine(root, folder);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
            }
        }

        private static void AppendLineToArea(string root, string areaFolder, DateTime timestamp, string line)
        {
            string dir = Path.Combine(root, areaFolder);
            string tag = DatabaseTag;
            string basePrefix = $"{tag}_{areaFolder}_{timestamp:yyyyMMdd}";
            string targetFile = ResolveWritableRollFile(dir, basePrefix, GetMaxFileBytes());

            string fullTarget = Path.GetFullPath(targetFile);
            string mutexName = BuildFileMutexName(fullTarget);
            Mutex fileMutex = null;
            bool acquired = false;
            try
            {
                fileMutex = new Mutex(false, mutexName);
                try
                {
                    acquired = fileMutex.WaitOne(5000);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                using (var fs = new FileStream(targetFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                using (var writer = new StreamWriter(fs, Encoding.UTF8))
                {
                    writer.WriteLine(line);
                    writer.Flush();
                    fs.Flush();
                }
            }
            finally
            {
                if (acquired && fileMutex != null)
                {
                    try { fileMutex.ReleaseMutex(); } catch { }
                }
                fileMutex?.Dispose();
            }
        }

        internal static string BuildFileMutexName(string fullPath)
        {
            string normalized = (fullPath ?? string.Empty).Trim().ToLowerInvariant();
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
                string hex = BitConverter.ToString(hash).Replace("-", string.Empty).Substring(0, 32);
                return @"Global\TenXLog_" + hex;
            }
        }

        private static string ResolveWritableRollFile(string dir, string basePrefix, long maxBytes)
        {
            string basePath = Path.Combine(dir, basePrefix + ".log");
            if (!File.Exists(basePath) || new FileInfo(basePath).Length < maxBytes)
            {
                return basePath;
            }

            for (int i = 1; i <= 999; i++)
            {
                string rolledPath = Path.Combine(dir, $"{basePrefix}_{i:D3}.log");
                if (!File.Exists(rolledPath) || new FileInfo(rolledPath).Length < maxBytes)
                {
                    return rolledPath;
                }
            }

            return Path.Combine(dir, $"{basePrefix}_999.log");
        }

        private static void RunDailyRetentionIfNeeded(string root, DateTime today)
        {
            if (_lastRetentionCheckDate == today) return;
            _lastRetentionCheckDate = today;

            int retentionDays = GetRetentionDays();
            DateTime cutoffUtc = DateTime.UtcNow.AddDays(-retentionDays);

            foreach (string folder in AreaFolders)
            {
                string dir = Path.Combine(root, folder);
                if (!Directory.Exists(dir)) continue;

                foreach (string file in Directory.GetFiles(dir, "*.log", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoffUtc)
                        {
                            File.Delete(file);
                        }
                    }
                    catch
                    {
                        // Ignore single-file deletion errors during retention sweep
                    }
                }
            }
        }

        private static void TryWriteEventLog(string message, EventLogEntryType entryType)
        {
            try
            {
                if (!EventLog.SourceExists(EventLogSource))
                {
                    EventLog.CreateEventSource(EventLogSource, "Application");
                }
                EventLog.WriteEntry(EventLogSource, message, entryType);
            }
            catch
            {
                // EventLog may require elevation to create source; never throw from logger
            }
        }

        internal static string ReadLogFileTail(string path, int maxBytes = 2 * 1024 * 1024)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    bool truncated = false;
                    if (stream.Length > maxBytes)
                    {
                        stream.Seek(-maxBytes, SeekOrigin.End);
                        truncated = true;
                    }
                    using (var reader = new StreamReader(stream))
                    {
                        string content = reader.ReadToEnd();
                        return truncated ? "... [TRUNCATED - Showing last 2 MB of log] ...\r\n" + content : content;
                    }
                }
            }
            catch (Exception ex)
            {
                return "Error reading log file: " + ex.Message;
            }
        }
    }
}
