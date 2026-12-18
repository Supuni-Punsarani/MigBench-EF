"""Turns a MigProbe.Eval result folder into one self-contained report.html.

    python tools/migprobe_report.py results/migprobe-dev

Reads predictions.json (and selftest.md when present). Changes nothing else, and is not part of the
frozen MigProbe v1 files: it only draws what the runner already wrote.
"""
import json
import os
import re
import sys

folder = sys.argv[1]
with open(os.path.join(folder, "predictions.json"), encoding="utf-8") as f:
    records = json.load(f)

selftest = []
path = os.path.join(folder, "selftest.md")
if os.path.exists(path):
    with open(path, encoding="utf-8") as f:
        for line in f:
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            if len(cells) == 6 and cells[1] in ("SqlServer", "PostgreSql"):
                selftest.append(cells)

summary = ""
path = os.path.join(folder, "summary.md")
if os.path.exists(path):
    with open(path, encoding="utf-8") as f:
        match = re.search(r"^Run: (\S+ \S+)", f.read(), re.M)
        summary = match.group(1) if match else ""

data = json.dumps({
    "folder": folder.replace("\\", "/"),
    "run": summary,
    "records": records,
    "selftest": selftest,
}).replace("</", "<\\/")

page = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "migprobe_report.template.html"),
            encoding="utf-8").read()
with open(os.path.join(folder, "report.html"), "w", encoding="utf-8", newline="\n") as out:
    out.write(page.replace("/*DATA*/null", data))
print("wrote", os.path.join(folder, "report.html"), "from", len(records), "records")
