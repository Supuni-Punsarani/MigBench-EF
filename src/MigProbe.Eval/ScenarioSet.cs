using System.Text.Json;
using System.Text.RegularExpressions;

namespace MigProbe.Eval;

public sealed record SeedRow(Dictionary<string, string?> Values);

public sealed record SeedTable(string Name, List<SeedRow> Rows);

public sealed class Scenario
{
    public required string Id { get; init; }
    public required string Family { get; init; }
    public required string Title { get; init; }

    /// <summary>Tables of the schema before the migration, in the order they have to be filled.</summary>
    public required List<string> Tables { get; init; }

    public required Dictionary<string, List<SeedTable>> States { get; init; }

    /// <summary>Expected outcome per provider and state, where the file gives one.</summary>
    public required Dictionary<string, Dictionary<string, string>> Expected { get; init; }

    public required Dictionary<string, long> ExpectedRows { get; init; }

    /// <summary>Old "Table.Column" to new "Table.Column". Used only to observe outcomes, never given to the prober.</summary>
    public required Dictionary<string, string> ColumnMap { get; init; }

    /// <summary>Old table name to new table name, for the same purpose.</summary>
    public required Dictionary<string, string> TableMap { get; init; }
}

public static partial class ScenarioSet
{
    public static List<Scenario> Load(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.EnumerateArray().Select(Read).ToList();
    }

    private static Scenario Read(JsonElement e)
    {
        var tables = e.GetProperty("before").EnumerateArray().Select(t => t.GetProperty("table").GetString()!).ToList();

        var states = e.GetProperty("data").EnumerateObject().ToDictionary(
            state => state.Name,
            state => tables
                .Where(t => state.Value.TryGetProperty(t, out _))
                .Select(t => new SeedTable(t, state.Value.GetProperty(t).EnumerateArray().SelectMany(Rows).ToList()))
                .ToList());

        var expected = !e.TryGetProperty("expected", out var all)
            ? []
            : all.EnumerateObject().ToDictionary(
                p => p.Name,
                p => p.Value.EnumerateObject().ToDictionary(s => s.Name, s => s.Value.GetString()!));

        return new Scenario
        {
            Id = e.GetProperty("id").GetString()!,
            Family = e.GetProperty("family").GetString()!,
            Title = e.GetProperty("title").GetString()!,
            Tables = tables,
            States = states,
            Expected = expected,
            ExpectedRows = e.TryGetProperty("affectedRows", out var rows)
                ? rows.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt64())
                : [],
            ColumnMap = Map(e, "columns"),
            TableMap = Map(e, "tables")
        };
    }

    private static Dictionary<string, string> Map(JsonElement e, string kind) =>
        e.TryGetProperty("map", out var map) && map.TryGetProperty(kind, out var entries)
            ? entries.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
            : [];

    private static IEnumerable<SeedRow> Rows(JsonElement row)
    {
        var values = new Dictionary<string, string?>();
        var repeat = 1;
        foreach (var property in row.EnumerateObject())
        {
            if (property.Name == "repeat") repeat = property.Value.GetInt32();
            else values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => Expand(property.Value.GetString()!),
                JsonValueKind.True => "1",
                JsonValueKind.False => "0",
                _ => property.Value.GetRawText()
            };
        }
        return Enumerable.Range(0, repeat).Select(_ => new SeedRow(new Dictionary<string, string?>(values)));
    }

    /// <summary>{rep:A:50} stands for fifty A characters. Any other placeholder stops the run.</summary>
    private static string Expand(string value)
    {
        var expanded = Repeat().Replace(value, m => new string(m.Groups[1].Value[0], int.Parse(m.Groups[2].Value)));
        return Placeholder().IsMatch(expanded)
            ? throw new NotSupportedException($"unknown placeholder in seed value '{value}'")
            : expanded;
    }

    [GeneratedRegex(@"\{rep:(.):(\d+)\}")]
    private static partial Regex Repeat();

    [GeneratedRegex(@"\{[a-z]+:[^}]*\}")]
    private static partial Regex Placeholder();
}
