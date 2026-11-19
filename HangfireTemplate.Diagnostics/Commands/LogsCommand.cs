using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using HangfireTemplate.Diagnostics.Reporting;

namespace HangfireTemplate.Diagnostics.Commands
{
    public class LogsCommand
    {
        public class LogsAnalysisResult
        {
            public int TotalFilesScanned { get; set; }
            public long TotalLinesScanned { get; set; }
            public Dictionary<string, DatabaseLogStats> DatabaseStats { get; set; } = new Dictionary<string, DatabaseLogStats>(StringComparer.OrdinalIgnoreCase);
            public List<CrossDbContaminationFinding> ContaminationFindings { get; set; } = new List<CrossDbContaminationFinding>();
            public List<SecretsFinding> SecretsFindings { get; set; } = new List<SecretsFinding>();
            public List<ScheduleGapFinding> ScheduleGaps { get; set; } = new List<ScheduleGapFinding>();
            public List<string> UnfinishedRuns { get; set; } = new List<string>();
            public List<Sap206LoginFailureReport> Sap206Reports { get; set; } = new List<Sap206LoginFailureReport>();
        }

        public class Sap206LoginFailureReport
        {
            public string Database { get; set; }
            public string TenantId { get; set; }
            public int FailureCount { get; set; }
            public string FirstSeen { get; set; }
            public string LastSeen { get; set; }
            public List<Sap206Occurrence> Occurrences { get; set; } = new List<Sap206Occurrence>();
        }

        public class Sap206Occurrence
        {
            public string Timestamp { get; set; }
            public string RunId { get; set; }
            public string DocRef { get; set; }
            public string TxId { get; set; }
            public string Summary { get; set; }
        }

        public class DatabaseLogStats
        {
            public string DatabaseName { get; set; }
            public Dictionary<string, int> RunsPerDay { get; set; } = new Dictionary<string, int>();
            public List<long> RunDurationsMs { get; set; } = new List<long>();
            public long DurationP50Ms { get; set; }
            public long DurationP95Ms { get; set; }
            public long DurationMaxMs { get; set; }

            public int DocsProcessed { get; set; }
            public int DocsFailed { get; set; }
            public int DocsSkipped { get; set; }
            public int DocsDeferred { get; set; }
            public int DocsExhausted { get; set; }

            public Dictionary<string, ErrorSummaryItem> TopErrors { get; set; } = new Dictionary<string, ErrorSummaryItem>();
            public Dictionary<string, int> SapErrorCodes { get; set; } = new Dictionary<string, int>();
            public Dictionary<string, int> RepeatedFailingDocs { get; set; } = new Dictionary<string, int>();
            public List<long> ServiceLayerLoginTimesMs { get; set; } = new List<long>();
            public int RunLockBusyCount { get; set; }
            public int OverlappingRunsCount { get; set; }
        }

        public class ErrorSummaryItem
        {
            public string ErrorMessage { get; set; }
            public int Count { get; set; }
            public string FirstSeen { get; set; }
            public string LastSeen { get; set; }
        }

        public class CrossDbContaminationFinding
        {
            public string FilePath { get; set; }
            public int LineNumber { get; set; }
            public string ExpectedDatabase { get; set; }
            public string ActualLineDatabase { get; set; }
            public string LogPreview { get; set; }
        }

        public class SecretsFinding
        {
            public string FilePath { get; set; }
            public int LineNumber { get; set; }
            public string SecretPatternType { get; set; }
        }

        public class ScheduleGapFinding
        {
            public string DatabaseName { get; set; }
            public string PreviousRunTime { get; set; }
            public string NextRunTime { get; set; }
            public double GapMinutes { get; set; }
        }

        public class ParsedLogLine
        {
            public DateTime Timestamp { get; set; }
            public string Level { get; set; }
            public string Area { get; set; }
            public string RunId { get; set; }
            public string DocRef { get; set; }
            public string TxId { get; set; }
            public string Step { get; set; }
            public string Message { get; set; }
            public string Database { get; set; }
            public string TenantId { get; set; }
            public bool IsPipeFormat { get; set; }
        }

