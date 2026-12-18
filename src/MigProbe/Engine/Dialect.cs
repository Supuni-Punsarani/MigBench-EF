namespace MigProbe.Engine;

public sealed record LiveColumn(string Name, SqlType Type, bool Nullable);

public enum CastSupport { Allowed, Rejected, Unknown }

/// <summary>Everything that differs between SQL Server and PostgreSQL.</summary>
public abstract class Dialect
{
    public abstract bool IsPostgres { get; }
    public abstract string Quote(string identifier);

    public string Table(string? schema, string name) =>
        schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);

    public abstract Task<List<LiveColumn>?> ColumnsAsync(ReadOnlyDb db, string? schema, string table);

    /// <summary>Whether ALTER COLUMN can convert between the two types without an explicit USING or CONVERT.</summary>
    public abstract Task<CastSupport> CastAsync(ReadOnlyDb db, SqlType from, SqlType to);

    /// <summary>The value a row would hold after conversion, for checks made by later operations.</summary>
    public abstract string Convert(string expression, SqlType to);

    /// <summary>Text the value would have in a string column of the given kind.</summary>
    public abstract string AsText(string expression, bool unicode);

    /// <summary>Length in the units of the column limit.</summary>
    public abstract string Length(string text, bool unicode);
    public abstract string TrimTrailingSpaces(string text);

    /// <summary>True where a character has no place in the target code page. Null where this cannot happen.</summary>
    public virtual string? LosesCharacters(string expression) => null;

    public abstract string AsNumber(string expression, int scale);
    public abstract string Round(string number, int scale);

    /// <summary>The integer a numeric value becomes: SQL Server cuts the fraction off, PostgreSQL rounds.</summary>
    public abstract string ToWhole(string number);

    public abstract string SumOfGroupSizes { get; }
}

public sealed class SqlServerDialect : Dialect
{
    public override bool IsPostgres => false;
    public override string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    public override async Task<List<LiveColumn>?> ColumnsAsync(ReadOnlyDb db, string? schema, string table)
    {
        var rows = await db.QueryAsync(
            """
            SELECT c.name, t.name, c.max_length, c.precision, c.scale, c.is_nullable
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            WHERE c.object_id = OBJECT_ID(@table, N'U')
            ORDER BY c.column_id
            """, ("@table", Table(schema, table)));
        if (rows.Count == 0) return null;

        return rows.Select(r =>
        {
            var type = (string)r[1]!;
            int bytes = System.Convert.ToInt32(r[2]), precision = System.Convert.ToInt32(r[3]), scale = System.Convert.ToInt32(r[4]);
            var store = type switch
            {
                "nvarchar" or "nchar" => $"{type}({(bytes < 0 ? "max" : (bytes / 2).ToString())})",
                "varchar" or "char" or "varbinary" or "binary" => $"{type}({(bytes < 0 ? "max" : bytes.ToString())})",
                "decimal" or "numeric" => $"{type}({precision},{scale})",
                "datetime2" or "datetimeoffset" or "time" => $"{type}({scale})",
                // SQL Server's "timestamp" is a row version, not a date and time.
                "timestamp" => "rowversion",
                _ => type
            };
            return new LiveColumn((string)r[0]!, SqlType.Parse(store), (bool)r[5]!);
        }).ToList();
    }

    public override Task<CastSupport> CastAsync(ReadOnlyDb db, SqlType from, SqlType to)
    {
        static bool Temporal(TypeFamily f) => f is TypeFamily.Date or TypeFamily.DateTime or TypeFamily.DateTimeOffset or TypeFamily.Time;
        static bool Numeric(TypeFamily f) => f is TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Float or TypeFamily.Boolean;

        // Only pairs whose ALTER COLUMN behaviour is certain are answered.
        var support =
            from.Family == TypeFamily.Other || to.Family == TypeFamily.Other ? CastSupport.Unknown :
            from.Family == to.Family ? CastSupport.Allowed :
            from.Family == TypeFamily.String && to.Family != TypeFamily.Binary ? CastSupport.Allowed :
            to.Family == TypeFamily.String && from.Family != TypeFamily.Binary ? CastSupport.Allowed :
            Numeric(from.Family) && Numeric(to.Family) ? CastSupport.Allowed :
            Temporal(from.Family) && Temporal(to.Family) && from.Family != TypeFamily.Time && to.Family != TypeFamily.Time
                ? CastSupport.Allowed :
            CastSupport.Unknown;
        return Task.FromResult(support);
    }

