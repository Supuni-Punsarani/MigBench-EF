using System.Text.Json.Serialization;

namespace MigBench.Core;

public enum DataStateType
{
    Clean,
    Boundary,
    Dirty
}

public enum MigrationOutcome
{
    Safe,
    LoudFailure,
    SilentDataChange,
    Unknown
}

public enum CheckerVerdict
{
    Safe,
    Unsafe,
    Warning,
    Unsupported,
    Error
}

public class ScenarioDefinition
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("family")]
    public string Family { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("variant")]
    public string Variant { get; set; } = string.Empty;

    /// <summary>DbContext in the pilot projects that holds the Init and Change migrations.</summary>
    [JsonPropertyName("context")]
    public string Context { get; set; } = string.Empty;

    [JsonPropertyName("changesColumnType")]
    public bool ChangesColumnType { get; set; }

    [JsonPropertyName("initialSchema")]
    public string InitialSchema { get; set; } = string.Empty;

    [JsonPropertyName("targetSchema")]
    public string TargetSchema { get; set; } = string.Empty;

    [JsonPropertyName("migrationOperation")]
    public string MigrationOperation { get; set; } = string.Empty;

    /// <summary>Old column name to new column name, for changes that are meant to move data.</summary>
    [JsonPropertyName("columnMap")]
    public Dictionary<string, string> ColumnMap { get; set; } = new();

    [JsonPropertyName("dataStates")]
    public Dictionary<string, List<Dictionary<string, object?>>> DataStates { get; set; } = new();

    [JsonPropertyName("expectedExecutedOutcome")]
    public Dictionary<string, string> ExpectedExecutedOutcome { get; set; } = new();
}

public class ExecutionResult
{
    public string ScenarioId { get; set; } = string.Empty;
    public string DatabaseProvider { get; set; } = string.Empty; // SqlServer or PostgreSQL
    public DataStateType DataState { get; set; }
    public MigrationOutcome Outcome { get; set; }
    public bool ExecutionSucceeded { get; set; }
    public string? DatabaseErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public int RowsBefore { get; set; }
    public int AffectedRows { get; set; }
    public bool DataIntegrityPreserved { get; set; }
    public bool? MigrationRecorded { get; set; }
    public List<string> DataChanges { get; set; } = new();
    public string SchemaBefore { get; set; } = string.Empty;
    public string SchemaAfter { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
}

public class CheckerEvaluationResult
{
    public string ScenarioId { get; set; } = string.Empty;
    public string CheckerName { get; set; } = string.Empty;
    public string DatabaseProvider { get; set; } = string.Empty;

    /// <summary>Null for checkers that do not read the data, so one run covers every data state.</summary>
    public DataStateType? DataState { get; set; }
    public CheckerVerdict Verdict { get; set; }
    public List<string> DiagnosticCodes { get; set; } = new();
    public string Notes { get; set; } = string.Empty;
    public int? ExitCode { get; set; }
    public string RawOutput { get; set; } = string.Empty;
    public TimeSpan Runtime { get; set; }
}