        public LogsAnalysisResult Execute(IEnumerable<string> searchPaths, int days, DiagnosticsReportWriter writer)
        {
            var result = new LogsAnalysisResult();
            var allFiles = new List<string>();

            DateTime cutoffDate = DateTime.Now.Date.AddDays(-days);

            foreach (var path in searchPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    if (File.Exists(path))
                    {
                        allFiles.Add(path);
                    }
                    else if (Directory.Exists(path))
                    {
                        var files = Directory.GetFiles(path, "*.*", SearchOption.AllDirectories)
                            .Where(f => f.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ||
                                        f.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
                        allFiles.AddRange(files);
                    }
                }
                catch { }
            }

            result.TotalFilesScanned = allFiles.Count;

            var activeRuns = new Dictionary<string, (DateTime StartTime, string Database)>();
            var runHistoryByDb = new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in allFiles)
            {
                FileInfo fi = new FileInfo(file);
                if (fi.LastWriteTime < cutoffDate) continue;

                // Check JSON retry state file
                if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && file.IndexOf("RetryState", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AnalyzeRetryJsonFile(file, result);
                    continue;
                }

                AnalyzeLogFile(file, cutoffDate, result, activeRuns, runHistoryByDb);
            }

            // Detect Schedule Gaps and calculate percentiles
            FinalizeStats(result, runHistoryByDb, activeRuns);

            // Generate Markdown report
            string markdown = GenerateMarkdownReport(result, days);
            writer.SaveReport("logs_analysis", result, markdown);

            return result;
        }

