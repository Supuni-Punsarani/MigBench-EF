using System.Text;
using MigBench.Core;

namespace MigBench.Runner.Bench;

public static class BenchReport
{
    private static readonly MigrationOutcome[] Outcomes =
        [MigrationOutcome.Safe, MigrationOutcome.LoudFailure, MigrationOutcome.SilentDataChange, MigrationOutcome.Unknown];

    public static void Write(string root, string output, string provider, List<BenchResult> results, IEnumerable<string> info)
    {
        WriteCsv(Path.Combine(output, $"ground-truth-{provider}.csv"), results);

        var text = new StringBuilder($"# Ground truth on {provider}\n\n");
        foreach (var line in info) text.AppendLine("- " + line);

        text.AppendLine("\n## Outcomes\n");
        text.AppendLine("| Set | Family | Scenarios | Executions | Safe | Loud failure | Silent data change | Unknown |");
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var set in results.GroupBy(r => r.Scenario.Set))
        {
            foreach (var family in set.GroupBy(r => r.Scenario.Family))
                Count(text, set.Key, family.Key, family.ToList());
            Count(text, set.Key, "**All**", set.ToList());
        }
        Count(text, "**both**", "**All**", results);

        text.AppendLine("\n## Checks against what was written down before execution\n");
        text.AppendLine($"- Outcome as expected: {results.Count(r => r.OutcomeMatches)} of {results.Count}");
        text.AppendLine($"- Changed rows as designed: {results.Count(r => r.RowsMatch)} of {results.Count}");
        text.AppendLine($"- Migration history consistent with the outcome: {results.Count(r => r.RecordedMatches)} of {results.Count}");
        var odd = results.Where(r => !r.OutcomeMatches || !r.RowsMatch || !r.RecordedMatches).ToList();
        if (odd.Count > 0)
        {
            text.AppendLine("\n| Scenario | State | Expected | Observed | Designed rows | Changed rows | Error | First change or message |");
            text.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var r in odd)
                text.AppendLine($"| {r.Scenario.Id} | {r.State} | {r.Expected} | {r.Outcome} | {r.DesignedRows} | {r.ChangedRows} | " +
                                $"{r.ErrorCode} | {Cell(r.Changes.FirstOrDefault() ?? r.ErrorMessage)} |");
        }

        EfWarning(root, text, provider, results);

        text.AppendLine("\n## Every scenario\n");
        text.AppendLine("| Scenario | Set | Change | Clean | Boundary | Dirty |");
        text.AppendLine("|---|---|---|---|---|---|");
        foreach (var scenario in results.GroupBy(r => r.Scenario))
        {
            var cells = new[] { "clean", "boundary", "dirty" }
                .Select(state => scenario.FirstOrDefault(r => r.State == state) is { } r ? Short(r) : "");
            text.AppendLine($"| {scenario.Key.Id} | {scenario.Key.Set} | {Cell(scenario.Key.Title)} | {string.Join(" | ", cells)} |");
        }
        File.WriteAllText(Path.Combine(output, $"summary-{provider}.md"), text.ToString());
    }

    private static void Count(StringBuilder text, string set, string family, List<BenchResult> results) =>
        text.AppendLine($"| {set} | {family} | {results.Select(r => r.Scenario.Id).Distinct().Count()} | {results.Count} | " +
                        string.Join(" | ", Outcomes.Select(o => results.Count(r => r.Outcome == o))) + " |");

    /// <summary>Compares the data loss warning printed by "dotnet ef migrations add" with what happened.</summary>
    private static void EfWarning(string root, StringBuilder text, string provider, List<BenchResult> results)
    {
        var file = Path.Combine(root, "results", "week2", $"ef-scaffold-{provider}.csv");
        if (!File.Exists(file)) return;
        var warned = File.ReadAllLines(file).Skip(1).Select(l => l.Split(',')).ToDictionary(c => c[0], c => c[1] == "yes");
        text.AppendLine("\n## Baseline: the warning EF Core prints while scaffolding\n");
        text.AppendLine("A scenario is harmful when at least one of its data states did not run safely. The warning is given once");
        text.AppendLine("per migration, before any hand edit, and does not look at data.\n");
        text.AppendLine("| Set | Harmful, warned | Harmful, not warned | Always safe, warned | Always safe, not warned |");
        text.AppendLine("|---|---|---|---|---|");
        foreach (var set in results.GroupBy(r => r.Scenario.Set))
        {
            var list = set.GroupBy(r => r.Scenario.Id)
                .Select(g => (Warned: warned.GetValueOrDefault(g.Key), Harmful: g.Any(r => r.Outcome != MigrationOutcome.Safe)))
                .ToList();
            text.AppendLine($"| {set.Key} | {list.Count(x => x.Harmful && x.Warned)} | {list.Count(x => x.Harmful && !x.Warned)} | " +
                            $"{list.Count(x => !x.Harmful && x.Warned)} | {list.Count(x => !x.Harmful && !x.Warned)} |");
        }
    }

    private static void WriteCsv(string path, List<BenchResult> results)
    {
        var text = new StringBuilder("scenario,set,family,provider,state,outcome,expected,errorCode,rowsBefore,designedRows," +
                                     "changedRows,migrationRecorded,durationMs,firstChange,errorMessage\r\n");
        foreach (var r in results)
        {
            object[] cells =
            [
                r.Scenario.Id, r.Scenario.Set, r.Scenario.Family, r.Provider, r.State, r.Outcome, r.Expected, r.ErrorCode,
                r.RowsBefore, r.DesignedRows, r.ChangedRows, r.MigrationRecorded, r.DurationMs,
                r.Changes.FirstOrDefault() ?? "", r.ErrorMessage
            ];
            text.Append(string.Join(",", cells.Select(c => "\"" + c.ToString()!.Replace("\"", "\"\"") + "\""))).Append("\r\n");
        }
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Short(BenchResult r) => r.Outcome switch
    {
        MigrationOutcome.Safe => "Safe",
        MigrationOutcome.LoudFailure => $"Loud {r.ErrorCode}",
        MigrationOutcome.SilentDataChange => $"Silent ({r.ChangedRows})",
        _ => "Unknown"
    } + (r.OutcomeMatches ? "" : " ≠");

    private static string Cell(string text) => (text.Length > 120 ? text[..120] + "…" : text).Replace("|", "\\|");
}
