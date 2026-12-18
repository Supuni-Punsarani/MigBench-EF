using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using MigProbe;
using MigProbe.Engine;
using Npgsql;

// Times the frozen Prober.AnalyzeAsync on generated tables of growing size. It changes nothing in MigProbe.
// One row in a hundred is made to violate each change, so the expected affected-row count is rows / 100 and
// the run also checks that predictions stay exact at scale.
//
//   dotnet run -c Release --project src/MigProbe.Timing -- [--sizes 1000,10000] [--reps 5] [--out results/migprobe-timing]

const string DatabaseName = "migprobe_timing";
var options = new Dictionary<string, string>();
for (var i = 0; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];
var sizes = options.GetValueOrDefault("--sizes", "1000,10000,100000,1000000").Split(',').Select(int.Parse).ToList();
var reps = int.Parse(options.GetValueOrDefault("--reps", "5"));
var output = options.GetValueOrDefault("--out", "results/migprobe-timing");
if (sizes.Any(n => n % 100 != 0)) { Console.Error.WriteLine("sizes must be multiples of 100"); return 1; }

var results = new List<Measurement>();
var servers = new List<string>();
foreach (var provider in new[] { Connections.SqlServer, Connections.PostgreSql })
{
    var pg = provider == Connections.PostgreSql;
    try
    {
        foreach (var size in sizes)
        {
            var load = Stopwatch.StartNew();
            await Recreate(pg);
            await Fill(pg, size);
            Console.WriteLine($"{provider}: {size:N0} rows loaded in {load.Elapsed.TotalSeconds:F1} s");

            var builder = new DbContextOptionsBuilder<DbContext>();
            if (pg) builder.UseNpgsql(Connections.For(provider, DatabaseName));
            else builder.UseSqlServer(Connections.For(provider, DatabaseName));

            foreach (var (name, operations, expected) in Cases(pg, size))
            {
                await using var context = new DbContext(builder.Options);
                var script = string.Join("\n", context.GetService<IMigrationsSqlGenerator>()
                    .Generate(operations, context.GetService<IDesignTimeModel>().Model).Select(c => c.CommandText));

                var times = new List<double>();
                ProbeResult? result = null;
                for (var run = 0; run <= reps; run++)
                {
                    var clock = Stopwatch.StartNew();
                    result = await Prober.AnalyzeAsync(context, operations, script, ["timing"]);
                    clock.Stop();
                    if (run > 0) times.Add(clock.Elapsed.TotalMilliseconds);   // run 0 warms the caches and the JIT
                }
                times.Sort();
                var m = new Measurement(provider, size, name, result!.Rule, result.Verdict.ToString(), result.PredictedRows,
                    expected, times[times.Count / 2], times[0], times[^1]);
                results.Add(m);
                Console.WriteLine($"  {name,-22} {m.Median,10:F1} ms   {m.Verdict} ({m.Predicted}) expected rows {expected}");
            }
        }
        servers.Add($"{provider}: {await ServerVersion(pg)}");
    }
    finally
    {
        await Drop(pg);
    }
}

Write();
return results.All(r => r.Predicted == r.Expected) ? 0 : 3;

// ---------------------------------------------------------------------------------------------------

static IEnumerable<(string, MigrationOperation[], long)> Cases(bool pg, int size)
{
    long dirty = size / 100;
    string Text(int length) => pg ? $"character varying({length})" : $"nvarchar({length})";
    var number = pg ? "numeric" : "decimal";
    var integer = pg ? "integer" : "int";

    AlterColumnOperation Alter(string column, Type clr, string type, string oldType, bool nullable, Type? oldClr = null) => new()
    {
        Table = "T", Name = column, ClrType = clr, ColumnType = type, IsNullable = nullable,
        OldColumn = new AddColumnOperation { ClrType = oldClr ?? clr, ColumnType = oldType, IsNullable = true }
    };

    var narrow = Alter("Name", typeof(string), Text(50), Text(100), true);
    narrow.MaxLength = 50;
    var scale = Alter("Amount", typeof(decimal), $"{number}(18,2)", $"{number}(18,4)", true);
    scale.Precision = 18; scale.Scale = 2;
    var required = Alter("Note", typeof(string), Text(50), Text(50), false);
    required.MaxLength = 50;
    var convert = Alter("Age", typeof(int), integer, Text(10), true, typeof(string));
    var unique = new CreateIndexOperation { Table = "T", Name = "IX_T_Code", Columns = ["Code"], IsUnique = true };
    var foreign = new AddForeignKeyOperation
    {
        Table = "T", Name = "FK_T_P", Columns = ["ParentId"], PrincipalTable = "P", PrincipalColumns = ["Id"]
    };
    var check = new AddCheckConstraintOperation { Table = "T", Name = "CK_T", Sql = pg ? "\"ParentId\" < 999999" : "[ParentId] < 999999" };
    var drop = new DropColumnOperation { Table = "T", Name = "Extra" };

    yield return ("narrow text", [narrow], dirty);
    yield return ("reduce decimal scale", [scale], dirty);
    yield return ("make required", [required], dirty);
    yield return ("text to integer", [convert], pg ? 0 : dirty);   // PostgreSQL has no such cast: the catalogue answers
    yield return ("add unique index", [unique], dirty);
    yield return ("add foreign key", [foreign], dirty);
    yield return ("add check", [check], dirty);
    yield return ("drop column", [drop], size);
}

