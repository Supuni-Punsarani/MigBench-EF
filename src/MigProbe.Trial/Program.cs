using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;

// MigProbe.Trial: a dress rehearsal of a SQL script on a COPY of a database.
//
//   trial --provider SqlServer|PostgreSql --connection-env <VAR> --script <file> --out <json>
//
// It reads every table, runs the script inside ONE transaction, reads every table again, compares the values,
// and ALWAYS rolls the transaction back. It is a measurement, not a prediction, and it uses none of MigProbe's
// rules. Because it runs the script, it must only be pointed at a copy of the database, never at production.
// Exit codes: 0 Safe, 10 SilentDataChange, 20 LoudFailure, 40 refused (script not allowed), 2 error.

const int MaxRowsPerTable = 200_000;
const long MaxRowsTotal = 1_000_000;

var json = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var options = new Dictionary<string, string>();
for (var i = 0; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];

try
{
    var provider = options.GetValueOrDefault("--provider") ?? throw new ArgumentException("--provider is required");
    var pg = provider == "PostgreSql";
    if (!pg && provider != "SqlServer") throw new ArgumentException("provider must be SqlServer or PostgreSql");
    var connectionString = Environment.GetEnvironmentVariable(options.GetValueOrDefault("--connection-env") ?? "") ?? "";
    if (string.IsNullOrWhiteSpace(connectionString)) throw new ArgumentException("the connection string is empty");
    var scriptText = File.ReadAllText(options.GetValueOrDefault("--script") ?? throw new ArgumentException("--script is required"));
    var outFile = options.GetValueOrDefault("--out") ?? throw new ArgumentException("--out is required");

    var refusal = Refuse(scriptText);
    if (refusal is not null)
    {
        File.WriteAllText(outFile, JsonSerializer.Serialize(new { verdict = "Refused", refusal, provider }, json));
        return 40;
    }

    var ignored = new List<string>();
    var batches = Prepare(scriptText, pg, ignored);
    if (batches.Count == 0) throw new ArgumentException("the script contains no statements");

    var clock = Stopwatch.StartNew();
    await using DbConnection db = pg ? new NpgsqlConnection(connectionString) : new SqlConnection(connectionString);
    await db.OpenAsync();

    var before = await Snapshot(db, null, pg);
    string? errorCode = null, errorMessage = null, failedAt = null;
    Dictionary<string, Table>? after = null;

    await using (var tx = await db.BeginTransactionAsync())
    {
        try
        {
            foreach (var (batch, n) in batches.Select((b, n) => (b, n)))
            {
                try
                {
                    await using var cmd = db.CreateCommand();
                    cmd.Transaction = tx; cmd.CommandText = batch; cmd.CommandTimeout = 300;
                    await cmd.ExecuteNonQueryAsync();
                }
                catch (DbException e)
                {
                    errorCode = e is SqlException s ? $"SQL Server {s.Number}" : $"PostgreSQL {(e as PostgresException)?.SqlState ?? "?"}";
                    errorMessage = Scrub(e.Message);
                    failedAt = $"statement {n + 1} of {batches.Count}: " + Preview(batch);
                    break;
                }
            }
            if (errorCode is null) after = await Snapshot(db, tx, pg);
        }
        finally
        {
            try { await tx.RollbackAsync(); } catch { /* the connection is closed below, which also rolls back */ }
        }
    }

    // Prove the copy is as it was: same tables, same columns, same row counts.
    var verify = await Snapshot(db, null, pg, countOnly: true);
    var rolledBack = Same(before, verify);
    clock.Stop();

    var perTable = new List<object>();
    long changed = 0;
    object? schema = null;
    var skipped = before.Values.Where(t => t.Skipped).Select(t => $"{t.Name} ({t.RowCount:N0} rows, too large to compare)").ToList();
    if (after is not null)
    {
        var counts = Compare(before, after);
        foreach (var (name, n) in counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key))
        {
            changed += n;
            perTable.Add(new { table = name, rowsChanged = n, rowsBefore = before[name].RowCount });
        }
        schema = SchemaDiff(before, after);
    }

    var verdict = errorCode is not null ? "LoudFailure" : changed > 0 ? "SilentDataChange" : "Safe";
    File.WriteAllText(outFile, JsonSerializer.Serialize(new
    {
        verdict,
        rows = changed,
        provider,
        database = db.Database,
        statements = batches.Count,
        error = errorCode is null ? null : new { code = errorCode, message = errorMessage, failedAt, hint = Hint(errorCode) },
        tables = perTable,
        schema,
        skipped,
        ignoredStatements = ignored,
        rolledBack,
        milliseconds = clock.ElapsedMilliseconds,
        checkedAt = DateTime.Now
    }, json));
    return verdict switch { "Safe" => 0, "SilentDataChange" => 10, _ => 20 };
}
catch (Exception e)
{
    Console.Error.WriteLine($"{e.GetType().Name}: {Scrub(e.Message)}");
    return 2;
}

