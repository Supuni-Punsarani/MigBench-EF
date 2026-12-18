using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using MigBench.Core;

namespace MigBench.Runner.Bench;

using Snapshot = Dictionary<string, SortedDictionary<int, Dictionary<string, object?>>>;

public sealed class BenchResult
{
    public required BenchScenario Scenario { get; init; }
    public required string Provider { get; init; }
    public required string State { get; init; }
    public MigrationOutcome Outcome { get; set; } = MigrationOutcome.Unknown;
    public string ErrorCode { get; set; } = "";
    public string ErrorMessage { get; set; } = "";
    public int RowsBefore { get; set; }
    public int ChangedRows { get; set; }
    public bool MigrationRecorded { get; set; }
    public long DurationMs { get; set; }
    public List<string> Changes { get; } = [];

    public string Expected => Scenario.Expected.TryGetValue(Provider, out var e) ? e[State] : "";
    public int DesignedRows => Scenario.AffectedRows[State];
    public bool OutcomeMatches => Outcome.ToString() == Expected;

    /// <summary>A silent change must harm exactly the designed rows; the other outcomes must leave every row as it was.</summary>
    public bool RowsMatch => ChangedRows == (Outcome == MigrationOutcome.SilentDataChange ? DesignedRows : 0);

    public bool RecordedMatches => MigrationRecorded == (Outcome is MigrationOutcome.Safe or MigrationOutcome.SilentDataChange);
}

/// <summary>
/// Ground truth for the benchmark scenarios. Usage:
///   dotnet run --project src/MigBench.Runner -- bench [--provider SqlServer] [--set development|evaluation]
///       [--scenario SN-D1] [--out results/week2]
/// No checker or prediction tool is involved: only what the database really does.
/// </summary>
public static class BenchRunner
{
    private static readonly string[] States = ["clean", "boundary", "dirty"];

    public static async Task<int> RunAsync(string root, string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        var provider = CreateProvider(root, Option("--provider") ?? "SqlServer");
        var factory = LoadFactory($"MigBench.Scenarios.{provider.Name}");
        var scenarios = BenchScenario.LoadAll(root, provider.Name)
            .Where(s => Option("--set") is not { } set || s.Set.Equals(set, StringComparison.OrdinalIgnoreCase))
            .Where(s => Option("--scenario") is not { } only || s.Id.Equals(only, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (scenarios.Count == 0)
        {
            Console.WriteLine("Nothing to run: check --set and --scenario.");
            return 1;
        }
        var missing = scenarios.Where(s => !s.Expected.ContainsKey(provider.Name)).Select(s => s.Id).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($"No expected outcomes for {provider.Name} yet: write them down before running ({missing.Count} scenarios).");
            return 1;
        }

        var folder = provider.Name == "SqlServer" ? "week2" : "week3";
        var output = Path.GetFullPath(Option("--out") ?? Path.Combine("results", folder), root);
        var sql = Path.Combine(output, "sql");
        Directory.CreateDirectory(sql);

        var started = DateTimeOffset.Now;
        var version = await ServerVersionAsync(factory, provider);
        Console.WriteLine($"{scenarios.Count} scenarios on {version}");
        var results = new List<BenchResult>();
        foreach (var scenario in scenarios)
        {
            DbContext Create(string database) => factory(scenario.Id, provider.ConnectionString(database));
            await using (var design = Create("mbw2_design"))
            {
                var ids = design.Database.GetMigrations().ToList();
                await File.WriteAllTextAsync(Path.Combine(sql, $"{scenario.Id}_{provider.Name}.sql"),
                    design.GetService<IMigrator>().GenerateScript(ids[0], ids[^1]));
            }
            foreach (var state in States)
            {
                var database = $"mbw2_{scenario.Id.Replace("-", "").ToLowerInvariant()}_{state}";
                var result = new BenchResult { Scenario = scenario, Provider = provider.Name, State = state };
                try
                {
                    await ExecuteAsync(provider, () => Create(database), result);
                }
                catch (Exception ex)
                {
                    result.Outcome = MigrationOutcome.Unknown;
                    result.ErrorMessage = "Harness or environment problem: " + OneLine(ex.GetBaseException().Message);
                }
                finally
                {
                    try
                    {
                        await using var drop = Create(database);
                        await drop.Database.EnsureDeletedAsync();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"   could not drop {database}: {OneLine(ex.Message)}");
                    }
                }
                results.Add(result);
                var flag = result.OutcomeMatches && result.RowsMatch && result.RecordedMatches ? "" : "  <-- check";
                Console.WriteLine($"{scenario.Id,-6} {state,-8} {result.Outcome,-16} {result.ErrorCode,-6} rows {result.ChangedRows}{flag}" +
                                  (result.Outcome == MigrationOutcome.Unknown ? " " + result.ErrorMessage : ""));
            }
        }

        var info = new[]
        {
            $"Run: {started:yyyy-MM-dd HH:mm zzz}, {(DateTimeOffset.Now - started).TotalMinutes:0.0} minutes",
            $".NET {Environment.Version}, EF Core {typeof(DbContext).Assembly.GetName().Version}",
            $"{provider.Name}: {version}"
        };
        BenchReport.Write(root, output, provider.Name, results, info);

        var unknown = results.Count(r => r.Outcome == MigrationOutcome.Unknown);
        var differ = results.Count(r => !r.OutcomeMatches);
        var rows = results.Count(r => !r.RowsMatch || !r.RecordedMatches);
        Console.WriteLine($"\n{results.Count} executions, {unknown} without a usable outcome, {differ} differ from expectations, " +
                          $"{rows} with unexpected row counts or history.");
        Console.WriteLine($"Results: {output}");
        return unknown == 0 ? 0 : 2;
    }