static async Task<DbConnection> Open(bool pg, string database)
{
    var provider = pg ? Connections.PostgreSql : Connections.SqlServer;
    DbConnection connection = pg
        ? new NpgsqlConnection(Connections.For(provider, database))
        : new SqlConnection(Connections.For(provider, database));
    await connection.OpenAsync();
    return connection;
}

static async Task Run(DbConnection connection, string sql)
{
    await using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.CommandTimeout = 0;
    await command.ExecuteNonQueryAsync();
}

static async Task Drop(bool pg)
{
    NpgsqlConnection.ClearAllPools();
    SqlConnection.ClearAllPools();
    await using var admin = await Open(pg, pg ? "postgres" : "master");
    await Run(admin, pg
        ? $"DROP DATABASE IF EXISTS {DatabaseName} WITH (FORCE)"
        : $"IF DB_ID('{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE {DatabaseName} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {DatabaseName}; END");
}

static async Task Recreate(bool pg)
{
    await Drop(pg);
    await using var admin = await Open(pg, pg ? "postgres" : "master");
    await Run(admin, $"CREATE DATABASE {DatabaseName}");
    if (!pg) await Run(admin, $"ALTER DATABASE {DatabaseName} SET RECOVERY SIMPLE");
}

// No indexes besides the primary keys, so every question has to scan the table.
static async Task Fill(bool pg, int size)
{
    await using var db = await Open(pg, DatabaseName);
    if (pg)
    {
        await Run(db, """CREATE TABLE "P" ("Id" int NOT NULL PRIMARY KEY); INSERT INTO "P" SELECT generate_series(1, 1000)""");
        await Run(db, """CREATE TABLE "T" ("Id" int NOT NULL PRIMARY KEY, "Name" varchar(100), "Amount" numeric(18,4), "Code" varchar(40), "ParentId" int, "Note" varchar(50), "Age" varchar(10), "Extra" varchar(50))""");
        await Run(db, $"""
            INSERT INTO "T" SELECT i,
                CASE WHEN i % 100 = 0 THEN repeat('x', 80) ELSE 'n' || i END,
                CASE WHEN i % 100 = 0 THEN 1.2345 ELSE (i % 1000) + 0.25 END,
                CASE WHEN i % 100 = 0 THEN 'DUP' ELSE 'C' || i END,
                CASE WHEN i % 100 = 0 THEN 999999 ELSE i % 1000 + 1 END,
                CASE WHEN i % 100 = 0 THEN NULL ELSE 'note' END,
                CASE WHEN i % 100 = 0 THEN 'abc' ELSE (i % 90)::text END,
                'e'
            FROM generate_series(1, {size}) AS i
            """);
        await Run(db, "VACUUM ANALYZE");
    }
    else
    {
        await Run(db, "CREATE TABLE P (Id int NOT NULL PRIMARY KEY); INSERT INTO P SELECT TOP (1000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) FROM sys.all_columns");
        await Run(db, "CREATE TABLE T (Id int NOT NULL PRIMARY KEY, Name nvarchar(100), Amount decimal(18,4), Code nvarchar(40), ParentId int, Note nvarchar(50), Age nvarchar(10), Extra nvarchar(50))");
        await Run(db, $"""
            WITH n AS (SELECT TOP ({size}) CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS int) AS i
                       FROM sys.all_columns a CROSS JOIN sys.all_columns b)
            INSERT INTO T WITH (TABLOCK) SELECT i,
                CASE WHEN i % 100 = 0 THEN REPLICATE(N'x', 80) ELSE CONCAT(N'n', i) END,
                CASE WHEN i % 100 = 0 THEN 1.2345 ELSE (i % 1000) + 0.25 END,
                CASE WHEN i % 100 = 0 THEN N'DUP' ELSE CONCAT(N'C', i) END,
                CASE WHEN i % 100 = 0 THEN 999999 ELSE i % 1000 + 1 END,
                CASE WHEN i % 100 = 0 THEN NULL ELSE N'note' END,
                CASE WHEN i % 100 = 0 THEN N'abc' ELSE CAST(i % 90 AS nvarchar(10)) END,
                N'e'
            FROM n
            """);
        await Run(db, "UPDATE STATISTICS T WITH FULLSCAN");
    }
    await using var count = db.CreateCommand();
    count.CommandText = pg ? """SELECT COUNT(*) FROM "T" """ : "SELECT COUNT(*) FROM T";
    var loaded = Convert.ToInt64(await count.ExecuteScalarAsync());
    if (loaded != size) throw new InvalidOperationException($"loaded {loaded} rows, wanted {size}");
}

