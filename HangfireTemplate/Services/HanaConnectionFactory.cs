using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.Odbc;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HangfireTemplate.Config;
using Microsoft.Win32;

namespace HangfireTemplate.Services
{
    public enum DatabaseDialect
    {
        Hana,
        SqlServer
    }

    /// <summary>
    /// Central factory for SAP HANA and Microsoft SQL Server database connectivity supporting
    /// SAP HANA ODBC / Native (Sap.Data.Hana) and SQL Server (SqlClient / ODBC) automatically.
    /// </summary>
    public static class HanaConnectionFactory
    {
        private static readonly ConcurrentDictionary<string, DateTime> _lastOdbcWarningLogged =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, bool> _autoMatchLogged =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, DateTime> _lastTenantNotReadyLogged =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Reads the installed ODBC driver names from the registry for the specified process bitness
        /// (HKLM\SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers, where value data equals "Installed").
        /// </summary>
        public static List<string> GetInstalledOdbcDrivers(bool is64BitProcess)
        {
            var list = new List<string>();
            string keyPath = @"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers";
            try
            {
                RegistryView view = is64BitProcess ? RegistryView.Registry64 : RegistryView.Registry32;
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var subKey = baseKey.OpenSubKey(keyPath))
                {
                    if (subKey != null)
                    {
                        foreach (string valName in subKey.GetValueNames())
                        {
                            object val = subKey.GetValue(valName);
                            if (val != null && string.Equals(val.ToString().Trim(), "Installed", StringComparison.OrdinalIgnoreCase))
                            {
                                list.Add(valName.Trim());
                            }
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// Pure decision logic for SAP HANA driver auto-matching across 32-bit and 64-bit process architectures.
        /// When configuredDriver is HDBODBC32 or HDBODBC (case-insensitive):
        /// - If configured driver is registered for this process bitness, returns it unchanged.
        /// - If not registered but counterpart is (HDBODBC32 &lt;-&gt; HDBODBC), returns counterpart.
        /// - If neither is registered, returns configured driver unchanged.
        /// - Never touches non-HANA driver names.
        /// </summary>
        public static string ResolveEffectiveDriver(string configuredDriver, bool is64BitProcess, IEnumerable<string> installedDriverNames)
        {
            if (string.IsNullOrWhiteSpace(configuredDriver)) return configuredDriver;

            string cleanDriver = configuredDriver.Trim().Trim('{', '}', '"', '\'').Trim();
            bool is32 = string.Equals(cleanDriver, "HDBODBC32", StringComparison.OrdinalIgnoreCase);
            bool is64 = string.Equals(cleanDriver, "HDBODBC", StringComparison.OrdinalIgnoreCase);

            if (!is32 && !is64)
            {
                return configuredDriver; // Non-HANA driver untouched
            }

            var installed = new HashSet<string>(installedDriverNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            // 1. If configured driver is registered for current process bitness, use unchanged
            if (installed.Contains(cleanDriver))
            {
                return configuredDriver;
            }

            // 2. If not registered but counterpart is registered, auto-match counterpart
            string counterpart = is32 ? "HDBODBC" : "HDBODBC32";
            if (installed.Contains(counterpart))
            {
                return counterpart;
            }

            // 3. Neither registered; return configured driver unchanged
            return configuredDriver;
        }

        /// <summary>
        /// Resolves effective connection string for ODBC connections by auto-matching driver name if needed.
        /// Config string, tenant object, and logs retain original string; only the in-memory string passed to OdbcConnection is swapped.
        /// </summary>
        public static string ResolveEffectiveConnectionString(string connectionString, string tenantId = null)
        {
            if (string.IsNullOrWhiteSpace(connectionString) || !IsOdbc(connectionString))
            {
                return connectionString;
            }

            string configuredDriver = ParseDriverName(connectionString);
            if (string.IsNullOrWhiteSpace(configuredDriver)) return connectionString;

            string cleanDriver = configuredDriver.Trim().Trim('{', '}', '"', '\'').Trim();
            if (!string.Equals(cleanDriver, "HDBODBC32", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(cleanDriver, "HDBODBC", StringComparison.OrdinalIgnoreCase))
            {
                return connectionString;
            }

            bool is64Bit = Environment.Is64BitProcess;
            List<string> installedDrivers = GetInstalledOdbcDrivers(is64Bit);
            string effectiveDriver = ResolveEffectiveDriver(configuredDriver, is64Bit, installedDrivers);

            if (!string.Equals(effectiveDriver, cleanDriver, StringComparison.OrdinalIgnoreCase))
            {
                string effectiveConn = Regex.Replace(
                    connectionString,
                    @"\bDriver\s*=\s*\{?[^;{}]+?\}?(?=;|$)",
                    $"Driver={{{effectiveDriver}}}",
                    RegexOptions.IgnoreCase);

                string effectiveTenantId = tenantId ?? TenantContext.Current?.Id ?? "-";
                string logKey = $"{effectiveTenantId}:{cleanDriver}->{effectiveDriver}";
                if (_autoMatchLogged.TryAdd(logKey, true))
                {
                    TenXLogger.Info(
                        "HanaDriver",
                        effectiveTenantId,
                        "-",
                        "-",
                        "DRIVER_AUTO_MATCH",
                        $"driver auto-matched {cleanDriver} -> {effectiveDriver} for {(is64Bit ? "64" : "32")}-bit process");
                }

                return effectiveConn;
            }

            return connectionString;
        }

        /// <summary>
        /// Detects if the connection string uses ODBC format (contains DRIVER= or SERVERNODE=).
        /// </summary>
        public static bool IsOdbc(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return false;
            return connectionString.IndexOf("DRIVER=", StringComparison.OrdinalIgnoreCase) >= 0
                || connectionString.IndexOf("SERVERNODE=", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Detects if an ODBC connection string targets Microsoft SQL Server.
        /// </summary>
        public static bool IsSqlServerOdbc(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return false;
            if (connectionString.IndexOf("DRIVER=", StringComparison.OrdinalIgnoreCase) < 0) return false;
            string driver = ParseDriverName(connectionString);
            return !string.IsNullOrWhiteSpace(driver)
                && driver.IndexOf("SQL Server", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Detects whether the connection string (or optional explicit dbType) targets Microsoft SQL Server.
        /// </summary>
        public static bool IsSqlServer(string connectionString, string explicitDbType = null)
        {
            return DetectDatabaseDialect(connectionString, explicitDbType) == DatabaseDialect.SqlServer;
        }

        /// <summary>
        /// Determines the database dialect (Hana or SqlServer) from an optional explicit dbType
        /// or by inspecting connection string keywords without hardcoding environment values.
        /// </summary>
        public static DatabaseDialect DetectDatabaseDialect(string connectionString, string explicitDbType = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitDbType))
            {
                string norm = explicitDbType.Trim();
                if (norm.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
                    || norm.Equals("MSSQL", StringComparison.OrdinalIgnoreCase)
                    || norm.Equals("SQL", StringComparison.OrdinalIgnoreCase))
                {
                    return DatabaseDialect.SqlServer;
                }
                if (norm.Equals("Hana", StringComparison.OrdinalIgnoreCase)
                    || norm.Equals("HANA", StringComparison.OrdinalIgnoreCase))
                {
                    return DatabaseDialect.Hana;
                }
            }

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                return DatabaseDialect.Hana;
            }

            // Explicit HANA markers take precedence
            if (connectionString.IndexOf("SERVERNODE=", StringComparison.OrdinalIgnoreCase) >= 0
                || connectionString.IndexOf("CurrentSchema=", StringComparison.OrdinalIgnoreCase) >= 0
                || connectionString.IndexOf("Current Schema=", StringComparison.OrdinalIgnoreCase) >= 0
                || Regex.IsMatch(connectionString, @"\bCS\s*=", RegexOptions.IgnoreCase)
                || connectionString.IndexOf("HDBODBC", StringComparison.OrdinalIgnoreCase) >= 0
                || connectionString.IndexOf("B1CRH", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return DatabaseDialect.Hana;
            }

            // SQL Server markers (SqlClient or SQL Server ODBC)
            if (IsSqlServerOdbc(connectionString)
                || Regex.IsMatch(connectionString, @"\b(?:Database|Initial\s+Catalog|Data\s+Source|Integrated\s+Security|Trusted_Connection|TrustServerCertificate|MultipleActiveResultSets)\s*=", RegexOptions.IgnoreCase))
            {
                return DatabaseDialect.SqlServer;
            }

            return DatabaseDialect.Hana;
        }

        /// <summary>
        /// Determines the DatabaseDialect for an open or initialized IDbConnection.
        /// </summary>
        public static DatabaseDialect GetConnectionDialect(IDbConnection connection)
        {
            if (connection == null) return DatabaseDialect.Hana;
            if (connection is SqlConnection) return DatabaseDialect.SqlServer;
            if (connection is Sap.Data.Hana.HanaConnection) return DatabaseDialect.Hana;

            string connStr = null;
            try { connStr = connection.ConnectionString; } catch { }
            if (!string.IsNullOrWhiteSpace(connStr))
            {
                return DetectDatabaseDialect(connStr, TenantContext.Current?.DbType);
            }

            return DatabaseDialect.Hana;
        }

        /// <summary>
        /// Creates an IDbConnection instance using SqlConnection (for SQL Server native),
        /// OdbcConnection (for HANA or SQL Server ODBC), or Sap.Data.Hana.HanaConnection (for HANA native).
        /// For HANA ODBC strings with HDBODBC32/HDBODBC, driver auto-matching is applied in memory.
        /// </summary>
        public static IDbConnection CreateConnection(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new ArgumentNullException(nameof(connectionString));

            if (IsOdbc(connectionString))
            {
                if (IsSqlServerOdbc(connectionString))
                {
                    return new OdbcConnection(connectionString);
                }
                string effectiveConn = ResolveEffectiveConnectionString(connectionString);
                return new OdbcConnection(effectiveConn);
            }
            else if (IsSqlServer(connectionString, TenantContext.Current?.DbType))
            {
                return new SqlConnection(connectionString);
            }
            else
            {
                string normalized = TenantRegistry.NormalizeHanaConnectionString(connectionString);
                return new Sap.Data.Hana.HanaConnection(normalized);
            }
        }

        /// <summary>
        /// Creates an IDbCommand with optional command text (automatically adapted for the connection dialect) and transaction.
        /// </summary>
        public static IDbCommand CreateCommand(IDbConnection connection, string commandText = null, IDbTransaction transaction = null)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            var cmd = connection.CreateCommand();
            if (!string.IsNullOrWhiteSpace(commandText))
            {
                cmd.CommandText = AdaptSql(connection, commandText);
            }
            if (transaction != null)
            {
                cmd.Transaction = transaction;
            }
            return cmd;
        }

        /// <summary>
        /// Adds a positional parameter in a driver-neutral way.
        /// ODBC and Sap.Data.Hana use '?' placeholders; SqlCommand uses sequential '@p0', '@p1', ... named parameters.
        /// </summary>
        public static IDbDataParameter AddParameter(IDbCommand command, string name, object value)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            var param = command.CreateParameter();
            if (command is SqlCommand)
            {
                param.ParameterName = "@p" + command.Parameters.Count;
            }
            else
            {
                param.ParameterName = name ?? string.Empty;
            }
            param.Value = value ?? DBNull.Value;
            command.Parameters.Add(param);
            return param;
        }

        /// <summary>
        /// Returns the query to retrieve the active schema/database name for the connection dialect.
        /// </summary>
        public static string GetCurrentSchemaQuery(IDbConnection connection)
        {
            return GetConnectionDialect(connection) == DatabaseDialect.SqlServer
                ? "SELECT DB_NAME()"
                : "SELECT CURRENT_SCHEMA FROM DUMMY";
        }

        /// <summary>
        /// Returns the query to retrieve the database server version for the connection dialect.
        /// </summary>
        public static string GetServerVersionQuery(IDbConnection connection)
        {
            return GetConnectionDialect(connection) == DatabaseDialect.SqlServer
                ? "SELECT @@VERSION"
                : "SELECT VERSION FROM M_DATABASE";
        }

        /// <summary>
        /// Adapts a HANA-authored SQL statement to Microsoft SQL Server T-SQL when executing against
        /// a SQL Server connection. Returns HANA SQL unchanged when executing against SAP HANA.
        /// </summary>
        public static string AdaptSql(IDbConnection connection, string hanaSql)
        {
            if (string.IsNullOrWhiteSpace(hanaSql)) return hanaSql;
            if (GetConnectionDialect(connection) != DatabaseDialect.SqlServer)
            {
                return hanaSql;
            }

            bool useNamedParams = connection is SqlConnection || (!IsOdbc(connection.ConnectionString) && GetConnectionDialect(connection) == DatabaseDialect.SqlServer);
            return AdaptSql(DatabaseDialect.SqlServer, hanaSql, useNamedParams);
        }

        /// <summary>
        /// Adapts a HANA-authored SQL statement for the specified dialect.
        /// </summary>
        public static string AdaptSql(DatabaseDialect dialect, string hanaSql, bool useNamedParameters = true)
        {
            if (dialect != DatabaseDialect.SqlServer || string.IsNullOrWhiteSpace(hanaSql))
            {
                return hanaSql;
            }

            string sql = hanaSql;

            // 1. Replace positional '?' placeholders with '@p0', '@p1', ... BEFORE moving LIMIT into TOP (@pN)
            if (useNamedParameters)
            {
                sql = ReplacePositionalParametersOutsideLiterals(sql);
            }

            // 2. Replace double-quoted identifiers "..." with [...] outside single-quoted literals
            sql = ReplaceDoubleQuotedIdentifiersOutsideLiterals(sql);

            // 3. Replace HANA-specific functions, concatenation, CURRENT_DATE, ADD_DAYS, TRIM, and FROM DUMMY outside literals
            sql = ReplaceHanaFunctionsOutsideLiterals(sql);

            // 4. Rewrite trailing LIMIT clauses to T-SQL TOP or OFFSET/FETCH
            sql = RewriteLimitToSqlServer(sql, useNamedParameters);

            return sql;
        }

        private static string ReplacePositionalParametersOutsideLiterals(string sql)
        {
            var sb = new StringBuilder(sql.Length + 16);
            bool inSingleQuote = false;
            bool inDoubleQuote = false;
            bool inBracket = false;
            int paramIndex = 0;

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (inSingleQuote)
                {
                    sb.Append(c);
                    if (c == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            sb.Append(sql[++i]);
                        }
                        else
                        {
                            inSingleQuote = false;
                        }
                    }
                }
                else if (inDoubleQuote)
                {
                    sb.Append(c);
                    if (c == '"')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '"')
                        {
                            sb.Append(sql[++i]);
                        }
                        else
                        {
                            inDoubleQuote = false;
                        }
                    }
                }
                else if (inBracket)
                {
                    sb.Append(c);
                    if (c == ']')
                    {
                        inBracket = false;
                    }
                }
                else if (c == '\'')
                {
                    inSingleQuote = true;
                    sb.Append(c);
                }
                else if (c == '"')
                {
                    inDoubleQuote = true;
                    sb.Append(c);
                }
                else if (c == '[')
                {
                    inBracket = true;
                    sb.Append(c);
                }
                else if (c == '?')
                {
                    sb.Append("@p").Append(paramIndex++);
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string ReplaceDoubleQuotedIdentifiersOutsideLiterals(string sql)
        {
            var sb = new StringBuilder(sql.Length);
            bool inSingleQuote = false;

            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (inSingleQuote)
                {
                    sb.Append(c);
                    if (c == '\'')
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == '\'')
                        {
                            sb.Append(sql[++i]);
                        }
                        else
                        {
                            inSingleQuote = false;
                        }
                    }
                }
                else if (c == '\'')
                {
                    inSingleQuote = true;
                    sb.Append(c);
                }
                else if (c == '"')
                {
                    int closeIdx = -1;
                    var ident = new StringBuilder();
                    for (int j = i + 1; j < sql.Length; j++)
                    {
                        if (sql[j] == '"')
                        {
                            if (j + 1 < sql.Length && sql[j + 1] == '"')
                            {
                                ident.Append('"');
                                j++;
                            }
                            else
                            {
                                closeIdx = j;
                                break;
                            }
                        }
                        else
                        {
                            ident.Append(sql[j]);
                        }
                    }

                    if (closeIdx > i)
                    {
                        sb.Append('[').Append(ident.ToString()).Append(']');
                        i = closeIdx;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string ReplaceHanaFunctionsOutsideLiterals(string sql)
        {
            // Transform outside '...' and [...] spans
            var sb = new StringBuilder(sql.Length + 32);
            int i = 0;
            while (i < sql.Length)
            {
                char c = sql[i];
                if (c == '\'')
                {
                    int end = ScanSingleQuotedEnd(sql, i);
                    sb.Append(sql, i, end - i);
                    i = end;
                    continue;
                }
                if (c == '[')
                {
                    int end = ScanBracketEnd(sql, i);
                    sb.Append(sql, i, end - i);
                    i = end;
                    continue;
                }

                if (c == '|' && i + 1 < sql.Length && sql[i + 1] == '|')
                {
                    sb.Append('+');
                    i += 2;
                    continue;
                }

                // Word-level checks
                if (IsWordBoundaryBefore(sql, i))
                {
                    if (MatchesKeywordAt(sql, i, "IFNULL") && IsNextNonSpaceChar(sql, i + 6, '('))
                    {
                        sb.Append("ISNULL");
                        i += 6;
                        continue;
                    }
                    if (MatchesKeywordAt(sql, i, "LENGTH") && IsNextNonSpaceChar(sql, i + 6, '('))
                    {
                        sb.Append("DATALENGTH");
                        i += 6;
                        continue;
                    }
                    if (MatchesKeywordAt(sql, i, "CURRENT_DATE") && IsWordBoundaryAfter(sql, i + 12))
                    {
                        sb.Append("CAST(GETDATE() AS DATE)");
                        i += 12;
                        continue;
                    }
                    if (MatchesKeywordAt(sql, i, "FROM"))
                    {
                        var mDummy = Regex.Match(sql.Substring(i), @"^FROM\s+DUMMY\b", RegexOptions.IgnoreCase);
                        if (mDummy.Success)
                        {
                            i += mDummy.Length;
                            continue;
                        }
                    }
                    if (MatchesKeywordAt(sql, i, "TRIM"))
                    {
                        int openParen = FindNextNonSpaceCharIndex(sql, i + 4, '(');
                        if (openParen >= 0)
                        {
                            int closeParen = FindMatchingCloseParen(sql, openParen);
                            if (closeParen > openParen)
                            {
                                string innerRaw = sql.Substring(openParen + 1, closeParen - openParen - 1);
                                string innerTransformed = ReplaceHanaFunctionsOutsideLiterals(innerRaw);
                                sb.Append("LTRIM(RTRIM(").Append(innerTransformed).Append("))");
                                i = closeParen + 1;
                                continue;
                            }
                        }
                    }
                    if (MatchesKeywordAt(sql, i, "ADD_DAYS"))
                    {
                        int openParen = FindNextNonSpaceCharIndex(sql, i + 8, '(');
                        if (openParen >= 0)
                        {
                            int closeParen = FindMatchingCloseParen(sql, openParen);
                            if (closeParen > openParen)
                            {
                                string innerRaw = sql.Substring(openParen + 1, closeParen - openParen - 1);
                                if (SplitTopLevelCommaArgs(innerRaw, out string arg1, out string arg2))
                                {
                                    string tArg1 = ReplaceHanaFunctionsOutsideLiterals(arg1.Trim());
                                    string tArg2 = ReplaceHanaFunctionsOutsideLiterals(arg2.Trim());
                                    sb.Append("DATEADD(DAY, ").Append(tArg2).Append(", ").Append(tArg1).Append(')');
                                    i = closeParen + 1;
                                    continue;
                                }
                            }
                        }
                    }
                }

                sb.Append(c);
                i++;
            }

            return sb.ToString();
        }

        private static string RewriteLimitToSqlServer(string sql, bool useNamedParameters)
        {
            var mLimit = Regex.Match(sql, @"\s+LIMIT\s+(@p\d+|\?|\d+)\s*;?\s*$", RegexOptions.IgnoreCase);
            if (!mLimit.Success)
            {
                return sql;
            }

            string limitToken = mLimit.Groups[1].Value.Trim();
            string withoutLimit = sql.Substring(0, mLimit.Index).TrimEnd();

            // For ODBC SQL Server (positional '?'), keep '?' at the end via OFFSET/FETCH when ORDER BY is present
            if (!useNamedParameters && limitToken == "?" && Regex.IsMatch(withoutLimit, @"\bORDER\s+BY\b", RegexOptions.IgnoreCase))
            {
                return withoutLimit + " OFFSET 0 ROWS FETCH NEXT ? ROWS ONLY";
            }

            string topClause = int.TryParse(limitToken, out _)
                ? $"TOP {limitToken}"
                : $"TOP ({limitToken})";

            // If top-level UNION / UNION ALL is present outside parentheses, wrap in subquery so TOP applies to entire union
            if (HasTopLevelUnion(withoutLimit))
            {
                return $"SELECT {topClause} * FROM ({withoutLimit}) AS _u";
            }

            // Inject TOP after leading SELECT [DISTINCT] if TOP is not already present
            var mSelect = Regex.Match(withoutLimit, @"^(\s*SELECT(?:\s+DISTINCT)?)\b(?!\s+TOP\b)", RegexOptions.IgnoreCase);
            if (mSelect.Success)
            {
                return withoutLimit.Substring(0, mSelect.Length) + " " + topClause + withoutLimit.Substring(mSelect.Length);
            }

            return withoutLimit;
        }

        private static int ScanSingleQuotedEnd(string s, int start)
        {
            int i = start + 1;
            while (i < s.Length)
            {
                if (s[i] == '\'')
                {
                    if (i + 1 < s.Length && s[i + 1] == '\'') i += 2;
                    else return i + 1;
                }
                else i++;
            }
            return s.Length;
        }

        private static int ScanBracketEnd(string s, int start)
        {
            int i = start + 1;
            while (i < s.Length)
            {
                if (s[i] == ']') return i + 1;
                i++;
            }
            return s.Length;
        }

        private static bool IsWordBoundaryBefore(string s, int idx)
        {
            if (idx <= 0) return true;
            char prev = s[idx - 1];
            return !(char.IsLetterOrDigit(prev) || prev == '_');
        }

        private static bool IsWordBoundaryAfter(string s, int idx)
        {
            if (idx >= s.Length) return true;
            char next = s[idx];
            return !(char.IsLetterOrDigit(next) || next == '_');
        }

        private static bool MatchesKeywordAt(string s, int idx, string keyword)
        {
            if (idx + keyword.Length > s.Length) return false;
            return string.Compare(s, idx, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static bool IsNextNonSpaceChar(string s, int idx, char target)
        {
            return FindNextNonSpaceCharIndex(s, idx, target) >= 0;
        }

        private static int FindNextNonSpaceCharIndex(string s, int idx, char target)
        {
            while (idx < s.Length && char.IsWhiteSpace(s[idx])) idx++;
            return (idx < s.Length && s[idx] == target) ? idx : -1;
        }

        private static int FindMatchingCloseParen(string s, int openIdx)
        {
            int depth = 0;
            for (int i = openIdx; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'') { i = ScanSingleQuotedEnd(s, i) - 1; continue; }
                if (c == '[') { i = ScanBracketEnd(s, i) - 1; continue; }
                if (c == '(') depth++;
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static bool SplitTopLevelCommaArgs(string inner, out string arg1, out string arg2)
        {
            arg1 = null;
            arg2 = null;
            int depth = 0;
            for (int i = 0; i < inner.Length; i++)
            {
                char c = inner[i];
                if (c == '\'') { i = ScanSingleQuotedEnd(inner, i) - 1; continue; }
                if (c == '[') { i = ScanBracketEnd(inner, i) - 1; continue; }
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 0)
                {
                    arg1 = inner.Substring(0, i);
                    arg2 = inner.Substring(i + 1);
                    return true;
                }
            }
            return false;
        }

        private static bool HasTopLevelUnion(string sql)
        {
            int depth = 0;
            for (int i = 0; i < sql.Length; i++)
            {
                char c = sql[i];
                if (c == '\'') { i = ScanSingleQuotedEnd(sql, i) - 1; continue; }
                if (c == '[') { i = ScanBracketEnd(sql, i) - 1; continue; }
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (depth == 0 && IsWordBoundaryBefore(sql, i) && MatchesKeywordAt(sql, i, "UNION") && IsWordBoundaryAfter(sql, i + 5))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Reads schema/database from CS=, CURRENTSCHEMA=, "Current Schema=" (HANA), or Database= / Initial Catalog= (SQL Server).
        /// </summary>
        public static string ParseSchema(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return string.Empty;

            // 1. Check CS={schema} or CS=schema (HANA ODBC syntax)
            var mCs = Regex.Match(connectionString, @"\bCS\s*=\s*\{?([^{};]+)\}?", RegexOptions.IgnoreCase);
            if (mCs.Success)
            {
                return mCs.Groups[1].Value.Trim().Trim('{', '}', '"', '\'').Trim();
            }

            // 2. Check CurrentSchema= or Current Schema= (HANA Native syntax)
            var mSchema = Regex.Match(connectionString, @"\bCurrent\s*Schema\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
            if (mSchema.Success)
            {
                return mSchema.Groups[1].Value.Trim().Trim('{', '}', '"', '\'').Trim();
            }

            // 3. Check Database= or Initial Catalog= (SQL Server syntax)
            var mDb = Regex.Match(connectionString, @"\b(?:Database|Initial\s+Catalog)\s*=\s*\{?""?([^"";{}]+)""?\}?", RegexOptions.IgnoreCase);
            if (mDb.Success)
            {
                return mDb.Groups[1].Value.Trim().Trim('{', '}', '"', '\'').Trim();
            }

            return string.Empty;
        }

        /// <summary>
        /// Reads host from SERVERNODE=, Server=, or Data Source= (returns host without port/instance, plus port separately).
        /// </summary>
        public static bool ParseServerHost(string connectionString, out string host, out int port)
        {
            host = string.Empty;
            bool isSql = IsSqlServer(connectionString);
            port = isSql ? 1433 : 30015;
            if (string.IsNullOrWhiteSpace(connectionString)) return false;

            var m = Regex.Match(connectionString, @"\b(?:SERVERNODE|Server|Data\s+Source|Address|Addr|Network\s+Address)\s*=\s*(?:\{(?<val>(?:[^{}]|\}\})*)\}|""?(?<val>[^"";]+)""?)", RegexOptions.IgnoreCase);
            if (!m.Success) return false;

            string raw = m.Groups["val"].Value.Trim().Replace("}}", "}");
            if (string.IsNullOrWhiteSpace(raw)) return false;

            // Handle tcp:host,port or np:host or host:port
            if (raw.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
            {
                raw = raw.Substring(4).Trim();
            }
            else if (raw.StartsWith("np:", StringComparison.OrdinalIgnoreCase))
            {
                raw = raw.Substring(3).Trim();
            }

            if (raw.Contains(":"))
            {
                string[] parts = raw.Split(':');
                host = parts[0].Trim();
                if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out int p))
                {
                    port = p;
                }
            }
            else if (raw.Contains(","))
            {
                string[] parts = raw.Split(',');
                host = parts[0].Trim();
                if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out int p))
                {
                    port = p;
                }
            }
            else
            {
                host = raw;
            }

            // Strip SQL Server named instance suffix (e.g., HOST\SQLEXPRESS -> HOST)
            int slashIdx = host.IndexOf('\\');
            if (slashIdx > 0)
            {
                host = host.Substring(0, slashIdx).Trim();
            }

            return !string.IsNullOrWhiteSpace(host);
        }

        /// <summary>
        /// Reads the driver name from Driver={...} in ODBC connection strings, "System.Data.SqlClient" for SQL Server native, or "Sap.Data.Hana" for HANA native.
        /// </summary>
        public static string ParseDriverName(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return string.Empty;
            if (!IsOdbc(connectionString))
            {
                return IsSqlServer(connectionString) ? "System.Data.SqlClient" : "Sap.Data.Hana";
            }

            var m = Regex.Match(connectionString, @"\bDriver\s*=\s*\{?([^{};]+)\}?", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                return m.Groups[1].Value.Trim().Trim('{', '}', '"', '\'').Trim();
            }
            return "ODBC (Unknown Driver)";
        }

        /// <summary>
        /// Replaces the values of UID, PWD, UserName, Password with [REDACTED].
        /// </summary>
        public static string Mask(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return string.Empty;

            string masked = connectionString;
            masked = Regex.Replace(masked, @"(\b(?:Password|PWD)\s*=\s*)(?:\{(?:[^{}]|\}\})*\}|[^{};]+)(;?)", "$1[REDACTED]$2", RegexOptions.IgnoreCase);
            masked = Regex.Replace(masked, @"(\b(?:UserName|UID|User\s*Id)\s*=\s*)(?:\{(?:[^{}]|\}\})*\}|[^{};]+)(;?)", "$1[REDACTED]$2", RegexOptions.IgnoreCase);
            return masked;
        }

        /// <summary>
        /// Opens a connection and sets schema via SET SCHEMA "&lt;schema&gt;" if ODBC connection string did not contain CS=.
        /// </summary>
        public static void OpenConnection(IDbConnection connection, string connectionString = null, string fallbackSchema = null)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));

            if (connection.State != ConnectionState.Open)
            {
                connection.Open();
            }

            if (connection is OdbcConnection)
            {
                string cs = !string.IsNullOrWhiteSpace(connectionString) ? ParseSchema(connectionString) : null;
                if (string.IsNullOrWhiteSpace(cs) && !string.IsNullOrWhiteSpace(fallbackSchema))
                {
                    SetSchema(connection, fallbackSchema);
                }
            }
        }

        /// <summary>
        /// Executes SET SCHEMA "&lt;schema&gt;" (HANA) or ChangeDatabase (SQL Server) using a validated identifier.
        /// </summary>
        public static void SetSchema(IDbConnection connection, string schema)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (string.IsNullOrWhiteSpace(schema)) return;

            string clean = schema.Trim().Trim('{', '}', '"', '\'').Trim();
            if (!Regex.IsMatch(clean, @"^[A-Za-z0-9_]+$"))
            {
                throw new ArgumentException($"Invalid schema identifier: '{clean}'");
            }

            if (GetConnectionDialect(connection) == DatabaseDialect.SqlServer)
            {
                connection.ChangeDatabase(clean);
                return;
            }

            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = $"SET SCHEMA \"{clean}\"";
                cmd.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// Translates ODBC IM002/IM014 architecture mismatch errors into clear operational guidance,
        /// logged once per tenant per hour.
        /// </summary>
        public static string TranslateOdbcError(string tenantId, Exception ex)
        {
            if (ex == null) return string.Empty;
            string msg = ex.Message ?? string.Empty;
            bool isIm002 = msg.IndexOf("IM002", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isIm014 = msg.IndexOf("IM014", StringComparison.OrdinalIgnoreCase) >= 0;

            if (isIm002 || isIm014)
            {
                string bitnessMsg = Environment.Is64BitProcess
                    ? "ODBC Driver architecture mismatch: running in 64-bit process. To fix: enable 32-bit applications on the app pool or use Driver={HDBODBC}."
                    : "ODBC Driver architecture mismatch: running in 32-bit process. To fix: use Driver={HDBODBC32}.";

                string key = $"{tenantId}:{(isIm002 ? "IM002" : "IM014")}";
                DateTime now = DateTime.UtcNow;
                if (!_lastOdbcWarningLogged.TryGetValue(key, out DateTime lastLogged) || (now - lastLogged).TotalHours >= 1)
                {
                    _lastOdbcWarningLogged[key] = now;
                    TenXLogger.Warn("HanaDriver", tenantId ?? "-", "-", "-", "ODBC_DRIVER_MISMATCH",
                        $"{bitnessMsg} Details: {msg}");
                }
                return $"{bitnessMsg} ({msg})";
            }
            return msg;
        }

        private static int _bitnessWarningLogged = 0;

        internal static void ResetBitnessWarningForTests()
        {
            System.Threading.Interlocked.Exchange(ref _bitnessWarningLogged, 0);
        }

        /// <summary>
        /// Startup verification: logs format, driver name, host, port, schema, process bitness,
        /// verifies driver registry installation, and runs non-blocking DNS check.
        /// </summary>
        public static void LogStartupBitnessAndDriverChecks(IEnumerable<TenantContext> tenants)
        {
            if (tenants == null) return;

            var tenantList = tenants.Where(t => t != null).ToList();
            var enabledTenants = tenantList.Where(t => t.Enabled).ToList();
            var disabledTenants = tenantList.Where(t => !t.Enabled).ToList();

            if (disabledTenants.Count > 0)
            {
                string disabledSummary = string.Join(", ", disabledTenants.Select(t => $"{t.Id} ({t.CompanyDb})"));
                TenXLogger.Info("HanaDriver", "-", "-", "-", "DISABLED_TENANTS",
                    $"Skipping driver and DNS checks for {disabledTenants.Count} disabled tenant(s): {disabledSummary}");
            }

            bool is64Bit = Environment.Is64BitProcess;
            string bitnessStr = is64Bit ? "64-bit" : "32-bit";

            if (is64Bit && System.Threading.Interlocked.CompareExchange(ref _bitnessWarningLogged, 1, 0) == 0)
            {
                var hdbodbc32Tenants = enabledTenants
                    .Where(t => !string.IsNullOrWhiteSpace(t.HanaConnection)
                             && string.Equals(ParseDriverName(t.HanaConnection), "HDBODBC32", StringComparison.OrdinalIgnoreCase))
                    .Select(t => t.Id)
                    .ToList();

                if (hdbodbc32Tenants.Count > 0)
                {
                    TenXLogger.Warn("HanaDriver", "-", "-", "-", "HANA_DRIVER_BITNESS_WARNING",
                        $"Configured HANA driver is 'HDBODBC32' on a 64-bit process for tenant(s): {string.Join(", ", hdbodbc32Tenants)}. HDBODBC32 is a 32-bit driver and may fail in a 64-bit process unless 32-bit application pool is enabled or 64-bit HDBODBC driver is used.");
                }
            }

            var checkedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var t in enabledTenants)
            {
                string connStr = t.HanaConnection;
                if (string.IsNullOrWhiteSpace(connStr)) continue;

                bool isOdbc = IsOdbc(connStr);
                bool isSqlServer = IsSqlServer(connStr, t.DbType);
                string format = isOdbc ? "ODBC" : (isSqlServer ? "SqlClient" : "Native");
                string driver = ParseDriverName(connStr);
                ParseServerHost(connStr, out string host, out int port);
                string schema = ParseSchema(connStr);

                string effectiveDriver = driver;
                if (isOdbc && !isSqlServer)
                {
                    var installed = GetInstalledOdbcDrivers(is64Bit);
                    effectiveDriver = ResolveEffectiveDriver(driver, is64Bit, installed);
                }

                TenXLogger.Info("HanaDriver", t.Id, "-", "-", "HANA_DRIVER_INFO",
                    $"Tenant '{t.Id}': source={t.HanaConnectionSource}, dbEngine={(isSqlServer ? "SqlServer" : "Hana")}, format={format}, configuredDriver={driver}, effectiveDriver={effectiveDriver}, host={host}:{port}, schema={schema}, processBitness={bitnessStr}");

                if (isOdbc && !isSqlServer)
                {
                    CheckOdbcDriverInstallation(t.Id, driver, effectiveDriver, is64Bit);
                }

                if (!string.IsNullOrWhiteSpace(host) && checkedHosts.Add(host))
                {
                    // Run non-blocking DNS check with 3-second timeout
                    string capturedHost = host;
                    string capturedTenant = t.Id;
                    Task.Run(() => RunDnsCheck(capturedTenant, capturedHost));
                }
            }
        }

        private static void CheckOdbcDriverInstallation(string tenantId, string configuredDriver, string effectiveDriver, bool is64BitProcess)
        {
            try
            {
                // If auto-match resolved to an installed driver in current process bitness, no warning needed
                bool effectiveInstalled = IsDriverInRegistry(effectiveDriver, is64BitProcess);
                if (effectiveInstalled)
                {
                    return;
                }

                bool installedInOppositeBitness = IsDriverInRegistry(configuredDriver, !is64BitProcess);
                string advice = is64BitProcess
                    ? "enable 32-bit applications on the app pool or use Driver={HDBODBC}."
                    : "use Driver={HDBODBC32}.";

                TenXLogger.Warn("HanaDriver", tenantId, "-", "-", "ODBC_DRIVER_WARNING",
                    $"ODBC driver '{configuredDriver}' is not installed for this {(is64BitProcess ? "64-bit" : "32-bit")} process (Installed in opposite bitness: {installedInOppositeBitness}). Fix: {advice}");
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("HanaDriver", tenantId, "-", "-", "ODBC_CHECK_FAIL",
                    $"Could not verify registry for ODBC driver '{configuredDriver}': {ex.Message}");
            }
        }

        private static bool IsDriverInRegistry(string driverName, bool is64Bit)
        {
            if (string.IsNullOrWhiteSpace(driverName)) return false;
            string keyPath = @"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers";

            try
            {
                RegistryView view = is64Bit ? RegistryView.Registry64 : RegistryView.Registry32;
                using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var subKey = baseKey.OpenSubKey(keyPath))
                {
                    if (subKey != null)
                    {
                        string[] valueNames = subKey.GetValueNames();
                        return valueNames.Any(v => string.Equals(v.Trim(), driverName.Trim(), StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            catch { }

            return false;
        }

        private static void RunDnsCheck(string tenantId, string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return;
            try
            {
                var task = Dns.GetHostEntryAsync(host);
                if (task.Wait(TimeSpan.FromSeconds(3)))
                {
                    var entry = task.Result;
                    string addrs = string.Join(", ", entry.AddressList.Select(a => a.ToString()));
                    TenXLogger.Info("HanaDns", tenantId, "-", "-", "DNS_OK",
                        $"DNS resolution for tenant '{tenantId}' host '{host}' succeeded: {addrs}");
                }
                else
                {
                    TenXLogger.Warn("HanaDns", tenantId, "-", "-", "DNS_TIMEOUT",
                        $"DNS resolution for tenant '{tenantId}' host '{host}' timed out after 3 seconds.");
                }
            }
            catch (Exception ex)
            {
                TenXLogger.Warn("HanaDns", tenantId, "-", "-", "DNS_FAIL",
                    $"DNS resolution for tenant '{tenantId}' host '{host}' failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Checks whether a TENANT_NOT_READY log should be emitted for the tenant based on rate limiting (default 1 minute).
        /// </summary>
        public static bool ShouldLogTenantNotReady(string tenantId, TimeSpan? throttleWindow = null)
        {
            if (string.IsNullOrWhiteSpace(tenantId)) return true;
            TimeSpan window = throttleWindow ?? TimeSpan.FromMinutes(1);
            DateTime now = DateTime.UtcNow;

            if (_lastTenantNotReadyLogged.TryGetValue(tenantId, out DateTime lastLogged))
            {
                if (now - lastLogged < window)
                {
                    return false;
                }
            }

            _lastTenantNotReadyLogged[tenantId] = now;
            return true;
        }

        /// <summary>
        /// Resets the rate limiting dictionary for testing.
        /// </summary>
        public static void ResetTenantNotReadyThrottleForTesting()
        {
            _lastTenantNotReadyLogged.Clear();
        }

        /// <summary>
        /// Tests a TCP socket connection to host:port with a timeout to separate network/firewall issues from driver issues.
        /// </summary>
        public static string TestTcpConnection(string host, int port, int timeoutMs = 2000)
        {
            if (string.IsNullOrWhiteSpace(host) || IsExampleHost(host))
            {
                return "SKIPPED (host is empty or example host)";
            }

            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient())
                {
                    var result = client.BeginConnect(host, port, null, null);
                    bool success = result.AsyncWaitHandle.WaitOne(timeoutMs);
                    sw.Stop();
                    if (!success)
                    {
                        client.Close();
                        return $"FAIL (timed out after {timeoutMs}ms)";
                    }
                    client.EndConnect(result);
                    return $"OK ({sw.ElapsedMilliseconds}ms)";
                }
            }
            catch (Exception ex)
            {
                sw.Stop();
                return $"FAIL ({ex.Message} after {sw.ElapsedMilliseconds}ms)";
            }
        }

        private static bool IsExampleHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host)) return true;
            string trimmed = host.Trim();
            return string.Equals(trimmed, "example.com", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "example.invalid", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "your-host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "your-server", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "sample-host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(trimmed, "example", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Builds comprehensive connection diagnostics capturing:
        /// 1) Raw exception type, message, inner exception
        /// 2) ODBC SQLSTATE and native error code if OdbcException
        /// 3) Environment.Is64BitProcess
        /// 4) Configured and effective driver name
        /// 5) Installed ODBC drivers in registry for current and opposite bitness
        /// 6) AppPool identity (user name)
        /// 7) TCP connect test to host:port
        /// 8) Masked connection string (passwords [REDACTED])
        /// </summary>
        public static string BuildConnectionDiagnostics(
            string tenantId,
            string companyDb,
            string connectionString,
            Exception ex = null,
            string extraReason = null)
        {
            var parts = new List<string>();

            // 1. Extra reason or failure summary
            if (!string.IsNullOrWhiteSpace(extraReason))
            {
                parts.Add($"failureReason=\"{extraReason}\"");
            }

            // 2. Exception details
            if (ex != null)
            {
                parts.Add($"exceptionType=\"{ex.GetType().FullName}\"");
                parts.Add($"exceptionMessage=\"{ex.Message?.Replace("\"", "'")}\"");
                if (ex.InnerException != null)
                {
                    parts.Add($"innerException=\"{ex.InnerException.GetType().FullName}: {ex.InnerException.Message?.Replace("\"", "'")}\"");
                }

                if (ex is OdbcException odbcEx && odbcEx.Errors != null && odbcEx.Errors.Count > 0)
                {
                    var odbcList = new List<string>();
                    foreach (OdbcError err in odbcEx.Errors)
                    {
                        odbcList.Add($"[SQLSTATE={err.SQLState}, NativeError={err.NativeError}, Msg={err.Message?.Replace("\"", "'")}]");
                    }
                    parts.Add($"odbcErrors=\"{string.Join("; ", odbcList)}\"");
                }
            }
            else
            {
                parts.Add("exception=\"None\"");
            }

            // 3. Process Architecture & AppPool identity
            bool is64 = Environment.Is64BitProcess;
            parts.Add($"processBitness=\"{(is64 ? "64-bit" : "32-bit")}\"");

            string appPoolUser = "Unknown";
            try
            {
                appPoolUser = WindowsIdentity.GetCurrent()?.Name ?? Environment.UserName;
            }
            catch
            {
                appPoolUser = Environment.UserName;
            }
            parts.Add($"appPoolUser=\"{appPoolUser}\"");

            // 4. Requested & Effective Driver
            string conn = connectionString ?? string.Empty;
            bool isOdbc = IsOdbc(conn);
            bool isSqlServer = IsSqlServer(conn);
            string configuredDriver = ParseDriverName(conn);
            parts.Add($"configuredDriver=\"{configuredDriver}\"");

            var installedCurrent = GetInstalledOdbcDrivers(is64);
            var installedOpposite = GetInstalledOdbcDrivers(!is64);
            string effectiveDriver = (isOdbc && !isSqlServer) ? ResolveEffectiveDriver(configuredDriver, is64, installedCurrent) : configuredDriver;
            parts.Add($"effectiveDriver=\"{effectiveDriver}\"");
            parts.Add($"installedDrivers=[{string.Join(", ", installedCurrent)}]");
            parts.Add($"installedOppositeBitnessDrivers=[{string.Join(", ", installedOpposite)}]");

            // 5. Host & Port TCP Socket Test
            ParseServerHost(conn, out string host, out int port);
            parts.Add($"hostPort=\"{host}:{port}\"");
            string tcpResult = TestTcpConnection(host, port, 2000);
            parts.Add($"tcpTest=\"{tcpResult}\"");

            // 6. Schema check
            string schema = ParseSchema(conn);
            parts.Add($"parsedSchema=\"{schema}\"");
            parts.Add($"configuredCompanyDb=\"{companyDb ?? string.Empty}\"");

            // 7. Masked Connection
            parts.Add($"connection=\"{Mask(conn)}\"");

            return string.Join(" | ", parts);
        }

        /// <summary>
        /// One-time startup self-test of enabled tenant connections, logged with detailed diagnostics.
        /// </summary>
        public static void RunStartupTenantSelfTest(IEnumerable<TenantContext> tenants)
        {
            if (tenants == null) return;
            var enabledTenants = tenants.Where(t => t != null && t.Enabled && !t.HasPlaceholderCredentials).ToList();
            if (enabledTenants.Count == 0) return;

            Task.Run(() =>
            {
                foreach (var t in enabledTenants)
                {
                    try
                    {
                        ParseServerHost(t.HanaConnection, out string host, out int port);
                        string tcpRes = TestTcpConnection(host, port, 2000);

                        using (var conn = CreateConnection(t.HanaConnection))
                        {
                            conn.Open();
                            string currentSchema = null;
                            using (var cmd = conn.CreateCommand())
                            {
                                cmd.CommandText = GetCurrentSchemaQuery(conn);
                                currentSchema = cmd.ExecuteScalar()?.ToString()?.Trim();
                            }

                            TenXLogger.Info("HanaSelfTest", t.Id, "-", "-", "SELF_TEST_PASS",
                                $"Startup self-test PASS for tenant '{t.Id}': DB='{t.CompanyDb}', CURRENT_SCHEMA='{currentSchema}', TCP='{tcpRes}'");

                            try
                            {
                                using (var cmdHdr = conn.CreateCommand())
                                {
                                    cmdHdr.CommandText = AdaptSql(conn, "SELECT COUNT(*) FROM \"@TNX_INV_HDR\" WHERE \"U_TYPE\" IS NULL OR TRIM(\"U_TYPE\") = ''");
                                    object untypedCountObj = cmdHdr.ExecuteScalar();
                                    long untypedCount = untypedCountObj != null && long.TryParse(untypedCountObj.ToString(), out long cnt) ? cnt : 0;
                                    if (untypedCount > 0)
                                    {
                                        TenXLogger.Warn("HanaSelfTest", t.Id, "-", "-", "UNTYPED_DOCS_WARNING",
                                            $"Warning: {untypedCount} rows in @TNX_INV_HDR have null or empty U_TYPE. These will not match AP duplicate checks.");
                                    }
                                }
                            }
                            catch (Exception)
                            {
                                // Suppress if table does not exist or schema difference during self-test
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        string diag = BuildConnectionDiagnostics(t.Id, t.CompanyDb, t.HanaConnection, ex, "startup_self_test_failed");
                        TenXLogger.Error("HanaSelfTest", t.Id, "-", "-", "SELF_TEST_FAIL",
                            $"Startup self-test FAIL for tenant '{t.Id}': {ex.Message} | {diag}", ex);
                    }
                }
            });
        }
    }
}
