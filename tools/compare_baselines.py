"""Compares MigProbe's held-out predictions with the Week 3 checker runs, on the same ground truth.

Ground truth is the Week 2 / Week 3 execution labels (results/week2, results/week3), which were produced
and frozen before MigProbe was written. It does not use MigProbe.Eval's own observer.
"Flagged" follows the Week 3 definition: the checker reported the migration as unsafe or gave a warning.
For MigProbe that is LoudFailure or SilentDataChange; Unknown counts as unsupported, like the checkers'
unsupported verdicts, and is left out of the rates.

    python tools/compare_baselines.py        writes results/baseline-comparison/
"""
import csv
import json
import os

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def rows(path):
    with open(os.path.join(ROOT, path), encoding="utf-8-sig", newline="") as f:
        return list(csv.DictReader(f))


checker_rows = (rows("results/week3/checkers/checker-results-SqlServer.csv")
                + rows("results/week3/checkers/checker-results-PostgreSql.csv"))
with open(os.path.join(ROOT, "results/migprobe-eval/predictions.json"), encoding="utf-8-sig") as f:
    predictions = json.load(f)

# Ground truth per record, as recorded by the Week 3 checker run (identical for every checker).
truth = {}
for r in checker_rows:
    if r["set"] != "evaluation":
        continue
    key = (r["scenario"], r["provider"], r["state"])
    if truth.setdefault(key, r["outcome"]) != r["outcome"]:
        raise SystemExit("checkers disagree on the ground truth of %s" % (key,))

keys = {(p["scenario"], p["provider"], p["state"]) for p in predictions}
if keys != set(truth):
    raise SystemExit("record sets differ: MigProbe %d, ground truth %d" % (len(keys), len(truth)))

tools = {}
for r in checker_rows:
    if r["set"] != "evaluation":
        continue
    v = r["verdict"]
    state = "flag" if r["score"] in ("TP", "FP") else "pass" if r["score"] in ("TN", "FN") else "other"
    tools.setdefault(r["checker"], {})[(r["scenario"], r["provider"], r["state"])] = (state, v)
tools["MigProbe v1"] = {
    (p["scenario"], p["provider"], p["state"]):
        ("other" if p["verdict"] == "Unknown" else "pass" if p["verdict"] == "Safe" else "flag", p["verdict"])
    for p in predictions}

READS = {r["checker"]: r["readsData"] for r in checker_rows}
READS["MigProbe v1"] = "yes"


def measure(name, provider):
    m = dict(tp=0, fn=0, fp=0, tn=0, other=0, silent=0, silent_all=0, loud=0, loud_all=0)
    for key, outcome in truth.items():
        if key[1] != provider:
            continue
        state = tools[name].get(key, ("other", ""))[0]
        harmful = outcome != "Safe"
        kind = {"SilentDataChange": "silent", "LoudFailure": "loud"}.get(outcome)
        if kind:
            m[kind + "_all"] += 1
            m[kind] += state == "flag"
        if state == "other":
            m["other"] += 1
        elif harmful:
            m["tp" if state == "flag" else "fn"] += 1
        else:
            m["fp" if state == "flag" else "tn"] += 1
    return m


def pct(a, b):
    return "%.1f%%" % (100.0 * a / b) if b else "-"


out = os.path.join(ROOT, "results", "baseline-comparison")
os.makedirs(out, exist_ok=True)
text = ["# MigProbe v1 against the existing checkers, evaluation set", "",
        "Ground truth: the frozen Week 2 and Week 3 execution labels. 120 records per database.",
        "Flagged = unsafe or warning. Unsupported, error and Unknown are left out of the rates.", ""]
table = [["provider", "tool", "readsData", "harmfulFlagged", "harmfulPassed", "safeFlagged", "safePassed",
          "unsupportedOrUnknown", "silentFlagged", "silentTotal", "loudFlagged", "loudTotal"]]
order = ["EfMigrationSafety.Cli", "SchemaFlow lint", "MigrationGuard", "MigrationTester",
         "SafeMigrations preflight", "EF Core scaffold warning", "MigProbe v1"]
missing = set(tools) - set(order)
if missing:
    raise SystemExit("unlisted checkers: %s" % missing)