static async Task<string> ServerVersion(bool pg)
{
    await using var admin = await Open(pg, pg ? "postgres" : "master");
    return admin.ServerVersion;
}

void Write()
{
    var inv = CultureInfo.InvariantCulture;
    Directory.CreateDirectory(output);
    var csv = new StringBuilder("provider,rows,change,rule,verdict,predictedRows,expectedRows,medianMs,minMs,maxMs,reps\n");
    foreach (var r in results)
        csv.AppendLine(string.Join(",", r.Provider, r.Rows, r.Change, r.Rule, r.Verdict, r.Predicted, r.Expected,
            r.Median.ToString("F2", inv), r.Min.ToString("F2", inv), r.Max.ToString("F2", inv), reps));
    File.WriteAllText(Path.Combine(output, "timing.csv"), csv.ToString());

    var md = new StringBuilder();
    md.AppendLine("# MigProbe analysis time by table size (RQ4)").AppendLine();
    md.AppendLine($"Run {DateTime.Now:yyyy-MM-dd HH:mm}. Median of {reps} runs after one warm-up run, data already cached, no indexes besides primary keys.");
    md.AppendLine("Time is the analysis only (the SELECT queries and the rules), not building the project or generating the SQL.");
    md.AppendLine($"Machine: {Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}, {Environment.ProcessorCount} logical processors, " +
                  $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024d * 1024 * 1024):F0} GB RAM, {RuntimeInformation.OSDescription}; databases in Docker.");
    foreach (var s in servers) md.AppendLine("Server " + s + ".");
    foreach (var provider in results.Select(r => r.Provider).Distinct())
    {
        md.AppendLine().AppendLine("## " + provider).AppendLine();
        md.AppendLine("| Change | " + string.Join(" | ", sizes.Select(n => n.ToString("N0", inv) + " rows")) + " | growth exponent |");
        md.AppendLine("|---" + string.Concat(Enumerable.Repeat("|---", sizes.Count + 1)) + "|");
        foreach (var change in results.Select(r => r.Change).Distinct())
        {
            var series = sizes.Select(n => results.Single(r => r.Provider == provider && r.Change == change && r.Rows == n)).ToList();
            md.AppendLine($"| {change} | {string.Join(" | ", series.Select(r => r.Median.ToString("F1", inv) + " ms"))} | {Exponent(series)} |");
        }
        md.AppendLine($"| **all eight, summed** | {string.Join(" | ", sizes.Select(n => results.Where(r => r.Provider == provider && r.Rows == n).Sum(r => r.Median).ToString("F1", inv) + " ms"))} | |");
    }
    var exact = results.Count(r => r.Predicted == r.Expected);
    md.AppendLine().AppendLine("Growth exponent: the slope of log(time) against log(rows) between the two largest sizes; 1 is proportional to the rows, 0 is constant.");
    md.AppendLine($"Predicted affected rows equalled the constructed number in {exact} of {results.Count} measurements.");
    File.WriteAllText(Path.Combine(output, "summary.md"), md.ToString());
    Console.WriteLine($"{exact}/{results.Count} row counts exact; written to {output}");
}

static string Exponent(List<Measurement> series)
{
    if (series.Count < 2) return "-";
    var (a, b) = (series[^2], series[^1]);
    return (Math.Log(b.Median / a.Median) / Math.Log((double)b.Rows / a.Rows)).ToString("F2", CultureInfo.InvariantCulture);
}

record Measurement(string Provider, int Rows, string Change, string Rule, string Verdict, long? Predicted, long Expected,
    double Median, double Min, double Max);
