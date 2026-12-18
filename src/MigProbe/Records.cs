using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MigProbe.Engine;

namespace MigProbe;

/// <summary>One output record per scenario and data state.</summary>
public sealed record ProbeRecord(
    string Scenario, string Provider, string State, string Verdict, long? PredictedRows, string Rule, string Reason)
{
    public static ProbeRecord From(string scenario, string provider, string state, ProbeResult result) =>
        new(scenario, provider, state, result.Verdict.ToString(), result.PredictedRows, result.Rule, result.Reason);

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Csv(IEnumerable<object?[]> rows)
    {
        var text = new StringBuilder();
        foreach (var row in rows)
            text.AppendLine(string.Join(",", row.Select(v => "\"" + (v?.ToString() ?? "").Replace("\"", "\"\"") + "\"")));
        return text.ToString();
    }
}
