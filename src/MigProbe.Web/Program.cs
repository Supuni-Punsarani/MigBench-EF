using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// Local web page for MigProbe. It never contains MigProbe's rules: runs start the frozen MigProbe.Eval
// program as a separate process, and results are read from the files it writes.

var root = FindRoot();
var builder = WebApplication.CreateBuilder(args);
var port = Environment.GetEnvironmentVariable("MIGPROBE_WEB_PORT") ?? "5088";
builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 250L * 1024 * 1024);
var app = builder.Build();

// Local-only: refuse other host names (DNS rebinding) and require a custom header on every POST, which a
// web page on another site cannot send without a cross-origin permission this server never grants.
app.Use(async (context, next) =>
{
    if (context.Request.Host.Host is not ("127.0.0.1" or "localhost")) { context.Response.StatusCode = 421; return; }
    if (context.Request.Method == "POST" && context.Request.Headers["X-MigProbe"] != "1") { context.Response.StatusCode = 403; return; }
    await next();
});
app.UseDefaultFiles();
app.MapGet("/favicon.ico", () => Results.NoContent());
app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache" });

var jobs = new ConcurrentDictionary<string, Job>();
var folderName = new Regex(@"^migprobe-[A-Za-z0-9._-]{1,60}$");
var scenarioIds = new Regex(@"^[A-Za-z]{2}-[A-Za-z]\d+(,[A-Za-z]{2}-[A-Za-z]\d+)*$");

// ---- status ----------------------------------------------------------------------------------------

app.MapGet("/api/status", async () => new
{
    sqlServer = await Reachable(1433),
    postgres = await Reachable(5432),
    freeze = CheckFreeze(),
    built = Directory.Exists(Path.Combine(root, "src", "MigProbe.Eval", "bin")),
    busy = jobs.Values.Any(j => j.Status == "running")
});

// ---- scenarios -------------------------------------------------------------------------------------

