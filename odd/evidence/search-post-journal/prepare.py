"""Prepare the one-shot search corpus; does not load configuration or call services."""
import csv
import hashlib
import io
import json
import os
from pathlib import Path
import re
import stat
import sys
import uuid

REPO = Path(__file__).resolve().parents[3]
EVALUATIONS = REPO / 'Evaluations'
SOURCE = EVALUATIONS / 'all-agents-isolated-20261201-203511-f6b54c/all-agents/search/run.log.json'
BUILD = REPO / 'dotnet/.verification-artifacts/search-post-journal/build/bin/Launcher/debug'
NAMES = ('search_facts_evaluation_scenarios.csv', 'extraction_evaluation_scenarios.csv', 'fact_validation_evaluation_scenarios.csv')
TEST_ID = 'search-post-journal'


def ordinary(path):
    path = Path(path).absolute()
    for item in (path, *path.parents):
        if item.exists() and (item.is_symlink() or getattr(item.lstat(), 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT):
            raise ValueError('reparse point')


def digest(path):
    ordinary(path)
    return hashlib.sha256(path.read_bytes()).hexdigest()


def rows(data):
    text = data.decode('utf-8-sig')
    outer = list(csv.reader(io.StringIO(text, newline='')))
    if outer and all(len(row) == 1 for row in outer):
        outer = [next(csv.reader([row[0]])) for row in outer]
        if [v.lower() for v in outer[0]] == ['number', 'question', 'category', 'type']:
            outer = [outer[0]] + [[row[0], ','.join(row[1:-2]), *row[-2:]] if len(row) > 4 else row for row in outer[1:]]
    if not outer or [v.lower() for v in outer[0][:4]] != ['number', 'question', 'category', 'type']:
        raise ValueError('unexpected search corpus header')
    if any(len(row) != len(outer[0]) for row in outer):
        raise ValueError('invalid search corpus row')
    if sorted(int(row[0]) for row in outer[1:]) != list(range(1, 51)):
        raise ValueError('unexpected scenario IDs')
    return outer


def inventory(exclude_root=None):
    result = {}
    for directory, dirs, files in os.walk(EVALUATIONS, followlinks=False):
        base = Path(directory)
        ordinary(base)
        # Prune protected locations before descending, including credential stores.
        dirs[:] = [name for name in dirs if not re.search(r'(secret|credential|config|password|token|auth|private|\.env|key|^\.ssh$)', name, re.I)
                   and not (base == EVALUATIONS and exclude_root is not None and name == exclude_root.name)]
        for name in dirs:
            ordinary(base / name)
        for name in files:
            path = base / name
            # Only evaluation data and managed sidecars; never read private configuration.
            if re.search(r'(secret|credential|config|password|token|auth|private|\.env|key)', str(path.relative_to(EVALUATIONS)), re.I):
                continue
            if path.suffix.lower() not in ('.json', '.jsonl', '.csv', '.lock', '.owner') and name not in ('closed', 'attempt-started.txt'):
                continue
            ordinary(path)
            result[path.relative_to(EVALUATIONS).as_posix()] = digest(path)
    return result


def main():
    ordinary(EVALUATIONS)
    ordinary(SOURCE)
    corpus = {}
    ordinary(REPO / 'evals' / NAMES[0])
    source_bytes = (REPO / 'evals' / NAMES[0]).read_bytes()
    parsed = rows(source_bytes)
    normalized = io.StringIO(newline='')
    csv.writer(normalized, lineterminator='\n').writerows(parsed)
    frozen_search = normalized.getvalue().encode('utf-8')
    if rows(frozen_search) != parsed:
        raise ValueError('normalization changed corpus')
    contents = {NAMES[0]: frozen_search}
    for name in NAMES[1:]:
        path = REPO / 'evals' / name
        ordinary(path)
        contents[name] = path.read_bytes()
    if json.loads(SOURCE.read_bytes()).get('Format') != 'evaluation-test-v1':
        raise ValueError('historical scope format mismatch')
    runtime = {p.name: digest(p) for p in BUILD.glob('*.dll')}
    if 'Launcher.dll' not in runtime:
        raise ValueError('build missing')
    before = inventory()
    for name, data in contents.items():
        source = REPO / 'evals' / name
        corpus[name] = {'source': digest(source), 'frozen': hashlib.sha256(data).hexdigest()}
    root = EVALUATIONS / ('search-post-journal-' + uuid.uuid4().hex)
    root.mkdir(exist_ok=False)
    for name, data in contents.items():
        (root / name).write_bytes(data)
    manifest = {'root': str(root), 'repository': str(REPO), 'testId': TEST_ID,
                'scenarioIds': list(range(1, 51)), 'historicalSha256': digest(SOURCE),
                'corpora': corpus, 'runtime': runtime, 'priorInventory': before}
    (root / 'preparation.json').write_text(json.dumps(manifest, indent=2), encoding='utf-8')
    print(f'Prepared {root}; 50 scenarios.')


def verify_history(root):
    root = Path(root)
    if not root.is_absolute() or root.parent != EVALUATIONS or not re.fullmatch(r'search-post-journal-[0-9a-f]{32}', root.name):
        raise ValueError('invalid root')
    ordinary(root)
    manifest_path = root / 'preparation.json'
    ordinary(manifest_path)
    manifest = json.loads(manifest_path.read_text(encoding='utf-8'))
    if manifest['root'] != str(root) or manifest['repository'] != str(REPO) or manifest['testId'] != TEST_ID:
        raise ValueError('manifest binding mismatch')
    before = manifest['priorInventory']
    after = inventory(exclude_root=root)
    added = len(after.keys() - before.keys())
    deleted = len(before.keys() - after.keys())
    changed = sum(before[name] != after[name] for name in before.keys() & after.keys())
    print(f'Historical inventory: added={added}, deleted={deleted}, changed={changed}.')
    if added or deleted or changed:
        raise ValueError('historical inventory mismatch')


if __name__ == '__main__':
    if len(sys.argv) == 1:
        main()
    elif len(sys.argv) == 3 and sys.argv[1] == 'verify-history':
        verify_history(sys.argv[2])
    else:
        raise SystemExit('Usage: prepare.py [verify-history <absolute-root>]')
