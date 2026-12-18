using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MigBench.Core;

namespace MigBench.Adapters;

internal static class Cli
{
    public static async Task<(int ExitCode, string Output, string Errors, TimeSpan Runtime)> RunAsync(
        string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        start.Environment["COLUMNS"] = "200"; // keeps table columns from wrapping

        var clock = Stopwatch.StartNew();
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {command}");
        var stdout = ReadAsync(process.StandardOutput.BaseStream);
        var stderr = ReadAsync(process.StandardError.BaseStream);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await process.WaitForExitAsync(limit.Token);
        clock.Stop();
        return (process.ExitCode, await stdout, await stderr, clock.Elapsed);
    }

    // Some tools write UTF-8 and others the console code page.
    private static async Task<string> ReadAsync(Stream stream)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var bytes = buffer.ToArray();
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(437).GetString(bytes);
        }
    }

    public static CheckerEvaluationResult Result(string checker, MigrationUnderTest m) => new()
    {
        CheckerName = checker,
        ScenarioId = m.ScenarioId,
        DatabaseProvider = m.Provider
    };
}

/// <summary>EfMigrationSafety.Cli: warnings and errors on the migration count as "flagged"; info alone does not.</summary>
public sealed class EfMigrationSafetyChecker : IMigrationCheckerAdapter
{
    public string CheckerName => "EfMigrationSafety.Cli";

    public async Task<CheckerEvaluationResult> AnalyzeAsync(MigrationUnderTest migration)
    {
        var result = Cli.Result(CheckerName, migration);
        var run = await Cli.RunAsync("ef-migration-safety", "check", migration.MigrationsDirectory, "--output", "json");
        result.ExitCode = run.ExitCode;
        result.Runtime = run.Runtime;
        result.RawOutput = run.Output + run.Errors;
        try
        {
            using var json = JsonDocument.Parse(run.Output[run.Output.IndexOf('{')..]);
            var flagged = false;
            foreach (var file in json.RootElement.GetProperty("files").EnumerateArray())
            {
                if (!Path.GetFileName(file.GetProperty("path").GetString()!)
                        .Equals(Path.GetFileName(migration.MigrationFile), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var issue in file.GetProperty("issues").EnumerateArray())
                {
                    var severity = issue.GetProperty("severity").GetString()!;
                    result.DiagnosticCodes.Add($"{issue.GetProperty("analyzerName").GetString()}:{severity}");
                    flagged |= !severity.Equals("Info", StringComparison.OrdinalIgnoreCase);
                }
            }
            result.Verdict = flagged ? CheckerVerdict.Unsafe : CheckerVerdict.Safe;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException or KeyNotFoundException)
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = "Output could not be parsed: " + ex.Message;
        }
        return result;
    }
}

/// <summary>SchemaFlow lint on the migration file: ERROR or WARNING rules count as "flagged"; INFO alone does not.</summary>
public sealed partial class SchemaFlowLintChecker : IMigrationCheckerAdapter
{
    public string CheckerName => "SchemaFlow lint";

    [GeneratedRegex(@"(ERROR|WARN\w*|INFO)[^A-Za-z0-9\r\n]+(MIG\w+)")]
    private static partial Regex Finding();

    public async Task<CheckerEvaluationResult> AnalyzeAsync(MigrationUnderTest migration)
    {
        var result = Cli.Result(CheckerName, migration);
        var run = await Cli.RunAsync("schemaflow", "lint", "-i", migration.MigrationFile);
        result.ExitCode = run.ExitCode;
        result.Runtime = run.Runtime;
        result.RawOutput = run.Output + run.Errors;

        var findings = Finding().Matches(run.Output)
            .Select(f => (Severity: f.Groups[1].Value, Rule: f.Groups[2].Value)).ToList();
        result.DiagnosticCodes.AddRange(findings.Select(f => $"{f.Rule}:{f.Severity}"));

        if (!run.Output.Contains("Roslyn"))
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = "The output does not show that the migration file was analysed.";
        }
        else if (run.ExitCode != 0 && findings.Count == 0)
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = "Non-zero exit code without a readable finding.";
        }
        else
        {
            result.Verdict = findings.Any(f => f.Severity != "INFO") ? CheckerVerdict.Unsafe : CheckerVerdict.Safe;
        }
        return result;
    }
}

/// <summary>
/// MigrationGuard.Tool with an explicit provider configuration. Error and warning findings count as "flagged".
/// A column type change on SQL Server with no finding is "unsupported", because rule MC0005 does not cover SQL Server.
/// </summary>
public sealed class MigrationGuardChecker(string configDirectory) : IMigrationCheckerAdapter
{
    public string CheckerName => "MigrationGuard";

    public async Task<CheckerEvaluationResult> AnalyzeAsync(MigrationUnderTest migration)
    {
        var result = Cli.Result(CheckerName, migration);
        var sqlServer = migration.Provider == "SqlServer";
        var config = Path.Combine(configDirectory, $"migrationguard.{migration.Provider}.json");
        await File.WriteAllTextAsync(config, sqlServer
            ? """{ "provider": "sqlserver", "providerVersion": 2022 }"""
            : """{ "provider": "postgresql", "providerVersion": 16 }""");

        var run = await Cli.RunAsync("migration-check", "--assembly", migration.AssemblyPath,
            "--context", migration.ContextName, "--config", config, "--format", "sarif");
        result.ExitCode = run.ExitCode;
        result.Runtime = run.Runtime;
        result.RawOutput = run.Output + run.Errors;
        try
        {
            using var json = JsonDocument.Parse(run.Output[run.Output.IndexOf('{')..]);
            var flagged = false;
            foreach (var sarifRun in json.RootElement.GetProperty("runs").EnumerateArray())
            foreach (var finding in sarifRun.GetProperty("results").EnumerateArray())
            {
                // Findings of earlier migrations are not about the change under test.
                var text = finding.GetRawText();
                if (text.Contains("_Init") && !text.Contains(migration.MigrationId)) continue;
                var level = finding.TryGetProperty("level", out var l) ? l.GetString()! : "warning";
                result.DiagnosticCodes.Add($"{finding.GetProperty("ruleId").GetString()}:{level}");
                flagged |= level is "error" or "warning";
            }
            result.Verdict = flagged ? CheckerVerdict.Unsafe : CheckerVerdict.Safe;
            if (!flagged && sqlServer && migration.ChangesColumnType)
            {
                result.Verdict = CheckerVerdict.Unsupported;
                result.Notes = "Column type changes are not modelled for SQL Server (rule MC0005).";
            }
            if (run.ExitCode == 2) result.Verdict = CheckerVerdict.Error;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException or KeyNotFoundException)
        {
            result.Verdict = CheckerVerdict.Error;
            result.Notes = "Output could not be parsed: " + ex.Message;
        }
        return result;
    }
}
