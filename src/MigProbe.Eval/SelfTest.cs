using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using MigProbe;
using MigProbe.Engine;

namespace MigProbe.Eval;

/// <summary>
/// Cases written from general database behaviour for the rules the development scenarios do not reach.
/// No outcome is written down: the truth is what the engine does when the generated SQL is run.
/// Reads no scenario file.
/// </summary>
public static class SelfTest
{
    private sealed record Column(string Name, string SqlServer, string Postgres, bool Nullable = true);

    private sealed record Table(string Name, Column[] Columns, string?[][] Rows);

    private sealed record Case(string Name, Table[] Tables, Func<bool, MigrationOperation[]> Operations)
    {
        public Dictionary<string, string> ColumnMap { get; init; } = [];
        public Dictionary<string, string> TableMap { get; init; } = [];
    }

    public static async Task<int> RunAsync(string folder)
    {
        var report = new StringBuilder();
        report.AppendLine("# MigProbe self-test").AppendLine();
        report.AppendLine("Hand-made cases for rules the development scenarios do not reach. " +
                          "Truth is the observed effect of running the SQL. Not part of the benchmark.").AppendLine();
        report.AppendLine("| Case | Provider | Predicted (rows) | Observed (rows) | Agrees | Rule |");
        report.AppendLine("|---|---|---|---|---|---|");
        int total = 0, agree = 0, unknown = 0;

        foreach (var provider in new[] { Connections.SqlServer, Connections.PostgreSql })
        {
            var database = new Database(provider, "migprobe_selftest");
            foreach (var test in Cases())
            {
                await database.RecreateAsync();
                var (verdict, predicted, rule, observed, changed) = await RunCaseAsync(provider, database, test);
                // Offending rows of a failed statement cannot be observed, so rows are compared only when it runs.
                var ok = verdict == observed && (changed is null || predicted == changed);
                total++;
                if (ok) agree++;
                if (verdict == "Unknown") unknown++;
                report.AppendLine($"| {test.Name} | {provider} | {verdict} ({predicted}) | {observed} ({changed}) | {(ok ? "yes" : "**no**")} | {rule} |");
                if (!ok) Console.WriteLine($"{provider,-10} {test.Name}: predicted {verdict} ({predicted}), observed {observed} ({changed}) {rule}");
            }
            await database.DropAsync();
        }

        report.AppendLine().AppendLine($"{agree} of {total} agree; {unknown} Unknown (counted as not agreeing).");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "selftest.md"), report.ToString());
        Console.WriteLine($"{agree}/{total} agree, {unknown} Unknown");
        return 0;
    }

    private static async Task<(string, long?, string, string, long?)> RunCaseAsync(string provider, Database database, Case test)
    {
        var pg = provider == Connections.PostgreSql;
        string Q(string name) => pg ? $"\"{name}\"" : $"[{name}]";

        foreach (var table in test.Tables)
        {
            var columns = table.Columns.Select(c => $"{Q(c.Name)} {(pg ? c.Postgres : c.SqlServer)} {(c.Nullable ? "NULL" : "NOT NULL")}");
            await database.ExecuteAsync(
                $"CREATE TABLE {Q(table.Name)} ({Q("Id")} int NOT NULL PRIMARY KEY, {string.Join(", ", columns)})");
            await database.SeedAsync([new SeedTable(table.Name, table.Rows.Select(row =>
                new SeedRow(table.Columns.Select((c, i) => (c.Name, Value: row[i])).ToDictionary(x => x.Name, x => x.Value))).ToList())]);
        }

        var names = test.Tables.Select(t => t.Name).ToList();
        var before = await database.SnapshotAsync(names);
        var operations = test.Operations(pg);

        var builder = new DbContextOptionsBuilder<DbContext>();
        if (pg) builder.UseNpgsql(database.ConnectionString);
        else builder.UseSqlServer(database.ConnectionString);
        await using var context = new DbContext(builder.Options);

        var commands = context.GetService<IMigrationsSqlGenerator>()
            .Generate(operations, context.GetService<IDesignTimeModel>().Model).Select(c => c.CommandText).ToList();
        var result = await Prober.AnalyzeAsync(context, operations, string.Join("\n", commands), ["selftest"]);

        string observed;
        long? changed = null;
        try
        {
            await using (var transaction = await context.Database.BeginTransactionAsync())
            {
                foreach (var command in commands) await context.Database.ExecuteSqlRawAsync(command.Replace("{", "{{").Replace("}", "}}"));
                await transaction.CommitAsync();
            }
            changed = await database.ChangedRowsAsync(before, test.ColumnMap, test.TableMap);
            observed = changed == 0 ? "Safe" : "SilentDataChange";
        }
        catch (DbException)
        {
            observed = "LoudFailure";
        }
        return (result.Verdict.ToString(), result.PredictedRows, result.Rule, observed, changed);
    }

    // ---- cases ---------------------------------------------------------------------------------

    private static Table T(string name, Column[] columns, params string?[][] rows) => new(name, columns, rows);

    private static string?[][] Values(params string?[] values) => values.Select(v => new[] { v }).ToArray();

    /// <summary>One table T with one column V whose type changes.</summary>
    private static Case Alter(string name, (string SqlServer, string Postgres) from, (string SqlServer, string Postgres) to,
        params string?[] values) => new(name,
        [new Table("T", [new Column("V", from.SqlServer, from.Postgres)], Values(values))],
        pg => [Change(pg ? from.Postgres : from.SqlServer, pg ? to.Postgres : to.SqlServer)]);

    private static AlterColumnOperation Change(
        string from, string to, bool wasNullable = true, bool nullable = true, object? fill = null, string column = "V") => new()
    {
        Table = "T", Name = column, ClrType = fill?.GetType() ?? typeof(string), ColumnType = to,
        IsNullable = nullable, DefaultValue = fill,
        OldColumn = new AddColumnOperation { ClrType = typeof(string), ColumnType = from, IsNullable = wasNullable }
    };

    private static CreateIndexOperation Unique(params string[] columns) =>
        new() { Table = "T", Name = "IX_T", Columns = columns, IsUnique = true };

    private static AddColumnOperation Add(string name, string type, bool nullable, object? value = null) =>
        new() { Table = "T", Name = name, ClrType = typeof(int), ColumnType = type, IsNullable = nullable, DefaultValue = value };

    private static IEnumerable<Case> Cases()
    {
        var str = ("nvarchar(50)", "character varying(50)");
        var str10 = ("nvarchar(10)", "character varying(10)");
        var num = ("int", "integer");
        var big = ("bigint", "bigint");
        var money = ("decimal(10,2)", "numeric(10,2)");
        var flag = ("bit", "boolean");
        var stamp = ("datetime2(7)", "timestamp(6) without time zone");
        var day = ("date", "date");
        Column S(string name = "V") => new(name, "nvarchar(50)", "character varying(50)");
        Column I(string name = "V", bool nullable = true) => new(name, "int", "integer", nullable);

        // Strings
        yield return Alter("narrow, overflow and trailing spaces", str, str10, "abcdefghijk", "ab          ", "ok");
        yield return Alter("unbounded to bounded", ("nvarchar(max)", "text"), str10, new string('x', 40), "short");
        yield return Alter("string to fixed length", str, ("nchar(10)", "character(10)"), "ab", "abcdefghij");

        // Numbers
        yield return Alter("bigint to int out of range", big, num, "3000000000", "5");
        yield return Alter("int to smallint in range", num, ("smallint", "smallint"), "100", "-100");
        yield return Alter("decimal to int with fractions", money, num, "1.50", "2.00", "-3.25");
        yield return Alter("int to short decimal overflow", num, ("decimal(4,0)", "numeric(4,0)"), "12345", "12");
        yield return Alter("overflow only after rounding", ("decimal(6,3)", "numeric(6,3)"), ("decimal(4,2)", "numeric(4,2)"), "99.995", "1.000");
        yield return Alter("int to boolean", num, flag, "0", "1", "5");
        yield return Alter("boolean to int", flag, num, "1", "0");
        yield return Alter("float to decimal", ("float", "double precision"), money, "1.005001", "2.5", "3");
        yield return Alter("decimal to real", ("decimal(18,6)", "numeric(18,6)"), ("real", "real"), "123456.789012", "1.5");
        yield return Alter("float to int overflow", ("float", "double precision"), num, "1e12", "4");

        // From strings
        yield return Alter("string to decimal", str, money, "1.005", "007", "1.50", "12");
        yield return Alter("string to decimal, clean", str, money, "1.5", "12", "-3.25");
        yield return Alter("string to int with blank and zeros", str, num, "", "007", "42");
        yield return Alter("string to date with time", str, day, "2024-03-05 13:30:00", "2024-03-05");
        yield return Alter("string to timestamp", str, stamp, "2024-03-05 13:30:00", "2024-03-06");
        yield return Alter("string to boolean", str, flag, "2", "1", "true");
        yield return Alter("string to uuid, invalid", str, ("uniqueidentifier", "uuid"), "not-a-guid", "6f9619ff-8b86-d011-b42d-00c04fc964ff");

        // To strings
        yield return Alter("int to short string", num, ("nvarchar(3)", "character varying(3)"), "12345", "7");
        yield return Alter("decimal to string", money, str, "1.50", "-3.25");

        // Dates
        yield return Alter("timestamp to date", stamp, day, "2024-03-05 13:30:00", "2024-03-05 00:00:00");
        yield return Alter("date to timestamp", day, stamp, "2024-03-05");
        yield return Alter("timestamp precision lowered", stamp, ("datetime2(0)", "timestamp(0) without time zone"), "2024-03-05 13:30:00.75", "2024-03-05 13:30:00");
        yield return Alter("zoned timestamp to plain", ("datetimeoffset(7)", "timestamp(6) with time zone"), stamp, "2024-03-05 13:30:00+05:30");

        // Nullability and new columns
        yield return new Case("string NOT NULL with default", [T("T", [S()], ["a"], [null], [null])],
            pg => [Change(pg ? str.Item2 : str.Item1, pg ? str.Item2 : str.Item1, nullable: false, fill: "none")]);
        yield return new Case("NOT NULL over no NULLs", [T("T", [I()], ["1"])],
            pg => [Change(pg ? num.Item2 : num.Item1, pg ? num.Item2 : num.Item1, nullable: false)]);
        yield return new Case("required column without default", [T("T", [I()], ["1"])], pg => [Add("W", pg ? "integer" : "int", false)]);
        yield return new Case("required column without default, empty table", [T("T", [I()])], pg => [Add("W", pg ? "integer" : "int", false)]);
        yield return new Case("required column with default", [T("T", [I()], ["1"])], pg => [Add("W", pg ? "integer" : "int", false, 0)]);
        yield return new Case("unique over new nullable column", [T("T", [I()], ["1"], ["2"])], pg => [Add("W", pg ? "integer" : "int", true), Unique("W")]);
        yield return new Case("unique over new defaulted column", [T("T", [I()], ["1"], ["2"])], pg => [Add("W", pg ? "integer" : "int", false, 7), Unique("W")]);

        // Constraints
        yield return new Case("composite unique with NULLs", [T("T", [I("A"), I("B")], ["1", null], ["1", null])], _ => [Unique("A", "B")]);
        yield return new Case("unique, case only differs", [T("T", [S()], ["abc"], ["ABC"])], _ => [Unique("V")]);
        yield return new Case("unique, trailing space only differs", [T("T", [S()], ["a"], ["a "])], _ => [Unique("V")]);
        yield return new Case("unique constraint", [T("T", [I()], ["1"], ["1"], ["2"])],
            _ => [new AddUniqueConstraintOperation { Table = "T", Name = "UQ_T", Columns = ["V"] }]);
        yield return new Case("foreign key with NULL reference",
            [T("P", [I("K")], ["1"]), T("T", [I("R")], [null], ["1"])], _ => [ForeignKey("R", "P")]);
        yield return new Case("foreign key to a new table", [T("T", [I("R")], ["1"], [null])], pg =>
        [
            new CreateTableOperation
            {
                Name = "N",
                Columns = { new AddColumnOperation { Table = "N", Name = "Id", ClrType = typeof(int), ColumnType = pg ? "integer" : "int" } },
                PrimaryKey = new AddPrimaryKeyOperation { Table = "N", Name = "PK_N", Columns = ["Id"] }
            },
            ForeignKey("R", "N")
        ]);
        yield return new Case("check over NULL", [T("T", [I()], [null], ["5"])],
            pg => [new AddCheckConstraintOperation { Table = "T", Name = "CK", Sql = pg ? "\"V\" > 0" : "[V] > 0" }]);
        yield return new Case("check on a renamed column", [T("T", [I()], ["-1"], ["5"])], pg =>
        [
            new RenameColumnOperation { Table = "T", Name = "V", NewName = "W" },
            new AddCheckConstraintOperation { Table = "T", Name = "CK", Sql = pg ? "\"W\" > 0" : "[W] > 0" }
        ]) { ColumnMap = new() { ["T.V"] = "T.W" } };
        yield return new Case("rounding creates duplicates", [T("T", [new Column("V", "decimal(10,3)", "numeric(10,3)")], ["1.001"], ["1.002"])],
            pg => [Change(pg ? "numeric(10,3)" : "decimal(10,3)", pg ? "numeric(10,2)" : "decimal(10,2)"), Unique("V")]);
        yield return new Case("NULL fill creates duplicates", [T("T", [I()], [null], ["0"])],
            pg => [Change(pg ? "integer" : "int", pg ? "integer" : "int", nullable: false, fill: 0), Unique("V")]);

        // Removal and renaming
        yield return new Case("drop table with rows", [T("T", [I()], ["1"], ["2"])], _ => [new DropTableOperation { Name = "T" }]);
        yield return new Case("drop empty table", [T("T", [I()])], _ => [new DropTableOperation { Name = "T" }]);
        yield return new Case("rename table", [T("T", [I()], ["1"])], _ => [new RenameTableOperation { Name = "T", NewName = "U" }])
            { TableMap = new() { ["T"] = "U" } };
        yield return new Case("drop column of empty strings", [T("T", [S(), I("K")], ["", "1"])], _ => [new DropColumnOperation { Table = "T", Name = "V" }]);
        yield return new Case("raw SQL", [T("T", [I()], ["1"])], pg => [new SqlOperation { Sql = pg ? "UPDATE \"T\" SET \"V\" = 2" : "UPDATE [T] SET [V] = 2" }]);
    }

    private static AddForeignKeyOperation ForeignKey(string column, string principal) => new()
    {
        Table = "T", Name = "FK_T", Columns = [column], PrincipalTable = principal,
        PrincipalColumns = ["Id"]
    };
}
