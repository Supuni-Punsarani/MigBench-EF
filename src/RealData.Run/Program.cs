using System.Data.Common;
using System.Globalization;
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
using RealData.Run;

// RQ5 part A. For each case in scenarios/realdata/cases.json:
//   1. make a fresh copy of the real database and apply the case's setup steps;
//   2. ask the frozen MigProbe (Prober.AnalyzeAsync) what the operations would do; it only reads;
//   3. apply the SQL that EF Core generates for the same operations, inside a transaction, and compare every
//      value of the table before and after (floats by bit pattern, decimals by value, nothing by display text);
//   4. drop the copy. The real databases are never written.
//   dotnet run --project src/RealData.Run [-- --only AW-STR-V,PG-NUM-V] [--out results/realdata]

var options = new Dictionary<string, string>();
for (var i = 0; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
var only = options.TryGetValue("--only", out var o) ? o.Split(',').ToHashSet() : null;
var outDir = options.GetValueOrDefault("--out", "results/realdata");
var casesPath = options.GetValueOrDefault("--cases", "scenarios/realdata/cases.json");

var casesBytes = File.ReadAllBytes(casesPath);
var casesHash = Convert.ToHexString(SHA256.HashData(casesBytes)).ToLowerInvariant();
var operationsHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes("src/RealData.Run/Operations.cs"))).ToLowerInvariant();
Console.WriteLine($"cases.json {casesHash[..12]}…  Operations.cs {operationsHash[..12]}…");

var cases = JsonDocument.Parse(casesBytes).RootElement.GetProperty("cases").EnumerateArray()
    .Select(c => new Case(
        c.GetProperty("id").GetString()!, c.GetProperty("dataset").GetString()!, c.GetProperty("provider").GetString()!,
        c.GetProperty("family").GetString()!, c.GetProperty("kind").GetString()!, c.GetProperty("change").GetString()!,
        c.GetProperty("setup").EnumerateArray().Select(s => s.GetString()!).ToList(),
        c.GetProperty("data_rows").GetInt64(), c.GetProperty("expected_by_data").GetString()!))
    .Where(c => only is null || only.Contains(c.Id)).ToList();

var results = new List<Result>();
foreach (var group in cases.GroupBy(c => c.Provider))
{
    var pg = group.Key == Connections.PostgreSql;
    if (!pg) await Admin(pg, $"BACKUP DATABASE [{group.First().Dataset}] TO DISK = N'/var/opt/mssql/backup/rq5_source.bak' WITH COPY_ONLY, INIT, FORMAT");
    foreach (var c in group)
    {
        var copy = "rq5_" + c.Id.ToLowerInvariant().Replace('-', '_');
        try
        {
            await MakeCopy(pg, c.Dataset, copy);
            var result = await RunCase(c, pg, copy);
            results.Add(result);
            Console.WriteLine($"{c.Id,-9} truth {result.Truth,-16} rows {result.TruthRows,5}   MigProbe {result.Verdict,-16} rows {result.PredictedRows,5}   {(result.Verdict == result.Truth ? "agree" : "DIFFERENT")}");
        }
        finally
        {
            await DropCopy(pg, copy);
        }
    }
}

Directory.CreateDirectory(outDir);
WriteOutputs(results, outDir, casesHash, operationsHash);
return 0;

// ---------------------------------------------------------------------------------------------------