// ---------------------------------------------------------------------------------------------------

static string? Refuse(string script)
{
    var checks = new (string Pattern, string Why)[]
    {
        (@"\b(create|drop|alter)\s+database\b", "it creates, drops or alters a whole database"),
        (@"\b(backup|restore)\s+(database|log)\b", "it backs up or restores a database"),
        (@"\bxp_cmdshell\b|\bsp_configure\b|\bshutdown\b", "it runs operating-system or server-level commands"),
        (@"\bcopy\b[^;]{0,300}\bprogram\b", "it runs a program on the server"),
        (@"\balter\s+system\b|\bcreate\s+(tablespace|extension)\b|\bdrop\s+(login|role|tablespace)\b", "it changes the server, not the data"),
        (@"\bcreate\s+(unique\s+)?index\s+concurrently\b|\bvacuum\b", "it cannot run inside a transaction, so it could not be rolled back"),
        (@"\bdblink\b|\bopenrowset\b|\bopendatasource\b|\blinked\s+server\b", "it reaches other servers")
    };
    var stripped = Regex.Replace(Regex.Replace(script, @"--[^\r\n]*", ""), @"/\*.*?\*/", "", RegexOptions.Singleline);
    foreach (var (pattern, why) in checks)
        if (Regex.IsMatch(stripped, pattern, RegexOptions.IgnoreCase)) return "A rehearsal cannot run this script: " + why + ".";
    return null;
}