app.MapGet("/api/sets", () =>
{
    var folder = Path.Combine(root, "scenarios", "week2");
    return Directory.Exists(folder)
        ? Directory.GetFiles(folder, "*.json")
            .Select(Path.GetFileName)
            .Where(n => !n!.StartsWith("expected", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n)
            .Select(n => new { path = "scenarios/week2/" + n, name = n, development = n!.Contains("development", StringComparison.OrdinalIgnoreCase) })
        : [];
});

app.MapGet("/api/scenarios", (string set) =>
    ResolveSet(set) is { } file ? Results.Content(File.ReadAllText(file), "application/json") : Results.BadRequest("unknown scenario set"));

// ---- runs ------------------------------------------------------------------------------------------

app.MapPost("/api/run", (RunRequest request) =>
{
    if (jobs.Values.Any(j => j.Status == "running")) return Results.Conflict("A run is already in progress.");
    var set = ResolveSet(request.Set);
    if (set is null) return Results.BadRequest("Unknown scenario set.");
    var relativeSet = Path.GetRelativePath(root, set).Replace('\\', '/');
    var development = Path.GetFileName(set).Contains("development", StringComparison.OrdinalIgnoreCase);

    var providers = (request.Providers ?? []).Where(p => p is "SqlServer" or "PostgreSql").Distinct().ToList();
    if (providers.Count == 0) return Results.BadRequest("Choose at least one provider.");
    if (!string.IsNullOrEmpty(request.Only) && !scenarioIds.IsMatch(request.Only)) return Results.BadRequest("Invalid scenario id.");

    if (!development)
    {
        // The held-out protocol: frozen version, whole set, one run, a name of its own.
        if (request.Confirm != "RUN ONCE") return Results.BadRequest("Type RUN ONCE to confirm a held-out run.");
        if (!CheckFreeze().Ok) return Results.BadRequest("The frozen version has changed. Do not run the held-out set.");
        if (!string.IsNullOrEmpty(request.Only)) return Results.BadRequest("A held-out run must cover the whole set.");
    }

    var name = string.IsNullOrWhiteSpace(request.Name)
        ? development ? $"migprobe-web-{DateTime.Now:yyyyMMdd-HHmmss}" : "migprobe-eval"
        : request.Name.Trim();
    if (!folderName.IsMatch(name) || name.Equals("migprobe-dev", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest("Result folder names look like migprobe-something, and migprobe-dev is kept as frozen.");
    if (File.Exists(Path.Combine(root, "results", name, "predictions.json")))
        return Results.BadRequest($"results/{name} already holds a run. Choose another name; runs are not overwritten.");

    var job = new Job { Id = Guid.NewGuid().ToString("N")[..8], Folder = name };
    jobs[job.Id] = job;
    var arguments = new List<string> { "run", "--no-build", "--project", "src/MigProbe.Eval", "--", "--set", relativeSet, "--out", "results/" + name, "--providers", string.Join(',', providers) };
    if (!string.IsNullOrEmpty(request.Only)) { arguments.Add("--only"); arguments.Add(request.Only); }
    if (request.Keep) arguments.Add("--keep");

    StartJob(job, async () =>
    {
        job.ExitCode = await Exec(job, arguments);
        if (job.ExitCode != 0) job.Fail("The runner stopped with an error.");
    });
    return Results.Ok(new { id = job.Id, folder = name });
});

app.MapGet("/api/jobs/{id}", (string id, int from) =>
{
    if (!jobs.TryGetValue(id, out var job)) return Results.NotFound();
    var lines = job.Snapshot();
    return Results.Ok(new
    {
        status = job.Status, exitCode = job.ExitCode, folder = job.Folder, error = job.Error,
        result = job.Result is null ? null : JsonNode.Parse(job.Result),
        next = lines.Count, lines = lines.Skip(from).ToList()
    });
});

// ---- check a real project --------------------------------------------------------------------------

const string DemoProject = "src/samples/ShopDemo/ShopDemo.csproj";
const string ConnectionVariable = "MIGPROBE_LIVE_CONNECTION";

app.MapGet("/api/projects", (string? folder) =>
{
    var start = string.IsNullOrWhiteSpace(folder) ? Path.Combine(root, "src", "samples") : folder.Trim().Trim('"');
    if (!Directory.Exists(start)) return Results.BadRequest("That folder does not exist.");
    var found = new List<object>();
    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", ".git", ".vs", "packages" };
    void Walk(string dir, int depth)
    {
        if (found.Count >= 40) return;
        IEnumerable<string> files, dirs;
        try { files = Directory.GetFiles(dir, "*.csproj"); dirs = Directory.GetDirectories(dir); } catch { return; }
        foreach (var f in files)
        {
            var migrations = Directory.Exists(Path.Combine(dir, "Migrations"));
            var ef = File.ReadAllText(f).Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase);
            if (migrations || ef) found.Add(new { path = f, name = Path.GetFileNameWithoutExtension(f), hasMigrations = migrations });
        }
        if (depth < 4) foreach (var d in dirs.Where(d => !skip.Contains(Path.GetFileName(d)))) Walk(d, depth + 1);
    }
    Walk(start, 0);
    return Results.Ok(new { folder = start, projects = found });
});

// Browsing shows file names, so like a POST it needs the header a page on another site cannot send.
app.MapGet("/api/browse", (HttpRequest http, string? folder) =>
    http.Headers["X-MigProbe"] == "1" ? Inputs.Browse(folder, Path.Combine(root, "src", "samples")) : Results.StatusCode(403));

app.MapGet("/api/project-info", (HttpRequest http, string? path) =>
    http.Headers["X-MigProbe"] == "1" ? Inputs.Inspect(path) : Results.StatusCode(403));

app.MapPost("/api/test-connection", (TestRequest request) => Inputs.Test(request));

app.MapPost("/api/check", (CheckRequest request) =>
{
    if (jobs.Values.Any(j => j.Status == "running")) return Results.Conflict("Another job is still running. Wait for it to finish.");
    var provider = request.Provider is "SqlServer" or "PostgreSql" ? request.Provider : null;
    if (provider is null) return Results.BadRequest("Choose SQL Server or PostgreSQL.");

    var demo = request.Demo;
    if (demo is not (null or "clean" or "dirty")) return Results.BadRequest("Unknown demo.");
    var project = demo is null ? request.Project?.Trim().Trim('"') : Path.Combine(root, DemoProject);
    if (string.IsNullOrWhiteSpace(project) || !File.Exists(project)
        || !(project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || project.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        return Results.BadRequest("Choose an existing .csproj project file (or a built .dll).");
    string? connection = null;
    if (demo is null)
    {
        (connection, var error) = Inputs.Connection(provider, request.Connection, request.Fields);
        if (connection is null) return Results.BadRequest(error);
    }
    if (!string.IsNullOrWhiteSpace(request.Context) && !Regex.IsMatch(request.Context, @"^[A-Za-z_][A-Za-z0-9_.]{0,80}$"))
        return Results.BadRequest("The context name is not valid.");

    var job = new Job { Id = Guid.NewGuid().ToString("N")[..8], Folder = "" };
    jobs[job.Id] = job;
    var secrets = new[] { connection, request.Connection?.Trim(), request.Fields?.Password }.OfType<string>().Concat(demo is null ? [] : DemoEngine.SecretsFor(root)).ToArray();

    StartJob(job, async () =>
    {
        var work = Path.Combine(Path.GetTempPath(), "migprobe-web", job.Id);
        Directory.CreateDirectory(work);
        var assembly = project;

        if (project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            job.Add("Step 1 of 2: building the project (this can take a minute the first time)...");
            var output = Path.Combine(work, "build");
            if (await Exec(job, ["build", project, "-c", "Debug", "-o", output, "-nologo", "-v", "q", "-tl:off"], null, secrets) != 0)
            { job.Fail("The project did not build. Fix the build errors above, then try again."); return; }
            var text = File.ReadAllText(project);
            var assemblyName = Regex.Match(text, @"<AssemblyName>\s*([^<\s]+)\s*</AssemblyName>").Groups[1].Value;
            assembly = Path.Combine(output, (assemblyName.Length > 0 ? assemblyName : Path.GetFileNameWithoutExtension(project)) + ".dll");
            if (!File.Exists(assembly)) { job.Fail("The build worked, but its .dll could not be found."); return; }
        }

        var live = new List<string> { "run", "--no-build", "--project", "src/MigProbe.Live", "--" };
        Dictionary<string, string?>? demoEnv = null;
        if (demo is not null)
        {
            string server;
            try { server = await DemoEngine.EnsureAsync(root, provider, job.Add); }
            catch (InvalidOperationException e) { job.Fail(e.Message); return; }
            demoEnv = DemoEnvironment(provider, server);
            job.Add($"Preparing the demo database ({demo} data) on {provider}...");
            if (await Exec(job, [.. live, "demo-setup", "--assembly", assembly, "--provider", provider, "--data", demo], demoEnv, secrets) != 0)
            { job.Fail("The demo database could not be created."); return; }
        }

        job.Add("Step 2 of 2: reading the database (SELECT only) and predicting...");
        var resultFile = Path.Combine(work, "check.json");
        var checkArgs = new List<string>(live) { "check", "--assembly", assembly, "--provider", provider, "--out", resultFile };
        if (demo is not null) { checkArgs.Add("--demo"); checkArgs.Add(demo); }
        else { checkArgs.Add("--connection-env"); checkArgs.Add(ConnectionVariable); }
        if (!string.IsNullOrWhiteSpace(request.Context)) { checkArgs.Add("--context"); checkArgs.Add(request.Context); }

        var env = demo is null ? new Dictionary<string, string?> { [ConnectionVariable] = connection } : demoEnv;
        job.ExitCode = await Exec(job, checkArgs, env, secrets);
        if (job.ExitCode is not (0 or 10 or 20 or 30) || !File.Exists(resultFile))
        { job.Fail(job.LastLine ?? "The check could not be completed."); return; }

        var report = JsonNode.Parse(File.ReadAllText(resultFile))!.AsObject();
        report["project"] = demo is not null ? "ShopDemo (built-in demo, " + demo + " data)" : project;
        report["demo"] = demo;
        var folderPath = Path.Combine(root, "results", "migprobe-checks");
        Directory.CreateDirectory(folderPath);
        var file = $"check-{DateTime.Now:yyyyMMdd-HHmmss}.json";
        File.WriteAllText(Path.Combine(folderPath, file), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        report["file"] = file;
        job.Result = report.ToJsonString();
        try { Directory.Delete(work, true); } catch { }
    });
    return Results.Ok(new { id = job.Id });
});

// ---- upload a project (zip) ------------------------------------------------------------------------

var uploads = Path.Combine(Path.GetTempPath(), "migprobe-web", "uploads");
try
{
    if (Directory.Exists(uploads))
        foreach (var old in Directory.GetDirectories(uploads).Where(d => Directory.GetCreationTime(d) < DateTime.Now.AddDays(-1)))
            try { Directory.Delete(old, true); } catch { }
}
catch { }

app.MapPost("/api/upload-project", async (HttpRequest http) =>
{
    if (!http.HasFormContentType) return Results.BadRequest("Send the project as a .zip file.");
    var form = await http.ReadFormAsync();
    var file = form.Files["file"];
    if (file is null || file.Length == 0) return Results.BadRequest("No file was received.");
    if (!file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest("Please upload a .zip of your project folder.");

    var id = Guid.NewGuid().ToString("N")[..10];
    var target = Path.Combine(uploads, id);
    Directory.CreateDirectory(target);
    var skipFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", "node_modules", "packages" };
    long total = 0; var count = 0;
    try
    {
        using var zip = new ZipArchive(file.OpenReadStream(), ZipArchiveMode.Read);
        if (zip.Entries.Count > 30000) return Results.BadRequest("The zip holds too many files (limit 30,000). Zip only the project folder, without bin, obj or node_modules.");
        var full = Path.GetFullPath(target) + Path.DirectorySeparatorChar;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.Name.Length == 0) continue;
            var parts = entry.FullName.Replace('\\', '/').Split('/');
            if (parts.Any(skipFolders.Contains)) continue;
            var destination = Path.GetFullPath(Path.Combine(target, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(full, StringComparison.OrdinalIgnoreCase)) continue;   // a path that tries to leave the folder
            total += entry.Length;
            if (total > 600L * 1024 * 1024) return Results.BadRequest("The unpacked project is larger than 600 MB.");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, true);
            count++;
        }
    }
    catch (InvalidDataException) { try { Directory.Delete(target, true); } catch { } return Results.BadRequest("That file is not a valid .zip."); }

    var found = new List<object>();
    foreach (var csproj in Directory.EnumerateFiles(target, "*.csproj", SearchOption.AllDirectories).Take(40))
    {
        var dir = Path.GetDirectoryName(csproj)!;
        var migrations = Directory.Exists(Path.Combine(dir, "Migrations"));
        var ef = File.ReadAllText(csproj).Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase);
        if (migrations || ef) found.Add(new { path = csproj, name = Path.GetFileNameWithoutExtension(csproj), hasMigrations = migrations });
    }
    if (found.Count == 0) return Results.BadRequest($"No EF Core project (.csproj) was found among the {count} files. Zip the folder that holds your .csproj and its Migrations folder.");
    return Results.Ok(new { id, files = count, projects = found });
});

// ---- rehearse a SQL script on a copy ---------------------------------------------------------------

const string TrialVariable = "MIGPROBE_TRIAL_CONNECTION";

app.MapPost("/api/trial", (TrialRequest request) =>
{
    if (jobs.Values.Any(j => j.Status == "running")) return Results.Conflict("Another job is still running. Wait for it to finish.");
    var provider = request.Provider is "SqlServer" or "PostgreSql" ? request.Provider : null;
    if (provider is null) return Results.BadRequest("Choose SQL Server or PostgreSQL.");
    var demo = request.Demo;
    if (demo is not (null or "clean" or "dirty")) return Results.BadRequest("Unknown demo.");
    if (demo is null && !request.ConfirmCopy) return Results.BadRequest("Tick the box to confirm this is a copy or test database, not production.");
    var script = request.Script ?? "";
    if (script.Trim().Length == 0) return Results.BadRequest("Paste or upload a SQL script first.");
    if (script.Length > 3_000_000) return Results.BadRequest("The script is larger than 3 MB.");
    string? connection = null, error = null;
    if (demo is null)
    {
        (connection, error) = Inputs.Connection(provider, request.Connection, request.Fields);
        if (connection is null) return Results.BadRequest(error);
    }

    var job = new Job { Id = Guid.NewGuid().ToString("N")[..8], Folder = "" };
    jobs[job.Id] = job;
    var secrets = new[] { connection, request.Connection?.Trim(), request.Fields?.Password }.OfType<string>().Concat(demo is null ? [] : DemoEngine.SecretsFor(root)).ToArray();

    StartJob(job, async () =>
    {
        var work = Path.Combine(Path.GetTempPath(), "migprobe-web", job.Id);
        Directory.CreateDirectory(work);
        if (demo is not null)
        {
            string server;
            try { server = await DemoEngine.EnsureAsync(root, provider, job.Add); }
            catch (InvalidOperationException e) { job.Fail(e.Message); return; }
            var demoEnv = DemoEnvironment(provider, server);
            connection = DemoDatabase(provider, server, demo);
            job.Add($"Preparing the demo database ({demo} data) on {provider}...");
            var output = Path.Combine(work, "build");
            if (await Exec(job, ["build", Path.Combine(root, DemoProject), "-c", "Debug", "-o", output, "-nologo", "-v", "q", "-tl:off"], null, secrets) != 0)
            { job.Fail("The demo project did not build."); return; }
            if (await Exec(job, ["run", "--no-build", "--project", "src/MigProbe.Live", "--", "demo-setup", "--assembly", Path.Combine(output, "ShopDemo.dll"), "--provider", provider, "--data", demo], demoEnv, secrets) != 0)
            { job.Fail("The demo database could not be created."); return; }
        }
        var scriptFile = Path.Combine(work, "script.sql");
        var resultFile = Path.Combine(work, "trial.json");
        File.WriteAllText(scriptFile, script);
        job.Add("Reading every table of the copy...");
        job.Add("Running your script inside one transaction, then rolling it back...");
        var code = await Exec(job, ["run", "--no-build", "--project", "src/MigProbe.Trial", "--", "--provider", provider, "--connection-env", TrialVariable, "--script", scriptFile, "--out", resultFile],
            new Dictionary<string, string?> { [TrialVariable] = connection }, secrets);
        job.ExitCode = code;
        if (code is not (0 or 10 or 20 or 40) || !File.Exists(resultFile)) { job.Fail(job.LastLine ?? "The rehearsal could not be completed."); return; }

        var report = JsonNode.Parse(File.ReadAllText(resultFile))!.AsObject();
        report["kind"] = "rehearsal";
        report["project"] = demo is not null ? "Example script on the demo database (" + demo + " data)" : request.Source is { Length: > 0 } ? request.Source : "SQL script";
        report["demo"] = demo;
        report["predictedRows"] = report["rows"]?.DeepClone();
        report["scriptText"] = script.Length > 20000 ? script[..20000] + "\n-- (shortened)" : script;
        if (code != 40)
        {
            var folderPath = Path.Combine(root, "results", "migprobe-checks");
            Directory.CreateDirectory(folderPath);
            var file = $"check-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            File.WriteAllText(Path.Combine(folderPath, file), report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            report["file"] = file;
        }
        job.Result = report.ToJsonString();
        try { Directory.Delete(work, true); } catch { }
    });
    return Results.Ok(new { id = job.Id });
});

var checkFile = new Regex(@"^check-\d{8}-\d{6}\.json$");

app.MapGet("/api/checks", () =>
{
    var folder = Path.Combine(root, "results", "migprobe-checks");
    if (!Directory.Exists(folder)) return Enumerable.Empty<object>();
    return Directory.GetFiles(folder, "check-*.json").OrderByDescending(f => f).Take(30).Select(f =>
    {
        var r = JsonNode.Parse(File.ReadAllText(f))!;
        return (object)new
        {
            file = Path.GetFileName(f), checkedAt = (string?)r["checkedAt"], project = (string?)r["project"], provider = (string?)r["provider"],
            database = (string?)r["database"], verdict = (string?)r["verdict"], rows = (long?)r["predictedRows"]
        };
    }).ToList();
});

app.MapGet("/api/checks/{file}", (string file) =>
    checkFile.IsMatch(file) && File.Exists(Path.Combine(root, "results", "migprobe-checks", file))
        ? Results.Content(File.ReadAllText(Path.Combine(root, "results", "migprobe-checks", file)), "application/json")
        : Results.NotFound());

// ---- results ---------------------------------------------------------------------------------------

app.MapGet("/api/results", () =>
{
    var results = Path.Combine(root, "results");
    if (!Directory.Exists(results)) return Enumerable.Empty<object>();
    return Directory.GetDirectories(results, "migprobe-*")
        .Where(d => File.Exists(Path.Combine(d, "predictions.json")))
        .OrderByDescending(d => File.GetLastWriteTime(Path.Combine(d, "predictions.json")))
        .Select(d =>
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(d, "predictions.json")));
            var records = doc.RootElement.EnumerateArray().ToList();
            return (object)new
            {
                name = Path.GetFileName(d),
                modified = File.GetLastWriteTime(Path.Combine(d, "predictions.json")),
                records = records.Count,
                correct = records.Count(r => r.GetProperty("correct").GetBoolean()),
                unknown = records.Count(r => r.GetProperty("verdict").GetString() == "Unknown")
            };
        }).ToList();
});

