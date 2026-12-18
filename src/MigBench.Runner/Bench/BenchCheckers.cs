using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MigBench.Adapters;
using MigBench.Core;

namespace MigBench.Runner.Bench;

/// <summary>
/// Runs the existing checkers on the benchmark scenarios and scores them against the executed outcomes. Usage:
///   dotnet run --project src/MigBench.Runner -- bench-check [--provider SqlServer|PostgreSql] [--scenario SN-D1]
///       [--out results/week3/checkers]
/// </summary>
public static class BenchCheckers
{
    private sealed record Row(BenchScenario Scenario, Scored Scored);

    private static readonly string[] States = ["clean", "boundary", "dirty"];

    public static async Task<int> RunAsync(string root, string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        var provider = BenchRunner.CreateProvider(root, Option("--provider") ?? "SqlServer");
        var plain = BenchRunner.LoadFactory($"MigBench.Scenarios.{provider.Name}");
        var safe = BenchRunner.LoadFactory($"MigBench.Scenarios.{provider.Name}.Safe");
        var scenarios = BenchScenario.LoadAll(root, provider.Name)
            .Where(s => Option("--scenario") is not { } only || s.Id.Equals(only, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var output = Path.GetFullPath(Option("--out") ?? Path.Combine("results", "week3", "checkers"), root);
        var raw = Path.Combine(output, "raw");
        Directory.CreateDirectory(raw);
        var truth = LoadTruth(root, provider.Name);
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}")
            ? "Release" : "Debug";
        var project = Path.Combine(root, "src", "scenarios", $"MigBench.Scenarios.{provider.Name}");
        var assembly = Path.Combine(project, "bin", configuration, "net10.0", $"MigBench.Scenarios.{provider.Name}.dll");

        IMigrationCheckerAdapter[] staticCheckers =
            [new EfMigrationSafetyChecker(), new SchemaFlowLintChecker(), new MigrationGuardChecker(raw)];
        var rows = new List<Row>();
        var started = DateTimeOffset.Now;

        foreach (var scenario in scenarios)
        {
            Console.WriteLine($"== {scenario.Id} on {provider.Name}");
            DbContext Plain(string database) => plain(scenario.Id, provider.ConnectionString(database));
            DbContext Safe(string database) => safe(scenario.Id, provider.ConnectionString(database));
            void Score(CheckerEvaluationResult check, string state)
            {
                var s = Enum.Parse<DataStateType>(state, ignoreCase: true);
                var executed = new ExecutionResult
                {
                    ScenarioId = scenario.Id, DatabaseProvider = provider.Name, DataState = s, Outcome = truth[(scenario.Id, state)]
                };
                rows.Add(new Row(scenario, new Scored(check, executed, s)));
            }

            // Checkers that do not read the scenario data: one run, scored against every state.
            MigrationUnderTest migration;
            await using (var design = Plain("mbw3c_design"))
            {
                var ids = design.Database.GetMigrations().ToList();
                var folder = Path.Combine(project, "Migrations", scenario.Id.Replace('-', '_'));
                migration = new MigrationUnderTest(scenario.Id, provider.Name, scenario.Id.Replace('-', '_') + "Context",
                    ids[^1], Path.Combine(folder, ids[^1] + ".cs"), folder, assembly, ChangesColumnType(scenario));
            }
            var checks = new List<CheckerEvaluationResult>();
            foreach (var checker in staticCheckers)
            {
                try
                {
                    checks.Add(await checker.AnalyzeAsync(migration));
                }
                catch (Exception ex)
                {
                    checks.Add(Failed(checker.CheckerName, scenario, provider, null, ex));
                }
            }
            checks.Add(await MigrationTesterChecker.AnalyzeAsync(migration, () => Plain("mbw3c_mt")));
            await DropAsync(() => Plain("mbw3c_mt"));
            foreach (var check in checks)
            {
                Save(raw, check);
                foreach (var state in States) Score(check, state);
                Console.WriteLine($"   {check.CheckerName,-26} {check.Verdict} {string.Join(",", check.DiagnosticCodes)}");
            }

            // SafeMigrations reads the live database, so it runs once per data state on its own migrations.
            foreach (var state in States)
            {
                var database = $"mbw3c_{scenario.Id.Replace("-", "").ToLowerInvariant()}_{state}";
                CheckerEvaluationResult check;
                try
                {
                    await using (var setup = Safe(database))
                    {
                        var ids = setup.Database.GetMigrations().ToList();
                        if (ids.Count != 2)
                            throw new InvalidOperationException("SafeMigrations could not scaffold this change.");
                        await setup.Database.EnsureDeletedAsync();
                        await setup.GetService<IMigrator>().MigrateAsync(ids[0]);
                        await BenchRunner.SeedAsync(provider, setup, scenario, state);
                    }
                    await using var context = Safe(database);
                    check = await SafeMigrationsChecker.AnalyzeAsync(
                        scenario.Id, provider.Name, Enum.Parse<DataStateType>(state, ignoreCase: true), context);
                }
                catch (Exception ex)
                {
                    check = Failed(SafeMigrationsChecker.Name, scenario, provider,
                        Enum.Parse<DataStateType>(state, ignoreCase: true), ex);
                }
                await DropAsync(() => Safe(database));
                Save(raw, check);
                Score(check, state);
                Console.WriteLine($"   {check.CheckerName,-26} {state}: {check.Verdict} {string.Join(",", check.DiagnosticCodes)}");
            }
        }

        AddEfWarning(root, provider.Name, scenarios, truth, rows);
        Write(output, provider.Name, rows,
            $"Run: {started:yyyy-MM-dd HH:mm zzz}, {(DateTimeOffset.Now - started).TotalMinutes:0.0} minutes");
        Console.WriteLine($"Results: {output}");
        return 0;
    }

    /// <summary>True when a column keeps its name but gets a different type (nullability apart).</summary>
    private static bool ChangesColumnType(BenchScenario s) => s.Before.Any(before =>
        s.After.FirstOrDefault(a => a.Table == before.Table) is { } after &&
        before.Columns.Any(c => after.Columns.TryGetValue(c.Key, out var type) && type.TrimEnd('?') != c.Value.TrimEnd('?')));

    private static Dictionary<(string, string), MigrationOutcome> LoadTruth(string root, string provider)
    {
        var week = provider == "SqlServer" ? "week2" : "week3";
        var file = Path.Combine(root, "results", week, $"ground-truth-{provider}.csv");
        // The first seven columns are always quoted and hold no commas or quotes.
        return File.ReadAllLines(file).Skip(1)
            .Select(line => Regex.Matches(line, "\"([^\"]*)\"").Take(6).Select(m => m.Groups[1].Value).ToArray())
            .Where(c => c.Length == 6 && Regex.IsMatch(c[0], "^[A-Z]{2}-[DE]\\d+$"))
            .ToDictionary(c => (c[0], c[4]), c => Enum.Parse<MigrationOutcome>(c[5]));
    }

    /// <summary>The "may result in the loss of data" warning of dotnet ef, as one more checker.</summary>
    private static void AddEfWarning(string root, string provider, List<BenchScenario> scenarios,
        Dictionary<(string, string), MigrationOutcome> truth, List<Row> rows)
    {
        var file = Path.Combine(root, "results", "week2", $"ef-scaffold-{provider}.csv");
        var warned = File.ReadAllLines(file).Skip(1).Select(l => l.Split(',')).ToDictionary(c => c[0], c => c[1] == "yes");
        foreach (var scenario in scenarios)
        foreach (var state in States)
        {
            var s = Enum.Parse<DataStateType>(state, ignoreCase: true);
            var check = new CheckerEvaluationResult
            {
                CheckerName = "EF Core scaffold warning", ScenarioId = scenario.Id, DatabaseProvider = provider,
                Verdict = warned[scenario.Id] ? CheckerVerdict.Warning : CheckerVerdict.Safe
            };
            rows.Add(new Row(scenario, new Scored(check, new ExecutionResult
            {
                ScenarioId = scenario.Id, DatabaseProvider = provider, DataState = s, Outcome = truth[(scenario.Id, state)]
            }, s)));
        }
    }

    private static CheckerEvaluationResult Failed(string checker, BenchScenario scenario, Provider provider,
        DataStateType? state, Exception ex) => new()
    {
        CheckerName = checker, ScenarioId = scenario.Id, DatabaseProvider = provider.Name, DataState = state,
        Verdict = CheckerVerdict.Error, Notes = ex.GetBaseException().Message, RawOutput = ex.ToString()
    };

    private static async Task DropAsync(Func<DbContext> create)
    {
        try
        {
            await using var context = create();
            await context.Database.EnsureDeletedAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine("   could not drop a test database: " + ex.GetBaseException().Message);
        }
    }

    private static void Save(string directory, CheckerEvaluationResult check)
    {
        var name = $"{check.ScenarioId}_{check.DatabaseProvider}_{check.CheckerName.Replace(' ', '-')}" +
                   (check.DataState is { } state ? "_" + state : "") + ".txt";
        File.WriteAllText(Path.Combine(directory, name),
            $"Verdict: {check.Verdict}\nExit code: {check.ExitCode}\nRuntime: {check.Runtime.TotalSeconds:0.00} s\n" +
            $"Notes: {check.Notes}\n\n{check.RawOutput}");
    }

    private static void Write(string output, string provider, List<Row> rows, string runInfo)
    {
        var csv = new StringBuilder("checker,scenario,set,provider,state,verdict,outcome,score,diagnostics,readsData,ms,notes\r\n");
        foreach (var (scenario, s) in rows)
        {
            object[] cells =
            [
                s.Check.CheckerName, scenario.Id, scenario.Set, provider, s.State.ToString().ToLowerInvariant(), s.Check.Verdict,
                s.Truth.Outcome, s.Score, string.Join("; ", s.Check.DiagnosticCodes), s.Check.DataState is null ? "no" : "yes",
                (int)s.Check.Runtime.TotalMilliseconds, Regex.Replace(s.Check.Notes ?? "", @"\s+", " ")
            ];
            csv.Append(string.Join(",", cells.Select(c => "\"" + c.ToString()!.Replace("\"", "\"\"") + "\""))).Append("\r\n");
        }
        File.WriteAllText(Path.Combine(output, $"checker-results-{provider}.csv"), csv.ToString(), new UTF8Encoding(true));

        var text = new StringBuilder($"# Existing checkers on {provider}\n\n- {runInfo}\n\n");
        text.AppendLine("Flagged = the checker reported the migration as unsafe or gave a warning. Harmful = the execution failed or");
        text.AppendLine("silently changed data. Unsupported and error verdicts are left out of the two rates and counted separately.");
        foreach (var set in rows.GroupBy(r => r.Scenario.Set))
        {
            var executions = set.Select(r => (r.Scenario.Id, r.Scored.State)).Distinct().Count();
            text.AppendLine($"\n## {set.Key} set ({executions} executions)\n");
            text.AppendLine("| Checker | Reads data | Harmful flagged | Harmful passed | Safe flagged | Safe passed | " +
                            "Unsupported | Error | Silent changes flagged | Loud failures flagged |");
            text.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            foreach (var g in set.GroupBy(r => r.Scored.Check.CheckerName))
            {
                var list = g.Select(r => r.Scored).ToList();
                int Count(string score) => list.Count(s => s.Score == score);
                string Flagged(MigrationOutcome o)
                {
                    var of = list.Where(s => s.Truth.Outcome == o).ToList();
                    return $"{of.Count(s => s.Score == "TP")} of {of.Count}";
                }
                var reads = list.Any(s => s.Check.DataState is not null) ? "yes" : "no";
                text.AppendLine($"| {g.Key} | {reads} | {Count("TP")} | {Count("FN")} | {Count("FP")} | {Count("TN")} | " +
                                $"{Count("Unsupported")} | {Count("Error")} | {Flagged(MigrationOutcome.SilentDataChange)} | " +
                                $"{Flagged(MigrationOutcome.LoudFailure)} |");
            }
        }
        File.WriteAllText(Path.Combine(output, $"summary-checkers-{provider}.md"), text.ToString());
    }
}
