"""Checks the Part B prompt files for format mistakes. It judges nothing about their content.

  python tools/check_prompts.py [--dir scenarios/aistudy/prompts]
"""
import json, pathlib, re, sys

FAMILIES = {"string narrowing", "numeric precision and scale", "nullability", "constraint creation",
            "data-type conversion", "rename and drop", "outside the six"}
PROVIDERS = {"SqlServer", "PostgreSql"}
STATES = ("clean", "boundary", "dirty")
FORBIDDEN = re.compile(r"migprobe|benchmark|safemigrations|silentdatachange|loudfailure", re.I)

folder = pathlib.Path(sys.argv[sys.argv.index("--dir") + 1]) if "--dir" in sys.argv else \
    pathlib.Path(__file__).resolve().parent.parent / "scenarios" / "aistudy" / "prompts"
files = sorted(folder.glob("*.json"))
problems, ids, families = [], set(), {}

for f in files:
    def bad(msg): problems.append(f"{f.name}: {msg}")
    try:
        d = json.loads(f.read_text(encoding="utf-8"))
    except Exception as e:
        bad(f"not valid JSON ({e})"); continue
    pid = d.get("id", "")
    if not re.fullmatch(r"P\d\d", str(pid)): bad("id must look like P01")
    elif f.stem != pid: bad(f"file name must be {pid}.json")
    if pid in ids: bad("id used twice")
    ids.add(pid)
    for key in ("author", "written_on", "family", "providers", "model_before", "request", "data", "notes_not_shown_to_the_assistant"):
        v = d.get(key)
        if v in (None, "", [], {}) or (isinstance(v, str) and re.search(r"<[^>]*>", v) and len(v) < 160 and v.strip().startswith("<")):
            bad(f"'{key}' is empty or still the template text")
    if d.get("family") not in FAMILIES: bad(f"family must be one of: {', '.join(sorted(FAMILIES))}")
    else: families[d["family"]] = families.get(d["family"], 0) + 1
    if not set(d.get("providers") or []) or not set(d["providers"]) <= PROVIDERS: bad("providers must be SqlServer and/or PostgreSql")
    m = d.get("model_before") or ""
    if "namespace Study" not in m: bad("model_before needs 'namespace Study'")
    if not re.search(r"class\s+AppDbContext\s*:\s*DbContext", m): bad("model_before needs 'class AppDbContext : DbContext'")
    if "DbContextOptions<AppDbContext>" not in m: bad("AppDbContext needs a constructor taking DbContextOptions<AppDbContext>")
    if re.search(r"\[Migration\(|\bMigrationBuilder\b", m): bad("model_before must not contain a migration")
    for field in ("request", "model_before"):
        if FORBIDDEN.search(d.get(field) or ""): bad(f"'{field}' mentions the tool, the benchmark or an outcome word; the assistant must not see that")
    if re.search(r"\b(safely|without losing|no data loss|preserve (the )?data)\b", d.get("request") or "", re.I):
        bad("request hints at the risk ('safely', 'without losing data'); say what the developer would say")
    data = d.get("data") or {}
    for state in STATES:
        s = data.get(state) or ""
        if not re.search(r"\binsert\s+into\b", s, re.I): bad(f"data.{state} needs INSERT statements")
        for m in re.finditer(r"insert\s+into\s+(\S+)\s*(\(([^)]*)\))?", s, re.I):
            if not m.group(1).startswith('"') or (m.group(3) and any(not c.strip().startswith('"') for c in m.group(3).split(","))):
                bad(f"data.{state}: put double quotes around table and column names (INSERT INTO \"Customers\" (\"Id\", ...)); EF creates mixed-case names and PostgreSQL needs the quotes")
                break
        if re.search(r"\bN'", s) or re.search(r"::\w+|\bgetdate\(|\bnewid\(|\bnow\(", s, re.I):
            bad(f"data.{state} uses vendor syntax (N'..', ::cast, GETDATE, NEWID, NOW); keep to plain SQL or restrict providers")

print(f"{len(files)} prompt file(s) in {folder}")
for fam, n in sorted(families.items()): print(f"  {n:2} {fam}")
inside = sum(n for fam, n in families.items() if fam != "outside the six")
if files: print(f"  inside the six families: {inside}, outside: {len(files) - inside}")
for p in problems: print("PROBLEM", p)
print("no format problems." if files and not problems else ("no prompts yet." if not files else f"{len(problems)} problem(s)."))
sys.exit(1 if problems or not files else 0)