// Splits SQL Server scripts at GO, and removes transaction statements: the rehearsal supplies the one transaction
// and rolls it back, so a COMMIT in the script must never reach the database.
static List<string> Prepare(string script, bool pg, List<string> ignored)
{
    var control = pg
        ? new Regex(@"^\s*(START\s+TRANSACTION|BEGIN(\s+TRANSACTION)?|COMMIT(\s+TRANSACTION|\s+WORK)?|ROLLBACK(\s+TRANSACTION|\s+WORK)?)\s*;\s*$", RegexOptions.IgnoreCase)
        : new Regex(@"^\s*(BEGIN\s+TRAN(SACTION)?|COMMIT(\s+TRAN(SACTION)?|\s+WORK)?|ROLLBACK(\s+TRAN(SACTION)?|\s+WORK)?)\s*;?\s*$", RegexOptions.IgnoreCase);
    var kept = new List<string>();
    foreach (var line in script.Replace("\r\n", "\n").Split('\n'))
    {
        if (control.IsMatch(line)) { ignored.Add(line.Trim()); continue; }
        kept.Add(line);
    }
    var text = string.Join("\n", kept);
    if (pg) return string.IsNullOrWhiteSpace(text) ? [] : [text];
    return Regex.Split(text, @"^\s*GO(?:\s+\d+)?\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
        .Select(b => b.Trim()).Where(b => b.Length > 0).ToList();
}

static string Preview(string batch)
{
    var one = Regex.Replace(batch.Trim(), @"\s+", " ");
    return one.Length > 160 ? one[..160] + "..." : one;
}

static string Scrub(string message) => Regex.Replace(message, @"(?i)\b(password|pwd)\s*=\s*[^;\s]+", "$1=***");

static string Hint(string code) => code switch
{
    "SQL Server 515" or "PostgreSQL 23502" => "A NULL went into a column that cannot hold one. Fill the NULLs first, or keep the column nullable.",
    "SQL Server 2628" or "SQL Server 8152" or "PostgreSQL 22001" => "A value is longer than the new column length. Shorten or move the long values first.",
    "SQL Server 2601" or "SQL Server 2627" or "SQL Server 1505" or "PostgreSQL 23505" => "Two rows hold the same value, so a unique rule cannot be created. Remove or change the duplicates first.",
    "SQL Server 547" or "PostgreSQL 23503" => "Some rows point to a row that does not exist (or still exist). Fix those rows before adding or dropping the link.",
    "SQL Server 245" or "SQL Server 8114" or "SQL Server 8115" or "SQL Server 241" or "PostgreSQL 22P02" or "PostgreSQL 42804" or "PostgreSQL 22003" =>
        "A value cannot be converted to the new type. Look for text that is not a number or date, or a number that is too large, and fix it first.",
    "SQL Server 1919" => "SQL Server cannot index a column of this type or length. Give the column a fixed length, or index a shorter column.",
    "SQL Server 2714" or "PostgreSQL 42P07" or "PostgreSQL 42701" => "Something with this name already exists. The script may already have been applied to this copy.",
    "SQL Server 208" or "SQL Server 207" or "PostgreSQL 42P01" or "PostgreSQL 42703" => "The script names a table or column that this copy does not have. Is it the right copy for this script?",
    _ => "Read the message above, fix what it names, and rehearse again."
};

static string Canonical(object v) => v switch
{
    decimal d => (d / 1.0000000000000000000000000000m).ToString("G29", CultureInfo.InvariantCulture),
    double d => double.IsFinite(d) && d == Math.Floor(d) && Math.Abs(d) < 1e15 ? d.ToString("0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
    float f => Canonical((double)f),
    byte[] b => Convert.ToHexString(b),
    DateTime t => t.ToString("O", CultureInfo.InvariantCulture),
    bool b => b ? "1" : "0",
    _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
};

static async Task<Dictionary<string, Table>> Snapshot(DbConnection db, DbTransaction? tx, bool pg, bool countOnly = false)
{
    async Task<List<string[]>> Rows(string sql)
    {
        var list = new List<string[]>();
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx; cmd.CommandText = sql; cmd.CommandTimeout = 300;
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) list.Add(Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "").ToArray());
        return list;
    }

    var names = await Rows(pg
        ? "SELECT table_schema, table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog','information_schema') AND table_name <> '__EFMigrationsHistory' ORDER BY 1, 2"
        : "SELECT s.name, t.name FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE t.is_ms_shipped = 0 AND t.name <> '__EFMigrationsHistory' ORDER BY 1, 2");
    var keys = (await Rows(pg
        ? "SELECT kcu.table_schema, kcu.table_name, kcu.column_name FROM information_schema.table_constraints tc JOIN information_schema.key_column_usage kcu ON kcu.constraint_name = tc.constraint_name AND kcu.table_schema = tc.table_schema WHERE tc.constraint_type = 'PRIMARY KEY' ORDER BY kcu.table_schema, kcu.table_name, kcu.ordinal_position"
        : "SELECT s.name, t.name, c.name FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE i.is_primary_key = 1 ORDER BY s.name, t.name, ic.key_ordinal"))
        .GroupBy(k => k[0] + "." + k[1]).ToDictionary(g => g.Key, g => g.Select(k => k[2]).ToList());

    string Q(string x) => pg ? "\"" + x.Replace("\"", "\"\"") + "\"" : "[" + x.Replace("]", "]]") + "]";
    var result = new Dictionary<string, Table>();
    long total = 0;
    foreach (var n in names)
    {
        var full = n[0] + "." + n[1];
        var table = new Table(full, keys.GetValueOrDefault(full) ?? []);
        var count = Convert.ToInt64((await Rows($"SELECT COUNT(*) FROM {Q(n[0])}.{Q(n[1])}"))[0][0], CultureInfo.InvariantCulture);
        table.RowCount = count;
        if (count > MaxRowsPerTable || total + count > MaxRowsTotal) { table.Skipped = true; result[full] = table; continue; }
        total += count;
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx; cmd.CommandText = $"SELECT * FROM {Q(n[0])}.{Q(n[1])}"; cmd.CommandTimeout = 300;
        await using var reader = await cmd.ExecuteReaderAsync();
        table.Columns.AddRange(Enumerable.Range(0, reader.FieldCount).Select(reader.GetName));
        if (!countOnly)
            while (await reader.ReadAsync())
            {
                var row = new string?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    if (reader.IsDBNull(i)) continue;
                    try { row[i] = Canonical(reader.GetValue(i)); } catch { row[i] = "?"; }
                }
                table.Rows.Add(row);
            }
        result[full] = table;
    }
    return result;
}

static bool Same(Dictionary<string, Table> a, Dictionary<string, Table> b) =>
    a.Count == b.Count && a.All(t => b.TryGetValue(t.Key, out var o) && o.RowCount == t.Value.RowCount && o.Columns.SequenceEqual(t.Value.Columns));

