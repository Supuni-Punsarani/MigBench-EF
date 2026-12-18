using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MigBench.Core;
using MigProbe;
using MigProbe.Engine;
using MigProbe.Live;
using Npgsql;
using Microsoft.Data.SqlClient;

// MigProbe.Live: checks the pending migrations of a real EF Core project against a real database.
// It adds nothing to the rules: it loads the project, calls the frozen Prober, and words the answer.
//
//   discover --assembly <dll>
//   check    --assembly <dll> --provider SqlServer|PostgreSql (--connection-env <VAR> | --demo clean|dirty)
//            [--context <name>] --out <file>
//   demo-setup --assembly <dll> --provider SqlServer|PostgreSql --data clean|dirty
//
// The connection string is read from an environment variable and is never printed.
// Exit codes for check: 0 Safe, 10 SilentDataChange, 20 LoudFailure, 30 Unknown, 2 error.

const string InitMigration = "20261215000001_Init";
var json = new JsonSerializerOptions
{
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter() }
};

if (args.Length == 0) { Console.WriteLine("commands: discover, check, demo-setup"); return 1; }
var options = new Dictionary<string, string>();
for (var i = 1; i + 1 < args.Length; i += 2) options[args[i]] = args[i + 1];

try
{
    var assemblyPath = options.GetValueOrDefault("--assembly") ?? throw new ArgumentException("--assembly is required");
    var assembly = LoadUserAssembly(assemblyPath);

    switch (args[0])
    {
        case "discover":
            Console.WriteLine(JsonSerializer.Serialize(new { contexts = Discover(assembly).Select(c => new { name = c.Type.Name, fullName = c.Type.FullName, migrations = c.Migrations }) }, json));
            return 0;

        case "check":
        {
            var provider = Connections.Provider(options.GetValueOrDefault("--provider") ?? throw new ArgumentException("--provider is required"));
            string connection;
            if (options.TryGetValue("--demo", out var demo))
                connection = Connections.For(provider, DemoDatabase(demo));
            else
            {
                var variable = options.GetValueOrDefault("--connection-env") ?? throw new ArgumentException("--connection-env or --demo is required");
                connection = Environment.GetEnvironmentVariable(variable);
                if (string.IsNullOrWhiteSpace(connection)) throw new ArgumentException("the connection string is empty");
            }

            var context = PickContext(assembly, options.GetValueOrDefault("--context"));
            var clock = Stopwatch.StartNew();
            await using var db = CreateContext(context, provider, connection);
            var result = await Prober.ProbeAsync(db);
            clock.Stop();

            var report = new
            {
                verdict = result.Verdict.ToString(),
                predictedRows = result.PredictedRows,
                rule = result.Rule,
                reason = result.Reason,
                provider,
                context = context.Name,
                database = db.Database.GetDbConnection().Database,
                migrations = result.Migrations,
                checkedAt = DateTime.Now,
                milliseconds = clock.ElapsedMilliseconds,
                findings = result.Findings.Select(f =>
                {
                    var a = Advice.For(f.Rule, f.Outcome.ToString());
                    return new { rule = f.Rule, outcome = f.Outcome.ToString(), rows = f.Rows, reason = f.Reason, title = a.Title, meaning = a.Meaning, action = a.Action };
                }).ToList(),
                script = result.Script
            };
            var text = JsonSerializer.Serialize(report, json);
            if (options.TryGetValue("--out", out var file)) File.WriteAllText(file, text); else Console.WriteLine(text);
            return result.Verdict switch
            {
                MigrationOutcome.Safe => 0,
                MigrationOutcome.SilentDataChange => 10,
                MigrationOutcome.LoudFailure => 20,
                _ => 30
            };
        }

        case "demo-setup":
        {
            var provider = Connections.Provider(options.GetValueOrDefault("--provider") ?? throw new ArgumentException("--provider is required"));
            var data = options.GetValueOrDefault("--data") ?? "dirty";
            await DemoSetup(assembly, provider, data);
            Console.WriteLine($"demo database {DemoDatabase(data)} is ready on {provider}");
            return 0;
        }

        default:
            Console.Error.WriteLine($"unknown command '{args[0]}'");
            return 1;
    }
}
catch (Exception e)
{
    // Only the type and message: connection strings are never part of these.
    Console.Error.WriteLine($"{e.GetType().Name}: {e.Message}");
    return 2;
}

// ---------------------------------------------------------------------------------------------------

static Assembly LoadUserAssembly(string path)
{
    path = Path.GetFullPath(path);
    if (!File.Exists(path)) throw new FileNotFoundException($"assembly not found: {path}");
    var folder = Path.GetDirectoryName(path)!;
    AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var file = Path.Combine(folder, name.Name + ".dll");
        return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
    };
    return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
}

static IEnumerable<Type> Types(Assembly assembly)
{
    try { return assembly.GetTypes(); }
    catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
}

static List<(Type Type, List<string> Migrations)> Discover(Assembly assembly)
{
    var byContext = new Dictionary<Type, List<string>>();
    foreach (var type in Types(assembly).Where(t => typeof(Migration).IsAssignableFrom(t) && !t.IsAbstract))
    {
        var context = type.GetCustomAttribute<DbContextAttribute>()?.ContextType;
        var id = type.GetCustomAttribute<MigrationAttribute>()?.Id;
        if (context is null || id is null) continue;
        if (!byContext.TryGetValue(context, out var list)) byContext[context] = list = [];
        list.Add(id);
    }
    return byContext.Select(p => (p.Key, p.Value.Order(StringComparer.Ordinal).ToList())).ToList();
}

