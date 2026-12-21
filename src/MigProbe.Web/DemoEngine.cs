using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Npgsql;

/// <summary>
/// The database engines behind the built-in demo. They are Docker containers of this app's own
/// (migprobe-demo-sqlserver, migprobe-demo-postgres), so the demo never depends on any other container or on
/// docker/docker-compose.yml. The passwords are made here, kept in docker/demo.local.json (not committed) and
/// never sent to the page.
/// </summary>
static class DemoEngine
{
    private const int SqlServerPort = 14330, PostgresPort = 54320;
    private const string SqlServerContainer = "migprobe-demo-sqlserver", PostgresContainer = "migprobe-demo-postgres";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private record Secrets(string SqlServer, string Postgres);

    private static Secrets Load(string root)
    {
        var file = Path.Combine(root, "docker", "demo.local.json");
        if (File.Exists(file))
        {
            try { var s = JsonSerializer.Deserialize<Secrets>(File.ReadAllText(file)); if (s is { SqlServer.Length: > 0, Postgres.Length: > 0 }) return s; } catch { }
        }
        // Meets SQL Server's complexity rules: upper, lower, digit, symbol, 24 characters.
        string Make() => "Mp" + Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant() + "!7A";
        var made = new Secrets(Make(), Make());
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(made));
        return made;
    }

    public static string[] SecretsFor(string root) { var s = Load(root); return [s.SqlServer, s.Postgres]; }

    /// <summary>Starts the engine if needed and returns a connection string to its server (no database chosen).</summary>
    public static async Task<string> EnsureAsync(string root, string provider, Action<string> log)
    {
        var sql = provider == "SqlServer";
        var container = sql ? SqlServerContainer : PostgresContainer;
        var secrets = Load(root);
        var password = sql ? secrets.SqlServer : secrets.Postgres;
        var connection = sql
            ? new SqlConnectionStringBuilder { DataSource = $"127.0.0.1,{SqlServerPort}", UserID = "sa", Password = password, TrustServerCertificate = true, ConnectTimeout = 5, Pooling = false }.ConnectionString
            : new NpgsqlConnectionStringBuilder { Host = "127.0.0.1", Port = PostgresPort, Username = "postgres", Password = password, Database = "postgres", Timeout = 5, Pooling = false }.ConnectionString;

        await Gate.WaitAsync();
        try
        {
            if (await CanConnect(sql, connection)) return connection;

            var (code, _) = await Docker("version --format {{.Server.Version}}");
            if (code != 0) throw new InvalidOperationException("Docker is not running. Start Docker Desktop, wait until it says it is running, then try again.");

            var (_, listed) = await Docker($"ps -a --filter name=^/{container}$ --format {{{{.Status}}}}");
            if (listed.Length > 0)
            {
                if (listed.StartsWith("Up")) log("The demo database engine is starting up...");
                else { log("Starting the demo database engine..."); await Docker($"start {container}"); }
            }
            else
            {
                log(sql
                    ? "Creating the demo SQL Server (first time only; this can take a few minutes while Docker downloads it)..."
                    : "Creating the demo PostgreSQL (first time only; this can take a minute while Docker downloads it)...");
                var run = sql
                    ? $"run -d --name {container} -e ACCEPT_EULA=Y -e MSSQL_PID=Developer -e MSSQL_SA_PASSWORD={password} -p 127.0.0.1:{SqlServerPort}:1433 mcr.microsoft.com/mssql/server:2022-latest"
                    : $"run -d --name {container} -e POSTGRES_PASSWORD={password} -p 127.0.0.1:{PostgresPort}:5432 postgres:16-alpine";
                var (runCode, runOut) = await Docker(run, password);
                if (runCode != 0)
                    throw new InvalidOperationException("Docker could not create the demo database: " + Tidy(runOut));
            }

            log("Waiting for the demo database engine to accept connections...");
            var until = DateTime.UtcNow.AddMinutes(4);
            while (DateTime.UtcNow < until)
            {
                if (await CanConnect(sql, connection)) return connection;
                await Task.Delay(2000);
            }
            throw new InvalidOperationException("The demo database engine did not become ready in time. Run docker logs " + container + " to see why.");
        }
        finally { Gate.Release(); }
    }

    private static async Task<bool> CanConnect(bool sql, string connection)
    {
        try
        {
            await using System.Data.Common.DbConnection db = sql ? new SqlConnection(connection) : new NpgsqlConnection(connection);
            await db.OpenAsync();
            return true;
        }
        catch { return false; }
    }

    private static string Tidy(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
        return line.Length > 300 ? line[..300] : line;
    }

    private static async Task<(int Code, string Output)> Docker(string arguments, string? secret = null)
    {
        try
        {
            var start = new ProcessStartInfo("docker", arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var text = (await output + "\n" + await error).Trim();
            if (secret is not null) text = text.Replace(secret, "***");
            return (process.ExitCode, text);
        }
        catch (System.ComponentModel.Win32Exception) { return (127, "docker was not found"); }
    }
}
