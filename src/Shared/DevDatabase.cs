using System.Text.RegularExpressions;

/// <summary>Password of the local development containers: the MSSQL_SA_PASSWORD environment variable, else
/// docker/docker-compose.yml (kept out of version control; copy docker-compose.example.yml).</summary>
public static class DevDatabase
{
    public static string SaPassword() => Password("MSSQL_SA_PASSWORD");

    public static string Password(string key)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrEmpty(fromEnvironment)) return fromEnvironment;
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var file = Path.Combine(dir.FullName, "docker", "docker-compose.yml");
                if (!File.Exists(file)) continue;
                var match = Regex.Match(File.ReadAllText(file), key + @"\s*[=:]\s*[""']?([^""'\s]+)");
                if (match.Success) return match.Groups[1].Value;
            }
        throw new InvalidOperationException($"Set {key}, or copy docker/docker-compose.example.yml to docker/docker-compose.yml.");
    }
}
