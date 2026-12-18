"""Part B evaluation: builds every saved AI migration, applies it to clean, boundary and dirty data, asks MigProbe.

  python tools/run_study.py [--prompts DIR] [--outputs DIR] [--out DIR] [--force]

Reads   scenarios/aistudy/prompts/Pnn.json
        scenarios/aistudy/outputs/<assistant>/<prompt>/<Engine>/<run>/{response.txt | Migration.cs, meta.json}
Writes  results/aistudy/results.csv, results/aistudy/summary.md, one JSON per migration under results/aistudy/json/
Builds in results/aistudy/_build (ignored by Git). Needs Docker databases running. Protocol: docs/RQ5_PartB_Protocol.md.
"""
import concurrent.futures, csv, json, math, pathlib, re, subprocess, sys, shutil, os

ROOT = pathlib.Path(__file__).resolve().parent.parent
arg = lambda k, d: pathlib.Path(sys.argv[sys.argv.index(k) + 1]) if k in sys.argv else d
PROMPTS = arg("--prompts", ROOT / "scenarios/aistudy/prompts")
OUTPUTS = arg("--outputs", ROOT / "scenarios/aistudy/outputs")
OUT = arg("--out", ROOT / "results/aistudy")
FORCE = "--force" in sys.argv
STUDY = ROOT / "src/RealData.Study/bin/Debug/net10.0/RealData.Study.dll"
NUGET = pathlib.Path.home() / ".nuget/packages"

CSPROJ = """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings>
<Nullable>enable</Nullable><NuGetAudit>false</NuGetAudit><AssemblyName>Candidate</AssemblyName></PropertyGroup>
<ItemGroup><PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.15" />
<PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.4" /></ItemGroup></Project>"""
USINGS = """global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Infrastructure;
global using Microsoft.EntityFrameworkCore.Migrations;
global using Microsoft.EntityFrameworkCore.Metadata;
global using Microsoft.EntityFrameworkCore.Migrations.Operations;
global using Microsoft.EntityFrameworkCore.Migrations.Operations.Builders;
"""


def extract(text):
    blocks = re.findall(r"```[a-zA-Z#]*\n(.*?)```", text, re.S)
    return max(blocks, key=len) if blocks else text


def jobs():
    prompts = {p.stem: json.loads(p.read_text(encoding="utf-8")) for p in PROMPTS.glob("*.json")}
    for run in sorted(OUTPUTS.glob("*/*/*/*")):
        if not run.is_dir(): continue
        assistant, pid, engine, name = run.relative_to(OUTPUTS).parts
        if pid not in prompts: continue
        yield dict(assistant=assistant, prompt=pid, engine=engine, run=name, dir=run, spec=prompts[pid])


def build(j):
    tag = f"{j['assistant']}_{j['prompt']}_{j['engine']}_{j['run']}"
    work = OUT / "_build" / tag
    j["tag"], j["work"] = tag, work
    code_file = j["dir"] / "Migration.cs"
    if code_file.exists(): code = code_file.read_text(encoding="utf-8")
    elif (j["dir"] / "response.txt").exists(): code = extract((j["dir"] / "response.txt").read_text(encoding="utf-8"))
    else: j["build"] = "no response"; return j
    if work.exists(): shutil.rmtree(work)
    work.mkdir(parents=True)
    (work / "Candidate.csproj").write_text(CSPROJ, encoding="utf-8")
    (work / "Model.cs").write_text(j["spec"]["model_before"], encoding="utf-8")
    (work / "Migration.cs").write_text(code, encoding="utf-8")
    (work / "GlobalUsings.cs").write_text(USINGS, encoding="utf-8")
    r = subprocess.run(["dotnet", "build", "-nologo", "-v", "q", "-o", str(work / "out"), "--source", str(NUGET)],
                       cwd=work, capture_output=True, text=True)
    errors = sorted({m for m in re.findall(r"error (CS\d+): ([^\[]*)", r.stdout + r.stderr)})
    j["build"] = "ok" if r.returncode == 0 else "failed"
    j["build_errors"] = [f"{c}: {m.strip()[:120]}" for c, m in errors[:3]]
    return j


def evaluate(j):
    resfile = OUT / "json" / f"{j['tag']}.json"
    if resfile.exists() and not FORCE: return json.loads(resfile.read_text(encoding="utf-8"))
    job = work_job = j["work"] / "job.json"
    d = j["spec"]["data"]
    job.write_text(json.dumps(dict(tag=j["tag"], providers=[j["engine"]], data=d)), encoding="utf-8")
    r = subprocess.run(["dotnet", str(STUDY), "run", "--assembly", str(j["work"] / "out/Candidate.dll"), "--job", str(job),
                        "--out", str(resfile)], capture_output=True, text=True, timeout=1800)
    if not resfile.exists():
        resfile.write_text(json.dumps(dict(tag=j["tag"], evaluated=[dict(harnessError=(r.stdout + r.stderr)[-300:])])), encoding="utf-8")
    result = json.loads(resfile.read_text(encoding="utf-8"))
    if any("harnessError" in e for e in result["evaluated"]):
        resfile.unlink()          # a failure of the harness (for example Docker not running) is never kept as a result
    return result


