using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace MigBench.Runner;

/// <summary>Everything that differs between the two database providers.</summary>
public sealed class Provider
{
    private readonly string _server;
    private readonly string _quoteOpen;
    private readonly string _quoteClose;

    private Provider(string name, string server, string quoteOpen, string quoteClose)
    {
        Name = name;
        _server = server;
        _quoteOpen = quoteOpen;
        _quoteClose = quoteClose;
    }

    public string Name { get; }
    public string AssemblyName => $"MigBench.Pilot.{Name}";
    public string SafeAssemblyName => AssemblyName + ".Safe";

    public static Provider SqlServer(string password) => new("SqlServer",
        $"Server=127.0.0.1,1433;User Id=sa;Password={password};TrustServerCertificate=True", "[", "]");

    public static Provider PostgreSql(string password) => new("PostgreSql",
        $"Host=127.0.0.1;Port=5432;Username=postgres;Password={password}", "\"", "\"");

    public string ConnectionString(string database) =>
        $"{_server};{(Name == "SqlServer" ? "Initial Catalog" : "Database")}={database}";

    public DbContext CreateContext(string contextName, string database, bool safe = false)
    {
        var catalog = Assembly.Load(safe ? SafeAssemblyName : AssemblyName)
            .GetType("MigBench.Pilot.PilotCatalog", throwOnError: true)!;
        return (DbContext)catalog.GetMethod("Create")!.Invoke(null, [contextName, ConnectionString(database)])!;
    }

    public string Quote(string identifier) => _quoteOpen + identifier + _quoteClose;

    public async Task<string> ServerVersionAsync()
    {
        await using var context = CreateContext("S01Context", Name == "SqlServer" ? "master" : "postgres");
        var rows = await QueryAsync(context, Name == "SqlServer" ? "SELECT @@VERSION" : "SELECT version()");
        return Regex.Replace(rows[0].Values.First() ?? "", @"\s+", " ");
    }

    public async Task SeedAsync(DbContext context, string table, IEnumerable<Dictionary<string, object?>> rows)
    {
        await context.Database.OpenConnectionAsync();
        foreach (var row in rows)
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            var columns = new List<string>();
            var names = new List<string>();
            foreach (var (column, raw) in row)
            {
                var value = Convert(raw);
                if (value is null) continue; // a column left out of the INSERT is stored as NULL
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@p" + names.Count;
                parameter.Value = value;
                command.Parameters.Add(parameter);
                columns.Add(Quote(column));
                names.Add(parameter.ParameterName);
            }
            command.CommandText = $"INSERT INTO {Quote(table)} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", names)})";
            await command.ExecuteNonQueryAsync();
        }
        await context.Database.CloseConnectionAsync();
    }

    private static object? Convert(object? raw) => raw is JsonElement e
        ? e.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => e.GetString(),
            JsonValueKind.Number => e.TryGetInt32(out var i) ? i : e.GetDecimal(),
            _ => throw new NotSupportedException($"Unsupported value {e}")
        }
        : raw;

    public Task<List<Dictionary<string, string?>>> ReadRowsAsync(DbContext context, string table) =>
        QueryAsync(context, $"SELECT * FROM {Quote(table)} ORDER BY {Quote("Id")}");

    /// <summary>Columns and indexes of a table as one readable line.</summary>
    public async Task<string> DescribeSchemaAsync(DbContext context, string table)
    {
        var columns = await QueryAsync(context,
            "SELECT column_name, data_type, character_maximum_length, numeric_precision, numeric_scale, is_nullable " +
            $"FROM information_schema.columns WHERE table_name = '{table}' ORDER BY ordinal_position");
        var indexes = await QueryAsync(context, Name == "SqlServer"
            ? $"SELECT name, is_unique FROM sys.indexes WHERE object_id = OBJECT_ID('{table}') AND name IS NOT NULL ORDER BY name"
            : $"SELECT indexname, indexdef LIKE 'CREATE UNIQUE%' AS is_unique FROM pg_indexes WHERE tablename = '{table}' ORDER BY indexname");

        var columnText = columns.Select(c =>
        {
            var v = c.Values.ToArray();
            var size = v[2] is not null ? $"({v[2]})" : v[1] is "decimal" or "numeric" ? $"({v[3]},{v[4]})" : "";
            return $"{v[0]} {v[1]}{size} {(v[5] == "YES" ? "NULL" : "NOT NULL")}";
        });
        var indexText = indexes.Select(i =>
        {
            var v = i.Values.ToArray();
            return $"{v[0]}{(v[1] is "True" ? " unique" : "")}";
        });
        return $"{string.Join(", ", columnText)} | indexes: {string.Join(", ", indexText)}";
    }

    private static async Task<List<Dictionary<string, string?>>> QueryAsync(DbContext context, string sql)
    {
        await context.Database.OpenConnectionAsync();
        var rows = new List<Dictionary<string, string?>>();
        await using (var command = context.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = sql;
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, string?>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Canonical(reader.GetValue(i));
                rows.Add(row);
            }
        }
        await context.Database.CloseConnectionAsync();
        return rows;
    }

    // One text form per value, so that 100.5000 and 100.50 are equal but 100.5555 and 100.56 are not.
    private static string Canonical(object value) => value switch
    {
        decimal d => d.ToString("0.############################", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
