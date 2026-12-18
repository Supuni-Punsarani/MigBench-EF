using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace RealData.Run;

/// <summary>
/// The migration operations of the 24 cases in scenarios/realdata/cases.json, written the way
/// <c>dotnet ef migrations add</c> writes them after the model property changed (same column types, old column
/// recorded, and a default value when a column becomes NOT NULL). Fixed before any case was run.
/// </summary>
public static class Operations
{
    const string AW = "SalesLT";

    public static MigrationOperation[] For(string id) => id switch
    {
        // ---- AdventureWorksLT on SQL Server
        "AW-STR-V" => [Text(AW, "Customer", "CompanyName", "nvarchar(40)", 40, true, "nvarchar(128)", 128, true)],
        "AW-STR-N" => [Text(AW, "Customer", "Phone", "nvarchar(20)", 20, true, "nvarchar(25)", 25, true)],
        "AW-NUM-V" => [Number(AW, "Product", "Weight", "decimal(8,1)", 8, 1, "decimal(8,2)", 8, 2)],
        "AW-NUM-N" => [Number(AW, "Product", "Weight", "decimal(7,2)", 7, 2, "decimal(8,2)", 8, 2)],
        "AW-NUL-V" => [Text(AW, "Customer", "Title", "nvarchar(8)", 8, false, "nvarchar(8)", 8, true)],
        "AW-NUL-N" => [Text(AW, "Customer", "SalesPerson", "nvarchar(256)", 256, false, "nvarchar(256)", 256, true)],
        "AW-UNQ-V" => [Unique(AW, "Customer", "IX_RQ5_Customer_LastName", "LastName")],
        "AW-UNQ-N" => [Unique(AW, "Customer", "IX_RQ5_Customer_rowguid", "rowguid")],
        "AW-CNV-V" => [Convert(AW, "Product", "Size", typeof(int), "int", true, typeof(string), "nvarchar(5)", 5, true)],
        "AW-CNV-N" => [Text(AW, "Customer", "PasswordSalt", "nvarchar(10)", 10, false, "varchar(10)", 10, false)],
        "AW-DRP-V" => [Drop(AW, "Customer", "Suffix")],
        "AW-DRP-N" => [Drop(AW, "Product", "DiscontinuedDate")],

        // ---- Pagila on PostgreSQL
        "PG-STR-V" => [Text(null, "customer", "email", "character varying(39)", 39, true, "character varying(50)", 50, true)],
        "PG-STR-N" => [Text(null, "address", "address2", "character varying(10)", 10, true, "character varying(50)", 50, true)],
        "PG-NUM-V" => [Number(null, "film", "replacement_cost", "numeric(5,1)", 5, 1, "numeric(5,2)", 5, 2)],
        "PG-NUM-N" => [Number(null, "film", "replacement_cost", "numeric(4,2)", 4, 2, "numeric(5,2)", 5, 2)],
        "PG-NUL-V" => [Text(null, "address", "address2", "character varying(50)", 50, false, "character varying(50)", 50, true)],
        "PG-NUL-N" => [Text(null, "customer", "email", "character varying(50)", 50, false, "character varying(50)", 50, true)],
        "PG-UNQ-V" => [Unique(null, "address", "ix_rq5_address_phone", "phone")],
        "PG-UNQ-N" => [Unique(null, "customer", "ix_rq5_customer_email", "email")],
        "PG-CNV-V" => [Convert(null, "address", "postal_code", typeof(int), "integer", true, typeof(string), "character varying(10)", 10, true)],
        "PG-CNV-N" => [Text(null, "address", "district", "text", null, false, "character varying(20)", 20, false)],
        "PG-DRP-V" => [Drop(null, "customer", "create_date")],
        "PG-DRP-N" => [Drop(null, "film", "original_language_id")],
        _ => throw new ArgumentException($"unknown case {id}")
    };

    /// <summary>The table and its key column, for the before/after comparison of the whole table.</summary>
    public static (string? Schema, string Table, string Key) Target(string id)
    {
        var op = For(id)[0];
        var (schema, table) = op switch
        {
            AlterColumnOperation o => (o.Schema, o.Table),
            CreateIndexOperation o => (o.Schema, o.Table),
            DropColumnOperation o => (o.Schema, o.Table),
            _ => throw new InvalidOperationException()
        };
        var key = table switch
        {
            "Customer" => "CustomerID", "Product" => "ProductID",
            "customer" => "customer_id", "address" => "address_id", "film" => "film_id",
            _ => throw new InvalidOperationException()
        };
        return (schema, table, key);
    }

    static AlterColumnOperation Text(string? schema, string table, string column, string type, int? max, bool nullable,
        string oldType, int? oldMax, bool oldNullable) => new()
    {
        Schema = schema, Table = table, Name = column, ClrType = typeof(string), ColumnType = type, MaxLength = max,
        IsNullable = nullable,
        // dotnet ef adds defaultValue: "" when a column becomes NOT NULL
        DefaultValue = oldNullable && !nullable ? "" : null,
        OldColumn = new AddColumnOperation { ClrType = typeof(string), ColumnType = oldType, MaxLength = oldMax, IsNullable = oldNullable }
    };

    static AlterColumnOperation Number(string? schema, string table, string column, string type, int precision, int scale,
        string oldType, int oldPrecision, int oldScale) => new()
    {
        Schema = schema, Table = table, Name = column, ClrType = typeof(decimal), ColumnType = type,
        Precision = precision, Scale = scale, IsNullable = true,
        OldColumn = new AddColumnOperation { ClrType = typeof(decimal), ColumnType = oldType, Precision = oldPrecision, Scale = oldScale, IsNullable = true }
    };

    static AlterColumnOperation Convert(string? schema, string table, string column, Type clr, string type, bool nullable,
        Type oldClr, string oldType, int? oldMax, bool oldNullable) => new()
    {
        Schema = schema, Table = table, Name = column, ClrType = clr, ColumnType = type, IsNullable = nullable,
        OldColumn = new AddColumnOperation { ClrType = oldClr, ColumnType = oldType, MaxLength = oldMax, IsNullable = oldNullable }
    };

    static CreateIndexOperation Unique(string? schema, string table, string name, string column) =>
        new() { Schema = schema, Table = table, Name = name, Columns = [column], IsUnique = true };

    static DropColumnOperation Drop(string? schema, string table, string column) =>
        new() { Schema = schema, Table = table, Name = column };
}
