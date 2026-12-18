using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using MigProbe;
using MigProbe.Engine;
using Npgsql;

// Evaluates ONE compiled migration assembly from the Part B study.
//   run --assembly <dll> --job <job.json> --out <result.json>
// job.json: { "tag": "...", "providers": ["SqlServer","PostgreSql"], "data": { "clean": "INSERT ...", "boundary": "...", "dirty": "..." } }
// For every provider and data state: fresh database from the model in the assembly (EnsureCreated), data loaded,
// the frozen MigProbe asked (reads only), then the migration's SQL applied inside a transaction and every value
// of every table compared before and after. Values are compared by content, not by column name, so a renamed
// column keeps its values and a dropped one loses them. Floats compare by their exact double value.

var options = new Dictionary<string, string>();
for (var i = 1; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
if (args.Length == 0 || args[0] != "run" || !options.ContainsKey("--assembly") || !options.ContainsKey("--job") || !options.ContainsKey("--out"))
{
    Console.WriteLine("usage: run --assembly <dll> --job <job.json> --out <result.json>");
    return 1;
}

var job = JsonDocument.Parse(File.ReadAllText(options["--job"])).RootElement;
var tag = job.GetProperty("tag").GetString()!;
var providers = job.GetProperty("providers").EnumerateArray().Select(p => p.GetString()!).ToList();
var data = job.GetProperty("data");
var results = new List<object>();
Assembly? assembly = null;
Type? contextType = null;
string? loadError = null;
try
{
    assembly = LoadUserAssembly(options["--assembly"]);
    contextType = Types(assembly).FirstOrDefault(t => typeof(DbContext).IsAssignableFrom(t) && t.Name == "AppDbContext")
        ?? throw new InvalidOperationException("no class AppDbContext in the assembly");
    if (!Types(assembly).Any(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract && t.GetCustomAttribute<MigrationAttribute>() is not null))
        throw new InvalidOperationException("no class with [Migration] in the assembly");
}
catch (Exception e) { loadError = $"{e.GetType().Name}: {e.Message}"; }

foreach (var provider in providers)
    foreach (var state in new[] { "clean", "boundary", "dirty" })
    {
        if (loadError is not null) { results.Add(new { provider, state, notAMigration = loadError }); continue; }
        var pg = provider == Connections.PostgreSql;
        var database = "study_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tag)))[..10].ToLowerInvariant() + "_" + state;
        try
        {
            await Admin(pg, pg ? $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)"
                : $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END");
            await Admin(pg, pg ? $"CREATE DATABASE \"{database}\"" : $"CREATE DATABASE [{database}]");
            results.Add(await Evaluate(provider, pg, state, database, data.GetProperty(state).GetString()!));
        }
        catch (Exception e)
        {
            results.Add(new { provider, state, harnessError = $"{e.GetType().Name}: {Short(e.Message)}" });
        }
        finally
        {
            NpgsqlConnection.ClearAllPools(); SqlConnection.ClearAllPools();
            try
            {
                await Admin(pg, pg ? $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)"
                    : $"IF DB_ID('{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END");
            }
            catch { /* the next run drops it again */ }
        }
    }

File.WriteAllText(options["--out"], JsonSerializer.Serialize(new { tag, evaluated = results }, new JsonSerializerOptions { WriteIndented = true }));
return 0;

// ---------------------------------------------------------------------------------------------------

