"""Dates and hashes the Part B prompts, and checks them later.

  python scripts/freeze_prompts.py            # write scenarios/aistudy/PROMPTS_FREEZE.txt (refuses to overwrite)
  python scripts/freeze_prompts.py --check    # compare the folder with the freeze

Run the first form once, after the last prompt is written and before the first generation.
"""
import hashlib, pathlib, sys, datetime

root = pathlib.Path(__file__).resolve().parent.parent / "scenarios" / "aistudy"
freeze = root / "PROMPTS_FREEZE.txt"
files = sorted(p for p in (root / "prompts").glob("*.json"))


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


if "--check" in sys.argv:
    if not freeze.exists():
        print("no freeze yet"); sys.exit(1)
    recorded = {}
    for line in freeze.read_text(encoding="utf-8").splitlines():
        if line and not line.startswith("#"):
            h, name = line.split("  ", 1)
            recorded[name] = h
    bad = [n for n, h in recorded.items() if not (root / "prompts" / n).exists() or sha(root / "prompts" / n) != h]
    extra = [p.name for p in files if p.name not in recorded]
    for n in bad: print("CHANGED or missing:", n)
    for n in extra: print("NOT in the freeze:", n)
    print("unchanged, all %d frozen prompts match." % len(recorded) if not bad and not extra else "FREEZE BROKEN")
    sys.exit(0 if not bad and not extra else 1)

if freeze.exists():
    print("PROMPTS_FREEZE.txt exists already; a freeze is written once."); sys.exit(1)
if not files:
    print("no prompts in scenarios/aistudy/prompts"); sys.exit(1)
lines = ["# Part B prompts frozen on %s, before the first generation." % datetime.date.today().isoformat()]
lines += ["%s  %s" % (sha(p), p.name) for p in files]
with open(freeze, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(lines) + "\n")
print("froze %d prompts" % len(files))
