using System.Collections.Concurrent;
using System.Diagnostics;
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
app.UseStaticFiles();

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
    var secrets = new[] { connection, request.Connection?.Trim(), request.Fields?.Password }.OfType<string>().ToArray();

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
        if (demo is not null)
        {
            job.Add($"Preparing the demo database ({demo} data) on {provider}...");
            if (await Exec(job, [.. live, "demo-setup", "--assembly", assembly, "--provider", provider, "--data", demo], null, secrets) != 0)
            { job.Fail("The demo database could not be created. Is Docker running?"); return; }
        }

        job.Add("Step 2 of 2: reading the database (SELECT only) and predicting...");
        var resultFile = Path.Combine(work, "check.json");
        var checkArgs = new List<string>(live) { "check", "--assembly", assembly, "--provider", provider, "--out", resultFile };
        if (demo is not null) { checkArgs.Add("--demo"); checkArgs.Add(demo); }
        else { checkArgs.Add("--connection-env"); checkArgs.Add(ConnectionVariable); }
        if (!string.IsNullOrWhiteSpace(request.Context)) { checkArgs.Add("--context"); checkArgs.Add(request.Context); }

        var env = demo is null ? new Dictionary<string, string?> { [ConnectionVariable] = connection } : null;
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
