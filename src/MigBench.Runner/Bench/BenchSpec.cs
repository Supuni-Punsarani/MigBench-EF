using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MigBench.Runner.Bench;

/// <summary>One benchmark scenario, as written in scenarios/week2/*.json.</summary>
public sealed class BenchScenario
{
    public string Id { get; set; } = "";
    public string Set { get; set; } = "";
    public string Family { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Edit { get; set; }
    public string? Pilot { get; set; }
    public List<TableSpec> Before { get; set; } = [];
    public List<TableSpec> After { get; set; } = [];

    /// <summary>Data state, then table, then rows.</summary>
    public Dictionary<string, Dictionary<string, List<Dictionary<string, JsonElement>>>> Data { get; set; } = [];

    /// <summary>Provider, then data state, then the outcome written down before execution.</summary>
    public Dictionary<string, Dictionary<string, string>> Expected { get; set; } = [];

    /// <summary>Data state to the number of rows designed to be harmed.</summary>
    public Dictionary<string, int> AffectedRows { get; set; } = [];

    public RenameMap Map { get; set; } = new();

    /// <summary>
    /// Reads both sets. Expectations for a later provider are kept in expected-&lt;Provider&gt;.json,
    /// so that the frozen scenario files never change.
    /// </summary>
    public static List<BenchScenario> LoadAll(string root, string provider)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var folder = Path.Combine(root, "scenarios", "week2");
        var scenarios = new[] { "development.json", "evaluation.json" }
            .SelectMany(f => JsonSerializer.Deserialize<List<BenchScenario>>(File.ReadAllText(Path.Combine(folder, f)), options)!)
            .ToList();

        var extra = Path.Combine(folder, $"expected-{provider}.json");
        if (!File.Exists(extra)) return scenarios;
        var expectations = JsonSerializer.Deserialize<Dictionary<string, Expectation>>(File.ReadAllText(extra), options)!;
        foreach (var scenario in scenarios)
        {
            if (!expectations.TryGetValue(scenario.Id, out var e)) continue;
            scenario.Expected[provider] = e.Expected;
            scenario.AffectedRows = e.AffectedRows; // one provider is loaded per run
        }
        return scenarios;
    }

    /// <summary>The rows to insert into one table, with repeats and text tokens expanded. Ids start at 1.</summary>
    public IEnumerable<Dictionary<string, object?>> Rows(string state, TableSpec table)
    {
        if (!Data[state].TryGetValue(table.Table, out var templates)) yield break;
        var id = 0;
        foreach (var template in templates)
        {
            var repeat = template.TryGetValue("repeat", out var r) ? r.GetInt32() : 1;
            for (var n = 0; n < repeat; n++)
            {
                id++;
                var row = new Dictionary<string, object?> { ["Id"] = id };
                foreach (var (column, type) in table.Columns)
                {
                    var text = template.TryGetValue(column, out var value) && value.ValueKind != JsonValueKind.Null
                        ? Expand(value.GetString()!, id)
                        : null;
                    row[column] = text is null ? null : Parse(type, text);
                }
                var unknown = template.Keys.Where(k => k != "repeat" && !table.Columns.ContainsKey(k)).ToList();
                if (unknown.Count > 0) throw new InvalidDataException($"{Id}: unknown column {unknown[0]}");
                yield return row;
            }
        }
    }

    private static string Expand(string text, int id) =>
        Regex.Replace(text.Replace("{i}", id.ToString(CultureInfo.InvariantCulture)), @"\{rep:(.):(\d+)\}",
            m => new string(m.Groups[1].Value[0], int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));

    /// <summary>Turns the text of a value into the CLR type of the column it is inserted into.</summary>
    private static object Parse(string type, string text)
    {
        var c = CultureInfo.InvariantCulture;
        return Regex.Match(type, @"^\w+").Value switch
        {
            "string" or "ascii" => text,
            "int" => int.Parse(text, c),
            "long" => long.Parse(text, c),
            "short" => short.Parse(text, c),
            "byte" => byte.Parse(text, c),
            "decimal" => decimal.Parse(text, c),
            "double" => double.Parse(text, c),
            "float" => float.Parse(text, c),
            "bool" => bool.Parse(text),
            "datetime" => DateTime.Parse(text, c),
            "date" => DateOnly.Parse(text, c).ToDateTime(TimeOnly.MinValue),
            "guid" => Guid.Parse(text),
            var other => throw new NotSupportedException("Unknown column type " + other)
        };
    }
}

public sealed class Expectation
{
    public Dictionary<string, string> Expected { get; set; } = [];
    public Dictionary<string, int> AffectedRows { get; set; } = [];
}

public sealed class TableSpec
{
    public string Table { get; set; } = "";
    public Dictionary<string, string> Columns { get; set; } = [];
}

/// <summary>Where data is meant to move: old table to new table, and "Table.Old" to "NewTable.New".</summary>
public sealed class RenameMap
{
    public Dictionary<string, string> Tables { get; set; } = [];
    public Dictionary<string, string> Columns { get; set; } = [];
}
