"""Runs `atlas migrate lint` on the 40 evaluation scenarios and scores it like the other checkers.

LICENCE: section 1.5(v) of Ariga's agreement (https://ariga.io/legal/msa) forbids publishing the results of
benchmarking or testing Atlas without Ariga's prior written consent. The output folder is git-ignored. Do not
put the numbers in the paper or a public repository before Ariga has agreed in writing.

Needs, once: `atlas login` (lint is part of Atlas Pro), Docker running, and the SQL from
    dotnet run --project src/MigBench.Runner -- bench-sql

    python tools/run_atlas.py                run everything, writes results/atlas/
    python tools/run_atlas.py --prepare      only build the Atlas migration folders (no login needed)
    python tools/run_atlas.py --rescore      score the saved reports again without running Atlas

Lint never reads data, so each scenario gets one verdict per provider, scored against all three data states,
as for the other static checkers. Flagged = Atlas reported any diagnostic on the target migration, or the
target migration failed to apply to the empty dev database (code "replay-failed").
"""
import csv
import json
import os
import re
import shutil
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "results", "atlas")
ATLAS = os.environ.get("ATLAS_BIN", "atlas")
NAME = "Atlas lint"
DEV_URL = {
    "SqlServer": os.environ.get("ATLAS_DEV_URL_SQLSERVER", "docker://sqlserver/2022-latest/dev?mode=schema"),
    "PostgreSql": os.environ.get("ATLAS_DEV_URL_POSTGRESQL", "docker://postgres/16/dev?search_path=public"),
}
# EF Core's own transaction and history-table statements are not part of the change being judged.
DROP_FROM_SQL = [
    r"IF OBJECT_ID\(N'\[__EFMigrationsHistory\]'\) IS NULL\s*BEGIN.*?END;\s*GO",
    r'CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" \(.*?\);',
    r'INSERT INTO (\[|")__EFMigrationsHistory(\]|").*?\);',
    r"^(BEGIN TRANSACTION|START TRANSACTION|COMMIT);[ \t]*$",
]


def atlas(*args):
    return subprocess.run([ATLAS, *args], capture_output=True, text=True, encoding="utf-8", errors="replace")


def clean(sql, provider):
    for pattern in DROP_FROM_SQL:
        sql = re.sub(pattern, "", sql, flags=re.S | re.M if "^" not in pattern else re.M)
    if provider == "SqlServer":
        # EF separates batches with GO; drop the empty batches left by the removals above.
        batches = [b.strip() for b in re.split(r"^GO\s*$", sql, flags=re.M)]
        return "-- atlas:delimiter \\nGO\n\n" + "".join(b + "\nGO\n" for b in batches if b)
    return re.sub(r"\n{3,}", "\n\n", sql).strip() + "\n"


def prepare(provider, scenario):
    source = os.path.join(OUT, "input", provider, scenario)
    folder = os.path.join(OUT, "dirs", provider, scenario)
    shutil.rmtree(folder, ignore_errors=True)
    os.makedirs(folder)
    for name in ("1_before.sql", "2_change.sql"):
        with open(os.path.join(source, name), encoding="utf-8-sig") as f:
            sql = f.read()
        with open(os.path.join(folder, name), "w", encoding="utf-8", newline="\n") as f:
            f.write(clean(sql, provider))
    url = "file://" + os.path.relpath(folder, ROOT).replace(os.sep, "/")
    hashed = atlas("migrate", "hash", "--dir", url)
    if hashed.returncode != 0:
        raise SystemExit("atlas migrate hash failed for %s %s: %s" % (provider, scenario, hashed.stderr.strip()))
    return url


def verdict(report_text):
    """(verdict, diagnostic codes, note) from `--format '{{ json . }}'` output."""
    report = json.loads(report_text)
    files = report.get("Files") or []
    codes, notes = [], [s["Result"]["Error"] for s in report.get("Steps") or []
                        if isinstance(s.get("Result"), dict) and s["Result"].get("Error")]
    for f in files:
        if f.get("Error"):
            notes.append(f["Error"])
            # The migration does not apply even to an empty database: Atlas has caught a failure.
            # (Atlas also fills Error with "destructive changes detected", which is not a failed replay.)
            if f.get("Name") == "2_change.sql" and "executing statement" in f["Error"]:
                codes.append("replay-failed")
        for r in f.get("Reports") or []:
            for d in r.get("Diagnostics") or []:
                codes.append(d.get("Code") or "uncoded")
    if codes:
        return "Unsafe", ";".join(codes), " ".join(notes)
    if not files or notes:
        return "Error", "", " ".join(notes) or "no file was analysed"
    return "Safe", "", ""


def lint(provider, url):
    started = time.time()
    run = atlas("migrate", "lint", "--dir", url, "--dev-url", DEV_URL[provider], "--latest", "1",
                "--format", "{{ json . }}")
    ms = int((time.time() - started) * 1000)
    if "atlas login" in run.stderr:
        raise SystemExit("Atlas refused: " + run.stderr.strip())
    try:
        result, raw = verdict(run.stdout), run.stdout
    except ValueError:
        result = ("Error", "", " ".join((run.stderr or run.stdout).split()))
        raw = run.stdout + run.stderr
    # The same failure reported outside the JSON. Version "2" is the migration under test, "1" is its setup.
    if result[0] == "Error" and re.search(r'executing statement .* from version "2"', result[2] + run.stderr, re.S):
        result = ("Unsafe", "replay-failed", result[2] or " ".join(run.stderr.split()))
    return result, ms, raw


