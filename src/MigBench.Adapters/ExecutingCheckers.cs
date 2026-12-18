using System.Diagnostics;
using System.Text;
using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MigBench.Core;
using MigrationTester;

namespace MigBench.Adapters;

/// <summary>
/// MigrationTester runs the migration on rows it plants itself, in its own throwaway database,
/// so one run covers every data state. It is a checker under test, never ground truth.
/// </summary>
public static class MigrationTesterChecker
{
    public const string Name = "MigrationTester";

    public static async Task<CheckerEvaluationResult> AnalyzeAsync(MigrationUnderTest m, Func<DbContext> createContext)
    {
        var result = new CheckerEvaluationResult { CheckerName = Name, ScenarioId = m.ScenarioId, DatabaseProvider = m.Provider };
        var clock = Stopwatch.StartNew();
        try
        {
            var report = await MigrationTestRunner.RunAllAsync(new MigrationTestOptions { CreateContext = createContext });
            result.RawOutput = report.ToString();
            var step = report.Steps.Single(s => s.MigrationId == m.MigrationId);
            result.DiagnosticCodes.AddRange(step.FailingScenarios.Select(s => s.Kind.ToString()));
            result.Notes = string.Join("; ", step.Scenarios.Select(s => $"{s.Kind}={s.Status}"));
            result.Verdict = step.Outcome.ToString() switch
            {
                "Passed" => CheckerVerdict.Safe,
                "Failed" => CheckerVerdict.Unsafe,
                _ => CheckerVerdict.Error
            };
            // "Passed" proves nothing when a risky case was found but could not be planted.
            if (result.Verdict == CheckerVerdict.Safe &&
                step.Scenarios.Any(s => s.Status.ToString() == "NotSeeded") &&
                step.Scenarios.All(s => s.Status.ToString() != "Planted"))
                result.Verdict = CheckerVerdict.Unsupported;
        }
        catch (Exception ex)
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = ex.GetType().Name + ": " + ex.Message;
            result.RawOutput += ex;
        }
        result.Runtime = clock.Elapsed;
        return result;
    }
}

/// <summary>
/// SafeMigrations preflight against the live database that already holds the scenario data.
/// It judges migrations scaffolded by its own generator from the same model change.
/// </summary>
public static class SafeMigrationsChecker
{
    public const string Name = "SafeMigrations preflight";

    public static async Task<CheckerEvaluationResult> AnalyzeAsync(
        string scenarioId, string provider, DataStateType state, DbContext context)
    {
        var result = new CheckerEvaluationResult
        {
            CheckerName = Name, ScenarioId = scenarioId, DatabaseProvider = provider, DataState = state
        };
        var clock = Stopwatch.StartNew();
        try
        {
            var runner = context.GetService<ISafeMigrationRunner>();
            var target = context.Database.GetMigrations().Last();
            var options = new SafeMigrationRunOptions(instanceId: "migbench", targetMigrationId: target);
            var report = await runner.AnalyzePendingMigrationsAsync(context, options, CancellationToken.None);
            var json = Encoding.UTF8.GetString(SafeMigrationReportJson.SerializeToUtf8Bytes(report));
            var status = report.Status.ToString();
            result.RawOutput = $"Status: {status}{Environment.NewLine}{json}";
            result.Notes = "status " + status;

            using var document = System.Text.Json.JsonDocument.Parse(json);
            foreach (var a in document.RootElement.GetProperty("assessments").EnumerateArray())
                result.DiagnosticCodes.Add(a.GetProperty("reasonCode").GetString()!);

            result.Verdict = status switch
            {
                "Ready" => CheckerVerdict.Safe,
                "Blocked" => CheckerVerdict.Unsafe,
                _ => CheckerVerdict.Warning
            };
            if (result.DiagnosticCodes.Any(c => c.Contains("unsupported", StringComparison.OrdinalIgnoreCase)))
                result.Verdict = CheckerVerdict.Unsupported;
        }
        catch (Exception ex)
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = ex.GetType().Name + ": " + ex.Message;
            result.RawOutput += ex;
        }
        result.Runtime = clock.Elapsed;
        return result;
    }
}
