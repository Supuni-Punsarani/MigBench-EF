using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MigBench.Core;

namespace MigBench.Runner;

/// <summary>
/// Establishes what really happens: fresh database, initial migration, seed rows, target migration,
/// then a comparison of the stored values. No checker output is used here.
/// </summary>
public static class GroundTruth
{
    public static string TableName(ScenarioDefinition s) =>
        Regex.Match(s.InitialSchema, @"CREATE TABLE\s+(\w+)").Groups[1].Value;

    public static string DatabaseName(ScenarioDefinition s, DataStateType state, bool safe) =>
        $"mbw1_{s.Id.Replace("-", "").ToLowerInvariant()}_{state.ToString().ToLowerInvariant()}{(safe ? "_safe" : "")}";

    /// <summary>Creates the database at the initial migration and inserts the rows of one data state.</summary>
    public static async Task PrepareAsync(Provider provider, ScenarioDefinition s, DataStateType state, string database, bool safe)
    {
        await using var context = provider.CreateContext(s.Context, database, safe);
        await context.Database.EnsureDeletedAsync();
        await context.GetService<IMigrator>().MigrateAsync(context.Database.GetMigrations().First());
        await provider.SeedAsync(context, TableName(s), s.DataStates[state.ToString().ToLowerInvariant()]);
    }

    public static async Task<ExecutionResult> RunAsync(
        Provider provider, ScenarioDefinition s, DataStateType state, bool safe = false)
    {
        var database = DatabaseName(s, state, safe);
        var table = TableName(s);
        var result = new ExecutionResult { ScenarioId = s.Id, DatabaseProvider = provider.Name, DataState = state };
        try
        {
            await PrepareAsync(provider, s, state, database, safe);
            await using var context = provider.CreateContext(s.Context, database, safe);
            var target = context.Database.GetMigrations().Last();
            var before = await provider.ReadRowsAsync(context, table);
            result.SchemaBefore = await provider.DescribeSchemaAsync(context, table);
            result.RowsBefore = before.Count;

            var clock = Stopwatch.StartNew();
            try
            {
                await context.GetService<IMigrator>().MigrateAsync(target);
                result.ExecutionSucceeded = true;
            }
            catch (Exception ex) when (DatabaseError(ex) is { } error)
            {
                result.DatabaseErrorCode = error is SqlException sql ? sql.Number.ToString() : error.SqlState;
                result.ErrorMessage = Regex.Replace(error.Message, @"\s+", " ").Trim();
            }
            result.Duration = clock.Elapsed;

            await using var check = provider.CreateContext(s.Context, database, safe);
            var after = await provider.ReadRowsAsync(check, table);
            result.SchemaAfter = await provider.DescribeSchemaAsync(check, table);
            result.MigrationRecorded = (await check.Database.GetAppliedMigrationsAsync()).Contains(target);

            // A rename moves values only when the migration succeeded.
            var map = result.ExecutionSucceeded ? s.ColumnMap : new Dictionary<string, string>();
            Compare(before, after, map, result);
            result.DataIntegrityPreserved = result.DataChanges.Count == 0;
            result.Outcome = result.ExecutionSucceeded
                ? result.DataIntegrityPreserved ? MigrationOutcome.Safe : MigrationOutcome.SilentDataChange
                : IsEnvironmental(result.DatabaseErrorCode) ? MigrationOutcome.Unknown : MigrationOutcome.LoudFailure;
        }
        catch (Exception ex)
        {
            result.Outcome = MigrationOutcome.Unknown;
            result.ErrorMessage = "Harness or environment problem: " + ex.Message;
        }
        return result;
    }

    public static async Task DropAsync(Provider provider, ScenarioDefinition s, DataStateType state, bool safe)
    {
        await using var context = provider.CreateContext(s.Context, DatabaseName(s, state, safe), safe);
        await context.Database.EnsureDeletedAsync();
    }

    private static DbException? DatabaseError(Exception? ex)
    {
        while (ex is not null and not DbException) ex = ex.InnerException;
        return ex as DbException;
    }

    // Connection, login and timeout errors say nothing about the migration.
    private static bool IsEnvironmental(string? code) =>
        code is null or "-2" or "-1" or "2" or "53" or "4060" or "18456" || code.StartsWith("08") || code.StartsWith("28");

    private static void Compare(
        List<Dictionary<string, string?>> before, List<Dictionary<string, string?>> after,
        Dictionary<string, string> columnMap, ExecutionResult result)
    {
        var afterById = after.ToDictionary(r => r["Id"]!);
        var changedRows = 0;
        foreach (var old in before)
        {
            var id = old["Id"]!;
            if (!afterById.TryGetValue(id, out var now))
            {
                result.DataChanges.Add($"row {id} is missing");
                changedRows++;
                continue;
            }
            var changed = false;
            foreach (var (column, value) in old)
            {
                var newName = columnMap.GetValueOrDefault(column, column);
                var exists = now.TryGetValue(newName, out var newValue);
                if (exists ? value == newValue : value is null) continue;
                result.DataChanges.Add(
                    $"row {id} {column}: {Show(value)} -> {(exists ? Show(newValue) : "column removed")}");
                changed = true;
            }
            if (changed) changedRows++;
        }
        if (after.Count > before.Count) result.DataChanges.Add($"{after.Count - before.Count} extra row(s)");
        result.AffectedRows = changedRows;
    }

    private static string Show(string? value) =>
        value is null ? "NULL" : value.Length > 60 ? $"'{value[..30]}...' ({value.Length} chars)" : $"'{value}'";
}