static Type PickContext(Assembly assembly, string? name)
{
    var found = Discover(assembly);
    if (found.Count == 0) throw new InvalidOperationException("this assembly has no EF Core migrations");
    if (name is not null)
        return found.Select(f => f.Type).FirstOrDefault(t => t.Name == name || t.FullName == name)
            ?? throw new InvalidOperationException($"no context named '{name}'; found: {string.Join(", ", found.Select(f => f.Type.Name))}");
    if (found.Count > 1)
        throw new InvalidOperationException($"several contexts have migrations ({string.Join(", ", found.Select(f => f.Type.Name))}); choose one");
    return found[0].Type;
}

static DbContext CreateContext(Type contextType, string provider, string connection)
{
    var builder = (DbContextOptionsBuilder)Activator.CreateInstance(typeof(DbContextOptionsBuilder<>).MakeGenericType(contextType))!;
    if (provider == Connections.SqlServer) builder.UseSqlServer(connection);
    else builder.UseNpgsql(connection);

    var constructor = contextType.GetConstructors().FirstOrDefault(c =>
        c.GetParameters() is [var p] && typeof(DbContextOptions).IsAssignableFrom(p.ParameterType))
        ?? throw new InvalidOperationException(
            $"{contextType.Name} needs a public constructor that takes DbContextOptions<{contextType.Name}>, so the provider and connection can be supplied");
    return (DbContext)constructor.Invoke([builder.Options]);
}

static string DemoDatabase(string data) =>
    data is "clean" or "dirty" ? $"migprobe_demo_{data}" : throw new ArgumentException("data must be clean or dirty");

static async Task DemoSetup(Assembly assembly, string provider, string data)
{
    var name = DemoDatabase(data);
    var sqlServer = provider == Connections.SqlServer;

    if (sqlServer)
    {
        await using var admin = new SqlConnection(Connections.For(provider, "master"));
        await admin.OpenAsync();
        await using var cmd = admin.CreateCommand();
        cmd.CommandText = $"IF DB_ID('{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END; CREATE DATABASE [{name}];";
        await cmd.ExecuteNonQueryAsync();
    }
    else
    {
        await using var admin = new NpgsqlConnection(Connections.For(provider, "postgres"));
        await admin.OpenAsync();
        await using var cmd = admin.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE); CREATE DATABASE \"{name}\";";
        await cmd.ExecuteNonQueryAsync();
    }

    var contextType = PickContext(assembly, "ShopContext");
    await using var context = CreateContext(contextType, provider, Connections.For(provider, name));
    // Only the first migration: the second one is the pending migration that gets checked.
    await context.GetService<IMigrator>().MigrateAsync(InitMigration);

    string Q(string identifier) => sqlServer ? $"[{identifier}]" : $"\"{identifier}\"";
    var customers = data == "dirty"
        ? new[]
        {
            "(1, {a}Ann Silva{b}, {a}ann@example.com{b}, {a}0771234567{b}, {a}Annie{b})",
            "(2, {a}Ben Perera{b}, {a}ben@example.com{b}, {a}+94 11 234 5678 ext. 99 reception desk{b}, {a}Ben{b})",
            "(3, {a}Chandra Fernando{b}, {a}ann@example.com{b}, {a}0712223333{b}, NULL)",
            "(4, {a}Dilani Jayasuriya{b}, {a}dilani@example.com{b}, NULL, NULL)",
            "(5, {a}Eshan Kumar{b}, {a}eshan@example.com{b}, {a}0759998888{b}, {a}E{b})"
        }
        : new[]
        {
            "(1, {a}Ann Silva{b}, {a}ann@example.com{b}, {a}0771234567{b}, {a}Annie{b})",
            "(2, {a}Ben Perera{b}, {a}ben@example.com{b}, {a}0112345678{b}, {a}Ben{b})",
            "(3, {a}Chandra Fernando{b}, {a}chandra@example.com{b}, {a}0712223333{b}, {a}Chandi{b})"
        };
    var orders = data == "dirty"
        ? new[] { "(1, 1, 10.5555)", "(2, 1, 20.0000)", "(3, 2, 5.5000)", "(4, 99, 7.2500)" }
        : new[] { "(1, 1, 10.5000)", "(2, 1, 20.0000)", "(3, 2, 5.2500)" };

    string Fill(string row) => sqlServer ? row.Replace("{a}", "N'").Replace("{b}", "'") : row.Replace("{a}", "'").Replace("{b}", "'");
    await context.Database.ExecuteSqlRawAsync(
        $"INSERT INTO {Q("Customers")} ({Q("Id")}, {Q("Name")}, {Q("Email")}, {Q("Phone")}, {Q("Nickname")}) VALUES {string.Join(", ", customers.Select(Fill))}");
    await context.Database.ExecuteSqlRawAsync(
        $"INSERT INTO {Q("Orders")} ({Q("Id")}, {Q("CustomerId")}, {Q("Total")}) VALUES {string.Join(", ", orders)}");
    NpgsqlConnection.ClearAllPools();
}