app.MapGet("/report/{folder}", (string folder) =>
{
    var dir = ResultFolder(folder);
    var template = Path.Combine(root, "tools", "migprobe_report.template.html");
    if (dir is null || !File.Exists(template)) return Results.NotFound();

    var selftest = new List<string[]>();
    var selftestFile = Path.Combine(dir, "selftest.md");
    if (File.Exists(selftestFile))
        foreach (var line in File.ReadAllLines(selftestFile))
        {
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Length == 6 && cells[1] is "SqlServer" or "PostgreSql") selftest.Add(cells);
        }
    var summaryFile = Path.Combine(dir, "summary.md");
    var run = File.Exists(summaryFile) ? Regex.Match(File.ReadAllText(summaryFile), @"^Run: (\S+ \S+)", RegexOptions.Multiline).Groups[1].Value : "";
    using var predictions = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "predictions.json")));
    var data = JsonSerializer.Serialize(new { folder = "results/" + folder, run, records = predictions.RootElement, selftest });
    return Results.Content(File.ReadAllText(template).Replace("/*DATA*/null", data.Replace("</", "<\\/")), "text/html; charset=utf-8");
});

app.MapGet("/download/{folder}/{file}", (string folder, string file) =>
{
    var dir = ResultFolder(folder);
    if (dir is null || file is not ("predictions.csv" or "predictions.json" or "summary.md")) return Results.NotFound();
    var path = Path.Combine(dir, file);
    return File.Exists(path) ? Results.File(path, "application/octet-stream", $"{folder}-{file}") : Results.NotFound();
});

