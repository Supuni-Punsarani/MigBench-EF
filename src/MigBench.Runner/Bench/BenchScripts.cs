using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MigBench.Runner.Bench;

/// <summary>
/// Writes each scenario's two migrations as separate SQL files, for checkers that lint SQL. Usage:
///   dotnet run --project src/MigBench.Runner -- bench-sql --out results/atlas/input [--set evaluation]
/// Only generates text: no database is opened.
/// </summary>
public static class BenchScripts
{
    public static async Task<int> RunAsync(string root, string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;

        var output = Path.GetFullPath(Option("--out") ?? Path.Combine("results", "atlas", "input"), root);
        var set = Option("--set") ?? "evaluation";
        foreach (var name in new[] { "SqlServer", "PostgreSql" })
        {
            var provider = BenchRunner.CreateProvider(root, name);
            var factory = BenchRunner.LoadFactory($"MigBench.Scenarios.{provider.Name}");
            var count = 0;
            foreach (var scenario in BenchScenario.LoadAll(root, provider.Name)
                         .Where(s => s.Set.Equals(set, StringComparison.OrdinalIgnoreCase)))
            {
                await using var context = factory(scenario.Id, provider.ConnectionString("mbw2_design"));
                var ids = context.Database.GetMigrations().ToList();
                var migrator = context.GetService<IMigrator>();
                var folder = Path.Combine(output, provider.Name, scenario.Id);
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "1_before.sql"),
                    migrator.GenerateScript(Migration.InitialDatabase, ids[0]));
                await File.WriteAllTextAsync(Path.Combine(folder, "2_change.sql"),
                    migrator.GenerateScript(ids[0], ids[^1]));
                count++;
            }
            Console.WriteLine($"{provider.Name}: {count} scenarios");
        }
        Console.WriteLine($"SQL written to {output}");
        return 0;
    }
}
