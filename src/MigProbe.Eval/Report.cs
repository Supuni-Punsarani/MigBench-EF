using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MigProbe.Eval;

public sealed record Row(
    string Scenario, string Family, string Provider, string State,
    string Verdict, long? PredictedRows, string Rule, string Reason,
    string? Expected, long? ExpectedRows, string Observed, long? ObservedRows, string ErrorCode,
    bool DataUntouchedByProbe, double ProbeMilliseconds)
{
    /// <summary>The file's expected outcome where it has one, otherwise what running the migration did.</summary>
    public string Truth => Expected ?? Observed;

    /// <summary>A failed migration changes no row, so its offending rows are only known from the file.</summary>
    public long? TruthRows => Expected is not null ? ExpectedRows : ObservedRows;

    public bool Correct => Verdict == Truth;
    public long? RowError => PredictedRows is long p && TruthRows is long t ? Math.Abs(p - t) : null;
}

public static class Report
{
    public static void Write(string folder, string set, List<Row> rows, List<string> failures)
    {
        File.WriteAllText(Path.Combine(folder, "predictions.json"), JsonSerializer.Serialize(rows, ProbeRecord.Json));
        File.WriteAllText(Path.Combine(folder, "predictions.csv"), ProbeRecord.Csv(
            new[]
            {
                new object?[]
                {
                    "scenario", "family", "provider", "state", "verdict", "predictedRows", "rule", "reason",
                    "expected", "expectedRows", "observed", "observedRows", "errorCode", "correct", "rowError",
                    "dataUntouchedByProbe", "probeMilliseconds"
                }
            }.Concat(rows.Select(r => new object?[]
            {
                r.Scenario, r.Family, r.Provider, r.State, r.Verdict, r.PredictedRows, r.Rule, r.Reason,
                r.Expected, r.ExpectedRows, r.Observed, r.ObservedRows, r.ErrorCode, r.Correct, r.RowError,
                r.DataUntouchedByProbe, r.ProbeMilliseconds.ToString(CultureInfo.InvariantCulture)
            }))));
        File.WriteAllText(Path.Combine(folder, "summary.md"), Summary(set, rows, failures));
    }

    private static string Summary(string set, List<Row> rows, List<string> failures)
    {
        var text = new StringBuilder();
        text.AppendLine($"# MigProbe run over {set.Replace('\\', '/')}");
        text.AppendLine();
        text.AppendLine($"Run: {DateTime.Now:yyyy-MM-dd HH:mm}. Truth is the file's expected outcome where it gives one, " +
                        "otherwise the outcome observed by applying the migration after the prediction.");
        text.AppendLine("Row error is the mean absolute difference between predicted and true affected rows, " +
                        "over the records where both are known. Unknown counts as not correct.");

        foreach (var provider in rows.GroupBy(r => r.Provider))
        {
            var source = provider.Any(r => r.Expected is not null) ? "expected outcomes in the file" : "observed outcomes";
            text.AppendLine().AppendLine($"## {provider.Key} (truth: {source})").AppendLine();
            text.AppendLine("| Family | Records | Correct | Accuracy | Unknown | Row error (records) |");
            text.AppendLine("|---|---|---|---|---|---|");
            foreach (var family in provider.GroupBy(r => r.Family))
                text.AppendLine(Line(family.Key, family.ToList()));
            text.AppendLine(Line("**All**", provider.ToList()));
        }

        text.AppendLine().AppendLine("## Records the runner could not run").AppendLine();
        if (failures.Count == 0) text.AppendLine("None.");
        else
        {
            text.AppendLine("These are missing from every table above.").AppendLine();
            foreach (var failure in failures) text.AppendLine("- " + failure);
        }
        if (rows.Count == 0) return text.ToString();

        var checkedRows = rows.Where(r => r.Expected is not null).ToList();
        text.AppendLine().AppendLine("## Checks on the run").AppendLine();
        text.AppendLine($"- Observed outcome equals the file's expected outcome: " +
                        $"{checkedRows.Count(r => r.Expected == r.Observed)} of {checkedRows.Count}.");
        text.AppendLine($"- Data identical before and after probing: {rows.Count(r => r.DataUntouchedByProbe)} of {rows.Count}.");
        text.AppendLine($"- Probe time per record: mean {rows.Average(r => r.ProbeMilliseconds):0} ms, " +
                        $"maximum {rows.Max(r => r.ProbeMilliseconds):0} ms.");

        text.AppendLine().AppendLine("## Wrong, Unknown or row-count mismatches").AppendLine();
        var problems = rows.Where(r => !r.Correct || r.RowError > 0 || (r.Expected is not null && r.Expected != r.Observed)).ToList();
        if (problems.Count == 0) text.AppendLine("None.");
        else
        {
            text.AppendLine("| Scenario | Provider | State | Predicted (rows) | Expected (rows) | Observed (rows) | Rule | Reason |");
            text.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var r in problems)
                text.AppendLine($"| {r.Scenario} | {r.Provider} | {r.State} | {r.Verdict} ({r.PredictedRows}) | " +
                                $"{r.Expected} ({r.ExpectedRows}) | {r.Observed} ({r.ObservedRows}) | {r.Rule} | {r.Reason.Replace("|", "\\|")} |");
        }
        return text.ToString();
    }

    private static string Line(string name, List<Row> rows)
    {
        var errors = rows.Where(r => r.RowError is not null).Select(r => (double)r.RowError!.Value).ToList();
        var error = errors.Count == 0 ? "n/a" : $"{errors.Average().ToString("0.00", CultureInfo.InvariantCulture)} ({errors.Count})";
        var accuracy = (100.0 * rows.Count(r => r.Correct) / rows.Count).ToString("0.0", CultureInfo.InvariantCulture);
        return $"| {name} | {rows.Count} | {rows.Count(r => r.Correct)} | {accuracy}% | {rows.Count(r => r.Verdict == "Unknown")} | {error} |";
    }
}
