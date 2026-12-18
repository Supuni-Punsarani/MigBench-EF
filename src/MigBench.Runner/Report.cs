using System.Text;
using MigBench.Core;

namespace MigBench.Runner;

/// <summary>One checker verdict set against the executed outcome of one scenario, provider and data state.</summary>
public sealed record Scored(CheckerEvaluationResult Check, ExecutionResult Truth, DataStateType State)
{
    public string Score
    {
        get
        {
            if (Truth.Outcome == MigrationOutcome.Unknown) return "NoTruth";
            if (Check.Verdict is CheckerVerdict.Unsupported) return "Unsupported";
            if (Check.Verdict is CheckerVerdict.Error) return "Error";
            var flagged = Check.Verdict is CheckerVerdict.Unsafe or CheckerVerdict.Warning;
            var harmful = Truth.Outcome != MigrationOutcome.Safe;
            return (flagged, harmful) switch { (true, true) => "TP", (true, false) => "FP", (false, false) => "TN", _ => "FN" };
        }
    }
}

public static class Report
{
    public static void Write(string directory, IReadOnlyList<ScenarioDefinition> scenarios,
        List<ExecutionResult> truths, List<Scored> scored, List<ExecutionResult> safeRuns, string runInfo)
    {
        WriteCsv(Path.Combine(directory, "ground-truth.csv"),
            ["scenario", "provider", "state", "outcome", "expected", "matchesExpected", "errorCode", "errorMessage",
             "rowsBefore", "rowsChanged", "migrationRecorded", "dataChanges", "schemaBefore", "schemaAfter", "ms"],
            truths.Select(t => new[]
            {
                t.ScenarioId, t.DatabaseProvider, t.DataState.ToString(), t.Outcome.ToString(), Expected(scenarios, t),
                Matches(scenarios, t) ? "yes" : "no", t.DatabaseErrorCode ?? "", t.ErrorMessage ?? "",
                t.RowsBefore.ToString(), t.AffectedRows.ToString(), t.MigrationRecorded?.ToString() ?? "",
                string.Join("; ", t.DataChanges), t.SchemaBefore, t.SchemaAfter, ((int)t.Duration.TotalMilliseconds).ToString()
            }));

        WriteCsv(Path.Combine(directory, "checker-results.csv"),
            ["checker", "scenario", "provider", "state", "verdict", "outcome", "score", "diagnostics", "readsData",
             "exitCode", "ms", "notes"],
            scored.Select(s => new[]
            {
                s.Check.CheckerName, s.Check.ScenarioId, s.Check.DatabaseProvider, s.State.ToString(), s.Check.Verdict.ToString(),
                s.Truth.Outcome.ToString(), s.Score, string.Join("; ", s.Check.DiagnosticCodes),
                s.Check.DataState is null ? "no" : "yes", s.Check.ExitCode?.ToString() ?? "",
                ((int)s.Check.Runtime.TotalMilliseconds).ToString(), s.Check.Notes
            }));

        var md = new StringBuilder("# MigBench-EF pilot results\n\n").AppendLine(runInfo);
        md.AppendLine("\n## Executed outcomes (ground truth)\n");
        md.AppendLine("| Scenario | Variant | Provider | Clean | Boundary | Dirty |\n|---|---|---|---|---|---|");
        foreach (var s in scenarios)
        foreach (var provider in truths.Select(t => t.DatabaseProvider).Distinct())
        {
            var cells = Enum.GetValues<DataStateType>().Select(state =>
            {
                var t = truths.SingleOrDefault(x => x.ScenarioId == s.Id && x.DatabaseProvider == provider && x.DataState == state);
                if (t is null) return "-";
                var code = t.DatabaseErrorCode is null ? "" : $" ({t.DatabaseErrorCode})";
                return Label(t.Outcome) + code + (Matches(scenarios, t) ? "" : " *");
            });
            md.AppendLine($"| {s.Id} {s.Family} | {s.Variant} | {provider} | {string.Join(" | ", cells)} |");
        }
        md.AppendLine("\n`*` differs from the expected outcome written in the scenario file.");

        md.AppendLine("\n## Checker counts\n");
        md.AppendLine("Counts only: this pilot is too small for rates. TP = flagged and harmful, FP = flagged but safe, " +
                      "TN = passed and safe, FN = passed but harmful. A silent change is detected when the checker flagged it.\n");
        md.AppendLine("| Checker | Provider | TP | FP | TN | FN | Unsupported | Error | Silent changes flagged |\n|---|---|---|---|---|---|---|---|---|");
        foreach (var g in scored.GroupBy(s => (s.Check.CheckerName, s.Check.DatabaseProvider)))
        {
            int Count(string score) => g.Count(s => s.Score == score);
            var silent = g.Where(s => s.Truth.Outcome == MigrationOutcome.SilentDataChange).ToList();
            md.AppendLine($"| {g.Key.CheckerName} | {g.Key.DatabaseProvider} | {Count("TP")} | {Count("FP")} | {Count("TN")} | " +
                          $"{Count("FN")} | {Count("Unsupported")} | {Count("Error")} | {silent.Count(s => s.Score == "TP")} of {silent.Count} |");
        }

        md.AppendLine("\n## Verdicts per scenario\n");
        md.AppendLine("Cells show clean / boundary / dirty scores.\n");
        var checkers = scored.Select(s => s.Check.CheckerName).Distinct().ToList();
        md.AppendLine($"| Scenario | Provider | {string.Join(" | ", checkers)} |");
        md.AppendLine("|---|---|" + string.Concat(Enumerable.Repeat("---|", checkers.Count)));
        foreach (var row in scored.GroupBy(s => (s.Check.ScenarioId, s.Check.DatabaseProvider)))
        {
            var cells = checkers.Select(c => string.Join(" / ",
                row.Where(s => s.Check.CheckerName == c).OrderBy(s => s.State).Select(s => s.Score)));
            md.AppendLine($"| {row.Key.ScenarioId} | {row.Key.DatabaseProvider} | {string.Join(" | ", cells)} |");
        }

        md.AppendLine("\n## SafeMigrations: what applying its own migration did\n");
        md.AppendLine("Informational. The ground truth above comes from the plain EF Core migrations.\n");
        md.AppendLine("| Scenario | Provider | State | Plain EF Core | SafeMigrations migration | Error |\n|---|---|---|---|---|---|");
        foreach (var r in safeRuns)
        {
            var plain = truths.Single(t => t.ScenarioId == r.ScenarioId && t.DatabaseProvider == r.DatabaseProvider && t.DataState == r.DataState);
            md.AppendLine($"| {r.ScenarioId} | {r.DatabaseProvider} | {r.DataState} | {Label(plain.Outcome)} | {Label(r.Outcome)} | {r.DatabaseErrorCode} |");
        }
        File.WriteAllText(Path.Combine(directory, "summary.md"), md.ToString());
    }

    private static string Label(MigrationOutcome o) => o switch
    {
        MigrationOutcome.LoudFailure => "Loud failure",
        MigrationOutcome.SilentDataChange => "Silent change",
        MigrationOutcome.Safe => "Safe",
        _ => "Unknown"
    };

    private static string Expected(IReadOnlyList<ScenarioDefinition> scenarios, ExecutionResult t) =>
        scenarios.Single(s => s.Id == t.ScenarioId).ExpectedExecutedOutcome[t.DataState.ToString().ToLowerInvariant()];

    public static bool Matches(IReadOnlyList<ScenarioDefinition> scenarios, ExecutionResult t) =>
        string.Equals(Expected(scenarios, t).Replace(" ", ""), t.Outcome.ToString(), StringComparison.OrdinalIgnoreCase);

    private static void WriteCsv(string path, string[] header, IEnumerable<string[]> rows)
    {
        static string Cell(string v) => "\"" + v.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        File.WriteAllLines(path, new[] { header }.Concat(rows).Select(r => string.Join(",", r.Select(Cell))),
            new UTF8Encoding(true));
    }
}
