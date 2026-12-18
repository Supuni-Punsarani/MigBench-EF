"""Freeze the evaluation set, or check that it has not changed since it was frozen.

    python scripts/freeze_evaluation.py                          check the SQL Server freeze
    python scripts/freeze_evaluation.py --write                  create it (refuses to replace an existing one)
    python scripts/freeze_evaluation.py --provider PostgreSql    the same for PostgreSQL

A manifest holds a SHA-256 hash of the evaluation scenarios, their migrations and models for one provider,
and their ground-truth labels. Line endings are normalised, so a Git checkout does not change the hashes.
The labels are hashed without the duration column, which differs from run to run.
"""
import csv
import datetime
import hashlib
import io
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SCENARIOS = ROOT / 'scenarios' / 'week2'
EVALUATION = SCENARIOS / 'evaluation.json'
# provider: manifest, folder holding the labels, name used in text, extra files that belong to the freeze
PROVIDERS = {
    'SqlServer': ('FREEZE_MANIFEST.txt', 'week2', 'SQL Server', []),
    'PostgreSql': ('FREEZE_MANIFEST_PostgreSql.txt', 'week3', 'PostgreSQL', ['expected-PostgreSql.json']),
}


def sha(data):
    return hashlib.sha256(data.replace(b'\r\n', b'\n')).hexdigest()


def labels(path):
    """The evaluation labels in a stable text form."""
    with open(str(path), encoding='utf-8-sig', newline='') as f:
        rows = [r for r in csv.DictReader(f) if r['set'] == 'evaluation']
    columns = ['scenario', 'state', 'outcome', 'errorCode', 'rowsBefore', 'changedRows', 'migrationRecorded']
    out = io.StringIO()
    writer = csv.writer(out, lineterminator='\n')
    writer.writerow(columns)
    for row in sorted(rows, key=lambda r: (r['scenario'], r['state'])):
        writer.writerow([row[c] for c in columns])
    return len(rows), out.getvalue().encode('utf-8')


def current(provider):
    _, week, _, extra = PROVIDERS[provider]
    project = ROOT / 'src' / 'scenarios' / ('MigBench.Scenarios.' + provider)
    label_file = ROOT / 'results' / week / ('ground-truth-%s.csv' % provider)
    scenarios = json.loads(EVALUATION.read_text(encoding='utf-8'))
    files = [EVALUATION] + [SCENARIOS / name for name in extra]
    for scenario in scenarios:
        name = scenario['id'].replace('-', '_')
        found = sorted((project / 'Migrations' / name).glob('*.cs'))
        if len(found) != 5:  # two migrations with their designer files, and the model snapshot
            raise SystemExit('Expected five migration files for %s, found %d.' % (scenario['id'], len(found)))
        files.extend(found)
        files.append(project / 'Scenarios' / (name + '.cs'))
    entries = {f.relative_to(ROOT).as_posix(): sha(f.read_bytes()) for f in files}
    count, text = labels(label_file)
    if count != 3 * len(scenarios):
        raise SystemExit('Expected %d evaluation labels, found %d.' % (3 * len(scenarios), count))
    entries['labels: %s (evaluation rows)' % label_file.relative_to(ROOT).as_posix()] = sha(text)
    return len(scenarios), entries


def main():
    provider = sys.argv[sys.argv.index('--provider') + 1] if '--provider' in sys.argv else 'SqlServer'
    if provider not in PROVIDERS:
        raise SystemExit('Provider must be one of: %s' % ', '.join(PROVIDERS))
    manifest_name, _, title, _ = PROVIDERS[provider]
    manifest = SCENARIOS / manifest_name
    count, entries = current(provider)
    if '--write' in sys.argv:
        if manifest.exists():
            raise SystemExit('The evaluation set is already frozen: %s' % manifest)
        command = 'python scripts/freeze_evaluation.py'
        if provider != 'SqlServer':
            command += ' --provider ' + provider
        lines = ['# Frozen evaluation set: %d scenarios, %d %s labels' % (count, 3 * count, title),
                 '# Frozen %s' % datetime.datetime.now().astimezone().isoformat(timespec='seconds'),
                 '# Check with: ' + command]
        lines += ['%s  %s' % (digest, name) for name, digest in sorted(entries.items())]
        manifest.write_text('\n'.join(lines) + '\n', encoding='utf-8')
        print('Frozen: %d entries written to %s' % (len(entries), manifest.relative_to(ROOT)))
        return 0
    if not manifest.exists():
        raise SystemExit('Not frozen yet. Run with --write.')
    recorded = {}
    for line in manifest.read_text(encoding='utf-8').splitlines():
        if line and not line.startswith('#'):
            digest, name = line.split('  ', 1)
            recorded[name] = digest
    changed = sorted(n for n in set(recorded) | set(entries) if recorded.get(n) != entries.get(n))
    if changed:
        print('CHANGED since the freeze:')
        print('\n'.join('  ' + n for n in changed))
        return 1
    print('%s: unchanged, all %d frozen entries match.' % (title, len(recorded)))
    return 0


if __name__ == '__main__':
    sys.exit(main())