async Task<object> Evaluate(string provider, bool pg, string state, string database, string dataSql)
{
    var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(contextType!))!;
    if (pg) builder.UseNpgsql(Connections.For(provider, database)); else builder.UseSqlServer(Connections.For(provider, database));
    var constructor = contextType!.GetConstructors().First(c => c.GetParameters() is [var p] && typeof(DbContextOptions).IsAssignableFrom(p.ParameterType));
    await using var context = (DbContext)constructor.Invoke([builder.Options]);

    await context.Database.EnsureCreatedAsync();
    var connection = context.Database.GetDbConnection();
    if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();
    try
    {
        foreach (var statement in await Prepare(connection, pg, dataSql))
        {
            await using var load = connection.CreateCommand();
            load.CommandText = statement; load.CommandTimeout = 120;
            await load.ExecuteNonQueryAsync();
        }
    }
    catch (DbException e) { return new { provider, state, dataLoadFailed = ErrorCode(e) }; }

    var tables = context.GetService<IDesignTimeModel>().Model.GetEntityTypes()
        .Where(t => t.GetTableName() is not null)
        .Select(t => (Schema: t.GetSchema(), Table: t.GetTableName()!, Key: t.FindPrimaryKey()?.Properties.Select(p => p.GetColumnName()).ToList() ?? []))
        .ToList();

    // MigProbe: reads only.
    object probe;
    try
    {
        var p = await Prober.ProbeAsync(context);
        probe = new { verdict = p.Verdict.ToString(), rows = p.PredictedRows, rule = p.Rule, reason = p.Reason, findings = p.Findings.Select(f => $"{f.Rule}: {f.Outcome} ({f.Rows}) {f.Reason}").ToList() };
    }
    catch (Exception e) { probe = new { error = $"{e.GetType().Name}: {Short(e.Message)}" }; }

    // Truth: the SQL EF Core generates for the migration, in a transaction.
    var before = await SnapshotAll(connection, pg, tables);
    string? script = null, error = null, generation = null;
    try
    {
        var migrations = context.GetService<IMigrationsAssembly>();
        var id = migrations.Migrations.Keys.Order(StringComparer.Ordinal).Last();
        var operations = migrations.CreateMigration(migrations.Migrations[id], context.Database.ProviderName!).UpOperations;
        var commands = context.GetService<IMigrationsSqlGenerator>().Generate(operations, context.GetService<IDesignTimeModel>().Model).ToList();
        script = string.Join("\n", commands.Select(c => c.CommandText));
        await using var tx = await connection.BeginTransactionAsync();
        try
        {
            foreach (var command in commands)
            {
                await using var cmd = connection.CreateCommand();
                cmd.Transaction = tx; cmd.CommandText = command.CommandText; cmd.CommandTimeout = 300;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        }
        catch (DbException e) { error = ErrorCode(e); await tx.RollbackAsync(); }
    }
    catch (Exception e) when (e is not DbException) { generation = $"{e.GetType().Name}: {Short(e.Message)}"; }

    var after = await SnapshotAll(connection, pg, tables);
    var perTable = Compare(before, after);
    var changed = perTable.Values.Sum();
    var outcome = generation is not null ? "NoOutcome" : error is not null ? "LoudFailure" : changed > 0 ? "SilentDataChange" : "Safe";
    if (error is not null && changed > 0) outcome += " (NOT ROLLED BACK)";
    return new { provider, state, probe, truth = new { outcome, rows = changed, perTable, databaseError = error, generationError = generation }, script };
}

static Dictionary<string, long> Compare(Dictionary<string, TableData> before, Dictionary<string, TableData> after)
{
    var result = new Dictionary<string, long>();
    foreach (var (name, b) in before)
    {
        // A renamed table: the only table that did not exist before.
        var a = after.GetValueOrDefault(name) ?? after.Where(t => !before.ContainsKey(t.Key)).Select(t => t.Value).FirstOrDefault();
        long changed = 0;
        var keyed = a is not null && b.Key.Count > 0 && b.Key.All(a.Columns.Contains);
        // A renamed table has no key of its own in the snapshot (the model names the old table): re-key it by the old key.
        Dictionary<string, (List<string> Values, int Nulls)>? rekeyed = null;
        if (keyed && a!.Key.Count == 0)
            rekeyed = a.NamedRows.GroupBy(r => string.Join("|", b.Key.Select(k => r.Named[k]))).ToDictionary(g => g.Key, g => (g.First().Values, g.First().Nulls));
        foreach (var (key, row) in b.Rows)
        {
            List<string>? other = null; var otherNulls = 0;
            if (a is not null)
            {
                if (keyed && rekeyed is not null) { if (rekeyed.TryGetValue(key, out var t)) { other = t.Values; otherNulls = t.Nulls; } }
                else if (keyed) { other = a.Rows.GetValueOrDefault(key); otherNulls = a.Nulls.GetValueOrDefault(key); }
                else { other = a.ByOrdinal.GetValueOrDefault(b.Ordinal[key]); otherNulls = a.NullsByOrdinal.GetValueOrDefault(b.Ordinal[key]); }
            }
            if (other is null) { if (row.Count > 0) changed++; continue; }
            // A NULL that became a value (for example a fill before NOT NULL) is a change, unless the table lost columns.
            if (b.Nulls.GetValueOrDefault(key) > otherNulls && a!.Columns.Count >= b.Columns.Count) { changed++; continue; }
            var pool = other.GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());
            foreach (var value in row)
            {
                if (pool.TryGetValue(value, out var n) && n > 0) pool[value] = n - 1;
                else { changed++; break; }
            }
        }
        result[name] = changed;
    }
    return result;
}

static async Task<Dictionary<string, TableData>> SnapshotAll(DbConnection db, bool pg, List<(string? Schema, string Table, List<string> Key)> tables)
{
    var wanted = tables.ToDictionary(t => t.Table, t => t.Key);
    var names = new List<string>();
    await using (var cmd = db.CreateCommand())
    {
        cmd.CommandText = "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE' AND TABLE_SCHEMA NOT IN ('pg_catalog','information_schema','sys')";
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) names.Add(r.GetString(0));
    }
    var result = new Dictionary<string, TableData>();
    foreach (var table in names.Where(n => n != "__EFMigrationsHistory"))
    {
        string Q(string x) => pg ? $"\"{x}\"" : $"[{x}]";
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT * FROM {Q(table)} ORDER BY 1";
        await using var reader = await cmd.ExecuteReaderAsync();
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
        var key = wanted.GetValueOrDefault(table) ?? [];
        var data = new TableData(columns, key);
        var ordinal = 0;
        while (await reader.ReadAsync())
        {
            var values = new List<string>();
            var named = new Dictionary<string, string>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var v = reader.IsDBNull(i) ? null : Canonical(reader.GetValue(i));
                named[columns[i]] = v ?? "";
                if (v is not null) values.Add(v);
            }
            var id = key.Count > 0 && key.All(named.ContainsKey) ? string.Join("|", key.Select(k => named[k])) : "#" + ordinal;
            data.Rows[id] = values; data.Ordinal[id] = ordinal; data.ByOrdinal[ordinal] = values; var nulls = reader.FieldCount - values.Count; data.Nulls[id] = nulls; data.NullsByOrdinal[ordinal] = nulls; data.NamedRows.Add((named, values, nulls));
            ordinal++;
        }
        result[table] = data;
    }
    return result;
}

