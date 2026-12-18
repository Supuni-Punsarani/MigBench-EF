"""Read-only checks of the real-data cases in scenarios/realdata/cases.json (see docs/RQ5_Cases.md).

  python tools/realdata_cases.py counts    # run each case's count query on the live databases
  python tools/realdata_cases.py fill      # write the counts into cases.json where still empty
  python tools/realdata_cases.py dryrun    # run setup + change inside a transaction that is rolled back

The database passwords are read inside the containers; nothing is printed or written.
"""
import json, subprocess, sys, pathlib

FILE = pathlib.Path(__file__).resolve().parent.parent / "scenarios" / "realdata" / "cases.json"
SQLCMD = '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -W -h -1 -d {db} -Q "$0"'


def run(case, sql):
    if case["provider"] == "SqlServer":
        cmd = ["docker", "exec", "migbench-sqlserver", "bash", "-c", SQLCMD.format(db=case["dataset"]), "SET NOCOUNT ON; " + sql]
    else:
        cmd = ["docker", "exec", "migbench-postgres", "psql", "-U", "postgres", "-d", case["dataset"], "-tA", "-v", "ON_ERROR_STOP=1", "-c", sql]
    r = subprocess.run(cmd, capture_output=True, text=True, timeout=300)
    return r.returncode, (r.stdout + r.stderr).strip()


def main(mode):
    doc = json.loads(FILE.read_text(encoding="utf-8"))
    bad = 0
    for c in doc["cases"]:
        if mode in ("counts", "fill"):
            code, out = run(c, c["data_count_sql"])
            try:
                n = int(out.splitlines()[-1].strip())
            except Exception:
                print(f"{c['id']:9} QUERY FAILED: {out[:150]}"); bad += 1; continue
            if mode == "fill" and c["data_rows"] is None:
                c["data_rows"] = n
            same = c["data_rows"] == n
            bad += 0 if same else 1
            print(f"{c['id']:9} rows by data {n:5}  recorded {c['data_rows']}  {'ok' if same else 'DIFFERENT'}")
        else:
            body = "; ".join(c["setup"] + c["sql"])
            if c["provider"] == "SqlServer":
                sql = "BEGIN TRAN; " + body + "; ROLLBACK TRAN; SELECT 'rolled back'"
            else:
                sql = body + "; ROLLBACK"
            code, out = run(c, sql)
            ok = code == 0
            bad += 0 if ok else 1
            print(f"{c['id']:9} {'runs (rolled back)' if ok else 'FAILS: ' + out.replace(chr(10), ' ')[:170]}")
    if mode == "fill":
        with open(FILE, "w", encoding="utf-8", newline="\n") as f:
            f.write(json.dumps(doc, indent=2, ensure_ascii=False) + "\n")
    return 1 if bad else 0


sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "counts"))
