using MigBench.Core;

namespace MigBench.Adapters;

/// <summary>The migration a checker is asked to judge.</summary>
public sealed record MigrationUnderTest(
    string ScenarioId,
    string Provider,
    string ContextName,
    string MigrationId,
    string MigrationFile,
    string MigrationsDirectory,
    string AssemblyPath,
    bool ChangesColumnType);

/// <summary>A checker that reads only code or a built assembly.</summary>
public interface IMigrationCheckerAdapter
{
    string CheckerName { get; }
    Task<CheckerEvaluationResult> AnalyzeAsync(MigrationUnderTest migration);
}
