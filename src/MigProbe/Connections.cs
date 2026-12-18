using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace MigProbe;

/// <summary>
/// Connection strings for the local benchmark containers. The passwords are read from the environment
/// or from docker/docker-compose.yml at run time and are never printed.
/// </summary>
public static class Connections
{
    public const string SqlServer = "SqlServer";
    public const string PostgreSql = "PostgreSql";

    public static string Provider(string name) =>
        name.Equals(SqlServer, StringComparison.OrdinalIgnoreCase) ? SqlServer :
        name.Equals(PostgreSql, StringComparison.OrdinalIgnoreCase) ? PostgreSql :
        throw new ArgumentException($"unknown provider '{name}', use SqlServer or PostgreSql");

    public static string For(string provider, string database)
    {
        if (provider == SqlServer)
        {
            var b = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MIGPROBE_SQLSERVER")
                ?? "Server=localhost,1433;User ID=sa;TrustServerCertificate=True");
            if (b.Password.Length == 0) b.Password = FromCompose("MSSQL_SA_PASSWORD");
            b.InitialCatalog = database;
            return b.ConnectionString;
        }

        var n = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MIGPROBE_POSTGRES")
            ?? "Host=localhost;Port=5432;Username=postgres");
        if (string.IsNullOrEmpty(n.Password)) n.Password = FromCompose("POSTGRES_PASSWORD");
        n.Database = database;
        return n.ConnectionString;
    }

    private static string FromCompose(string key)
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "docker", "docker-compose.yml");
            if (!File.Exists(file)) continue;
            var match = Regex.Match(File.ReadAllText(file), $@"{key}\s*[=:]\s*[""']?([^""'\s]+)");
            if (match.Success) return match.Groups[1].Value;
        }
        throw new InvalidOperationException(
            $"no password: set MIGPROBE_SQLSERVER / MIGPROBE_POSTGRES, or run where docker/docker-compose.yml has {key}");
    }
}
