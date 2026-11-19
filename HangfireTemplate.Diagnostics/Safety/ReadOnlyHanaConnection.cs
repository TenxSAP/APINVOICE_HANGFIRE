using System;
using System.Data;
using System.Text.RegularExpressions;
using Sap.Data.Hana;
using HangfireTemplate.Services;
using HanaConnectionFactory = HangfireTemplate.Services.HanaConnectionFactory;

namespace HangfireTemplate.Diagnostics.Safety
{
    public class ReadOnlyHanaConnection : IDbConnection
    {
        private readonly IDbConnection _inner;
        private bool _disposed;

        public ReadOnlyHanaConnection(string connectionString)
        {
            _inner = HanaConnectionFactory.CreateConnection(connectionString);
        }

        public ReadOnlyHanaConnection(IDbConnection inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IDbConnection Inner => _inner;

        public string ConnectionString
        {
            get => _inner.ConnectionString;
            set => _inner.ConnectionString = value;
        }

        public int ConnectionTimeout => _inner.ConnectionTimeout;

        public string Database => _inner.Database;

        public ConnectionState State => _inner.State;

        public IDbTransaction BeginTransaction()
        {
            throw new InvalidOperationException("SAFETY_VIOLATION: Transactions that could allow writes are prohibited in ReadOnlyHanaConnection.");
        }

        public IDbTransaction BeginTransaction(IsolationLevel il)
        {
            throw new InvalidOperationException("SAFETY_VIOLATION: Transactions that could allow writes are prohibited in ReadOnlyHanaConnection.");
        }

        public void ChangeDatabase(string databaseName)
        {
            _inner.ChangeDatabase(databaseName);
        }

        public void Close()
        {
            _inner.Close();
        }

        public IDbCommand CreateCommand()
        {
            return new ReadOnlyHanaCommand(_inner.CreateCommand());
        }

        public void Open()
        {
            _inner.Open();
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _inner?.Dispose();
                _disposed = true;
            }
        }
    }

    public class ReadOnlyHanaCommand : IDbCommand
    {
        private readonly IDbCommand _inner;

