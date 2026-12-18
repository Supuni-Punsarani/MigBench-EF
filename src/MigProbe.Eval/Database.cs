using System.Data.Common;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;
using NpgsqlTypes;

namespace MigProbe.Eval;

/// <summary>A cell as read: whether it is a string, and its value in one spelling per meaning.</summary>
public sealed record Cell(bool IsText, string Value)
{
    public bool Means(Cell other)
    {
        if (Value == other.Value) return true;
        if (IsText == other.IsText) return false;
        var (text, typed) = IsText ? (Value, other.Value) : (other.Value, Value);

        // "007" and "" are not spellings of 7 and 0: something is lost when they become numbers.
        if (decimal.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return text is "true" or "false"
                ? number == (text == "true" ? 1 : 0)
                : decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                  && parsed == number && !Regex.IsMatch(text.Trim(), "^-?0[0-9]");
        if (DateTime.TryParse(typed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var written) && written == time;
        return Guid.TryParse(typed, out var id) && Guid.TryParse(text, out var same) && id == same;
    }
}

public sealed class Snapshot : Dictionary<string, SortedDictionary<long, Dictionary<string, Cell?>>>;

/// <summary>
/// The writing side of the evaluation: creates throwaway databases, fills them and reads them back.
/// It is test harness, not part of the tool. It only ever drops databases whose name starts with migprobe_.
/// </summary>
public sealed class Database(string provider, string name)
{
    private bool Postgres => provider == Connections.PostgreSql;
    public string ConnectionString { get; } = Connections.For(provider, name);

    private string Quote(string identifier) => Postgres ? $"\"{identifier}\"" : $"[{identifier}]";

    private DbConnection Open(string connectionString)
    {
        DbConnection connection = Postgres ? new NpgsqlConnection(connectionString) : new SqlConnection(connectionString);
        connection.Open();
        return connection;
    }

    private async Task OnServerAsync(string sql)
    {
        await using var connection = Open(Connections.For(provider, Postgres ? "postgres" : "master"));
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public async Task RecreateAsync()
    {
        await DropAsync();
        await OnServerAsync($"CREATE DATABASE {Quote(name)}");
    }

    public async Task DropAsync()
    {
        if (!name.StartsWith("migprobe_", StringComparison.Ordinal))
            throw new InvalidOperationException($"refusing to drop {name}");
        if (Postgres)
        {
            NpgsqlConnection.ClearAllPools();
            await OnServerAsync($"DROP DATABASE IF EXISTS {Quote(name)} WITH (FORCE)");
        }
        else
        {
            SqlConnection.ClearAllPools();
            await OnServerAsync(
                $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE {Quote(name)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                $"DROP DATABASE {Quote(name)}; END");
        }
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = Open(ConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public async Task<Snapshot> SnapshotAsync(IEnumerable<string> tables)
    {
        var snapshot = new Snapshot();
        foreach (var table in tables) snapshot[table] = await ReadAsync(table);
        return snapshot;
    }

    /// <summary>
    /// A row counts as changed when a value it had before is gone or reads differently after the migration.
    /// The maps say where a table or "Table.Column" went when the change was meant to move it.
    /// </summary>
    public async Task<long> ChangedRowsAsync(
        Snapshot before, Dictionary<string, string> columnMap, Dictionary<string, string>? tableMap = null)
    {
        long changed = 0;
        foreach (var (table, rows) in before)
        {
            SortedDictionary<long, Dictionary<string, Cell?>> after;
            try { after = await ReadAsync(tableMap?.GetValueOrDefault(table) ?? table); }
            catch (DbException) { changed += rows.Count; continue; }

            foreach (var (id, row) in rows)
            {
                if (!after.TryGetValue(id, out var now)) { changed++; continue; }
                var differs = row.Any(column =>
                {
                    var name = columnMap.TryGetValue($"{table}.{column.Key}", out var target)
                        ? target[(target.IndexOf('.') + 1)..]
                        : column.Key;
                    var value = now.GetValueOrDefault(name);
                    return column.Value is null ? value is not null : value is null || !column.Value.Means(value);
                });
                if (differs) changed++;
            }
        }
        return changed;
    }

    public async Task SeedAsync(IEnumerable<SeedTable> tables)
    {
        await using var connection = Open(ConnectionString);
        foreach (var table in tables)
        {
            var id = 0;
            foreach (var row in table.Rows)
            {
                id++;
                var values = new Dictionary<string, string?>(row.Values);
                values.TryAdd("Id", id.ToString(CultureInfo.InvariantCulture));

                await using var command = connection.CreateCommand();
                var columns = values.Keys.ToList();
                command.CommandText =
                    $"INSERT INTO {Quote(table.Name)} ({string.Join(", ", columns.Select(Quote))}) " +
                    $"VALUES ({string.Join(", ", columns.Select((_, i) => "@p" + i))})";
                for (var i = 0; i < columns.Count; i++)
                    command.Parameters.Add(Parameter("@p" + i, values[columns[i]]));
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    // The server converts the text to the column's type, as it would a literal.
    private DbParameter Parameter(string parameterName, string? value) => Postgres
        ? new NpgsqlParameter(parameterName, NpgsqlDbType.Unknown) { Value = (object?)value ?? DBNull.Value }
        : new SqlParameter(parameterName, System.Data.SqlDbType.NVarChar, -1) { Value = (object?)value ?? DBNull.Value };

    /// <summary>Rows of a table by Id, every value in a form that ignores how the type prints it.</summary>
    public async Task<SortedDictionary<long, Dictionary<string, Cell?>>> ReadAsync(string table)
    {
        await using var connection = Open(ConnectionString);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {Quote(table)}";
        var rows = new SortedDictionary<long, Dictionary<string, Cell?>>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, Cell?>();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : new Cell(reader.GetFieldType(i) == typeof(string), Canonical(reader.GetValue(i)));
            rows.Add(long.Parse(row["Id"]!.Value, CultureInfo.InvariantCulture), row);
        }
        return rows;
    }

    private static string Canonical(object value) => value switch
    {
        decimal d => d.ToString("0.############################", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        DateTime t => t.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        DateOnly d => d.ToDateTime(TimeOnly.MinValue).ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToHexString(bytes),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()!
    };
}
