using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MigProbe;
using MigProbe.Engine;
using MigProbe.Eval;

// Runs MigProbe over a scenario set and compares it with the expected and the observed outcomes.
// Defaults cover the development set only.
if (args.Length > 0 && args[0] == "selftest") return await SelfTest.RunAsync("results/migprobe-dev");

var set = "scenarios/week2/development.json";
var output = "results/migprobe-dev";
var providers = new[] { Connections.SqlServer, Connections.PostgreSql };
string? only = null;
var keep = false;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--set": set = args[++i]; break;
        case "--out": output = args[++i]; break;
        case "--providers": providers = args[++i].Split(',').Select(Connections.Provider).ToArray(); break;
        case "--only": only = args[++i]; break;
        case "--keep": keep = true; break;
        default: Console.Error.WriteLine($"unknown argument '{args[i]}'"); return 1;
    }
}

var folder = Path.GetFullPath(output);
if (new DirectoryInfo(folder).Name is "week1" or "week2" or "week3")
{
    Console.Error.WriteLine("refusing to write into the benchmark's result folders");
    return 1;
}

var scenarios = ScenarioSet.Load(set).Where(s => only is null || only.Split(',').Contains(s.Id)).ToList();
Directory.CreateDirectory(folder);
var rows = new List<Row>();
var failures = new List<string>();

foreach (var provider in providers)
foreach (var scenario in scenarios)
foreach (var (state, data) in scenario.States)
{
    var database = new Database(provider, $"migprobe_{scenario.Id.Replace('-', '_')}_{state}".ToLowerInvariant());
    Row row;
    try
    {
        row = await RunAsync(provider, scenario, state, data, database);
    }
    catch (Exception e)
    {
        // The runner's own failure, not a prediction. Database messages can quote values, so only the type is kept.
        failures.Add($"{provider} {scenario.Id} {state}: {e.GetType().Name}");
        Console.WriteLine($"{provider,-10} {scenario.Id,-6} {state,-8} could not be run: {e.GetType().Name}");
        continue;
    }
    finally
    {
        if (!keep) await database.DropAsync();
    }
    rows.Add(row);
    Console.WriteLine($"{provider,-10} {scenario.Id,-6} {state,-8} predicted {row.Verdict,-16} truth {row.Truth,-16} {(row.Correct ? "" : "  <-- wrong")}");
}

Report.Write(folder, set, rows, failures);
Console.WriteLine($"{rows.Count(r => r.Correct)}/{rows.Count} verdicts correct, {failures.Count} not run, written to {output}");
return 0;

static async Task<Row> RunAsync(string provider, Scenario scenario, string state, List<SeedTable> data, Database database)
{
    await database.RecreateAsync();

    await using (var setup = ScenarioContexts.Create(provider, scenario.Id, database.ConnectionString))
        await setup.GetService<IMigrator>().MigrateAsync(setup.Database.GetMigrations().First());
    await database.SeedAsync(data);
    var before = await database.SnapshotAsync(scenario.Tables);

    ProbeResult result;
    var clock = Stopwatch.StartNew();
    await using (var context = ScenarioContexts.Create(provider, scenario.Id, database.ConnectionString))
    {
        try { result = await Prober.ProbeAsync(context); }
        catch (Exception e)
        {
            result = ProbeResult.Combine(
                [new Finding("UNKNOWN.PROBE", MigBench.Core.MigrationOutcome.Unknown, null, $"the probe failed ({e.GetType().Name})")], [], "");
        }
    }
    clock.Stop();
    var untouched = JsonSerializer.Serialize(before) == JsonSerializer.Serialize(await database.SnapshotAsync(scenario.Tables));

    // Observe what the migration really does, after the prediction has been made.
    string observed;
    long? observedRows = null;
    var errorCode = "";
    try
    {
        await using var context = ScenarioContexts.Create(provider, scenario.Id, database.ConnectionString);
        await context.Database.MigrateAsync();
        observedRows = await database.ChangedRowsAsync(before, scenario.ColumnMap, scenario.TableMap);
        observed = observedRows == 0 ? "Safe" : "SilentDataChange";
    }
    catch (DbException e)
    {
        observed = "LoudFailure";
        errorCode = e is Microsoft.Data.SqlClient.SqlException s ? s.Number.ToString() : e.SqlState ?? "";
    }

    var expected = scenario.Expected.GetValueOrDefault(provider)?.GetValueOrDefault(state);
    // The file's row count was written for the providers it gives outcomes for.
    long? expectedRows = expected is not null && scenario.ExpectedRows.TryGetValue(state, out var r) ? r : null;

    return new Row(
        scenario.Id, scenario.Family, provider, state,
        result.Verdict.ToString(), result.PredictedRows, result.Rule, result.Reason,
        expected, expectedRows, observed, observedRows, errorCode, untouched,
        Math.Round(clock.Elapsed.TotalMilliseconds, 1));
}
