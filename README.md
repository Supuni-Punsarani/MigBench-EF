# MigBench-EF and MigProbe-EF

**MigBench-EF** is a benchmark of Entity Framework Core migrations whose outcome depends on the data already in the database. **MigProbe-EF** is a read-only preflight check for such migrations. Given an EF Core project and a database, it predicts one of four outcomes, plus the number of rows affected, using `SELECT` queries only:

| Outcome | Meaning |
|---|---|
| `Safe` | the migration runs and changes no stored value |
| `LoudFailure` | the migration fails on this data |
| `SilentDataChange` | the migration succeeds but changes or removes values |
| `Unknown` | the tool cannot tell (for example raw SQL it does not read) |

Supported: SQL Server 2022 and PostgreSQL 16, EF Core 10, .NET 10.

## Why

A migration can pass on a developer's empty database and then fail, or quietly truncate, round or drop values, on production data. Static checkers read only the migration text, so they give the same answer for every database. MigProbe reads the data.

## Results in brief

- **Held-out benchmark:** MigProbe v1 was built from 20 development scenarios, frozen, and run once on 40 held-out scenarios (240 predictions over two providers): 235 correct, 3 Unknown, 2 wrong, no false alarm on a safe migration.
- **Public sample databases:** 24 changes written down before the run (AdventureWorksLT and Pagila): 23 named correctly, 1 Unknown, none wrong.
- **AI-written migrations:** 120 migrations written by three Claude assistants for ten requests were applied to clean, boundary and dirty data. About 40% changed stored values even on good data. MigProbe raised no false alarm and was right on 92% of the rows where it gave a verdict inside its rule families, but answered Unknown on over a quarter of them, mostly because the migration contains raw SQL.

These come from one run on two engines and small, single-purpose scenarios; they show agreement on chosen cases, not how often harm happens in real projects. The full write-up (method, limits and departures from the plan) is kept outside this repository.

## Repository layout

| Path | Contents |
|---|---|
| `src/MigProbe` | the preflight library (rules, projection, read-only database access) |
| `src/MigProbe.Web` | local browser interface (paste SQL, drop a file or upload a project zip; history, dashboard) |
| `src/MigProbe.Trial` | rehearses a SQL script on a copy of a database and rolls it back (a measurement, not a prediction) |
| `src/MigProbe.Live` | command line: `MigProbe.Live check ...` |
| `src/MigProbe.Eval`, `src/MigBench.Runner` | benchmark runners and ground-truth executor |
| `src/MigProbe.Timing` | analysis time by table size |
| `src/RealData.*` | real-data study (AdventureWorksLT, Pagila) and the AI-migration study evaluator |
| `src/scenarios`, `src/pilot` | EF Core scenario projects |
| `scenarios/` | scenario lists, expected outcomes, freeze manifests, real-data cases, AI-study prompts, requests and saved answers |
| `tools/`, `scripts/` | analysis, comparison, reporting and freeze scripts (Python, PowerShell) |
| `docker/` | example Docker Compose file for the two databases |

## Set up

You need the .NET 10 SDK, Docker Desktop and, for the scripts, Python 3.

```powershell
Copy-Item docker/docker-compose.example.yml docker/docker-compose.yml
```

Replace every `<set-a-strong-password>` in the copy (the copy is git-ignored, never commit it), then start the databases:

```powershell
docker compose -f docker/docker-compose.yml up -d
dotnet build src/MigBench.sln
```

## Check a migration

In the browser:

```powershell
dotnet run --project src/MigProbe.Web
```

Open http://127.0.0.1:5088. There are three ways in:

- **Paste SQL or any text, or drop a `.sql` / `.txt` file.** The script is *rehearsed on a copy* of your database: run in one transaction, compared table by table, then rolled back. Use a copy or test database, never production; the page asks you to confirm.
- **Upload a zip of your EF Core project.** The project is built and its pending migrations are *predicted* by reading the data (`SELECT` only; nothing is changed).
- **Try an example.** Uses a demo database in two Docker containers of the app's own (`migprobe-demo-sqlserver`, `migprobe-demo-postgres`), created on first use. Docker Desktop must be running. Their generated passwords stay in `docker/demo.local.json`, which is not committed.

The older technical view (history, dashboard, benchmark) is at `/research.html`.

From the command line:

```powershell
dotnet run --project src/MigProbe.Live -- discover --assembly <dll>   # list contexts and migrations
dotnet run --project src/MigProbe.Live -- demo-setup                   # create the demo database
dotnet run --project src/MigProbe.Live -- check ...                    # run a check
```

Exit codes of `check`: 0 Safe, 10 SilentDataChange, 20 LoudFailure, 30 Unknown, 2 error. The options of `check` are described in the program's source (`src/MigProbe.Live/Program.cs`).

## Reproduce

| What | Command |
|---|---|
| Check the benchmark files are unchanged | `python scripts/freeze_evaluation.py` and again with `--provider PostgreSql` |
| Development-set run | `dotnet run --project src/MigProbe.Eval -- --set scenarios/week2/development.json --out results/migprobe-dev-rerun` |
| Comparison with existing checkers | `python tools/compare_baselines.py` |
| Analysis time by table size | `dotnet run -c Release --project src/MigProbe.Timing` |
| AI-migration study | `python scripts/freeze_prompts.py --check`, `python tools/run_study.py`, `python tools/aistudy_analysis.py` |

Result folders are generated and are not part of this repository.

## Rules for contributors

- MigProbe v1 is frozen. Its source files were hashed before the held-out run; do not edit them. A changed tool needs a new version number.
- The benchmark freeze manifests in `scenarios/week2/` store SHA-256 hashes of the scenario files. Files are kept byte-exact (`.gitattributes` disables line-ending conversion).
- Anyone writing new rules must not read the evaluation scenarios or their results.
- Never commit database passwords. `docker/docker-compose.yml` is ignored for that reason.

## Status

Research code for a thesis project; not a released product.