Console.WriteLine($"MigProbe web: http://127.0.0.1:{port}   (Ctrl+C to stop)");
app.Run();

// ---- helpers ---------------------------------------------------------------------------------------

void StartJob(Job job, Func<Task> work) => _ = Task.Run(async () =>
{
    try
    {
        await work();
        if (job.Status == "running") job.Status = "done";
    }
    catch (Exception e)
    {
        job.Fail("Something went wrong inside the page: " + e.GetType().Name);
    }
});

async Task<int> Exec(Job job, IEnumerable<string> arguments, Dictionary<string, string?>? environment = null, string[]? secrets = null)
{
    var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var a in arguments) start.ArgumentList.Add(a);
    if (environment is not null) foreach (var (k, v) in environment) start.Environment[k] = v;
    using var process = Process.Start(start)!;
    DataReceivedEventHandler handler = (_, e) => { if (e.Data is not null) job.Add(Scrub(e.Data, secrets)); };
    process.OutputDataReceived += handler;
    process.ErrorDataReceived += handler;
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    await process.WaitForExitAsync();
    return process.ExitCode;
}

// Connection strings never reach the page: the value itself and any password= text are masked.
static string Scrub(string line, string[]? secrets)
{
    foreach (var secret in secrets ?? []) if (secret.Length > 3) line = line.Replace(secret, "***");
    return Regex.Replace(line, @"(?i)\b(password|pwd)\s*=\s*[^;\s]+", "$1=***");
}

