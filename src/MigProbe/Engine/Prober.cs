using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using MigBench.Core;

namespace MigProbe.Engine;

/// <summary>Predicts what the pending migrations of a context would do to the data now in its database.</summary>
public sealed class Prober
{
    private readonly Dialect _dialect;
    private readonly ReadOnlyDb _db;
    private readonly IRelationalTypeMappingSource _types;
    private readonly ISqlGenerationHelper _sql;
    private readonly string _script;
    private readonly IReadOnlyList<MigrationOperation> _operations;
    private readonly List<ProjectedTable> _tables = [];
    private readonly List<Finding> _findings = [];

    private Prober(Dialect dialect, ReadOnlyDb db, DbContext context, string script, IReadOnlyList<MigrationOperation> operations)
    {
        _dialect = dialect;
        _db = db;
        _types = context.GetService<IRelationalTypeMappingSource>();
        _sql = context.GetService<ISqlGenerationHelper>();
        _script = script;
        _operations = operations;
    }

    public static async Task<ProbeResult> ProbeAsync(DbContext context)
    {
        var provider = context.Database.ProviderName!;
        DialectFor(context);

        var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count == 0) return ProbeResult.Combine([], [], "");
        var applied = (await context.Database.GetAppliedMigrationsAsync()).ToList();

        var assembly = context.GetService<IMigrationsAssembly>();
        var operations = pending
            .SelectMany(id => assembly.CreateMigration(assembly.Migrations[id], provider).UpOperations)
            .ToList();
        var script = context.GetService<IMigrator>().GenerateScript(
            applied.Count == 0 ? Migration.InitialDatabase : applied[^1], pending[^1]);

