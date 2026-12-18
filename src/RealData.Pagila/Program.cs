using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using RealData.Pagila;

// verify: compares this hand-written model with the live pagila database (read-only queries).
//   dotnet run --project src/RealData.Pagila -- verify
if (args.FirstOrDefault() != "verify") { Console.WriteLine("usage: verify"); return 1; }

await using var context = new PagilaContextFactory().CreateDbContext([]);
var model = context.GetService<IDesignTimeModel>().Model;
await using var db = new NpgsqlConnection(Connection.String());
await db.OpenAsync();

var problems = 0;
foreach (var entity in model.GetEntityTypes().OrderBy(e => e.GetTableName()))
{
    var table = entity.GetTableName()!;
    var actual = new Dictionary<string, (string Type, bool Nullable)>();
    await using (var command = db.CreateCommand())
    {
        command.CommandText = """
            SELECT a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull
            FROM pg_attribute a WHERE a.attrelid = @t::regclass AND a.attnum > 0 AND NOT a.attisdropped
            """;
        command.Parameters.AddWithValue("t", "public." + table);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) actual[reader.GetString(0)] = (reader.GetString(1), reader.GetBoolean(2));
    }

    var store = StoreObjectIdentifier.Create(entity, StoreObjectType.Table)!.Value;
    var modelled = new HashSet<string>();
    foreach (var property in entity.GetProperties())
    {
        var column = property.GetColumnName(store)!;
        modelled.Add(column);
        var type = property.GetColumnType(store);
        if (!actual.TryGetValue(column, out var real)) { Console.WriteLine($"  PROBLEM {table}.{column} is not in the database"); problems++; continue; }
        if (!string.Equals(type, real.Type, StringComparison.OrdinalIgnoreCase)) { Console.WriteLine($"  PROBLEM {table}.{column}: model {type}, database {real.Type}"); problems++; }
        if (property.IsNullable != real.Nullable) { Console.WriteLine($"  PROBLEM {table}.{column}: model nullable={property.IsNullable}, database nullable={real.Nullable}"); problems++; }
    }
    var key = string.Join(", ", entity.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName(store)));
    await using (var command = db.CreateCommand())
    {
        command.CommandText = """
            SELECT string_agg(a.attname, ', ' ORDER BY k.position)
            FROM pg_index i
            CROSS JOIN LATERAL unnest(i.indkey::int2[]) WITH ORDINALITY AS k(attnum, position)
            JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
            WHERE i.indrelid = @t::regclass AND i.indisprimary AND k.position <= i.indnkeyatts
            """;
        command.Parameters.AddWithValue("t", "public." + table);
        var real = (string?)await command.ExecuteScalarAsync();
        if (real != key) { Console.WriteLine($"  PROBLEM {table}: primary key model ({key}), database ({real})"); problems++; }
    }
    var left = actual.Keys.Except(modelled).Order().ToList();
    Console.WriteLine($"{table,-14} {modelled.Count,2} of {actual.Count,2} columns modelled" + (left.Count > 0 ? $"; not modelled: {string.Join(", ", left)}" : ""));
}
Console.WriteLine(problems == 0 ? "The model matches the database." : $"{problems} problem(s).");
return problems == 0 ? 0 : 2;
