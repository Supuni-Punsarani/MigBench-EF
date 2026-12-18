"""Compare the SQL Server and PostgreSQL ground-truth labels.

    python scripts/compare_providers.py     writes results/week3/provider-differences.md
"""
import csv
import json
import pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
STATES = ('clean', 'boundary', 'dirty')
SHORT = {'Safe': 'Safe', 'LoudFailure': 'Loud', 'SilentDataChange': 'Silent', 'Unknown': 'Unknown'}


def load(path):
    with open(str(ROOT / path), encoding='utf-8-sig', newline='') as f:
        return {(r['scenario'], r['state']): r for r in csv.DictReader(f)}


def cell(row):
    text = SHORT[row['outcome']]
    if row['outcome'] == 'LoudFailure':
        text += ' ' + row['errorCode']
    if row['outcome'] == 'SilentDataChange':
        text += ' (%s)' % row['changedRows']
    return text


def main():
    sql = load('results/week2/ground-truth-SqlServer.csv')
    pg = load('results/week3/ground-truth-PostgreSql.csv')
    if sql.keys() != pg.keys():
        raise SystemExit('The two runs do not cover the same scenarios and states.')
    titles = {}
    for name in ('development', 'evaluation'):
        for s in json.loads((ROOT / 'scenarios' / 'week2' / (name + '.json')).read_text(encoding='utf-8')):
            titles[s['id']] = s['title']

    out = ['# Where SQL Server and PostgreSQL behave differently', '',
           'A difference means the same scenario and data state received a different outcome class.', '',
           '## Counts', '', '| Set | Executions | Same outcome | Different outcome |', '|---|---|---|---|']
    different = sorted((k for k in sql if sql[k]['outcome'] != pg[k]['outcome']),
                       key=lambda k: (sql[k]['set'], k[0], STATES.index(k[1])))
    for chosen in ('development', 'evaluation'):
        keys = [k for k in sql if sql[k]['set'] == chosen]
        n = sum(1 for k in different if sql[k]['set'] == chosen)
        out.append('| %s | %d | %d | %d |' % (chosen, len(keys), len(keys) - n, n))

    out += ['', '## Outcome on SQL Server (rows) against PostgreSQL (columns), all executions', '',
            '| | ' + ' | '.join(SHORT.values()) + ' |', '|---' * 5 + '|']
    for a in SHORT:
        counts = [sum(1 for k in sql if sql[k]['outcome'] == a and pg[k]['outcome'] == b) for b in SHORT]
        out.append('| **%s** | %s |' % (SHORT[a], ' | '.join(map(str, counts))))

    out += ['', '## Every difference', '', '| Scenario | Set | Change | State | SQL Server | PostgreSQL |', '|---|---|---|---|---|---|']
    for k in different:
        out.append('| %s | %s | %s | %s | %s | %s |' % (k[0], sql[k]['set'], titles[k[0]], k[1], cell(sql[k]), cell(pg[k])))
    (ROOT / 'results' / 'week3' / 'provider-differences.md').write_text('\n'.join(out) + '\n', encoding='utf-8')

    names = sorted({k[0] for k in different})
    print('%d of %d executions differ, in %d scenarios: %s' % (len(different), len(sql), len(names), ' '.join(names)))


if __name__ == '__main__':
    main()
