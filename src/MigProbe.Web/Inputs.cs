using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Npgsql;

// Helps the page collect correct input: browsing for a project, describing what is in it, building a connection
// string from form fields and testing it. Everything here only reads.

record ConnectionFields(string? Server, string? Port, string? Database, string? Auth, string? User, string? Password, bool TrustCertificate);

record TestRequest(string? Provider, string? Connection, ConnectionFields? Fields, List<string>? Migrations);

static class Inputs
{
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", "node_modules", ".git", ".vs", ".idea", "packages" };

    // ---- folder browser ----------------------------------------------------------------------------

    public static IResult Browse(string? folder, string samples)
    {
        var shortcuts = new List<object>();
        void Shortcut(string name, string path) { if (path.Length > 0 && Directory.Exists(path)) shortcuts.Add(new { name, path }); }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Shortcut("Home", profile);
        Shortcut("source\\repos", Path.Combine(profile, "source", "repos"));
        Shortcut("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Shortcut("Samples", samples);
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
            shortcuts.Add(new { name = drive.Name, path = drive.RootDirectory.FullName });

        var start = string.IsNullOrWhiteSpace(folder) ? profile : folder.Trim().Trim('"');
        if (File.Exists(start)) start = Path.GetDirectoryName(Path.GetFullPath(start))!;
        if (!Directory.Exists(start)) return Results.BadRequest("That folder does not exist.");
        start = Path.GetFullPath(start);

        List<object> folders = [], projects = [];
        try
        {
            var visible = new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
            foreach (var d in Directory.EnumerateDirectories(start, "*", visible).Order(StringComparer.OrdinalIgnoreCase).Take(500))
                if (!Skip.Contains(Path.GetFileName(d)) && !Path.GetFileName(d).StartsWith('.')) folders.Add(new { name = Path.GetFileName(d), path = d });
            foreach (var f in Directory.EnumerateFiles(start, "*.csproj", visible).Order(StringComparer.OrdinalIgnoreCase))
                projects.Add(new { name = Path.GetFileName(f), path = f, hasMigrations = Directory.Exists(Path.Combine(start, "Migrations")) });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Results.BadRequest("That folder cannot be opened.");
        }
        return Results.Ok(new { folder = start, parent = Directory.GetParent(start)?.FullName, folders, projects, shortcuts });
    }

    // ---- what is in a project ----------------------------------------------------------------------

    public static IResult Inspect(string? path)
    {
        var project = path?.Trim().Trim('"') ?? "";
        if (project.Length == 0) return Results.BadRequest("Choose a project.");
        if (Directory.Exists(project))
        {
            var found = Directory.GetFiles(project, "*.csproj");
            if (found.Length == 0) return Results.BadRequest("That folder has no .csproj file. Use Browse to pick the project.");
            if (found.Length > 1) return Results.BadRequest("That folder has several .csproj files. Choose one of them.");
            project = found[0];
        }
        if (!File.Exists(project)) return Results.BadRequest("That file does not exist.");

        var problems = new List<object>();
        void Problem(string level, string text) => problems.Add(new { level, text });

        if (project.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            Problem("info", "A built assembly: what is inside is read when the check runs.");
            return Results.Ok(new { path = project, name = Path.GetFileNameWithoutExtension(project), framework = (string?)null,
                providers = Array.Empty<string>(), migrations = Array.Empty<object>(), contexts = Array.Empty<string>(), problems });
        }
        if (!project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest("Choose a .csproj project file.");

        var folder = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var xml = File.ReadAllText(project);
        var framework = Regex.Match(xml, @"<TargetFrameworks?>\s*([^<]+?)\s*</TargetFrameworks?>").Groups[1].Value;

        var providers = new List<string>();
        if (xml.Contains("Microsoft.EntityFrameworkCore.SqlServer", StringComparison.OrdinalIgnoreCase)) providers.Add("SqlServer");
        if (xml.Contains("Npgsql.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)) providers.Add("PostgreSql");

        var found2 = Migrations(folder);
        var contexts = found2.Select(m => m.Context).Where(c => c is not null).Distinct().Order().ToList();

        var version = Regex.Match(framework, @"net(\d+)\.\d");
        if (version.Success && int.Parse(version.Groups[1].Value) > 10)
            Problem("error", $"This project is built for {framework}. The checker runs on .NET 10 and cannot load it.");
        var ef = Regex.Match(xml, @"Include=""(?:Microsoft\.EntityFrameworkCore|Npgsql\.EntityFrameworkCore)[^""]*""\s+Version=""(\d+)\.");
        if (ef.Success && ef.Groups[1].Value != "10")
            Problem("warning", $"This project uses EF Core {ef.Groups[1].Value}. The checker is built on EF Core 10, so other versions may not load.");
        if (found2.Count == 0)
            Problem("error", "No EF Core migrations were found in this project. Choose the project that contains the Migrations folder.");

        return Results.Ok(new
        {
            path = project,
            name = Path.GetFileNameWithoutExtension(project),
            framework,
            providers,
            migrations = found2.Select(m => new { id = m.Id, context = m.Context }),
            contexts,
            problems
        });
    }

    private static List<(string Id, string? Context)> Migrations(string folder)
    {
        var found = new List<(string, string?)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 5 };
        var files = Directory.EnumerateFiles(folder, "*.cs", options)
            .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar).Any(Skip.Contains))
            .Take(4000);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            var id = Regex.Match(text, @"\[Migration\(""([^""]+)""\)\]");
            if (!id.Success) continue;
            var context = Regex.Match(text, @"\[DbContext\(typeof\(\s*(?:[\w.]+\.)?(\w+)\s*\)\)\]");
            found.Add((id.Groups[1].Value, context.Success ? context.Groups[1].Value : null));
        }
        return found.OrderBy(m => m.Item1, StringComparer.Ordinal).ToList();
    }