async Task<Result> RunCase(Case c, bool pg, string copy)
{
    var provider = pg ? Connections.PostgreSql : Connections.SqlServer;
    var operations = Operations.For(c.Id);
    var (schema, table, key) = Operations.Target(c.Id);

    await using (var setup = await Open(pg, copy))
        foreach (var sql in c.Setup) await Run(setup, sql);

    var builder = new DbContextOptionsBuilder<DbContext>();
    if (pg) builder.UseNpgsql(Connections.For(provider, copy)); else builder.UseSqlServer(Connections.For(provider, copy));
    await using var context = new DbContext(builder.Options);
    var commands = context.GetService<IMigrationsSqlGenerator>().Generate(operations, context.GetService<IDesignTimeModel>().Model).ToList();
    var script = string.Join("\n", commands.Select(x => x.CommandText));

    // MigProbe: reads only.
    var probe = await Prober.AnalyzeAsync(context, operations, script, [c.Id]);

    // Truth: apply the generated SQL and compare the whole table.
    await using var db = await Open(pg, copy);
    var before = await Snapshot(db, pg, schema, table, key);
    string? error = null;
    await using (var tx = await db.BeginTransactionAsync())
    {
        try
        {
            foreach (var command in commands)
            {
                await using var cmd = db.CreateCommand();
                cmd.Transaction = tx; cmd.CommandText = command.CommandText; cmd.CommandTimeout = 600;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        }
        catch (DbException e)
        {
            // Database messages can quote row values: keep the error code only.
            error = e is SqlException s ? $"SQL Server {s.Number}" : $"PostgreSQL {(e as PostgresException)?.SqlState ?? e.ErrorCode.ToString()}";
            await tx.RollbackAsync();
        }
    }
    var after = await Snapshot(db, pg, schema, table, key);
    var changed = Compare(before, after);

    // Error 42804/42846 are type errors, not data errors: the statement fails whatever the rows hold, so no row count applies.
    var dataIndependent = error is "PostgreSQL 42804" or "PostgreSQL 42846";
    string truth; long truthRows;
    if (error is not null)
    {
        truth = "LoudFailure"; truthRows = dataIndependent ? 0 : c.DataRows;
        if (changed != 0) truth += " (NOT ROLLED BACK)";
    }
    else if (changed > 0) { truth = "SilentDataChange"; truthRows = changed; }
    else { truth = "Safe"; truthRows = 0; }

    return new Result(c, truth, truthRows, error, changed, probe.Verdict.ToString(), probe.PredictedRows ?? 0, probe.Rule,
        probe.Findings.Select(f => $"{f.Rule}: {f.Outcome} ({f.Rows}) {f.Reason}").ToList(), script, dataIndependent);
}

static long Compare(TableState before, TableState after)
{
    long changed = 0;
    foreach (var (id, row) in before.Rows)
    {
        if (!after.Rows.TryGetValue(id, out var other)) { changed++; continue; }
        var differs = false;
        foreach (var (column, value) in row)
        {
            if (other.TryGetValue(column, out var now)) differs |= now != value;
            else differs |= value != TableState.Null;     // a dropped column loses its values
        }
        if (differs) changed++;
    }
    return changed + after.Rows.Keys.Count(k => !before.Rows.ContainsKey(k));
}

static async Task<TableState> Snapshot(DbConnection db, bool pg, string? schema, string table, string key)
{
    string Q(string x) => pg ? $"\"{x}\"" : $"[{x}]";
    var name = schema is null ? Q(table) : $"{Q(schema)}.{Q(table)}";
    await using var cmd = db.CreateCommand();
    cmd.CommandText = $"SELECT * FROM {name} ORDER BY {Q(key)}";
    cmd.CommandTimeout = 600;
    await using var reader = await cmd.ExecuteReaderAsync();
    var rows = new Dictionary<string, Dictionary<string, string>>();
    while (await reader.ReadAsync())
    {
        var row = new Dictionary<string, string>();
        for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = Exact(reader.IsDBNull(i) ? null : reader.GetValue(i));
        rows[row[key]] = row;
    }
    return new TableState(rows);
}

// An exact text for a value: floats by their bits, decimals by value (88.50 equals 88.5), bytes in hex.
static string Exact(object? v) => v switch
{
    null => TableState.Null,
    decimal d => (d / 1.0000000000000000000000000000m).ToString("G29", CultureInfo.InvariantCulture),
    double d => "f64:" + BitConverter.DoubleToInt64Bits(d).ToString("x"),
    float f => "f32:" + BitConverter.SingleToInt32Bits(f).ToString("x"),
    byte[] b => "x:" + Convert.ToHexString(b),
    DateTime t => t.ToString("O", CultureInfo.InvariantCulture),
    string s => "s:" + s,
    _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? TableState.Null
};

// ---- copies ---------------------------------------------------------------------------------------

async Task MakeCopy(bool pg, string source, string copy)
{
    await DropCopy(pg, copy);
    if (pg) await Admin(pg, $"CREATE DATABASE \"{copy}\" TEMPLATE \"{source}\"");
    else await Admin(pg, $"RESTORE DATABASE [{copy}] FROM DISK = N'/var/opt/mssql/backup/rq5_source.bak' WITH " +
        $"MOVE N'{source}_Data' TO N'/var/opt/mssql/data/{copy}.mdf', MOVE N'{source}_Log' TO N'/var/opt/mssql/data/{copy}_log.ldf', REPLACE");
}

async Task DropCopy(bool pg, string copy)
{
    NpgsqlConnection.ClearAllPools(); SqlConnection.ClearAllPools();
    await Admin(pg, pg ? $"DROP DATABASE IF EXISTS \"{copy}\" WITH (FORCE)"
        : $"IF DB_ID('{copy}') IS NOT NULL BEGIN ALTER DATABASE [{copy}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{copy}]; END");
}

static async Task Admin(bool pg, string sql)
{
    await using var admin = await Open(pg, pg ? "postgres" : "master");
    await Run(admin, sql);
}

static async Task<DbConnection> Open(bool pg, string database)
{
    var provider = pg ? Connections.PostgreSql : Connections.SqlServer;
    DbConnection connection = pg ? new NpgsqlConnection(Connections.For(provider, database)) : new SqlConnection(Connections.For(provider, database));
    await connection.OpenAsync();
    return connection;
}

static async Task Run(DbConnection connection, string sql)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql; command.CommandTimeout = 0;
    await command.ExecuteNonQueryAsync();
}