        return await AnalyzeAsync(context, operations, script, pending);
    }

    /// <summary>The analysis itself, for operations that do not come from a migrations assembly.</summary>
    public static async Task<ProbeResult> AnalyzeAsync(
        DbContext context, IReadOnlyList<MigrationOperation> operations, string script, IReadOnlyList<string> migrations)
    {
        var dialect = DialectFor(context);
        await using var db = new ReadOnlyDb(context.Database.GetDbConnection(), dialect.IsPostgres);
        var prober = new Prober(dialect, db, context, script, operations);
        foreach (var operation in operations)
            await prober.AnalyzeAsync(operation);
        return ProbeResult.Combine(prober._findings, migrations, script);
    }

    private static Dialect DialectFor(DbContext context)
    {
        var provider = context.Database.ProviderName!;
        return provider.EndsWith("SqlServer", StringComparison.Ordinal) ? new SqlServerDialect()
            : provider.EndsWith("PostgreSQL", StringComparison.Ordinal) ? new PostgreSqlDialect()
            : throw new NotSupportedException($"provider {provider} is not supported");
    }

    private async Task AnalyzeAsync(MigrationOperation operation)
    {
        try
        {
            switch (operation)
            {
                case AlterColumnOperation o: await AlterColumnAsync(o); break;
                case AddColumnOperation o: await AddColumnAsync(o); break;
                case DropColumnOperation o: await DropColumnAsync(o); break;
                case DropTableOperation o: await DropTableAsync(o); break;
                case RenameColumnOperation o: await RenameColumnAsync(o); break;
                case RenameTableOperation o: await RenameTableAsync(o); break;
                case CreateTableOperation o: CreateTable(o); break;
                case CreateIndexOperation { IsUnique: true } o:
                    await UniqueAsync(o.Schema, o.Table, o.Columns, o.Filter, o.Name, primaryKey: false); break;
                case AddUniqueConstraintOperation o:
                    await UniqueAsync(o.Schema, o.Table, o.Columns, null, o.Name, primaryKey: false); break;
                case AddPrimaryKeyOperation o:
                    await UniqueAsync(o.Schema, o.Table, o.Columns, null, o.Name, primaryKey: true); break;
                case AddForeignKeyOperation o: await ForeignKeyAsync(o); break;
                case AddCheckConstraintOperation o: await CheckAsync(o); break;

                case CreateIndexOperation or DropIndexOperation or RenameIndexOperation
                    or DropForeignKeyOperation or DropPrimaryKeyOperation or DropUniqueConstraintOperation
                    or DropCheckConstraintOperation or EnsureSchemaOperation or DropSchemaOperation
                    or CreateSequenceOperation or AlterSequenceOperation or DropSequenceOperation
                    or RenameSequenceOperation or RestartSequenceOperation or AlterTableOperation:
                    Add("SCHEMA.ONLY", MigrationOutcome.Safe, 0, $"{Label(operation)} changes no stored value");
                    break;

                case AlterDatabaseOperation o when o.Collation == o.OldDatabase.Collation:
                    Add("SCHEMA.ONLY", MigrationOutcome.Safe, 0, "database options change no stored value");
                    break;

                default:
                    Unknown("UNKNOWN.OPERATION", $"{Label(operation)} is not analysed");
                    break;
            }
        }
        catch (DbException e)
        {
            // Database messages can quote row values, so only the error code is kept.
            var code = e is Microsoft.Data.SqlClient.SqlException s ? s.Number.ToString() : e.SqlState ?? "timeout";
            Unknown("UNKNOWN.QUERY", $"{Label(operation)}: probe query failed ({code})");
        }
        catch (InvalidOperationException e)
        {
            Unknown("UNKNOWN.PROBE", $"{Label(operation)}: {e.Message}");
        }
        catch (Exception e)
        {
            // An operation the rules cannot handle must not take the whole answer down.
            Unknown("UNKNOWN.PROBE", $"{Label(operation)}: analysis failed ({e.GetType().Name})");
        }
    }

    // ---- columns ------------------------------------------------------------------------------

    private async Task AlterColumnAsync(AlterColumnOperation o)
    {
        var table = await TableAsync(o.Schema, o.Table);
        var column = Column(table, o.Name);
        var where = $"{o.Table}.{o.Name}";

        if (o.ComputedColumnSql is not null || o.OldColumn.ComputedColumnSql is not null)
        {
            Unknown("UNKNOWN.COMPUTED", $"{where}: computed columns are not analysed");
            return;
        }
        if (o.Collation != o.OldColumn.Collation)
            Unknown("UNKNOWN.COLLATION", $"{where}: a collation change can change comparisons and code pages");

        var target = TargetType(o);
        var expression = column.Expression;
        var found = _findings.Count;

        // Nullability first: EF Core fills the NULLs before it alters the column.
        if (column.Nullable && !o.IsNullable)
        {
            var nulls = table.Source is null ? 0 : await CountAsync(table, $"{expression} IS NULL");
            var fill = DefaultLiteral(o, target);
            if (fill is not null && ScriptFills(table, o.Name))
            {
                Add("NULL.FILL", nulls > 0 ? MigrationOutcome.SilentDataChange : MigrationOutcome.Safe, nulls,
                    $"{where}: {nulls} NULL value(s) replaced by the default before NOT NULL");
                expression = $"COALESCE({expression}, {fill})";
            }
            else
            {
                Add("NULL.REJECT", nulls > 0 ? MigrationOutcome.LoudFailure : MigrationOutcome.Safe, nulls,
                    $"{where}: {nulls} NULL value(s) in a column that becomes NOT NULL without a fill");
            }
        }

        if (!column.Type.SameAs(target))
        {
            await ConversionAsync(table, where, expression, column.Type, target, o);
            expression = _dialect.Convert(expression, target);
        }

        if (_findings.Count == found)
            Add("SCHEMA.ONLY", MigrationOutcome.Safe, 0, $"{where}: the alteration changes no stored value");
        table.Replace(column, column with { Expression = expression, Type = target, Nullable = o.IsNullable });
    }

    private async Task ConversionAsync(
        ProjectedTable table, string where, string x, SqlType from, SqlType to, AlterColumnOperation o)
    {
        var change = $"{where} {from.Store} -> {to.Store}";

        if (_dialect.IsPostgres && ScriptUsesUsing(table, o.Name))
        {
            Unknown("UNKNOWN.USING", $"{change}: the script converts with its own USING expression");
            return;
        }
        switch (await _dialect.CastAsync(_db, from, to))
        {
            case CastSupport.Rejected:
                Add("CONV.NOCAST", MigrationOutcome.LoudFailure, 0,
                    $"{change}: no automatic cast, the statement fails whatever the data is");
                return;
            case CastSupport.Unknown:
                Unknown("UNKNOWN.CONVERSION", $"{change}: no rule for this pair of types");
                return;
        }
        if (table.Source is null)
        {
            Add("CONV.OK", MigrationOutcome.Safe, 0, $"{change}: the table holds no rows yet");
            return;
        }

        if (from.Family == TypeFamily.String && to.Family == TypeFamily.String)
        {
            if (from.FixedLength && !to.FixedLength) Unknown("UNKNOWN.FIXED", $"{change}: padding of fixed-length values");
            else await ToStringAsync(table, change, x, from, to);
        }
        else if (to.Family == TypeFamily.String)
        {
            // These SQL Server conversions to text drop digits under the default style.
            if (!_dialect.IsPostgres && (from.Family == TypeFamily.Float || from.Name is "datetime" or "smalldatetime" or "money" or "smallmoney"))
                Unknown("UNKNOWN.FORMAT", $"{change}: the text form may lose digits");
            else await ToStringAsync(table, change, x, from, to);
        }
        else if (from.Family == TypeFamily.String)
        {
            await FromStringAsync(table, change, x, from, to);
        }
        else if (from.Family == TypeFamily.Integer && to.Family == TypeFamily.Integer)
        {
            var (min, max) = to.IntegerRange;
            var (fromMin, fromMax) = from.IntegerRange;
            var bad = fromMin >= min && fromMax <= max ? 0 : await CountAsync(table, $"{x} < {min} OR {x} > {max}");
            Loud("NUM.OVERFLOW", "NUM.FIT", bad, $"{change}: {bad} value(s) outside the target range");
        }
        else if (from.Family is TypeFamily.Integer or TypeFamily.Decimal && to.Family is TypeFamily.Integer or TypeFamily.Decimal)
        {
            await ExactNumberAsync(table, change, x, from, to);
        }
        else if (from.Family == TypeFamily.Integer && to.Family == TypeFamily.Boolean)
        {
            var other = await CountAsync(table, $"{x} NOT IN (0, 1)");
            Silent("CONV.LOSSY", "CONV.OK", other, $"{change}: {other} value(s) other than 0 and 1 become 1");
        }
        else if (from.Family == TypeFamily.Boolean && to.Family is TypeFamily.Integer or TypeFamily.Decimal)
        {
            Add("CONV.OK", MigrationOutcome.Safe, 0, $"{change}: every value is kept");
        }
        else if (from.Family is TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Float
                 && to.Family is TypeFamily.Integer or TypeFamily.Decimal or TypeFamily.Float)
        {
            await RoundTripAsync(table, change, x, from, to);
        }
        else if (from.Family == TypeFamily.DateTime && to.Family == TypeFamily.Date)
        {
            var timed = await CountAsync(table, $"{_dialect.Convert(_dialect.Convert(x, to), from)} <> {x}");
            Silent("CONV.LOSSY", "CONV.OK", timed, $"{change}: {timed} value(s) lose their time of day");
        }
        else if (from.Family == TypeFamily.DateTimeOffset && to.Family != TypeFamily.DateTimeOffset && _dialect.IsPostgres)
        {
            Unknown("UNKNOWN.TIMEZONE", $"{change}: the result depends on the session time zone of the migration");
        }
        else if (from.Family == TypeFamily.DateTime && to.Family == TypeFamily.DateTimeOffset && _dialect.IsPostgres)
        {
            Unknown("UNKNOWN.TIMEZONE", $"{change}: the result depends on the session time zone of the migration");
        }
        else if (from.Family == TypeFamily.DateTimeOffset && to.Family is TypeFamily.DateTime or TypeFamily.Date)
        {
            var offset = await CountAsync(table, $"DATEPART(TZoffset, {x}) <> 0");
            Silent("CONV.LOSSY", "CONV.OK", offset, $"{change}: {offset} value(s) lose a non-zero UTC offset");
        }
        else if (from.Family == TypeFamily.Binary && to.Family == TypeFamily.Binary)
        {
            var longer = to.Length is null ? 0 : await CountAsync(table, $"DATALENGTH({x}) > {to.Length}");
            Loud("STR.OVERFLOW", "STR.FIT", longer, $"{change}: {longer} value(s) longer than the new limit");
        }
        else
        {
            await RoundTripAsync(table, change, x, from, to);
        }
    }

    /// <summary>Converting there and back shows which values the target type cannot hold.</summary>
    private async Task RoundTripAsync(ProjectedTable table, string change, string x, SqlType from, SqlType to)
    {
        if (_dialect.IsPostgres && from.Family == TypeFamily.Float && OutOfRange(x, to) is { } outside)
        {
            var over = await CountAsync(table, outside);
            if (over > 0)
            {
                Add("NUM.OVERFLOW", MigrationOutcome.LoudFailure, over, $"{change}: {over} value(s) too large for the target");
                return;
            }
        }

        var converted = _dialect.Convert(x, to);
        // TRY_CONVERT gives NULL where ALTER COLUMN would fail; a PostgreSQL CAST fails the query instead.
        var invalid = _dialect.IsPostgres ? 0 : await CountAsync(table, $"{x} IS NOT NULL AND {converted} IS NULL");
        var lossy = await CountAsync(table, $"{_dialect.Convert(converted, from)} <> {x}");
        if (invalid > 0)
            Add("CONV.INVALID", MigrationOutcome.LoudFailure, invalid, $"{change}: {invalid} value(s) out of range");
        else
            Silent("CONV.LOSSY", "CONV.OK", lossy, $"{change}: {lossy} value(s) change precision");
    }

    /// <summary>True where a float cannot be held by an integer or decimal type once it has been rounded.</summary>
    private static string? OutOfRange(string x, SqlType to)
    {
        if (to.Family == TypeFamily.Integer)
        {
            var (min, max) = to.IntegerRange;
            // Written against max + 1, which a float holds exactly also for bigint.
            return $"round({x}) < {min} OR round({x}) >= {(decimal)max + 1}";
        }
        return to is { Precision: int precision, Scale: int scale }
            ? $"abs({x}) >= 1{new string('0', precision - scale)} - 0.5 / 1{new string('0', scale)}"
            : null;
    }

    private async Task ToStringAsync(ProjectedTable table, string change, string x, SqlType from, SqlType to)
    {
        var unicode = to.Unicode;
        var found = _findings.Count;
        var text = _dialect.AsText(x, unicode);
        var significant = _dialect.Length(_dialect.TrimTrailingSpaces(text), unicode);

        if (to.Length is int limit)
        {
            var over = await CountAsync(table, $"{significant} > {limit}");
            if (over > 0)
                Add("STR.OVERFLOW", MigrationOutcome.LoudFailure, over, $"{change}: {over} value(s) longer than {limit}");

            var trailing = await CountAsync(table, $"{_dialect.Length(text, unicode)} > {limit} AND {significant} <= {limit}");
            if (trailing > 0)
                Add("STR.TRAILING", MigrationOutcome.SilentDataChange, trailing,
                    $"{change}: {trailing} value(s) have trailing spaces cut off");
        }

        if (from is { Family: TypeFamily.String, Unicode: true } && !unicode && _dialect.LosesCharacters(x) is { } lost)
        {
            var replaced = await CountAsync(table, lost);
            if (replaced > 0)
                Add("STR.CODEPAGE", MigrationOutcome.SilentDataChange, replaced,
                    $"{change}: {replaced} value(s) hold characters outside the code page");
        }

        if (to.FixedLength && to.Length is int width)
        {
            var padded = await CountAsync(table, $"{_dialect.Length(text, unicode)} < {width}");
            if (padded > 0)
                Add("STR.PADDING", MigrationOutcome.SilentDataChange, padded, $"{change}: {padded} value(s) get padded with spaces");
        }

        if (_findings.Count == found)
            Add("STR.FIT", MigrationOutcome.Safe, 0, $"{change}: every value fits unchanged");
    }

    /// <summary>Only reached on SQL Server: PostgreSQL has no automatic cast from a string type.</summary>
    private async Task FromStringAsync(ProjectedTable table, string change, string x, SqlType from, SqlType to)
    {
        if (to.Family is TypeFamily.Time or TypeFamily.DateTimeOffset or TypeFamily.Float or TypeFamily.Binary)
        {
            Unknown("UNKNOWN.PARSE", $"{change}: no rule for the values this conversion would alter");
            return;
        }

        var converted = _dialect.Convert(x, to);
        var invalid = await CountAsync(table, $"{x} IS NOT NULL AND {converted} IS NULL");
        if (invalid > 0)
        {
            Add("CONV.INVALID", MigrationOutcome.LoudFailure, invalid, $"{change}: {invalid} value(s) cannot be converted");
            return;
        }

        var trimmed = $"LTRIM(RTRIM({x}))";
        var blank = $"{trimmed} = N''";
        var changed = to.Family switch
        {
            // '007', '+5' and '' convert, but not back to the same text.
            TypeFamily.Integer => $"CONVERT(nvarchar(4000), {converted}) <> {trimmed}",
            TypeFamily.Decimal => $"{blank} OR {trimmed} LIKE N'0[0-9]%' OR {trimmed} LIKE N'-0[0-9]%' " +
                                  $"OR TRY_CONVERT(decimal(38,18), {x}) <> {converted}",
            TypeFamily.Boolean => $"LOWER({trimmed}) NOT IN (N'0', N'1', N'true', N'false')",
            TypeFamily.Date => $"{blank} OR TRY_CONVERT(datetime2(7), {x}) <> CONVERT(datetime2(7), {converted})",
            TypeFamily.DateTime => $"{blank} OR TRY_CONVERT(datetime2(7), {x}) <> CONVERT(datetime2(7), {converted}) " +
                                   $"OR DATEPART(TZoffset, TRY_CONVERT(datetimeoffset(7), {x})) <> 0",
            TypeFamily.Guid => $"DATALENGTH({x}) / {(from.Unicode ? 2 : 1)} > 36",
            _ => null
        };
        if (changed is null)
        {
            Unknown("UNKNOWN.PARSE", $"{change}: no rule for this target type");
            return;
        }
        var altered = await CountAsync(table, $"{x} IS NOT NULL AND ({changed})");
        Silent("CONV.LOSSY", "CONV.OK", altered, $"{change}: {altered} value(s) convert to something that reads differently");
    }

    private async Task ExactNumberAsync(ProjectedTable table, string change, string x, SqlType from, SqlType to)
    {
        var fromScale = from.Family == TypeFamily.Integer ? 0 : from.Scale;
        var number = _dialect.AsNumber(x, fromScale ?? 18);

        string? overflow = null;
        string? lossy;
        if (to.Family == TypeFamily.Integer)
        {
            var (min, max) = to.IntegerRange;
            var whole = _dialect.ToWhole(number);
            overflow = $"{whole} < {min} OR {whole} > {max}";
            lossy = fromScale == 0 ? null : $"{number} <> {_dialect.Round(number, 0)}";
        }
        else if (to.Precision is int precision && to.Scale is int scale)
        {
            var digits = precision - scale;
            var rounds = fromScale is null || fromScale > scale;
            // With more room in front of the point nothing can overflow, even after rounding up.
            if (from.IntegerDigits is not int had || had > digits || (had == digits && rounds))
                overflow = $"ABS({_dialect.Round(number, scale)}) >= 1{new string('0', digits)}";
            lossy = rounds ? $"{_dialect.Round(number, scale)} <> {number}" : null;
        }
        else
        {
            lossy = null; // unconstrained numeric keeps everything
        }

        var over = overflow is null ? 0 : await CountAsync(table, overflow);
        if (over > 0)
        {
            Add("NUM.OVERFLOW", MigrationOutcome.LoudFailure, over, $"{change}: {over} value(s) too large for the target");
            return;
        }
        var rounded = lossy is null ? 0 : await CountAsync(table, lossy);
        Silent("NUM.ROUND", "NUM.FIT", rounded, $"{change}: {rounded} value(s) lose decimal places");
    }

    private async Task AddColumnAsync(AddColumnOperation o)
    {
        var table = await TableAsync(o.Schema, o.Table);
        var type = TargetType(o);
        var fill = DefaultLiteral(o, type);

        if (o.ComputedColumnSql is not null)
        {
            Unknown("UNKNOWN.COMPUTED", $"{o.Table}.{o.Name}: computed columns are not analysed");
        }
        else if (!o.IsNullable && fill is null && !o.IsRowVersion)
        {
            var rows = await CountAsync(table, null);
            Loud("NEWCOL.REQUIRED", "NEWCOL.OK", rows, $"{o.Table}.{o.Name}: required column without a default over {rows} row(s)");
        }
        else
        {
            Add("NEWCOL.OK", MigrationOutcome.Safe, 0, $"{o.Table}.{o.Name}: new column, existing values untouched");
        }

        // SQL Server leaves existing rows NULL in a nullable new column; PostgreSQL applies the default.
        var value = fill is not null && (_dialect.IsPostgres || !o.IsNullable) ? fill : $"CAST(NULL AS {type.Store})";
        table.Columns.Add(new ProjectedColumn(o.Name, value, type, o.IsNullable, ExistsToday: false));
    }

    private async Task DropColumnAsync(DropColumnOperation o)
    {
        var table = await TableAsync(o.Schema, o.Table);
        var column = Column(table, o.Name);
        var values = column.ExistsToday && table.Source is not null
            ? await CountAsync(table, $"{column.Expression} IS NOT NULL")
            : 0;
        var added = _operations.OfType<AddColumnOperation>().Where(a => a.Table == o.Table && a.Schema == o.Schema)
            .Select(a => a.Name).ToList();
        var hint = added.Count > 0 && values > 0 ? $" (if {string.Join(", ", added)} was meant to replace it, the data is not copied)" : "";
        Silent("DROP.DATA", "DROP.EMPTY", values, $"{o.Table}.{o.Name}: dropped column holds {values} value(s){hint}");
        table.Columns.Remove(column);
    }

    private async Task DropTableAsync(DropTableOperation o)
    {
        var table = await TableAsync(o.Schema, o.Name);
        var rows = await CountAsync(table, null);
        Silent("DROP.DATA", "DROP.EMPTY", rows, $"{o.Name}: dropped table holds {rows} row(s)");
        _tables.Remove(table);
    }

    private async Task RenameColumnAsync(RenameColumnOperation o)
    {
        var table = await TableAsync(o.Schema, o.Table);
        var column = Column(table, o.Name);
        table.Replace(column, column with { Name = o.NewName });
        Add("RENAME.KEEP", MigrationOutcome.Safe, 0,
            $"{o.Table}.{o.Name} -> {o.NewName}: rename keeps the values (whether the pairing is intended is not checked)");
    }

    private async Task RenameTableAsync(RenameTableOperation o)
    {
        var table = await TableAsync(o.Schema, o.Name);
        table.Name = o.NewName ?? table.Name;
        table.Schema = o.NewSchema ?? table.Schema;
        Add("RENAME.KEEP", MigrationOutcome.Safe, 0, $"{o.Name} -> {table.Name}: rename keeps the rows");
    }

    private void CreateTable(CreateTableOperation o)
    {
        var table = new ProjectedTable { Schema = o.Schema, Name = o.Name, Source = null };
        foreach (var c in o.Columns)
            table.Columns.Add(new ProjectedColumn(c.Name, "NULL", TargetType(c), c.IsNullable, ExistsToday: false));
        _tables.Add(table);
        Add("SCHEMA.ONLY", MigrationOutcome.Safe, 0, $"{o.Name}: new table");
    }

    // ---- constraints ---------------------------------------------------------------------------

    private async Task UniqueAsync(
        string? schema, string name, string[] columns, string? filter, string constraint, bool primaryKey)
    {
        var table = await TableAsync(schema, name);
        var keys = columns.Select(c => _dialect.Quote(Column(table, c).Name)).ToList();
        var list = string.Join(", ", keys);
        var projected = $"({table.Select(_dialect)}) AS p";

        if (primaryKey)
        {
            var nulls = await _db.CountAsync(
                $"SELECT COUNT(*) FROM {projected} WHERE {string.Join(" OR ", keys.Select(k => k + " IS NULL"))}");
            if (nulls > 0)
                Add("PK.NULL", MigrationOutcome.LoudFailure, nulls, $"{constraint}: {nulls} row(s) with NULL in a key column");
        }

        var conditions = new List<string>();
        if (filter is not null) conditions.Add($"({filter})");
        // PostgreSQL treats NULLs as distinct; SQL Server treats them as equal.
        if (_dialect.IsPostgres) conditions.AddRange(keys.Select(k => k + " IS NOT NULL"));
        var where = conditions.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conditions);

        var duplicates = await _db.CountAsync(
            $"SELECT {_dialect.SumOfGroupSizes} FROM (SELECT COUNT(*) AS c FROM {projected}{where} " +
            $"GROUP BY {list} HAVING COUNT(*) > 1) AS g");
        Loud("UNIQUE.DUP", "UNIQUE.OK", duplicates, $"{constraint}: {duplicates} row(s) share a key value");
    }

    private async Task ForeignKeyAsync(AddForeignKeyOperation o)
    {
        var child = await TableAsync(o.Schema, o.Table);
        var parent = await TableAsync(o.PrincipalSchema, o.PrincipalTable);
        if (o.PrincipalColumns is null)
        {
            Unknown("UNKNOWN.PRINCIPAL", $"{o.Name}: principal columns are not named");
            return;
        }

        var childKeys = o.Columns.Select(c => "c." + _dialect.Quote(Column(child, c).Name)).ToList();
        var parentKeys = o.PrincipalColumns.Select(c => "p." + _dialect.Quote(Column(parent, c).Name)).ToList();
        var match = string.Join(" AND ", parentKeys.Zip(childKeys, (p, c) => $"{p} = {c}"));
        var present = string.Join(" AND ", childKeys.Select(k => k + " IS NOT NULL"));

        var orphans = await _db.CountAsync(
            $"SELECT COUNT(*) FROM ({child.Select(_dialect)}) AS c WHERE {present} " +
            $"AND NOT EXISTS (SELECT 1 FROM ({parent.Select(_dialect)}) AS p WHERE {match})");
        Loud("FK.ORPHAN", "FK.OK", orphans, $"{o.Name}: {orphans} row(s) without a matching {o.PrincipalTable} row");
    }

    private async Task CheckAsync(AddCheckConstraintOperation o)
    {
        var table = await TableAsync(o.Schema, o.Table);
        // NOT (expr) keeps only FALSE rows: a check constraint accepts TRUE and UNKNOWN.
        var bad = await _db.CountAsync($"SELECT COUNT(*) FROM ({table.Select(_dialect)}) AS p WHERE NOT ({o.Sql})");
        Loud("CHECK.VIOLATION", "CHECK.OK", bad, $"{o.Name}: {bad} row(s) break the check");
    }

    // ---- helpers -------------------------------------------------------------------------------

    private async Task<ProjectedTable> TableAsync(string? schema, string name)
    {
        var known = _tables.FirstOrDefault(t => t.Name == name && t.Schema == schema);
        if (known is not null) return known;

        var columns = await _dialect.ColumnsAsync(_db, schema, name)
                      ?? throw new InvalidOperationException($"table {name} was not found in the database");
        var table = new ProjectedTable { Schema = schema, Name = name, Source = _dialect.Table(schema, name) };
        table.Columns.AddRange(columns.Select(c =>
            new ProjectedColumn(c.Name, _dialect.Quote(c.Name), c.Type, c.Nullable, ExistsToday: true)));
        _tables.Add(table);
        return table;
    }

    private static ProjectedColumn Column(ProjectedTable table, string name) =>
        table.Find(name) ?? throw new InvalidOperationException($"column {table.Name}.{name} was not found");

    private Task<long> CountAsync(ProjectedTable table, string? condition) => table.Source is null
        ? Task.FromResult(0L)
        : _db.CountAsync($"SELECT COUNT(*) FROM {table.Source}" + (condition is null ? "" : $" WHERE {condition}"));

    private SqlType TargetType(ColumnOperation o)
    {
        var store = o.ColumnType ?? _types.FindMapping(
            o.ClrType, null, keyOrIndex: false, unicode: o.IsUnicode, size: o.MaxLength, rowVersion: o.IsRowVersion,
            fixedLength: o.IsFixedLength, precision: o.Precision, scale: o.Scale)?.StoreType;
        return store is null
            ? throw new InvalidOperationException($"no store type for column {o.Name}")
            : SqlType.Parse(store);
    }

    private string? DefaultLiteral(ColumnOperation o, SqlType type)
    {
        if (o.DefaultValueSql is not null) return $"({o.DefaultValueSql})";
        if (o.DefaultValue is null) return null;
        var mapping = _types.FindMapping(o.DefaultValue.GetType(), type.Store)
                      ?? _types.FindMapping(o.DefaultValue.GetType());
        return mapping?.GenerateSqlLiteral(o.DefaultValue)
               ?? throw new InvalidOperationException($"no literal for the default of {o.Name}");
    }

    /// <summary>Whether the generated script really overwrites NULLs before altering the column.</summary>
    private bool ScriptFills(ProjectedTable table, string column) => ScriptNames(table).Any(t =>
        _script.Contains($"UPDATE {t} SET {_sql.DelimitIdentifier(column)} =", StringComparison.OrdinalIgnoreCase));

    private bool ScriptUsesUsing(ProjectedTable table, string column) => _script
        .Split(';')
        .Any(s => s.Contains($"ALTER COLUMN {_sql.DelimitIdentifier(column)} TYPE", StringComparison.OrdinalIgnoreCase)
                  && ScriptNames(table).Any(t => s.Contains($"ALTER TABLE {t} ", StringComparison.OrdinalIgnoreCase))
                  && s.Contains(" USING ", StringComparison.OrdinalIgnoreCase));

    private IEnumerable<string> ScriptNames(ProjectedTable table) =>
        [_sql.DelimitIdentifier(table.Name, table.Schema)];

    private void Add(string rule, MigrationOutcome outcome, long rows, string reason) =>
        _findings.Add(new Finding(rule, outcome, outcome == MigrationOutcome.Safe ? 0 : rows, reason));

    private void Loud(string rule, string cleanRule, long rows, string reason) =>
        Add(rows > 0 ? rule : cleanRule, rows > 0 ? MigrationOutcome.LoudFailure : MigrationOutcome.Safe, rows, reason);

    private void Silent(string rule, string cleanRule, long rows, string reason) =>
        Add(rows > 0 ? rule : cleanRule, rows > 0 ? MigrationOutcome.SilentDataChange : MigrationOutcome.Safe, rows, reason);

    private void Unknown(string rule, string reason) =>
        _findings.Add(new Finding(rule, MigrationOutcome.Unknown, null, reason));

    private static string Label(MigrationOperation operation) =>
        operation.GetType().Name.Replace("Operation", "");
}