        public ReadOnlyHanaCommand(IDbCommand inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public IDbCommand Inner => _inner;

        public string CommandText
        {
            get => _inner.CommandText;
            set
            {
                _inner.CommandText = value;
            }
        }

        public int CommandTimeout
        {
            get => _inner.CommandTimeout;
            set => _inner.CommandTimeout = value;
        }

        public CommandType CommandType
        {
            get => _inner.CommandType;
            set
            {
                if (value == CommandType.StoredProcedure)
                {
                    throw new InvalidOperationException("SAFETY_VIOLATION: Stored procedures are prohibited in ReadOnlyHanaCommand.");
                }
                _inner.CommandType = value;
            }
        }

        public IDbConnection Connection
        {
            get => _inner.Connection;
            set => _inner.Connection = value is ReadOnlyHanaConnection roc ? roc.Inner : value;
        }

        public IDataParameterCollection Parameters => _inner.Parameters;

        public IDbTransaction Transaction
        {
            get => _inner.Transaction;
            set => _inner.Transaction = value;
        }

        public UpdateRowSource UpdatedRowSource
        {
            get => _inner.UpdatedRowSource;
            set => _inner.UpdatedRowSource = value;
        }

        public void Cancel()
        {
            _inner.Cancel();
        }

        public IDbDataParameter CreateParameter()
        {
            return _inner.CreateParameter();
        }

        public int ExecuteNonQuery()
        {
            ValidateSelectOnly(CommandText);
            return _inner.ExecuteNonQuery();
        }

        public IDataReader ExecuteReader()
        {
            ValidateSelectOnly(CommandText);
            return _inner.ExecuteReader();
        }

        public IDataReader ExecuteReader(CommandBehavior behavior)
        {
            ValidateSelectOnly(CommandText);
            return _inner.ExecuteReader(behavior);
        }

        public object ExecuteScalar()
        {
            ValidateSelectOnly(CommandText);
            return _inner.ExecuteScalar();
        }

        public void Prepare()
        {
            ValidateSelectOnly(CommandText);
            _inner.Prepare();
        }

        public void Dispose()
        {
            _inner?.Dispose();
        }

        public static void ValidateSelectOnly(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new ArgumentException("SAFETY_VIOLATION: CommandText cannot be null or empty.");
            }

            string stripped = StripSqlComments(sql).TrimStart();
            if (string.IsNullOrWhiteSpace(stripped))
            {
                throw new ArgumentException("SAFETY_VIOLATION: SQL statement is empty after removing comments.");
            }

            // 1. Reject statements containing ';' other than trailing semicolons
            string withoutTrailingSemicolon = stripped.TrimEnd();
            while (withoutTrailingSemicolon.EndsWith(";"))
            {
                withoutTrailingSemicolon = withoutTrailingSemicolon.Substring(0, withoutTrailingSemicolon.Length - 1).TrimEnd();
            }
            if (withoutTrailingSemicolon.Contains(";"))
            {
                throw new InvalidOperationException("SAFETY_VIOLATION: Multiple SQL statements or embedded semicolons are prohibited in ReadOnlyHanaCommand.");
            }

            // 2. Reject FOR UPDATE (locking / write constructs)
            if (Regex.IsMatch(stripped, @"\bFOR\s+UPDATE\b", RegexOptions.IgnoreCase))
            {
                throw new InvalidOperationException("SAFETY_VIOLATION: FOR UPDATE write locks are prohibited in ReadOnlyHanaCommand.");
            }

            // 3. Reject CALL / EXEC / EXECUTE
            if (Regex.IsMatch(stripped, @"\b(?:CALL|EXEC|EXECUTE)\b", RegexOptions.IgnoreCase))
            {
                throw new InvalidOperationException("SAFETY_VIOLATION: Stored procedure execution (CALL/EXEC) is prohibited in ReadOnlyHanaCommand.");
            }

            // 4. Must start with SELECT or WITH
            bool isSelect = Regex.IsMatch(stripped, @"^SELECT\b", RegexOptions.IgnoreCase);
            bool isWith = Regex.IsMatch(stripped, @"^WITH\b", RegexOptions.IgnoreCase);

            if (!isSelect && !isWith)
            {
                string preview = sql.Length > 80 ? sql.Substring(0, 80) + "..." : sql;
                throw new InvalidOperationException($"SAFETY_VIOLATION: Non-SELECT statement rejected by ReadOnlyHanaCommand: {preview.Replace("\r", " ").Replace("\n", " ")}");
            }

            // 5. If starts with WITH, allow only when the rest is a SELECT (no INSERT/UPDATE/DELETE/MERGE)
            if (isWith)
            {
                if (Regex.IsMatch(stripped, @"\b(?:INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase) ||
                    !Regex.IsMatch(stripped, @"\)\s*SELECT\b", RegexOptions.IgnoreCase))
                {
                    throw new InvalidOperationException("SAFETY_VIOLATION: CTE (WITH statement) is permitted only when followed by a read-only SELECT query.");
                }
            }
        }

        public static string StripSqlComments(string sql)
        {
            if (string.IsNullOrEmpty(sql)) return string.Empty;
            string current = sql.Trim();
            bool changed = true;
            while (changed && current.Length > 0)
            {
                changed = false;
                if (current.StartsWith("--"))
                {
                    int newlineIdx = current.IndexOf('\n');
                    current = newlineIdx >= 0 ? current.Substring(newlineIdx + 1).TrimStart() : string.Empty;
                    changed = true;
                }
                else if (current.StartsWith("/*"))
                {
                    int endIdx = current.IndexOf("*/");
                    current = endIdx >= 0 ? current.Substring(endIdx + 2).TrimStart() : string.Empty;
                    changed = true;
                }
            }
            return current;
        }
    }
}