// ---- output ---------------------------------------------------------------------------------------

static void WriteOutputs(List<Result> results, string dir, string casesHash, string operationsHash)
{
    string Csv(string s) => s.Contains(',') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    var lines = new List<string> { "case,dataset,family,kind,expected_by_data,truth,truth_rows,rows_by_data,migprobe,predicted_rows,rule,class_agrees,rows_agree,database_error" };
    foreach (var r in results)
        lines.Add(string.Join(",", new[] { r.Case.Id, r.Case.Dataset, r.Case.Family, r.Case.Kind, r.Case.Expected, r.Truth, r.TruthRows.ToString(),
            r.Case.DataRows.ToString(), r.Verdict, r.PredictedRows.ToString(), r.Rule, (r.Verdict == r.Truth).ToString(), (r.PredictedRows == r.TruthRows).ToString(), r.Error ?? "" }.Select(Csv)));
    File.WriteAllLines(Path.Combine(dir, "results.csv"), lines);

    var json = results.Select(r => new
    {
        id = r.Case.Id, change = r.Case.Change, expectedByData = r.Case.Expected, truth = r.Truth, truthRows = r.TruthRows, databaseError = r.Error, failsWhateverTheData = r.DataIndependent, script = r.Script,
        rowsByData = r.Case.DataRows, migProbe = r.Verdict, predictedRows = r.PredictedRows, rule = r.Rule, findings = r.Findings
    });
    File.WriteAllText(Path.Combine(dir, "results.json"), JsonSerializer.Serialize(new { casesSha256 = casesHash, operationsSha256 = operationsHash, ranAt = DateTime.Now, results = json },
        new JsonSerializerOptions { WriteIndented = true }));
}

record Case(string Id, string Dataset, string Provider, string Family, string Kind, string Change, List<string> Setup, long DataRows, string Expected);
record TableState(Dictionary<string, Dictionary<string, string>> Rows) { public const string Null = "∅"; }
record Result(Case Case, string Truth, long TruthRows, string? Error, long Changed, string Verdict, long PredictedRows, string Rule, List<string> Findings, string Script, bool DataIndependent);
