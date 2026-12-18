using System.Text.RegularExpressions;

namespace MigProbe.Engine;

public enum TypeFamily
{
    String, Binary, Integer, Decimal, Float, Boolean, Date, DateTime, DateTimeOffset, Time, Guid, Other
}

/// <summary>A column type of either provider, parsed from its store type name.</summary>
public sealed partial record SqlType(
    string Store,
    string Name,
    TypeFamily Family,
    int? Length = null,
    int? Precision = null,
    int? Scale = null,
    bool Unicode = false,
    bool FixedLength = false)
{
    public static SqlType Parse(string store)
    {
        var text = store.Trim().ToLowerInvariant();
        var args = Arguments().Match(text);
        var name = Spaces().Replace(Arguments().Replace(text, ""), " ").Trim();
        int? first = args.Success && args.Groups[1].Value != "max" ? int.Parse(args.Groups[1].Value) : null;
        int? second = args.Success && args.Groups[2].Success ? int.Parse(args.Groups[2].Value) : null;
        var type = new SqlType(store, name, TypeFamily.Other);

        return name switch
        {
            "nvarchar" => type with { Family = TypeFamily.String, Length = first, Unicode = true },
            "nchar" => type with { Family = TypeFamily.String, Length = first, Unicode = true, FixedLength = true },
            "ntext" => type with { Family = TypeFamily.String, Unicode = true },
            "varchar" => type with { Family = TypeFamily.String, Length = first },
            "char" => type with { Family = TypeFamily.String, Length = first, FixedLength = true },
            "character varying" => type with { Family = TypeFamily.String, Length = first, Unicode = true },
            "character" or "bpchar" => type with { Family = TypeFamily.String, Length = first, Unicode = true, FixedLength = true },
            // PostgreSQL text holds any character of a UTF-8 server; SQL Server text does not.
            "text" => type with { Family = TypeFamily.String, Unicode = true },
            "varbinary" => type with { Family = TypeFamily.Binary, Length = first },
            "binary" => type with { Family = TypeFamily.Binary, Length = first, FixedLength = true },
            "bytea" => type with { Family = TypeFamily.Binary },
            "tinyint" or "smallint" or "int" or "integer" or "bigint" => type with { Family = TypeFamily.Integer },
            "decimal" or "numeric" => type with { Family = TypeFamily.Decimal, Precision = first, Scale = first is null ? null : second ?? 0 },
            "money" => type with { Family = TypeFamily.Decimal, Precision = 19, Scale = 4 },
            "smallmoney" => type with { Family = TypeFamily.Decimal, Precision = 10, Scale = 4 },
            "float" or "real" or "double precision" => type with { Family = TypeFamily.Float },
            "bit" or "boolean" => type with { Family = TypeFamily.Boolean },
            "date" => type with { Family = TypeFamily.Date },
            "datetime" or "smalldatetime" or "datetime2" or "timestamp without time zone" or "timestamp"
                => type with { Family = TypeFamily.DateTime, Scale = first },
            "datetimeoffset" or "timestamp with time zone" => type with { Family = TypeFamily.DateTimeOffset, Scale = first },
            "time" or "time without time zone" => type with { Family = TypeFamily.Time, Scale = first },
            "uniqueidentifier" or "uuid" => type with { Family = TypeFamily.Guid },
            _ => type
        };
    }

    public bool SameAs(SqlType other) =>
        Canonical(Name) == Canonical(other.Name) && Length == other.Length
        && Precision == other.Precision && Scale == other.Scale;

    private static string Canonical(string name) => name switch
    {
        "integer" => "int",
        "numeric" => "decimal",
        "timestamp" => "timestamp without time zone",
        _ => name
    };

    public (long Min, long Max) IntegerRange => Name switch
    {
        "tinyint" => (0, 255),
        "smallint" => (short.MinValue, short.MaxValue),
        "bigint" => (long.MinValue, long.MaxValue),
        _ => (int.MinValue, int.MaxValue)
    };

    /// <summary>Digits in front of the decimal point.</summary>
    public int? IntegerDigits => Family switch
    {
        TypeFamily.Decimal => Precision - Scale,
        TypeFamily.Integer => Name switch { "tinyint" => 3, "smallint" => 5, "bigint" => 19, _ => 10 },
        _ => null
    };

    [GeneratedRegex(@"\(\s*(max|\d+)\s*(?:,\s*(\d+)\s*)?\)")]
    private static partial Regex Arguments();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