    public override string Convert(string expression, SqlType to) => $"TRY_CONVERT({to.Store}, {expression})";

    public override string AsText(string expression, bool unicode) => unicode
        ? $"CONVERT(nvarchar(max), {expression})"
        : $"CONVERT(varchar(max), CONVERT(nvarchar(max), {expression}) COLLATE DATABASE_DEFAULT)";

    // DATALENGTH counts trailing spaces, which LEN does not. nvarchar limits count UTF-16 units, varchar limits count bytes.
    public override string Length(string text, bool unicode) => unicode ? $"(DATALENGTH({text}) / 2)" : $"DATALENGTH({text})";
    public override string TrimTrailingSpaces(string text) => $"RTRIM({text})";

    public override string? LosesCharacters(string expression)
    {
        var original = $"CONVERT(nvarchar(max), {expression})";
        var converted = $"CONVERT(nvarchar(max), {AsText(expression, unicode: false)})";
        return $"CONVERT(varbinary(max), {converted}) <> CONVERT(varbinary(max), {original})";
    }

    public override string AsNumber(string expression, int scale) => $"CONVERT(decimal(38,{Math.Min(scale, 38)}), {expression})";
    public override string Round(string number, int scale) => $"ROUND({number}, {scale})";
    public override string ToWhole(string number) => $"ROUND({number}, 0, 1)";
    public override string SumOfGroupSizes => "COALESCE(SUM(c), 0)";
}

public sealed class PostgreSqlDialect : Dialect
{
    public override bool IsPostgres => true;
    public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    public override async Task<List<LiveColumn>?> ColumnsAsync(ReadOnlyDb db, string? schema, string table)
    {
        var rows = await db.QueryAsync(
            """
            SELECT a.attname::text, format_type(a.atttypid, a.atttypmod), a.attnotnull
            FROM pg_attribute a
            WHERE a.attrelid = to_regclass(@table) AND a.attnum > 0 AND NOT a.attisdropped
            ORDER BY a.attnum
            """, ("@table", Table(schema, table)));
        return rows.Count == 0
            ? null
            : rows.Select(r => new LiveColumn((string)r[0]!, SqlType.Parse((string)r[1]!), !(bool)r[2]!)).ToList();
    }

    /// <summary>
    /// ALTER COLUMN ... TYPE without USING needs an implicit or assignment cast, whatever the data is.
    /// The server's own pg_cast catalog answers that.
    /// </summary>
    public override async Task<CastSupport> CastAsync(ReadOnlyDb db, SqlType from, SqlType to)
    {
        if (from.Family == TypeFamily.Other || to.Family == TypeFamily.Other) return CastSupport.Unknown;
        // Any type can be assigned to a string type through its text output.
        if (to.Family == TypeFamily.String) return CastSupport.Allowed;

        var rows = await db.QueryAsync(
            """
            SELECT s.oid = t.oid,
                   EXISTS (SELECT 1 FROM pg_cast c
                           WHERE c.castsource = s.oid AND c.casttarget = t.oid AND c.castcontext IN ('i', 'a'))
            FROM (SELECT to_regtype(@from) AS oid) s, (SELECT to_regtype(@to) AS oid) t
            WHERE s.oid IS NOT NULL AND t.oid IS NOT NULL
            """, ("@from", from.Name), ("@to", to.Name));
        if (rows.Count == 0) return CastSupport.Unknown;
        return (bool)rows[0][0]! || (bool)rows[0][1]! ? CastSupport.Allowed : CastSupport.Rejected;
    }

    public override string Convert(string expression, SqlType to) => $"CAST({expression} AS {to.Store})";
    public override string AsText(string expression, bool unicode) => $"CAST({expression} AS text)";
    public override string Length(string text, bool unicode) => $"char_length({text})";
    public override string TrimTrailingSpaces(string text) => $"rtrim({text}, ' ')";
    public override string AsNumber(string expression, int scale) => $"CAST({expression} AS numeric)";
    public override string Round(string number, int scale) => $"round({number}, {scale})";
    public override string ToWhole(string number) => $"round({number})";
    public override string SumOfGroupSizes => "COALESCE(SUM(c), 0)";
}