        private void AnalyzeLogFile(
            string file,
            DateTime cutoffDate,
            LogsAnalysisResult result,
            Dictionary<string, (DateTime StartTime, string Database)> activeRuns,
            Dictionary<string, List<DateTime>> runHistoryByDb)
        {
            string fileName = Path.GetFileName(file);
            string expectedDb = ExtractExpectedDbFromFileName(file);

            int lineNum = 0;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs, Encoding.UTF8))
            {
                string lineText;
                while ((lineText = reader.ReadLine()) != null)
                {
                    lineNum++;
                    result.TotalLinesScanned++;
                    if (string.IsNullOrWhiteSpace(lineText)) continue;

                    // 1. Secrets check (reporting file:line only, NEVER value)
                    DetectSecrets(file, lineNum, lineText, result);

                    // 2. Parse log line
                    var parsed = ParseLine(lineText);
                    if (parsed == null || parsed.Timestamp < cutoffDate) continue;

                    string effectiveDb = parsed.Database ?? expectedDb ?? "UNKNOWN";
                    if (!result.DatabaseStats.TryGetValue(effectiveDb, out var stats))
                    {
                        stats = new DatabaseLogStats { DatabaseName = effectiveDb };
                        result.DatabaseStats[effectiveDb] = stats;
                    }

                    // 3. Cross-DB Contamination Check
                    if (!string.IsNullOrEmpty(expectedDb) && !string.IsNullOrEmpty(parsed.Database) &&
                        !string.Equals(expectedDb, "UNKNOWN", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(parsed.Database, "UNKNOWN", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(expectedDb, parsed.Database, StringComparison.OrdinalIgnoreCase))
                    {
                        result.ContaminationFindings.Add(new CrossDbContaminationFinding
                        {
                            FilePath = file,
                            LineNumber = lineNum,
                            ExpectedDatabase = expectedDb,
                            ActualLineDatabase = parsed.Database,
                            LogPreview = lineText.Length > 120 ? lineText.Substring(0, 117) + "..." : lineText
                        });
                    }

                    // 4. Aggregations
                    string dateKey = parsed.Timestamp.ToString("yyyy-MM-dd");
                    if (parsed.Step == "RUN_START" || parsed.Step == "CYCLE_START" || parsed.Step == "AR_SYNC_START")
                    {
                        stats.RunsPerDay[dateKey] = stats.RunsPerDay.TryGetValue(dateKey, out int c) ? c + 1 : 1;
                        if (!string.IsNullOrEmpty(parsed.RunId) && parsed.RunId != "-")
                        {
                            activeRuns[parsed.RunId] = (parsed.Timestamp, effectiveDb);
                        }

                        if (!runHistoryByDb.TryGetValue(effectiveDb, out var rList))
                        {
                            rList = new List<DateTime>();
                            runHistoryByDb[effectiveDb] = rList;
                        }
                        rList.Add(parsed.Timestamp);
                    }

                    if (parsed.Step == "RUN_END" || parsed.Step == "CYCLE_END" || parsed.Step == "AR_SYNC_END")
                    {
                        if (!string.IsNullOrEmpty(parsed.RunId) && activeRuns.ContainsKey(parsed.RunId))
                        {
                            activeRuns.Remove(parsed.RunId);
                        }

                        // Extract elapsedMs
                        var mElapsed = Regex.Match(parsed.Message ?? "", @"elapsedMs=(\d+)", RegexOptions.IgnoreCase);
                        if (mElapsed.Success && long.TryParse(mElapsed.Groups[1].Value, out long ems))
                        {
                            stats.RunDurationsMs.Add(ems);
                        }

                        // Extract document counts from summary
                        ExtractCountsFromSummary(parsed.Message, stats);
                    }

                    if (lineText.IndexOf("RUN_LOCK_BUSY", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        lineText.IndexOf("SKIPPED_ALREADY_RUNNING", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        stats.RunLockBusyCount++;
                    }

                    // SL Login timing
                    var mSlLogin = Regex.Match(parsed.Message ?? "", @"SL_LOGIN_OK.*elapsedMs=(\d+)", RegexOptions.IgnoreCase);
                    if (mSlLogin.Success && long.TryParse(mSlLogin.Groups[1].Value, out long slMs))
                    {
                        stats.ServiceLayerLoginTimesMs.Add(slMs);
                    }

                    // Extract SAP error codes and error messages
                    if (parsed.Level == "ERROR" || parsed.Level == "FATAL" || lineText.IndexOf("[ERROR]", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        ProcessErrorMessage(parsed.Message ?? lineText, parsed.Timestamp, stats);
                    }

                    // Check for SAP Error 206 (Service Layer Login Failure)
                    if (lineText.IndexOf("\"code\" : 206", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        lineText.IndexOf("code: 206", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        lineText.IndexOf("Invalid login credential", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        RecordSap206Occurrence(parsed, lineText, effectiveDb, result);
                    }
                }
            }
        }

        private static void RecordSap206Occurrence(ParsedLogLine parsed, string lineText, string database, LogsAnalysisResult result)
        {
            string tenant = parsed?.TenantId ?? "-";
            string timeStr = parsed != null ? parsed.Timestamp.ToString("yyyy-MM-dd HH:mm:ss") : DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            var report = result.Sap206Reports.FirstOrDefault(r =>
                string.Equals(r.Database, database, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.TenantId, tenant, StringComparison.OrdinalIgnoreCase));

            if (report == null)
            {
                report = new Sap206LoginFailureReport
                {
                    Database = database,
                    TenantId = tenant,
                    FirstSeen = timeStr,
                    LastSeen = timeStr,
                    FailureCount = 0
                };
                result.Sap206Reports.Add(report);
            }

            report.FailureCount++;
            report.LastSeen = timeStr;

            string cleanMsg = parsed?.Message ?? lineText;
            cleanMsg = Regex.Replace(cleanMsg, @"(Password|SapPassword|PWD)=[^;,\s]+", "$1=***", RegexOptions.IgnoreCase);
            if (cleanMsg.Length > 120) cleanMsg = cleanMsg.Substring(0, 117) + "...";

            if (report.Occurrences.Count < 50)
            {
                report.Occurrences.Add(new Sap206Occurrence
                {
                    Timestamp = timeStr,
                    RunId = parsed?.RunId ?? "-",
                    DocRef = parsed?.DocRef ?? "-",
                    TxId = parsed?.TxId ?? "-",
                    Summary = cleanMsg
                });
            }
        }

        public static ParsedLogLine ParseLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;

            // Format 1: TenX Pipe-delimited: timestamp | level | area | runId | docRef | txId | step | message
            if (line.IndexOf(" | ") > 0)
            {
                var parts = line.Split(new[] { " | " }, 8, StringSplitOptions.None);
                if (parts.Length >= 8 && DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime ts))
                {
                    string msg = parts[7];
                    string db = null;
                    string tenant = null;

                    var mDb = Regex.Match(msg, @"\[DATABASE:\s*([^\]]+)\]");
                    if (mDb.Success) db = mDb.Groups[1].Value.Trim();

                    var mTenant = Regex.Match(msg, @"\[TENANT:\s*([^\]]+)\]");
                    if (mTenant.Success) tenant = mTenant.Groups[1].Value.Trim();

                    return new ParsedLogLine
                    {
                        Timestamp = ts,
                        Level = parts[1].Trim(),
                        Area = parts[2].Trim(),
                        RunId = parts[3].Trim(),
                        DocRef = parts[4].Trim(),
                        TxId = parts[5].Trim(),
                        Step = parts[6].Trim(),
                        Message = msg,
                        Database = db,
                        TenantId = tenant,
                        IsPipeFormat = true
                    };
                }
            }

            // Format 2: Bracketed Legacy: [2026-11-06 16:44:17] [TxID: ...] [ERROR] ...
            var mBracket = Regex.Match(line, @"^\[(\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}:\d{2}(?:\.\d+)?)\](.*)$");
            if (mBracket.Success && DateTime.TryParse(mBracket.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime legTs))
            {
                string rest = mBracket.Groups[2].Value;
                string level = "INFO";
                if (rest.IndexOf("[ERROR]", StringComparison.OrdinalIgnoreCase) >= 0) level = "ERROR";
                else if (rest.IndexOf("[WARNING]", StringComparison.OrdinalIgnoreCase) >= 0) level = "WARNING";
                else if (rest.IndexOf("[SUCCESS]", StringComparison.OrdinalIgnoreCase) >= 0) level = "SUCCESS";

                string db = null;
                var mDb = Regex.Match(rest, @"\[DATABASE:\s*([^\]]+)\]");
                if (mDb.Success) db = mDb.Groups[1].Value.Trim();

                string txId = null;
                var mTx = Regex.Match(rest, @"\[TxID:\s*([^\]]+)\]");
                if (mTx.Success) txId = mTx.Groups[1].Value.Trim();

                return new ParsedLogLine
                {
                    Timestamp = legTs,
                    Level = level,
                    Area = "APInvoiceSync",
                    RunId = "-",
                    DocRef = txId ?? "-",
                    TxId = txId ?? "-",
                    Step = "LEGACY_LOG",
                    Message = rest,
                    Database = db,
                    IsPipeFormat = false
                };
            }

            return null;
        }

        private static void DetectSecrets(string file, int lineNum, string line, LogsAnalysisResult result)
        {
            // Ignore already redacted placeholders
            if (line.IndexOf("***REDACTED***", StringComparison.OrdinalIgnoreCase) >= 0) return;
            if (line.IndexOf("<xml-redacted", StringComparison.OrdinalIgnoreCase) >= 0) return;

            string patternType = null;
            if (Regex.IsMatch(line, @"Bearer\s+[A-Za-z0-9\-._~+/]{20,}", RegexOptions.IgnoreCase))
            {
                patternType = "Unredacted Bearer Token";
            }
            else if (Regex.IsMatch(line, @"Basic\s+[A-Za-z0-9+/=]{15,}", RegexOptions.IgnoreCase))
            {
                patternType = "Unredacted Basic Auth Token";
            }
            else if (Regex.IsMatch(line, @"(?i)(?:Password|PWD)\s*=\s*[^;,\s]{4,}") && line.IndexOf("Password=CHANGE_ME", StringComparison.OrdinalIgnoreCase) < 0)
            {
                patternType = "Unredacted Connection String Password";
            }
            else if (Regex.IsMatch(line, @"(?i)(?:SapPassword|ClientSecret)\s*[:=]\s*[""'][^""'\s]{4,}[""']"))
            {
                patternType = "Unredacted SAP/Taxilla Password or Secret";
            }
            else if (Regex.IsMatch(line, @"(?i)B1SESSION\s*[:=]\s*[""'][A-Za-z0-9\-]{10,}[""']"))
            {
                patternType = "Unredacted Service Layer B1SESSION Cookie";
            }

            if (patternType != null)
            {
                result.SecretsFindings.Add(new SecretsFinding
                {
                    FilePath = file,
                    LineNumber = lineNum,
                    SecretPatternType = patternType
                });
            }
        }

        private static void ProcessErrorMessage(string text, DateTime timestamp, DatabaseLogStats stats)
        {
            // SAP error code detection: e.g., "code" : -1000 or SAP -1000 or "code" : 206
            var mSapCode = Regex.Match(text, @"(?:SAP(?:Code)?:\s*(-?\d+)|""code""\s*:\s*(-?\d+))", RegexOptions.IgnoreCase);
            if (mSapCode.Success)
            {
                string code = mSapCode.Groups[1].Success ? mSapCode.Groups[1].Value : mSapCode.Groups[2].Value;
                stats.SapErrorCodes[code] = stats.SapErrorCodes.TryGetValue(code, out int sc) ? sc + 1 : 1;
            }

            // Clean error message template
            string cleanErr = Regex.Replace(text, @"(DocEntry|TxID|attempt|runId)[=:\s]+[A-Za-z0-9_\-]+", "$1=*", RegexOptions.IgnoreCase);
            if (cleanErr.Length > 120) cleanErr = cleanErr.Substring(0, 117) + "...";

            string timeStr = timestamp.ToString("yyyy-MM-dd HH:mm:ss");
            if (!stats.TopErrors.TryGetValue(cleanErr, out var item))
            {
                item = new ErrorSummaryItem
                {
                    ErrorMessage = cleanErr,
                    Count = 1,
                    FirstSeen = timeStr,
                    LastSeen = timeStr
                };
                stats.TopErrors[cleanErr] = item;
            }
            else
            {
                item.Count++;
                item.LastSeen = timeStr;
            }
        }

        private static void ExtractCountsFromSummary(string message, DatabaseLogStats stats)
        {
            if (string.IsNullOrWhiteSpace(message)) return;

            var mProc = Regex.Match(message, @"Processed[:=]\s*(\d+)", RegexOptions.IgnoreCase);
            if (mProc.Success && int.TryParse(mProc.Groups[1].Value, out int p)) stats.DocsProcessed += p;

            var mFail = Regex.Match(message, @"Failed[:=]\s*(\d+)", RegexOptions.IgnoreCase);
            if (mFail.Success && int.TryParse(mFail.Groups[1].Value, out int f)) stats.DocsFailed += f;

            var mSkip = Regex.Match(message, @"(?:Skipped|Duplicates)[:=]\s*(\d+)", RegexOptions.IgnoreCase);
            if (mSkip.Success && int.TryParse(mSkip.Groups[1].Value, out int s)) stats.DocsSkipped += s;

            var mDef = Regex.Match(message, @"Deferred[:=]\s*(\d+)", RegexOptions.IgnoreCase);
            if (mDef.Success && int.TryParse(mDef.Groups[1].Value, out int d)) stats.DocsDeferred += d;

            var mExh = Regex.Match(message, @"(?:PermanentlyFailed|Exhausted)[:=]\s*(\d+)", RegexOptions.IgnoreCase);
            if (mExh.Success && int.TryParse(mExh.Groups[1].Value, out int e)) stats.DocsExhausted += e;
        }

        private void AnalyzeRetryJsonFile(string file, LogsAnalysisResult result)
        {
            try
            {
                string json = File.ReadAllText(file);
                var dict = JsonConvert.DeserializeObject<Dictionary<string, JObject>>(json);
                if (dict == null) return;

                string expectedDb = ExtractExpectedDbFromFileName(file) ?? "UNKNOWN";
                if (!result.DatabaseStats.TryGetValue(expectedDb, out var stats))
                {
                    stats = new DatabaseLogStats { DatabaseName = expectedDb };
                    result.DatabaseStats[expectedDb] = stats;
                }

                foreach (var kv in dict)
                {
                    int attempts = kv.Value["AttemptCount"]?.Value<int>() ?? 0;
                    bool permFailed = kv.Value["PermanentlyFailed"]?.Value<bool>() ?? false;
                    if (attempts > 1)
                    {
                        stats.RepeatedFailingDocs[kv.Key] = attempts;
                    }
                }
            }
            catch { }
        }

        private static string ExtractExpectedDbFromFileName(string file)
        {
            string name = Path.GetFileName(file);
            var mPrefix = Regex.Match(name, @"^([A-Za-z0-9_]+)_(?:Hangfire|TaxillaSync|Errors|APINVOICE_SYNC)");
            if (mPrefix.Success)
            {
                return mPrefix.Groups[1].Value;
            }

            // Check parent folder name
            string parentDir = Path.GetFileName(Path.GetDirectoryName(file));
            if (!string.IsNullOrEmpty(parentDir) && !parentDir.Equals("10XLogs", StringComparison.OrdinalIgnoreCase) &&
                !parentDir.Equals("Hangfire", StringComparison.OrdinalIgnoreCase) &&
                !parentDir.Equals("TaxillaSync", StringComparison.OrdinalIgnoreCase) &&
                !parentDir.Equals("Errors", StringComparison.OrdinalIgnoreCase) &&
                !parentDir.Equals("App_Data", StringComparison.OrdinalIgnoreCase))
            {
                return parentDir;
            }

            return null;
        }

        private static void FinalizeStats(
            LogsAnalysisResult result,
            Dictionary<string, List<DateTime>> runHistoryByDb,
            Dictionary<string, (DateTime StartTime, string Database)> activeRuns)
        {
            // Record unfinished runs
            foreach (var kv in activeRuns)
            {
                result.UnfinishedRuns.Add($"RunId `{kv.Key}` on DB `{kv.Value.Database}` started at {kv.Value.StartTime:yyyy-MM-dd HH:mm:ss} without corresponding RUN_END (possible recycle/crash).");
            }

            foreach (var kv in result.DatabaseStats)
            {
                var stats = kv.Value;
                if (stats.RunDurationsMs.Count > 0)
                {
                    var sorted = stats.RunDurationsMs.OrderBy(x => x).ToList();
                    stats.DurationP50Ms = sorted[(int)(sorted.Count * 0.50)];
                    stats.DurationP95Ms = sorted[(int)(sorted.Count * 0.95)];
                    stats.DurationMaxMs = sorted[sorted.Count - 1];
                }

                // Check schedule gaps (> 6 minutes between runs)
                if (runHistoryByDb.TryGetValue(kv.Key, out var timestamps) && timestamps.Count > 1)
                {
                    var sortedTimes = timestamps.OrderBy(t => t).ToList();
                    for (int i = 1; i < sortedTimes.Count; i++)
                    {
                        var diff = sortedTimes[i] - sortedTimes[i - 1];
                        if (diff.TotalMinutes > 6.0)
                        {
                            result.ScheduleGaps.Add(new ScheduleGapFinding
                            {
                                DatabaseName = kv.Key,
                                PreviousRunTime = sortedTimes[i - 1].ToString("yyyy-MM-dd HH:mm:ss"),
                                NextRunTime = sortedTimes[i].ToString("yyyy-MM-dd HH:mm:ss"),
                                GapMinutes = Math.Round(diff.TotalMinutes, 1)
                            });
                        }
                    }
                }
            }
        }

        private static string GenerateMarkdownReport(LogsAnalysisResult result, int days)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Historical Log Analysis & Diagnostics Report (Last {days} Days)");
            sb.AppendLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss} (Local) | Scanned: {result.TotalFilesScanned} files, {result.TotalLinesScanned:N0} lines");
            sb.AppendLine();

            // 1. Cross-DB Contamination
            sb.AppendLine("## 1. Cross-Database Contamination Check");
            if (result.ContaminationFindings.Count == 0)
            {
                sb.AppendLine("> [!NOTE] Zero cross-database contamination detected across all scanned log lines.");
            }
            else
            {
                sb.AppendLine($"> [!CAUTION] Detected {result.ContaminationFindings.Count} log line(s) where DATABASE tag does not match file/tenant origin!");
                sb.AppendLine();
                sb.AppendLine("| File | Line | Expected DB | Line DB | Preview |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var f in result.ContaminationFindings.Take(25))
                {
                    sb.AppendLine($"| `{Path.GetFileName(f.FilePath)}` | {f.LineNumber} | `{f.ExpectedDatabase}` | `{f.ActualLineDatabase}` | {f.LogPreview} |");
                }
            }
            sb.AppendLine();

            // 2. Secrets Leak Detection
            sb.AppendLine("## 2. Secrets & Credential Leak Check in Logs");
            if (result.SecretsFindings.Count == 0)
            {
                sb.AppendLine("> [!NOTE] Zero unredacted passwords, tokens, or session keys detected in logs.");
            }
            else
            {
                sb.AppendLine($"> [!WARNING] Found {result.SecretsFindings.Count} unredacted secret occurrences! (Locations reported below, values redacted)");
                sb.AppendLine();
                sb.AppendLine("| File | Line | Pattern Type |");
                sb.AppendLine("|---|---|---|");
                foreach (var sf in result.SecretsFindings)
                {
                    sb.AppendLine($"| `{Path.GetFileName(sf.FilePath)}` | {sf.LineNumber} | {sf.SecretPatternType} |");
                }
            }
            sb.AppendLine();

            // 3. Database Sync Statistics
            sb.AppendLine("## 3. Sync Execution Statistics per Database");
            sb.AppendLine();

            foreach (var kv in result.DatabaseStats)
            {
                var s = kv.Value;
                sb.AppendLine($"### Database: `{s.DatabaseName}`");
                sb.AppendLine($"- Total Runs Documented: {s.RunsPerDay.Values.Sum()}");
                sb.AppendLine($"- Document Outcomes: Processed: **{s.DocsProcessed}**, Failed: **{s.DocsFailed}**, Skipped (Duplicates): **{s.DocsSkipped}**, Deferred: **{s.DocsDeferred}**, Permanently Failed: **{s.DocsExhausted}**");
                sb.AppendLine($"- Run Duration Percentiles: p50 = **{s.DurationP50Ms} ms**, p95 = **{s.DurationP95Ms} ms**, max = **{s.DurationMaxMs} ms**");
                sb.AppendLine($"- Run Lock Busy / Skipped Triggers: **{s.RunLockBusyCount}**");

                if (s.SapErrorCodes.Count > 0)
                {
                    sb.AppendLine($"- SAP Error Codes: {string.Join(", ", s.SapErrorCodes.Select(c => $"{c.Key} (count: {c.Value})"))}");
                }

                if (s.TopErrors.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("#### Top Errors Seen");
                    sb.AppendLine("| Count | Error Summary | First Seen | Last Seen |");
                    sb.AppendLine("|---|---|---|---|");
                    foreach (var err in s.TopErrors.Values.OrderByDescending(e => e.Count).Take(10))
                    {
                        sb.AppendLine($"| {err.Count} | {err.ErrorMessage} | {err.FirstSeen} | {err.LastSeen} |");
                    }
                }

                if (s.RepeatedFailingDocs.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("#### Repeated Failing Documents (Stuck in Retry)");
                    sb.AppendLine("| Document Identifier | Attempt Count |");
                    sb.AppendLine("|---|---|");
                    foreach (var rf in s.RepeatedFailingDocs.Take(10))
                    {
                        sb.AppendLine($"| `{rf.Key}` | {rf.Value} |");
                    }
                }
                sb.AppendLine();
            }

            // 4. Schedule Gaps & Crashes
            sb.AppendLine("## 4. Schedule Health & Job Recycles");
            sb.AppendLine($"- Schedule gaps (> 6 minutes between runs): **{result.ScheduleGaps.Count}**");
            if (result.ScheduleGaps.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("| Database | Previous Run | Next Run | Gap Duration |");
                sb.AppendLine("|---|---|---|---|");
                foreach (var g in result.ScheduleGaps.Take(10))
                {
                    sb.AppendLine($"| `{g.DatabaseName}` | {g.PreviousRunTime} | {g.NextRunTime} | {g.GapMinutes} min |");
                }
            }

            sb.AppendLine();
            // 5. Service Layer Login Failures (SAP Error 206)
            sb.AppendLine("## 5. Service Layer Login Failures (SAP Error 206)");
            if (result.Sap206Reports.Count == 0)
            {
                sb.AppendLine("> [!NOTE] Zero Service Layer login failures (Error 206) found in scanned logs.");
            }
            else
            {
                int totalFailures = result.Sap206Reports.Sum(r => r.FailureCount);
                sb.AppendLine($"Total Failures: **{totalFailures}** across **{result.Sap206Reports.Count}** database/tenant scopes.");
                sb.AppendLine();
                sb.AppendLine("| Database | Tenant | Failure Count | First Seen | Last Seen |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var r in result.Sap206Reports)
                {
                    sb.AppendLine($"| `{r.Database}` | `{r.TenantId}` | **{r.FailureCount}** | {r.FirstSeen} | {r.LastSeen} |");
                }
                sb.AppendLine();

                sb.AppendLine("### Sample Occurrences (DocRef / RunId)");
                sb.AppendLine("| Timestamp | Database | RunId | DocRef | TxId | Details |");
                sb.AppendLine("|---|---|---|---|---|---|");
                foreach (var r in result.Sap206Reports)
                {
                    foreach (var occ in r.Occurrences.Take(15))
                    {
                        sb.AppendLine($"| {occ.Timestamp} | `{r.Database}` | `{occ.RunId}` | `{occ.DocRef}` | `{occ.TxId}` | {occ.Summary} |");
                    }
                }
            }
            sb.AppendLine();

            return sb.ToString();
        }
    }
}
