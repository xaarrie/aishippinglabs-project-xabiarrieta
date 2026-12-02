"""Read-only verification of the isolated recovery; prints only a summary."""
import csv
import hashlib
import io
import json
from pathlib import Path
import re
import sys

REPO = Path(__file__).absolute().parents[3]
SOURCE_REL = 'Evaluations/all-agents-isolated-20261201-203511-f6b54c/all-agents'
CORPORA = {'search': 'search_facts_evaluation_scenarios.csv', 'extraction': 'extraction_evaluation_scenarios.csv',
           'verification': 'fact_validation_evaluation_scenarios.csv', 'reconciliation': 'reconciliation_judgment_scenarios.csv',
           'isolated-reconciliation': 'isolated_reconciliation_scenarios.csv', 'regeneration': 'regeneration_scenarios.csv',
           'guided-pair': 'guided_pair_judgment_scenarios.csv'}


def require(value):
    if not value:
        raise ValueError('verification failed')


def ordinary(path):
    for part in (path, *path.parents):
        try:
            info = part.lstat()
        except FileNotFoundError:
            continue
        require(not part.is_symlink() and not getattr(info, 'st_file_attributes', 0) & 1024)


def inventory(root):
    result = {}
    def walk(directory):
        ordinary(directory)
        for path in directory.iterdir():
            ordinary(path)
            if path.is_dir():
                walk(path)
            else:
                require(path.is_file())
                result[path.relative_to(root).as_posix()] = hashlib.sha256(path.read_bytes()).hexdigest()
    require(root.is_dir())
    walk(root)
    return result


def rows(path):
    records = list(csv.reader(io.StringIO(path.read_text(encoding='utf-8-sig'), newline='')))
    if len(records[0]) == 1 and ',' in records[0][0]:
        records = [next(csv.reader([record[0]])) for record in records]
    index = [x.lower() for x in records[0]].index('number')
    result = [int(record[index]) for record in records[1:] if record]
    require(len(result) == len(set(result)))
    return set(result)


def read_entries(path):
    ordinary(path)
    return [json.loads(line) for line in path.read_text(encoding='utf-8-sig').splitlines() if line.strip()]


def add(entries, suite, value):
    key = (suite, value['Number'], value['JudgeType'])
    require(value['JudgeType'] in ('Human', 'LLM'))
    if key in entries:
        require(entries[key] == value)
    entries[key] = value


def main():
    require(len(sys.argv) == 2 and Path(sys.argv[1]).is_absolute())
    require(not any(p in ('.', '..') for p in re.split(r'[/\\]', sys.argv[1])))
    parent = Path(sys.argv[1])
    require(parent.parent == REPO / 'Evaluations' and re.fullmatch(r'offline-recovery-[0-9a-f]{32}', parent.name))
    source = REPO / SOURCE_REL
    copy = parent / 'all-agents'
    for path in (parent, source, copy, parent / 'recovery-manifest.json'):
        ordinary(path)
    manifest = json.loads((parent / 'recovery-manifest.json').read_text(encoding='utf-8'))
    require(manifest['source'] == SOURCE_REL and manifest['destination'] == f'Evaluations/{parent.name}/all-agents')
    expected = manifest['files']
    require(isinstance(expected, dict) and expected and all(re.fullmatch(r'[0-9a-f]{64}', value) for value in expected.values()))
    require(inventory(source) == expected)
    copy_inventory = inventory(copy)
    for name in CORPORA.values():
        require(copy_inventory.get(name) == expected.get(name) and expected.get(name) is not None)
    old = {}
    final = {}
    for suite, csv_name in CORPORA.items():
        src = source / suite
        dst = copy / suite
        valid = rows(copy / csv_name)
        for role in ('human', 'llm'):
            for entry in read_entries(src / f'{role}.jsonl'):
                add(old, suite, entry)
            for entry in read_entries(dst / f'{role}.jsonl'):
                require(entry['Number'] in valid and entry['JudgeType'] == ('Human' if role == 'human' else 'LLM'))
                add(final, suite, entry)
        for log in (src / 'run.log.json', *sorted((src / '.scenarios').glob(f'*/{suite}/run.log.json'))):
            ordinary(log)
            data = json.loads(log.read_text(encoding='utf-8-sig'))
            if log.parent != src:
                for role in ('human', 'llm'):
                    for entry in read_entries(log.parent / f'{role}.jsonl'):
                        add(old, suite, entry)
            pending = data.get('Pending')
            if pending:
                require(pending['File'] in ('human.jsonl', 'llm.jsonl'))
                for line in pending['Content'].splitlines():
                    if line.strip():
                        add(old, suite, json.loads(line))
        comparison = read_entries(dst / 'comparison.jsonl')
        require(len(comparison) == len([key for key in final if key[0] == suite]))
        require(len({(e['Number'], e['JudgeType']) for e in comparison}) == len(comparison))
        require(all(final.get((suite, e['Number'], e['JudgeType'])) == e for e in comparison))
    require(all(final.get(key) == value for key, value in old.items()))
    humans = {key[:2]: e for key, e in final.items() if key[2] == 'Human'}
    llms = {key[:2]: e for key, e in final.items() if key[2] == 'LLM'}
    require(len(humans) == 131 and len(llms) == 129 and set(humans) - set(llms) == {('extraction', 101), ('extraction', 106)})
    require(set(llms) <= set(humans))
    for key, llm in llms.items():
        human = humans[key]
        require(all(human.get(field) == llm.get(field) for field in ('Question', 'Category', 'ScenarioType', 'Input', 'Response')))
        require(llm.get('Rating') in ('Good', 'Bad'))
    missing = {(suite, n) for suite, name in CORPORA.items() for n in rows(copy / name)} - set(humans)
    require({('verification', 6), ('verification', 15)} <= missing and len(missing) == 14)
    log = json.loads((copy / 'verification' / 'run.log.json').read_text(encoding='utf-8-sig'))
    for n in (6, 15):
        require(log.get(f'fact-target-{n}', {}).get('State') == 'NoModel')
    owners = {(suite, p.name) for suite in CORPORA for p in (copy / suite / '.scenarios').glob('*.owner.json')}
    require(owners == {('verification', '304.owner.json')})
    children = {(suite, p.name) for suite in CORPORA for p in (copy / suite / '.scenarios').iterdir() if p.is_dir()}
    require(children == {('verification', '304')})
    require(inventory(source) == expected)
    print(json.dumps({'originalUnchanged': True, 'human': len(humans), 'llm': len(llms), 'pairs': len(llms),
                      'humanOnly': 2, 'captureGaps': 12, 'noModel': 2, 'remainingChild': 'verification/304'}))


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print(f'verification {type(error).__name__}', file=sys.stderr)
        sys.exit(1)