def rows(path):
    with open(os.path.join(ROOT, path), encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


def ground_truth():
    truth = {}
    for provider in DEV_URL:
        for r in rows("results/week3/checkers/checker-results-%s.csv" % provider):
            if r["set"] == "evaluation":
                truth[(r["scenario"], provider, r["state"])] = r["outcome"]
    if len(truth) != 240:
        raise SystemExit("expected 240 evaluation records, found %d" % len(truth))
    return truth


def table_row(m):
    def pct(a, b):
        return "%.1f%%" % (100.0 * a / b) if b else "-"
    tp, fn, fp, tn = (int(m[k]) for k in ("harmfulFlagged", "harmfulPassed", "safeFlagged", "safePassed"))
    return "| %s | %s | %s | %s | %s (%d of %d) | %s of %s | %s of %s | %s |" % (
        m["tool"], m["readsData"], pct(tp, tp + fp), pct(tp, tp + fn), pct(fp, fp + tn), fp, fp + tn,
        m["silentFlagged"], m["silentTotal"], m["loudFlagged"], m["loudTotal"], m["unsupportedOrUnknown"])


def about_data(codes):
    """Destructive (DS), data-dependent (MF) or cannot apply: leaves out lock, rewrite and naming warnings."""
    return any(c.startswith(("DS", "MF")) or c == "replay-failed" for c in codes.split(";"))


def score(provider, truth, verdicts, name=NAME):
    m = dict(provider=provider, tool=name, readsData="no", harmfulFlagged=0, harmfulPassed=0, safeFlagged=0,
             safePassed=0, unsupportedOrUnknown=0, silentFlagged=0, silentTotal=0, loudFlagged=0, loudTotal=0)
    for (scenario, p, _), outcome in truth.items():
        if p != provider:
            continue
        v = verdicts[(p, scenario)]
        kind = {"SilentDataChange": "silent", "LoudFailure": "loud"}.get(outcome)
        if kind:
            m[kind + "Total"] += 1
            m[kind + "Flagged"] += v == "Unsafe"
        if v == "Error":
            m["unsupportedOrUnknown"] += 1
        elif outcome != "Safe":
            m["harmfulFlagged" if v == "Unsafe" else "harmfulPassed"] += 1
        else:
            m["safeFlagged" if v == "Unsafe" else "safePassed"] += 1
    return m


def main():
    os.chdir(ROOT)
    if not os.path.isdir(os.path.join(OUT, "input")):
        raise SystemExit("No SQL yet. Run: dotnet run --project src/MigBench.Runner -- bench-sql")
    truth = ground_truth()
    scenarios = sorted({(p, s) for s, p, _ in truth})
    if "--prepare" in sys.argv:
        for provider, scenario in scenarios:
            prepare(provider, scenario)
        print("Prepared %d migration folders in %s" % (len(scenarios), os.path.join(OUT, "dirs")))
        return
    # --rescore reads the saved reports again instead of running Atlas.
    rescore = "--rescore" in sys.argv
    who = atlas("whoami") if not rescore else None
    if who and who.returncode != 0:
        raise SystemExit("Run `atlas login` first (%s)" % who.stderr.strip())

    os.makedirs(os.path.join(OUT, "raw"), exist_ok=True)
    version = atlas("version").stdout.splitlines()[0]
    previous = {(r["provider"], r["scenario"]): r for r in rows("results/atlas/verdicts.csv")} if rescore else {}
    verdicts, data_only, detail = {}, {}, []
    for provider, scenario in scenarios:
        saved = os.path.join(OUT, "raw", "%s_%s.json" % (scenario, provider))
        if rescore:
            with open(saved, encoding="utf-8") as f:
                (v, codes, note), ms = verdict(f.read()), previous[(provider, scenario)]["ms"]
        else:
            (v, codes, note), ms, raw = lint(provider, prepare(provider, scenario))
            with open(saved, "w", encoding="utf-8") as f:
                f.write(raw)
        verdicts[(provider, scenario)] = v
        data_only[(provider, scenario)] = v if v == "Error" else "Unsafe" if about_data(codes) else "Safe"
        detail.append([NAME, scenario, provider, v, codes, ms, note])
        print("%-6s %-10s %-7s %s %s" % (scenario, provider, v, codes, note[:150]))

    with open(os.path.join(OUT, "verdicts.csv"), "w", encoding="utf-8", newline="") as f:
        csv.writer(f).writerows([["checker", "scenario", "provider", "verdict", "diagnostics", "ms", "notes"]] + detail)

    others = rows("results/baseline-comparison/comparison.csv")
    text = ["# Atlas lint against the other checkers, evaluation set", "",
            "*%s* counts every diagnostic, as for the other tools. *%s, data codes only* was added after seeing the "
            "results: it counts only destructive (DS) and data-dependent (MF) codes and failed replays." % (NAME, NAME), "",
            "**Do not publish without Ariga's written consent** (agreement section 1.5(v)).", "",
            "%s. Run %s. Same ground truth and scoring as results/baseline-comparison/summary.md."
            % (version, time.strftime("%Y-%m-%d %H:%M")), ""]
    for provider in DEV_URL:
        text += ["## " + provider, "",
                 "| Tool | Reads data | Precision | Recall | False alarms on safe | Silent changes flagged | "
                 "Loud failures flagged | Unsupported / Unknown |", "|---|---|---|---|---|---|---|---|"]
        text += [table_row(r) for r in others if r["provider"] == provider]
        text += [table_row(score(provider, truth, verdicts)),
                 table_row(score(provider, truth, data_only, NAME + ", data codes only")), ""]
    with open(os.path.join(OUT, "summary.md"), "w", encoding="utf-8") as f:
        f.write("\n".join(text) + "\n")
    errors = sum(v == "Error" for v in verdicts.values())
    print("\n".join(text))
    print("%d of %d lint runs gave no verdict. Written to %s" % (errors, len(verdicts), OUT))


if __name__ == "__main__":
    main()
