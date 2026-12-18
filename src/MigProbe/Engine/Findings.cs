using MigBench.Core;

namespace MigProbe.Engine;

/// <summary>What one rule concluded about one migration operation.</summary>
public sealed record Finding(string Rule, MigrationOutcome Outcome, long? Rows, string Reason);

/// <summary>The verdict for a whole migration, with the findings it was built from.</summary>
public sealed record ProbeResult(
    MigrationOutcome Verdict,
    long? PredictedRows,
    string Rule,
    string Reason,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<string> Migrations,
    string Script)
{
    /// <summary>
    /// A certain failure outranks everything, because the migration then changes nothing.
    /// An undecided operation outranks a silent change, because it might still make the migration fail.
    /// </summary>
    public static ProbeResult Combine(IReadOnlyList<Finding> findings, IReadOnlyList<string> migrations, string script)
    {
        var verdict =
            findings.Any(f => f.Outcome == MigrationOutcome.LoudFailure) ? MigrationOutcome.LoudFailure :
            findings.Any(f => f.Outcome == MigrationOutcome.Unknown) ? MigrationOutcome.Unknown :
            findings.Any(f => f.Outcome == MigrationOutcome.SilentDataChange) ? MigrationOutcome.SilentDataChange :
            MigrationOutcome.Safe;

        var decisive = findings.Where(f => f.Outcome == verdict).ToList();
        long? rows = verdict switch
        {
            MigrationOutcome.Safe => 0,
            MigrationOutcome.Unknown => null,
            // Summed per finding: a row hit by two operations is counted twice.
            _ => decisive.Sum(f => f.Rows ?? 0)
        };
        return new ProbeResult(
            verdict, rows,
            decisive.Count == 0 ? "NO.OPERATIONS" : string.Join("+", decisive.Select(f => f.Rule).Distinct()),
            decisive.Count == 0 ? "no operation touches existing data" : string.Join("; ", decisive.Select(f => f.Reason)),
            findings, migrations, script);
    }
}