    // ---- connection --------------------------------------------------------------------------------

    /// <summary>The pasted connection string, or one built from the form fields with the driver's own quoting.</summary>
    public static (string? Connection, string? Error) Connection(string provider, string? pasted, ConnectionFields? fields)
    {
        try
        {
            if (fields is null)
            {
                if (string.IsNullOrWhiteSpace(pasted)) return (null, "Enter the connection string of the database to check.");
                // Parsing here catches a mistyped or wrong-provider string before anything is built.
                _ = provider == "SqlServer"
                    ? new SqlConnectionStringBuilder(pasted.Trim()).ConnectionString
                    : new NpgsqlConnectionStringBuilder(pasted.Trim()).ConnectionString;
                return (pasted.Trim(), null);
            }

            var server = fields.Server?.Trim() ?? "";
            var database = fields.Database?.Trim() ?? "";
            var windows = provider == "SqlServer" && fields.Auth == "windows";
            if (server.Length == 0) return (null, "Enter the server name.");
            if (database.Length == 0) return (null, "Enter the database name.");
            if (!windows && string.IsNullOrWhiteSpace(fields.User)) return (null, "Enter the user name.");
            if (!windows && string.IsNullOrEmpty(fields.Password)) return (null, "Enter the password.");
            int? port = null;
            if (!string.IsNullOrWhiteSpace(fields.Port))
            {
                if (!int.TryParse(fields.Port, out var p) || p is < 1 or > 65535) return (null, "The port is a number from 1 to 65535.");
                port = p;
            }

            if (provider == "SqlServer")
            {
                var b = new SqlConnectionStringBuilder
                {
                    DataSource = port is null ? server : $"{server},{port}",
                    InitialCatalog = database,
                    TrustServerCertificate = fields.TrustCertificate
                };
                if (windows) b.IntegratedSecurity = true;
                else { b.UserID = fields.User!.Trim(); b.Password = fields.Password; }
                return (b.ConnectionString, null);
            }

            var pg = new NpgsqlConnectionStringBuilder { Host = server, Database = database, Username = fields.User!.Trim(), Password = fields.Password };
            if (port is not null) pg.Port = port.Value;
            return (pg.ConnectionString, null);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, "That connection string is not valid for this database type.");
        }
    }

    public static async Task<IResult> Test(TestRequest request)
    {
        var provider = request.Provider is "SqlServer" or "PostgreSql" ? request.Provider : null;
        if (provider is null) return Results.BadRequest("Choose SQL Server or PostgreSQL.");
        var (connection, error) = Connection(provider, request.Connection, request.Fields);
        if (connection is null) return Results.BadRequest(error);
        var sqlServer = provider == "SqlServer";

        try
        {
            if (sqlServer) connection = new SqlConnectionStringBuilder(connection) { ConnectTimeout = 8, Pooling = false }.ConnectionString;
            else connection = new NpgsqlConnectionStringBuilder(connection) { Timeout = 8, Pooling = false }.ConnectionString;
            await using DbConnection db = sqlServer ? new SqlConnection(connection) : new NpgsqlConnection(connection);
            await db.OpenAsync();

            async Task<object?> Scalar(string sql)
            {
                await using var command = db.CreateCommand();
                command.CommandText = sql;
                command.CommandTimeout = 15;
                return await command.ExecuteScalarAsync();
            }

            var tables = Convert.ToInt32(await Scalar(sqlServer
                ? "SELECT COUNT(*) FROM sys.tables WHERE name <> '__EFMigrationsHistory'"
                : "SELECT COUNT(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') AND tablename <> '__EFMigrationsHistory'"));

            var history = Convert.ToBoolean(await Scalar(sqlServer
                ? "SELECT CAST(CASE WHEN OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL THEN 0 ELSE 1 END AS bit)"
                : "SELECT to_regclass('\"__EFMigrationsHistory\"') IS NOT NULL"));

            var applied = new HashSet<string>(StringComparer.Ordinal);
            if (history)
            {
                await using var command = db.CreateCommand();
                command.CommandText = sqlServer ? "SELECT [MigrationId] FROM [__EFMigrationsHistory]" : "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\"";
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) applied.Add(reader.GetString(0));
            }

            var canWrite = Convert.ToBoolean(await Scalar(sqlServer
                ? "SELECT CAST(ISNULL(HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'), 0) AS bit)"
                : """
                  SELECT COALESCE(bool_or(has_table_privilege(c.oid, 'INSERT')), false) FROM pg_class c
                  JOIN pg_namespace n ON n.oid = c.relnamespace
                  WHERE c.relkind = 'r' AND n.nspname NOT IN ('pg_catalog','information_schema')
                  """));

            var known = request.Migrations ?? [];
            return Results.Ok(new
            {
                ok = true,
                server = (sqlServer ? "SQL Server " : "PostgreSQL ") + db.ServerVersion,
                database = db.Database,
                tables,
                history,
                applied = applied.Count,
                pending = known.Where(id => !applied.Contains(id)).ToList(),
                canWrite
            });
        }
        catch (Exception e) when (e is DbException or InvalidOperationException or ArgumentException or TimeoutException or System.Net.Sockets.SocketException)
        {
            var message = Regex.Replace(e.Message, @"(?i)\b(password|pwd)\s*=\s*[^;\s]+", "$1=***");
            return Results.Ok(new { ok = false, message });
        }
    }
}
