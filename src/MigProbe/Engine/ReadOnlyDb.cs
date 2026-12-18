using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;

namespace MigProbe.Engine;

/// <summary>
/// The only way the prober reaches the target database. Every statement must be a single SELECT,
/// runs in its own transaction and is rolled back. On PostgreSQL the transaction is also READ ONLY.
/// SQL Server has no read-only transaction, so there the guard and the rollback are the protection;
/// against a real database, connect with a login that only has db_datareader.
/// </summary>
public sealed partial class ReadOnlyDb(DbConnection connection, bool postgres) : IAsyncDisposable
{
    private const int TimeoutSeconds = 120;
    private bool _opened;

    public async Task<List<object?[]>> QueryAsync(string sql, params (string Name, object Value)[] parameters)
    {
        Guard(sql);
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync();
            _opened = true;
        }

        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        try
        {
            if (postgres)
            {
                await using var readOnly = connection.CreateCommand();
                readOnly.Transaction = transaction;
                readOnly.CommandText = "SET TRANSACTION READ ONLY";
                await readOnly.ExecuteNonQueryAsync();
            }

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.CommandTimeout = TimeoutSeconds;
            foreach (var (name, value) in parameters)
            {
                var p = command.CreateParameter();
                p.ParameterName = name;
                p.Value = value;
                command.Parameters.Add(p);
            }

            var rows = new List<object?[]>();
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var row = new object?[reader.FieldCount];
                    for (var i = 0; i < row.Length; i++)
                        row[i] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
                    rows.Add(row);
                }
            }
            return rows;
        }
        finally
        {
            await transaction.RollbackAsync();
        }
    }

    public async Task<long> CountAsync(string sql)
    {
        var rows = await QueryAsync(sql);
        return rows.Count == 0 || rows[0][0] is null ? 0 : Convert.ToInt64(rows[0][0]);
    }

    /// <summary>
    /// Refuses anything but one plain SELECT. Text from the migration (check constraints, index filters,
    /// SQL defaults) ends up inside these statements, so it is checked here.
    /// </summary>
    public static void Guard(string sql)
    {
        var code = Quoted().Replace(sql, " ");
        if (!code.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
            || code.Contains(';') || code.Contains("--") || code.Contains("/*")
            || Writes().IsMatch(code))
            throw new InvalidOperationException("statement refused by the read-only guard");
    }

    // String literals, [bracketed] and "quoted" identifiers.
    [GeneratedRegex("""'(?:[^']|'')*'|\[(?:[^\]]|\]\])*\]|"(?:[^"]|"")*"|\$\$.*?\$\$""", RegexOptions.Singleline)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|MERGE|DROP|ALTER|CREATE|TRUNCATE|GRANT|REVOKE|EXEC|EXECUTE|INTO|COMMIT|ROLLBACK)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Writes();

    public async ValueTask DisposeAsync()
    {
        if (_opened) await connection.CloseAsync();
    }
}
