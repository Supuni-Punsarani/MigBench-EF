namespace MigProbe.Engine;

/// <summary>A column as it will be after the operations seen so far, computed from today's data.</summary>
public sealed record ProjectedColumn(string Name, string Expression, SqlType Type, bool Nullable, bool ExistsToday);

/// <summary>
/// A table as it will be after the operations seen so far. Operations of one migration run in order,
/// so a constraint added late has to be checked against renamed, converted and filled values.
/// </summary>
public sealed class ProjectedTable
{
    public required string? Schema { get; set; }
    public required string Name { get; set; }

    /// <summary>Quoted name of the table holding the rows today; null for a table this migration creates.</summary>
    public required string? Source { get; init; }

    public List<ProjectedColumn> Columns { get; } = [];

    public ProjectedColumn? Find(string column) =>
        Columns.FirstOrDefault(c => c.Name.Equals(column, StringComparison.OrdinalIgnoreCase));

    public void Replace(ProjectedColumn old, ProjectedColumn next) => Columns[Columns.IndexOf(old)] = next;

    /// <summary>A SELECT that returns the rows with their post-migration column names and values.</summary>
    public string Select(Dialect dialect)
    {
        var columns = string.Join(", ", Columns.Select(c => $"{c.Expression} AS {dialect.Quote(c.Name)}"));
        if (Source is not null) return $"SELECT {columns} FROM {Source}";

        var empty = string.Join(", ", Columns.Select(c => $"CAST(NULL AS {c.Type.Store}) AS {dialect.Quote(c.Name)}"));
        return dialect.IsPostgres ? $"SELECT {empty} WHERE false" : $"SELECT {empty} WHERE 1 = 0";
    }
}