// The demo runs on this app's own Docker containers (see DemoEngine). The demo programs read the server from these
// two variables, so the password never goes into a file the user has to edit or into the page.
static Dictionary<string, string?> DemoEnvironment(string provider, string server) =>
    provider == "SqlServer" ? new() { ["MIGPROBE_SQLSERVER"] = server } : new() { ["MIGPROBE_POSTGRES"] = server };

static string DemoDatabase(string provider, string server, string data)
{
    var name = $"migprobe_demo_{data}";
    if (provider == "SqlServer") return new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server) { InitialCatalog = name }.ConnectionString;
    return new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString;
}

string? ResultFolder(string folder)
{
    if (!folderName.IsMatch(folder)) return null;
    var dir = Path.Combine(root, "results", folder);
    return File.Exists(Path.Combine(dir, "predictions.json")) ? dir : null;
}

string? ResolveSet(string set)
{
    var full = Path.GetFullPath(Path.Combine(root, set));
    var allowed = Path.GetFullPath(Path.Combine(root, "scenarios")) + Path.DirectorySeparatorChar;
    return full.StartsWith(allowed, StringComparison.OrdinalIgnoreCase)
           && full.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
           && !Path.GetFileName(full).StartsWith("expected", StringComparison.OrdinalIgnoreCase)
           && File.Exists(full) ? full : null;
}