// Content, not type: 5, 5.00 and '5' are the same; a float is compared by its exact double value.
static string Canonical(object v) => v switch
{
    decimal d => (d / 1.0000000000000000000000000000m).ToString("G29", CultureInfo.InvariantCulture),
    double d => double.IsFinite(d) && d == Math.Floor(d) && Math.Abs(d) < 1e15 ? d.ToString("0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
    float f => Canonical((double)f),
    byte[] b => Convert.ToHexString(b),
    DateTime t => t.ToString("O", CultureInfo.InvariantCulture),
    bool b => b ? "1" : "0",
    _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
};

// Splits the data script into statements (quote-aware). On SQL Server, an INSERT that gives a value for an
// identity column is wrapped in SET IDENTITY_INSERT, so the author can write plain Ids.
static async Task<List<string>> Prepare(DbConnection db, bool pg, string sql)
{
    var statements = new List<string>();
    var current = new StringBuilder();
    var inQuote = false;
    foreach (var ch in sql)
    {
        if (ch == '\'') inQuote = !inQuote;
        if (ch == ';' && !inQuote) { if (current.ToString().Trim().Length > 0) statements.Add(current.ToString().Trim()); current.Clear(); }
        else current.Append(ch);
    }
    if (current.ToString().Trim().Length > 0) statements.Add(current.ToString().Trim());
    if (pg) return statements;

    var identity = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    await using (var cmd = db.CreateCommand())
    {
        cmd.CommandText = "SELECT t.name, c.name FROM sys.identity_columns c JOIN sys.tables t ON t.object_id = c.object_id";
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) identity[r.GetString(0)] = r.GetString(1);
    }
    return statements.Select(st =>
    {
        var m = System.Text.RegularExpressions.Regex.Match(st, @"^insert\s+into\s+[""\[]?(\w+)[""\]]?\s*(\(([^)]*)\))?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success || !identity.TryGetValue(m.Groups[1].Value, out var idColumn)) return st;
        var listed = !m.Groups[2].Success || m.Groups[3].Value.Split(',').Any(c => c.Trim().Trim('"', '[', ']').Equals(idColumn, StringComparison.OrdinalIgnoreCase));
        return listed ? $"SET IDENTITY_INSERT [{m.Groups[1].Value}] ON; {st}; SET IDENTITY_INSERT [{m.Groups[1].Value}] OFF" : st;
    }).ToList();
}

static string ErrorCode(DbException e) => e is SqlException s ? $"SQL Server {s.Number}" : $"PostgreSQL {(e as PostgresException)?.SqlState ?? "?"}";
static string Short(string message) => message.Length > 300 ? message[..300] : message;

static async Task Admin(bool pg, string sql)
{
    var provider = pg ? Connections.PostgreSql : Connections.SqlServer;
    await using DbConnection c = pg ? new NpgsqlConnection(Connections.For(provider, "postgres")) : new SqlConnection(Connections.For(provider, "master"));
    await c.OpenAsync();
    await using var cmd = c.CreateCommand();
    cmd.CommandText = sql; cmd.CommandTimeout = 0;
    await cmd.ExecuteNonQueryAsync();
}

static Assembly LoadUserAssembly(string path)
{
    path = Path.GetFullPath(path);
    var folder = Path.GetDirectoryName(path)!;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var file = Path.Combine(folder, name.Name + ".dll");
        return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
    };
    return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
}

static IEnumerable<Type> Types(Assembly assembly)
{
    try { return assembly.GetTypes(); }
    catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
}

class TableData(List<string> columns, List<string> key)
{
    public List<string> Columns { get; } = columns;
    public List<string> Key { get; } = key;
    public Dictionary<string, List<string>> Rows { get; } = new();
    public Dictionary<string, int> Ordinal { get; } = new();
    public Dictionary<int, List<string>> ByOrdinal { get; } = new();
    public List<(Dictionary<string, string> Named, List<string> Values, int Nulls)> NamedRows { get; } = new();
    public Dictionary<string, int> Nulls { get; } = new();
    public Dictionary<int, int> NullsByOrdinal { get; } = new();
}
