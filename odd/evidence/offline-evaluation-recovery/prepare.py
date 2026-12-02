"""Create a hash-bound, exclusive recovery copy; never open the original for writing."""
import hashlib
import json
from pathlib import Path
import shutil
import sys
import uuid

REPO = Path(__file__).resolve().parents[3]
SOURCE = REPO / 'Evaluations/all-agents-isolated-20261201-203511-f6b54c/all-agents'
MANAGED = {'human.jsonl', 'llm.jsonl', 'comparison.jsonl', 'comparison.jsonl.lock', 'worker.lock', 'run.log.json', 'closed'}


def ordinary(path):
    for item in (path, *path.parents):
        if item.exists() and (item.is_symlink() or getattr(item.stat(), 'st_file_attributes', 0) & 1024):
            raise ValueError('Reparse paths are not permitted')


def inventory(root):
    ordinary(root)
    result = {}
    for path in sorted(root.rglob('*')):
        ordinary(path)
        if path.is_file():
            if path.name not in MANAGED and path.suffix != '.csv' and not path.name.endswith('.owner.json'):
                raise ValueError('Unexpected managed file: ' + str(path.relative_to(root)))
            result[path.relative_to(root).as_posix()] = hashlib.sha256(path.read_bytes()).hexdigest()
    if not result:
        raise ValueError('Empty source')
    return result


def main():
    if len(sys.argv) != 1:
        raise ValueError('No arguments accepted; source and destination policy are fixed')
    before = inventory(SOURCE)
    parent = REPO / 'Evaluations' / ('offline-recovery-' + uuid.uuid4().hex)
    ordinary(parent.parent)
    parent.mkdir(exist_ok=False)
    destination = parent / 'all-agents'
    shutil.copytree(SOURCE, destination)
    if inventory(destination) != before or inventory(SOURCE) != before:
        raise ValueError('Source or copy changed during preparation; recovery forbidden')
    manifest = {'source': SOURCE.relative_to(REPO).as_posix(), 'destination': destination.relative_to(REPO).as_posix(), 'files': before}
    with (parent / 'recovery-manifest.json').open('x', encoding='utf-8') as stream:
        json.dump(manifest, stream, indent=2)
    print(json.dumps({'copyParent': parent.relative_to(REPO).as_posix(), 'files': len(before), 'copyVerified': True, 'originalUnchanged': True}))


if __name__ == '__main__':
    main()
