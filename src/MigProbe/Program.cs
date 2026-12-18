using System.Text.Json;
using MigProbe;
using MigProbe.Engine;

const string Usage = """
    MigProbe v1: predicts what pending EF Core migrations would do to the data, using SELECT queries only.

      probe --provider SqlServer|PostgreSql --scenario <id>
            [--state clean|boundary|dirty]   label of the record; also picks the default database (dirty)
            [--database <name>]              default migprobe_<id>_<state>
            [--connection "<string>"]        overrides --database and the dev containers
            [--format json|csv] [--out <file>] [--script]
    """;

if (args.Length == 0 || args[0] != "probe")
{
    Console.WriteLine(Usage);
    return args.Length == 0 ? 0 : 1;
}

var options = new Dictionary<string, string>();
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--script") options["--script"] = "";
    else if (args[i].StartsWith("--") && i + 1 < args.Length) options[args[i]] = args[++i];
    else { Console.Error.WriteLine($"unexpected argument '{args[i]}'"); return 1; }
}
if (!options.TryGetValue("--provider", out var providerName) || !options.TryGetValue("--scenario", out var scenario))
{
    Console.WriteLine(Usage);
    return 1;
}

try
{
    var provider = Connections.Provider(providerName);
    var state = options.GetValueOrDefault("--state", "dirty");
    var database = options.GetValueOrDefault("--database", $"migprobe_{scenario.Replace('-', '_')}_{state}".ToLowerInvariant());
    var connection = options.GetValueOrDefault("--connection") ?? Connections.For(provider, database);

    await using var context = ScenarioContexts.Create(provider, scenario, connection);
    var result = await Prober.ProbeAsync(context);
    var record = ProbeRecord.From(scenario, provider, state, result);

    var text = options.GetValueOrDefault("--format", "json") == "csv"
        ? ProbeRecord.Csv([
            ["scenario", "provider", "state", "verdict", "predictedRows", "rule", "reason"],
            [record.Scenario, record.Provider, record.State, record.Verdict, record.PredictedRows, record.Rule, record.Reason]])
        : JsonSerializer.Serialize(record, ProbeRecord.Json);
    if (options.TryGetValue("--out", out var file)) File.WriteAllText(file, text);
    else Console.WriteLine(text);
    if (options.ContainsKey("--script")) Console.WriteLine(result.Script);
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"probe failed: {e.GetType().Name}: {e.Message}");
    return 2;
}