    internal static Provider CreateProvider(string root, string name)
    {
        var compose = File.ReadAllText(Path.Combine(root, "docker", "docker-compose.yml"));
        string Password(string variable, string key) => Environment.GetEnvironmentVariable(variable)
            ?? Regex.Match(compose, key + @"=(\S+)").Groups[1].Value;
        return name.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase)
            ? Provider.PostgreSql(Password("MIGBENCH_PG_PASSWORD", "POSTGRES_PASSWORD"))
            : Provider.SqlServer(Password("MIGBENCH_SQL_PASSWORD", "MSSQL_SA_PASSWORD"));
    }

    /// <summary>The ScenarioCatalog.Create method of one generated scenario project.</summary>
    internal static Func<string, string, DbContext> LoadFactory(string assembly)
    {
        var catalog = Assembly.Load(assembly)
            .GetType("MigBench.Scenarios.ScenarioCatalog", throwOnError: true)!;
        return catalog.GetMethod("Create")!.CreateDelegate<Func<string, string, DbContext>>();
    }

    private static async Task<string> ServerVersionAsync(Func<string, string, DbContext> factory, Provider provider)
    {
        var sqlServer = provider.Name == "SqlServer";
        await using var context = factory("SN-D1", provider.ConnectionString(sqlServer ? "master" : "postgres"));
        await context.Database.OpenConnectionAsync();
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = sqlServer ? "SELECT @@VERSION" : "SELECT version()";
        return OneLine((string)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>Fresh database, initial migration, seed rows, target migration, then a row by row comparison.</summary>
    private static async Task ExecuteAsync(Provider provider, Func<DbContext> create, BenchResult result)
    {
        var scenario = result.Scenario;
        await using var context = create();
        await context.Database.EnsureDeletedAsync();
        var migrator = context.GetService<IMigrator>();
        var ids = context.Database.GetMigrations().ToList();
        if (ids.Count != 2) throw new InvalidOperationException($"Expected two migrations, found {ids.Count}.");
        await migrator.MigrateAsync(ids[0]);
        await SeedAsync(provider, context, scenario, result.State);

        var before = await ReadAsync(provider, context, scenario.Before.Select(t => t.Table));
        result.RowsBefore = before.Values.Sum(t => t.Count);
        CheckSeed(scenario, result.State, before);

        var succeeded = false;
        var clock = Stopwatch.StartNew();
        try
        {
            await migrator.MigrateAsync(ids[1]);
            succeeded = true;
        }
        catch (Exception ex) when (DatabaseError(ex) is { } error)
        {
            result.ErrorCode = error is SqlException sql ? sql.Number.ToString() : error.SqlState ?? "";
            result.ErrorMessage = OneLine(error.Message);
        }
        result.DurationMs = clock.ElapsedMilliseconds;

        await using var check = create();
        var tables = scenario.Before.Concat(scenario.After).Select(t => t.Table).Distinct();
        var after = await ReadAsync(provider, check, tables);
        result.MigrationRecorded = (await check.Database.GetAppliedMigrationsAsync()).Contains(ids[1]);

        // A rename moves values only when the migration succeeded.
        Compare(before, after, succeeded ? scenario.Map : new RenameMap(), result);
        result.Outcome = succeeded
            ? result.Changes.Count == 0 ? MigrationOutcome.Safe : MigrationOutcome.SilentDataChange
            : IsEnvironmental(result.ErrorCode) ? MigrationOutcome.Unknown : MigrationOutcome.LoudFailure;
    }

    internal static async Task SeedAsync(Provider provider, DbContext context, BenchScenario scenario, string state)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();
        var connection = context.Database.GetDbConnection();
        foreach (var table in scenario.Before) // parents are listed before children
        {
            foreach (var row in scenario.Rows(state, table))
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction.GetDbTransaction();
                var columns = new List<string>();
                var names = new List<string>();
                foreach (var (column, value) in row)
                {
                    if (value is null) continue; // a column left out of the INSERT is stored as NULL
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = "@p" + names.Count;
                    parameter.Value = value;
                    if (value is DateTime time)
                    {
                        // SQL Server needs datetime2 for early years; PostgreSQL accepts only UTC for time zone columns.
                        if (provider.Name == "SqlServer") parameter.DbType = DbType.DateTime2;
                        else parameter.Value = DateTime.SpecifyKind(time, DateTimeKind.Utc);
                    }
                    command.Parameters.Add(parameter);
                    columns.Add(provider.Quote(column));
                    names.Add(parameter.ParameterName);
                }
                command.CommandText =
                    $"INSERT INTO {provider.Quote(table.Table)} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", names)})";
                await command.ExecuteNonQueryAsync();
            }
        }
        await transaction.CommitAsync();
    }

    /// <summary>Stops the run if the database did not store exactly what the scenario describes.</summary>
    private static void CheckSeed(BenchScenario scenario, string state, Snapshot stored)
    {
        foreach (var table in scenario.Before)
        {
            var wanted = scenario.Rows(state, table).ToList();
            var rows = stored[table.Table];
            if (rows.Count != wanted.Count)
                throw new InvalidDataException($"Seed check: {table.Table} has {rows.Count} rows, expected {wanted.Count}.");
            foreach (var row in wanted)
            foreach (var (column, value) in row)
            {
                var found = rows[(int)row["Id"]!][column];
                if (!Values.Same(value, found))
                    throw new InvalidDataException(
                        $"Seed check: {table.Table}.{column} stored {Values.Show(found)}, expected {Values.Show(value)}.");
            }
        }
    }

    /// <summary>All rows of those named tables that exist, keyed by Id.</summary>
    private static async Task<Snapshot> ReadAsync(Provider provider, DbContext context, IEnumerable<string> tables)
    {
        await context.Database.OpenConnectionAsync();
        var connection = context.Database.GetDbConnection();
        var existing = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT table_name FROM information_schema.tables";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) existing.Add(reader.GetString(0));
        }

        var snapshot = new Snapshot();
        foreach (var table in tables.Where(existing.Contains))
        {
            var rows = snapshot[table] = new SortedDictionary<int, Dictionary<string, object?>>();
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {provider.Quote(table)}";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add((int)row["Id"]!, row);
            }
        }
        await context.Database.CloseConnectionAsync();
        return snapshot;
    }

    private static void Compare(Snapshot before, Snapshot after, RenameMap map, BenchResult result)
    {
        var changed = 0;
        foreach (var (table, rows) in before)
        {
            var newTable = map.Tables.GetValueOrDefault(table, table);
            after.TryGetValue(newTable, out var newRows);
            foreach (var (id, old) in rows)
            {
                if (newRows is null || !newRows.TryGetValue(id, out var now))
                {
                    result.Changes.Add($"{table} row {id} is missing");
                    changed++;
                    continue;
                }
                var harmed = false;
                foreach (var (column, value) in old)
                {
                    if (column == "Id") continue;
                    var newColumn = map.Columns.TryGetValue($"{table}.{column}", out var mapped) ? mapped.Split('.')[1] : column;
                    var exists = now.TryGetValue(newColumn, out var newValue);
                    if (exists ? Values.Same(value, newValue) : value is null) continue;
                    result.Changes.Add(
                        $"{table} row {id} {column}: {Values.Show(value)} -> {(exists ? Values.Show(newValue) : "column removed")}");
                    harmed = true;
                }
                if (harmed) changed++;
            }
            if (newRows is not null && newRows.Count > rows.Count)
                result.Changes.Add($"{newTable}: {newRows.Count - rows.Count} extra row(s)");
        }
        result.ChangedRows = changed;
    }

    private static DbException? DatabaseError(Exception? ex)
    {
        while (ex is not null and not DbException) ex = ex.InnerException;
        return ex as DbException;
    }

    // Connection, login and timeout errors say nothing about the migration.
    private static bool IsEnvironmental(string code) =>
        code is "" or "-2" or "-1" or "2" or "53" or "4060" or "18456" || code.StartsWith("08") || code.StartsWith("28");

    private static string OneLine(string text) => Regex.Replace(text, @"\s+", " ").Trim();
}