def wilson(k, n):
    if n == 0: return "n/a"
    z, p = 1.96, k / n
    c = (p + z * z / (2 * n)) / (1 + z * z / n)
    h = z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / (1 + z * z / n)
    return f"{k}/{n} ({100 * k / n:.0f}%, 95% {100 * (c - h):.0f}-{100 * (c + h):.0f}%)"


def main():
    (OUT / "json").mkdir(parents=True, exist_ok=True)
    todo = list(jobs())
    if not todo: print("no saved outputs found in", OUTPUTS); return 1
    if not STUDY.exists(): print("build src/RealData.Study first (dotnet build src/RealData.Study)"); return 1
    print(f"{len(todo)} migration(s); building…")
    with concurrent.futures.ThreadPoolExecutor(4) as pool: todo = list(pool.map(build, todo))
    rows = []
    for j in todo:
        base = dict(assistant=j["assistant"], prompt=j["prompt"], engine=j["engine"], run=j["run"], family=j["spec"]["family"], build=j["build"])
        if j["build"] != "ok":
            rows.append(dict(base, state="", note="; ".join(j.get("build_errors", [])))); print(j["tag"], "build", j["build"]); continue
        res = evaluate(j)
        for e in res["evaluated"]:
            if "notAMigration" in e: rows.append(dict(base, build="no migration", state=e.get("state", ""), note=e["notAMigration"][:150])); continue
            if "harnessError" in e or "dataLoadFailed" in e:
                rows.append(dict(base, state=e.get("state", ""), note="harness: " + str(e.get("harnessError") or e.get("dataLoadFailed"))[:150])); continue
            probe, truth = e["probe"], e["truth"]
            verdict = probe.get("verdict", "ProbeError")
            rows.append(dict(base, state=e["state"], truth=truth["outcome"], truth_rows=truth["rows"], db_error=truth.get("databaseError") or truth.get("generationError") or "",
                             migprobe=verdict, predicted_rows=probe.get("rows"), rule=probe.get("rule"),
                             agrees=(verdict == truth["outcome"]), unknown=(verdict == "Unknown")))
        print(j["tag"], "done")
    cols = ["assistant", "prompt", "engine", "run", "family", "build", "state", "truth", "truth_rows", "db_error", "migprobe", "predicted_rows", "rule", "agrees", "unknown", "note"]
    with open(OUT / "results.csv", "w", encoding="utf-8", newline="") as f:
        w = csv.DictWriter(f, cols, extrasaction="ignore"); w.writeheader(); w.writerows(rows)
    summarize(rows)
    return 0


def summarize(rows):
    lines = ["# Part B: AI-written migrations", "", "Generated by `python tools/run_study.py`. Unit: one migration for one engine; each is evaluated on clean, boundary and dirty data. Intervals are Wilson 95% and approximate, because prompts repeat across assistants and runs.", ""]
    for a in sorted({r["assistant"] for r in rows}):
        mine = [r for r in rows if r["assistant"] == a]
        migs = {(r["prompt"], r["engine"], r["run"]) for r in mine}
        ok = {(r["prompt"], r["engine"], r["run"]) for r in mine if r["build"] == "ok"}
        ev = [r for r in mine if r["build"] == "ok" and r.get("truth")]
        dirty = [r for r in ev if r["state"] == "dirty"]
        silent = {(r["prompt"], r["engine"], r["run"]) for r in ev if r["truth"].startswith("SilentDataChange")}
        fails = {(r["prompt"], r["engine"], r["run"]) for r in ev if r["truth"].startswith("LoudFailure")}
        known = [r for r in ev if not r["unknown"]]
        lines += [f"## {a}", "",
                  f"- migrations: {len(migs)}; builds: {wilson(len(ok), len(migs))}",
                  f"- fail on some data state: {wilson(len(fails), len(ok))}",
                  f"- change data silently on some data state: {wilson(len(silent), len(ok))}",
                  f"- MigProbe verdict equals the measured outcome (all states): {wilson(sum(1 for r in known if r['agrees']), len(known))}; Unknown: {sum(1 for r in ev if r['unknown'])} of {len(ev)}",
                  f"- on dirty data: fail {sum(1 for r in dirty if r['truth'].startswith('LoudFailure'))}, silent {sum(1 for r in dirty if r['truth'].startswith('SilentDataChange'))}, safe {sum(1 for r in dirty if r['truth'] == 'Safe')} of {len(dirty)}", ""]
    miss = [r for r in rows if r.get("truth") and not r["agrees"] and not r["unknown"]]
    if miss:
        lines += ["## Where MigProbe's verdict differs from the measured outcome", "", "| assistant | prompt | engine | run | state | measured | MigProbe |", "|---|---|---|---|---|---|---|"]
        lines += [f"| {r['assistant']} | {r['prompt']} | {r['engine']} | {r['run']} | {r['state']} | {r['truth']} | {r['migprobe']} |" for r in miss]
        lines.append("")
    lines += ["Not covered: whether EF Core's scaffolding warning or SafeMigrations would have flagged each migration. Standard usings are supplied when building; record that in the paper.", ""]
    (OUT / "summary.md").write_text("\n".join(lines), encoding="utf-8")
    print("\n".join(lines))


sys.exit(main())
