"""Make a sheet for a person to review the evaluation scenarios.

    python scripts/make_review_sheet.py     writes results/week3/evaluation-review-sheet.csv

It describes each scenario in words and leaves the last columns empty for the reviewer. It refuses to
replace an existing sheet, so that written comments are not lost.
"""
import csv
import json
import pathlib
import re

ROOT = pathlib.Path(__file__).resolve().parent.parent
STATES = ('clean', 'boundary', 'dirty')
SHORT = {'Safe': 'safe', 'LoudFailure': 'error', 'SilentDataChange': 'silent change'}


def value(text):
    if text is None:
        return 'NULL'
    text = re.sub(r'\{rep:(.):(\d+)\}', lambda m: '<%s repeated %s times>' % ('space' if m.group(1) == ' ' else m.group(1), m.group(2)), text)
    return "'%s'" % text.replace('{i}', '<row number>')


def data(tables):
    parts = []
    for table, rows in tables.items():
        if not rows:
            parts.append('%s: no rows' % table)
            continue
        written = []
        for row in rows:
            cells = ', '.join('%s=%s' % (k, value(v)) for k, v in row.items() if k != 'repeat')
            written.append('%s rows of (%s)' % (row['repeat'], cells) if 'repeat' in row else '(%s)' % cells)
        parts.append('%s: %s' % (table, '; '.join(written)))
    return ' | '.join(parts)


def schema(tables):
    parts = []
    for t in tables:
        text = '%s(%s)' % (t['table'], ', '.join('%s %s' % c for c in t['columns'].items()))
        extra = []
        extra += ['unique on ' + '+'.join(c) for c in t.get('unique', [])]
        extra += ['index on ' + '+'.join(c) for c in t.get('indexes', [])]
        extra += ['alternate key on ' + '+'.join(c) for c in t.get('alternateKeys', [])]
        extra += ['foreign key %s -> %s' % (k['column'], k['references']) for k in t.get('foreignKeys', [])]
        extra += ['check ' + c['sql']['SqlServer'] for c in t.get('checks', [])]
        parts.append(text + (' [%s]' % '; '.join(extra) if extra else ''))
    return ' | '.join(parts)


def observed(path):
    with open(str(ROOT / path), encoding='utf-8-sig', newline='') as f:
        return {(r['scenario'], r['state']): r for r in csv.DictReader(f)}


def outcomes(values):
    return ' / '.join(SHORT[v] for v in values)


def main():
    scenarios = json.loads((ROOT / 'scenarios/week2/evaluation.json').read_text(encoding='utf-8'))
    pg_expected = json.loads((ROOT / 'scenarios/week2/expected-PostgreSql.json').read_text(encoding='utf-8'))
    sql = observed('results/week2/ground-truth-SqlServer.csv')
    pg = observed('results/week3/ground-truth-PostgreSql.csv')
    header = ['Scenario', 'Type of change', 'What changes', 'Tables before', 'Tables after', 'Migration edited by hand',
              'Intended renames', 'Clean data', 'Boundary data', 'Dirty data',
              'SQL Server expected (clean / boundary / dirty)', 'SQL Server happened',
              'PostgreSQL expected', 'PostgreSQL happened',
              'REVIEW: is it realistic and correct? (yes / no)', 'REVIEW: comment']
    path = ROOT / 'results/week3/evaluation-review-sheet.csv'
    with open(str(path), 'x', encoding='utf-8-sig', newline='') as f:
        writer = csv.writer(f)
        writer.writerow(header)
        for s in scenarios:
            renames = ['%s to %s' % pair for kind in s.get('map', {}).values() for pair in kind.items()]
            writer.writerow([
                s['id'], s['family'], s['title'], schema(s['before']), schema(s['after']), s.get('edit', ''),
                '; '.join(renames)] + [data(s['data'][state]) for state in STATES] + [
                outcomes(s['expected']['SqlServer'][state] for state in STATES),
                outcomes(sql[(s['id'], state)]['outcome'] for state in STATES),
                outcomes(pg_expected[s['id']]['expected'][state] for state in STATES),
                outcomes(pg[(s['id'], state)]['outcome'] for state in STATES),
                '', ''])
    print('%d scenarios written to %s' % (len(scenarios), path.relative_to(ROOT)))


if __name__ == '__main__':
    main()