Freeze CheckFreeze()
{
    var note = Path.Combine(root, "docs", "MigProbe_v1_FREEZE.md");
    if (!File.Exists(note)) return new Freeze(false, 0, ["docs/MigProbe_v1_FREEZE.md is missing"]);
    var changed = new List<string>();
    var total = 0;
    foreach (Match m in Regex.Matches(File.ReadAllText(note), @"^\| `(.+?)` \| `([0-9a-f]{64})` \|", RegexOptions.Multiline))
    {
        total++;
        var path = Path.Combine(root, m.Groups[1].Value);
        var actual = File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : "";
        if (actual != m.Groups[2].Value) changed.Add(m.Groups[1].Value);
    }
    return new Freeze(changed.Count == 0 && total > 0, total, changed);
}

static async Task<bool> Reachable(int port)
{
    try
    {
        using var client = new TcpClient();
        using var timeout = new CancellationTokenSource(800);
        await client.ConnectAsync("127.0.0.1", port, timeout.Token);
        return true;
    }
    catch { return false; }
}

static string FindRoot()
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "src", "MigBench.sln"))) return dir.FullName;
    throw new InvalidOperationException("Run this from inside the MigBench-EF folder.");
}

record Freeze(bool Ok, int Total, List<string> Changed);

record CheckRequest(string? Project, string? Provider, string? Connection, string? Context, string? Demo, ConnectionFields? Fields);

record TrialRequest(string? Provider, string? Connection, ConnectionFields? Fields, string? Script, bool ConfirmCopy, string? Source, string? Demo);

record RunRequest(string Set, string? Only, List<string>? Providers, bool Keep, string? Name, string? Confirm);

class Job
{
    private readonly List<string> _lines = [];
    public required string Id { get; init; }
    public required string Folder { get; init; }
    public string Status { get; set; } = "running";
    public int? ExitCode { get; set; }
    public string? Error { get; set; }
    public string? Result { get; set; }
    public string? LastLine { get { lock (_lines) return _lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l)); } }
    public void Add(string line) { lock (_lines) _lines.Add(line); }
    public void Fail(string message) { Error = message; Status = "failed"; }
    public List<string> Snapshot() { lock (_lines) return [.. _lines]; }
}
