using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MigBench.Adapters;
using MigBench.Core;

namespace MigBench.Runner;

/// <summary>
/// Pilot harness. Usage:
///   dotnet run --project src/MigBench.Runner [-- --out results/week1] [--provider SqlServer|PostgreSql] [--scenario PILOT-01]
/// </summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        var root = FindRoot();
        if (args is ["bench", ..]) return await Bench.BenchRunner.RunAsync(root, args);
        if (args is ["bench-check", ..]) return await Bench.BenchCheckers.RunAsync(root, args);
        if (args is ["bench-sql", ..]) return await Bench.BenchScripts.RunAsync(root, args);
        var output = Path.GetFullPath(Option("--out") ?? Path.Combine("results", "week1"), root);
        var raw = Path.Combine(output, "raw");
        var sql = Path.Combine(output, "sql");
        Directory.CreateDirectory(raw);
        Directory.CreateDirectory(sql);

        var compose = File.ReadAllText(Path.Combine(root, "docker", "docker-compose.yml"));
        string Password(string variable, string key) => Environment.GetEnvironmentVariable(variable)
            ?? Regex.Match(compose, key + @"=(\S+)").Groups[1].Value;
        Provider[] all =
        [
            Provider.SqlServer(Password("MIGBENCH_SQL_PASSWORD", "MSSQL_SA_PASSWORD")),
            Provider.PostgreSql(Password("MIGBENCH_PG_PASSWORD", "POSTGRES_PASSWORD"))
        ];
        var providers = all.Where(p => Option("--provider") is not { } only || p.Name.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();

        var scenarios = JsonSerializer.Deserialize<List<ScenarioDefinition>>(
                File.ReadAllText(Path.Combine(root, "scenarios", "pilot", "pilot_scenarios.json")))!
            .Where(s => Option("--scenario") is not { } only || s.Id.Equals(only, StringComparison.OrdinalIgnoreCase)).ToList();
        if (scenarios.Count == 0 || providers.Count == 0)
        {
            Console.WriteLine("Nothing to run: check --scenario and --provider.");
            return 1;
        }

        var info = new List<string> { $"Run: {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}", $".NET {Environment.Version}",
            $"EF Core {typeof(DbContext).Assembly.GetName().Version}" };
        foreach (var p in providers) info.Add($"{p.Name}: {await p.ServerVersionAsync()}");
        info.Add("Checkers: EfMigrationSafety.Cli 0.2.0, SchemaFlow 1.0.6 (lint), MigrationGuard.Tool 0.3.0, " +
                 "MigrationTester 0.3.0, SafeMigrations 10.7.3. Atlas not run (needs atlas login; deferred).");
        var runInfo = string.Join(Environment.NewLine, info.Select(i => "- " + i));
        Console.WriteLine(runInfo);

        IMigrationCheckerAdapter[] staticCheckers =
            [new EfMigrationSafetyChecker(), new SchemaFlowLintChecker(), new MigrationGuardChecker(raw)];
        var truths = new List<ExecutionResult>();
        var safeRuns = new List<ExecutionResult>();
        var scored = new List<Scored>();

        foreach (var provider in providers)
        foreach (var scenario in scenarios)
        {
            Console.WriteLine($"\n== {scenario.Id} on {provider.Name}");
            var states = Enum.GetValues<DataStateType>()
                .Where(s => scenario.DataStates.ContainsKey(s.ToString().ToLowerInvariant())).ToList();
            var here = new Dictionary<DataStateType, ExecutionResult>();
            foreach (var state in states)
            {
                var truth = await GroundTruth.RunAsync(provider, scenario, state);
                truths.Add(here[state] = truth);
                Console.WriteLine($"   {state,-8} {truth.Outcome} {truth.DatabaseErrorCode} {(truth.Outcome == MigrationOutcome.Unknown ? truth.ErrorMessage : "")}");
                await GroundTruth.DropAsync(provider, scenario, state, safe: false);
            }

            // Checkers that do not read the scenario data: one run, scored against every state.
            var migration = await DescribeAsync(root, provider, scenario, sql);
            var checks = new List<CheckerEvaluationResult>();
            foreach (var checker in staticCheckers) checks.Add(await checker.AnalyzeAsync(migration));
            checks.Add(await MigrationTesterChecker.AnalyzeAsync(migration,
                () => provider.CreateContext(scenario.Context, "mbw1_mt")));
            foreach (var check in checks)
            {
                Save(raw, check);
                scored.AddRange(states.Select(state => new Scored(check, here[state], state)));
                Console.WriteLine($"   {check.CheckerName,-26} {check.Verdict} {string.Join(",", check.DiagnosticCodes)}");
            }

            // SafeMigrations reads the live database, so it runs once per data state.
            foreach (var state in states)
            {
                var database = GroundTruth.DatabaseName(scenario, state, safe: true);
                CheckerEvaluationResult check;
                try
                {
                    await GroundTruth.PrepareAsync(provider, scenario, state, database, safe: true);
                    await using var context = provider.CreateContext(scenario.Context, database, safe: true);
                    check = await SafeMigrationsChecker.AnalyzeAsync(scenario.Id, provider.Name, state, context);
                }
                catch (Exception ex)
                {
                    check = new CheckerEvaluationResult
                    {
                        CheckerName = SafeMigrationsChecker.Name, ScenarioId = scenario.Id, DatabaseProvider = provider.Name,
                        DataState = state, Verdict = CheckerVerdict.Error, Notes = "Setup failed: " + ex.Message, RawOutput = ex.ToString()
                    };
                }
                Save(raw, check);
                scored.Add(new Scored(check, here[state], state));
                Console.WriteLine($"   {check.CheckerName,-26} {state}: {check.Verdict} {string.Join(",", check.DiagnosticCodes)}");
                safeRuns.Add(await GroundTruth.RunAsync(provider, scenario, state, safe: true));
                await GroundTruth.DropAsync(provider, scenario, state, safe: true);
            }
        }

        Report.Write(output, scenarios, truths, scored, safeRuns, runInfo);
        File.WriteAllText(Path.Combine(output, "safemigrations-apply.json"),
            JsonSerializer.Serialize(safeRuns, new JsonSerializerOptions { WriteIndented = true }));
        var unknown = truths.Count(t => t.Outcome == MigrationOutcome.Unknown);
        Console.WriteLine($"\n{truths.Count} executions, {unknown} without a usable outcome, " +
                          $"{truths.Count(t => !Report.Matches(scenarios, t))} differ from expectations.");
        Console.WriteLine($"Results: {output}");
        return unknown == 0 ? 0 : 2;
    }

    private static async Task<MigrationUnderTest> DescribeAsync(string root, Provider provider, ScenarioDefinition s, string sqlDirectory)
    {
        await using var context = provider.CreateContext(s.Context, "mbw1_design");
        var ids = context.Database.GetMigrations().ToList();
        await File.WriteAllTextAsync(Path.Combine(sqlDirectory, $"{s.Id}_{provider.Name}.sql"),
            context.GetService<IMigrator>().GenerateScript(ids[0], ids[^1]));

        var project = Path.Combine(root, "src", "pilot", provider.AssemblyName);
        var folder = Path.Combine(project, "Migrations", s.Context.Replace("Context", ""));
        // Copy the migration pair alone, so folder-based checkers see only this scenario.
        var file = Path.Combine(folder, ids[^1] + ".cs");
        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}") ? "Release" : "Debug";
        return new MigrationUnderTest(s.Id, provider.Name, s.Context, ids[^1], file, folder,
            Path.Combine(project, "bin", configuration, "net10.0", provider.AssemblyName + ".dll"), s.ChangesColumnType);
    }

    private static void Save(string directory, CheckerEvaluationResult check)
    {
        var name = $"{check.ScenarioId}_{check.DatabaseProvider}_{check.CheckerName.Replace(' ', '-')}" +
                   (check.DataState is { } state ? "_" + state : "") + ".txt";
        File.WriteAllText(Path.Combine(directory, name),
            $"Verdict: {check.Verdict}\nExit code: {check.ExitCode}\nRuntime: {check.Runtime.TotalSeconds:0.00} s\n" +
            $"Notes: {check.Notes}\n\n{check.RawOutput}");
    }

    private static string FindRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "docker", "docker-compose.yml"))) return d.FullName;
        throw new DirectoryNotFoundException("Run from inside the MigBench-EF folder.");
    }
}