static Dictionary<string, long> Compare(Dictionary<string, Table> before, Dictionary<string, Table> after)
{
    var result = new Dictionary<string, long>();
    var added = after.Where(t => !before.ContainsKey(t.Key)).Select(t => t.Value).ToList();
    foreach (var (name, b) in before)
    {
        if (b.Skipped) continue;
        // A renamed table: the only table that did not exist before.
        var a = after.GetValueOrDefault(name) ?? (added.Count == 1 ? added[0] : null);
        if (a is { Skipped: true }) continue;
        long changed = 0;
        var keyed = a is not null && b.Key.Count > 0 && b.Key.All(k => a.Columns.Contains(k));

        if (a is null) { changed = b.Rows.Count(r => r.Any(v => v is not null)); }
        else if (keyed)
        {
            var kb = b.Key.Select(k => b.Columns.IndexOf(k)).ToArray();
            var ka = b.Key.Select(k => a.Columns.IndexOf(k)).ToArray();
            var afterByKey = new Dictionary<string, string?[]>();
            foreach (var r in a.Rows) afterByKey[string.Join("\u0001", ka.Select(i => r[i] ?? "\0"))] = r;
            foreach (var r in b.Rows)
            {
                if (!afterByKey.TryGetValue(string.Join("\u0001", kb.Select(i => r[i] ?? "\0")), out var other)) { if (r.Any(v => v is not null)) changed++; continue; }
                var nullsBefore = r.Count(v => v is null); var nullsAfter = other.Count(v => v is null);
                // A NULL that became a value (for example a fill before NOT NULL) is a change, unless columns were removed.
                if (nullsBefore > nullsAfter && a.Columns.Count >= b.Columns.Count) { changed++; continue; }
                var pool = other.Where(v => v is not null).GroupBy(v => v!).ToDictionary(g => g.Key, g => g.Count());
                foreach (var v in r.Where(v => v is not null))
                {
                    if (pool.TryGetValue(v!, out var left) && left > 0) pool[v!] = left - 1;
                    else { changed++; break; }
                }
            }
        }
        else
        {
            // No usable key: compare rows by their values. A column that is new in the after table is ignored on the second try.
            string Sig(IEnumerable<string?> values) { var l = values.ToList(); return string.Join("\u0001", l.Where(v => v is not null).Order(StringComparer.Ordinal)) + "\u0002" + l.Count(v => v is null); }
            var exact = new Dictionary<string, int>();
            var restricted = new Dictionary<string, int>();
            var common = a.Columns.Select((c, i) => (c, i)).Where(x => b.Columns.Contains(x.c, StringComparer.OrdinalIgnoreCase)).Select(x => x.i).ToArray();
            foreach (var r in a.Rows)
            {
                var s1 = Sig(r); exact[s1] = exact.GetValueOrDefault(s1) + 1;
                var s2 = Sig(common.Select(i => r[i])); restricted[s2] = restricted.GetValueOrDefault(s2) + 1;
            }
            foreach (var r in b.Rows)
            {
                var s = Sig(r);
                if (exact.TryGetValue(s, out var n1) && n1 > 0) { exact[s] = n1 - 1; continue; }
                if (restricted.TryGetValue(s, out var n2) && n2 > 0) { restricted[s] = n2 - 1; continue; }
                if (r.Any(v => v is not null)) changed++;
            }
        }
        result[name] = changed;
    }
    return result;
}

static object SchemaDiff(Dictionary<string, Table> before, Dictionary<string, Table> after)
{
    var droppedTables = before.Keys.Where(k => !after.ContainsKey(k)).ToList();
    var newTables = after.Keys.Where(k => !before.ContainsKey(k)).ToList();
    var columns = new List<object>();
    foreach (var (name, b) in before)
    {
        if (!after.TryGetValue(name, out var a) || b.Skipped || a.Skipped) continue;
        var dropped = b.Columns.Where(c => !a.Columns.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        var added = a.Columns.Where(c => !b.Columns.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        if (dropped.Count + added.Count > 0) columns.Add(new { table = name, dropped, added });
    }
    return new { droppedTables, newTables, columns, note = "A renamed column appears as one dropped and one added column." };
}

class Table(string name, List<string> key)
{
    public string Name { get; } = name;
    public List<string> Key { get; } = key;
    public List<string> Columns { get; } = [];
    public List<string?[]> Rows { get; } = [];
    public long RowCount { get; set; }
    public bool Skipped { get; set; }
}