for provider in ("SqlServer", "PostgreSql"):
    text += ["## " + provider, "",
             "| Tool | Reads data | Precision | Recall | False alarms on safe | Silent changes flagged | "
             "Loud failures flagged | Unsupported / Unknown |",
             "|---|---|---|---|---|---|---|---|"]
    for name in order:
        m = measure(name, provider)
        table.append([provider, name, READS[name], m["tp"], m["fn"], m["fp"], m["tn"], m["other"],
                      m["silent"], m["silent_all"], m["loud"], m["loud_all"]])
        text.append("| %s | %s | %s | %s | %s (%d of %d) | %d of %d | %d of %d | %d |" % (
            name, READS[name], pct(m["tp"], m["tp"] + m["fp"]), pct(m["tp"], m["tp"] + m["fn"]),
            pct(m["fp"], m["fp"] + m["tn"]), m["fp"], m["fp"] + m["tn"],
            m["silent"], m["silent_all"], m["loud"], m["loud_all"], m["other"]))
    text.append("")

text += ["## MigProbe's exact outcome against this ground truth", ""]
for provider in ("SqlServer", "PostgreSql"):
    mine = [p for p in predictions if p["provider"] == provider]
    wrong = [p for p in mine if p["verdict"] != truth[(p["scenario"], provider, p["state"])]]
    text.append("- %s: %d of %d correct. Not correct: %s." % (
        provider, len(mine) - len(wrong), len(mine),
        ", ".join("%s %s (%s, truth %s)" % (p["scenario"], p["state"], p["verdict"],
                                           truth[(p["scenario"], provider, p["state"])]) for p in wrong) or "none"))
    differs = [p for p in mine if p["observed"] != truth[(p["scenario"], provider, p["state"])]]
    text.append("  The MigProbe runner's observer disagrees with this ground truth on: %s." % (
        ", ".join("%s %s" % (p["scenario"], p["state"]) for p in differs) or "no record"))

# H1: can a tool tell the data states of one scenario apart? Only scenarios whose three states do not all have
# the same true outcome class (some harmful, some safe) can show it.
family = {(p["scenario"]): p["family"] for p in predictions}
text += ["", "## Telling clean, boundary and dirty data apart (H1)", "",
         "Scenarios where some states are harmful and some are safe. *Separates*: the tool flags exactly the harmful states "
         "and passes the safe ones. *Same for all states*: it gives one answer for every state.", "",
         "| Provider | Tool | Reads data | Mixed scenarios | Separates | Same for all states | Other |", "|---|---|---|---|---|---|---|"]
for provider in ("SqlServer", "PostgreSql"):
    scenarios = sorted({k[0] for k in truth if k[1] == provider})
    mixed = [sc for sc in scenarios
             if len({truth[(sc, provider, st)] == "Safe" for st in ("clean", "boundary", "dirty")}) == 2]
    for name in order:
        sep = same = other = 0
        for sc in mixed:
            states = [tools[name].get((sc, provider, st), ("other", ""))[0] for st in ("clean", "boundary", "dirty")]
            harmful = [truth[(sc, provider, st)] != "Safe" for st in ("clean", "boundary", "dirty")]
            if "other" in states: other += 1
            elif all((x == "flag") == h for x, h in zip(states, harmful)): sep += 1
            elif len(set(states)) == 1: same += 1
        text.append("| %s | %s | %s | %d | %d | %d | %d |" % (provider, name, READS[name], len(mixed), sep, same, other))

# RQ3: where do the tools go wrong, by change family? (flagged a safe record, or passed a harmful one)
text += ["", "## Mistakes by change family, records (RQ3)", "",
         "A mistake is a false alarm (flagged a safe record) or a miss (passed a harmful one). Unsupported and Unknown are not counted.", ""]
families = sorted(set(family.values()))
text += ["| Provider | Tool | " + " | ".join(families) + " |", "|---|---|" + "---|" * len(families)]
for provider in ("SqlServer", "PostgreSql"):
    for name in order:
        counts = {f: 0 for f in families}
        for key, outcome in truth.items():
            if key[1] != provider: continue
            state = tools[name].get(key, ("other", ""))[0]
            if state == "other": continue
            if (state == "flag") != (outcome != "Safe"): counts[family[key[0]]] += 1
        text.append("| %s | %s | %s |" % (provider, name, " | ".join(str(counts[f]) for f in families)))

with open(os.path.join(out, "summary.md"), "w", encoding="utf-8") as f:
    f.write("\n".join(text) + "\n")
with open(os.path.join(out, "comparison.csv"), "w", encoding="utf-8", newline="") as f:
    csv.writer(f).writerows(table)
print("\n".join(text))
