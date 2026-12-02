"""Offline rejection tests. No production configuration or services are accessed."""
import contextlib
import csv
import importlib.util
import json
import io
import pathlib
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True

REPO = pathlib.Path(__file__).resolve().parents[3]
DLL = REPO / 'dotnet/.verification-artifacts/search-post-journal/build/bin/Launcher/debug/Launcher.dll'
VERIFY = REPO / 'dotnet/.verification-artifacts/search-post-journal/build/bin/Verify/debug/Verify.dll'


def call(*args):
    return subprocess.run(['dotnet', str(DLL), *map(str, args)], capture_output=True, text=True, timeout=30)


def main():
    spec = importlib.util.spec_from_file_location('prepare', pathlib.Path(__file__).with_name('prepare.py'))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    records = [['number', 'question', 'category', 'type']] + [[str(i), 'comma, and "quote"', 'category', 'type'] for i in range(1, 51)]
    inner = []
    for record in records:
        text = io.StringIO(newline='')
        csv.writer(text, lineterminator='').writerow(record)
        inner.append([text.getvalue()])
    outer = io.StringIO(newline='')
    csv.writer(outer, lineterminator='\n').writerows(inner)
    assert module.rows(outer.getvalue().encode()) == records
    legacy = io.StringIO(newline='')
    csv.writer(legacy, lineterminator='\n').writerows([['number,question,category,type']] + [[f'{i},question, with comma,category,type'] for i in range(1, 51)])
    assert module.rows(legacy.getvalue().encode())[1] == ['1', 'question, with comma', 'category', 'type']
    try:
        module.rows(outer.getvalue().replace('50,', '49,').encode())
    except ValueError:
        pass
    else:
        raise AssertionError('duplicate scenario accepted')
    help_result = call('help')
    assert help_result.returncode == 0 and help_result.stdout == 'Usage: Launcher <repository> run <absolute-new-parent>\n' and not help_result.stderr
    with tempfile.TemporaryDirectory(prefix='search-post-journal-guards-') as scratch:
        repo = pathlib.Path(scratch)
        evaluations = repo / 'Evaluations'
        evaluations.mkdir()
        original = evaluations / 'old-run'
        original.mkdir()
        root = evaluations / ('search-post-journal-' + 'a' * 32)
        root.mkdir()
        sentinel = root / 'sentinel.txt'
        sentinel.write_text('unchanged', encoding='utf-8')
        module.EVALUATIONS = evaluations
        (evaluations / '.ssh').mkdir()
        (evaluations / '.ssh' / 'secret.json').write_text('private', encoding='utf-8')
        (original / 'closed').write_text('marker', encoding='utf-8')
        (original / 'attempt-started.txt').write_text('marker', encoding='utf-8')
        inventory = module.inventory(exclude_root=root)
        assert inventory['old-run/closed'] and inventory['old-run/attempt-started.txt'] and not any('.ssh' in key for key in inventory)
        module.REPO = repo
        (root / 'preparation.json').write_text(json.dumps({'root': str(root), 'repository': str(repo), 'testId': module.TEST_ID, 'priorInventory': inventory}), encoding='utf-8')
        def verify(expected):
            capture = io.StringIO()
            try:
                with contextlib.redirect_stdout(capture):
                    module.verify_history(root)
            except ValueError:
                assert expected != (0, 0, 0)
            else:
                assert expected == (0, 0, 0)
            assert capture.getvalue() == f'Historical inventory: added={expected[0]}, deleted={expected[1]}, changed={expected[2]}.\n'
        verify((0, 0, 0))
        added = original / 'new.json'
        added.write_text('{}', encoding='utf-8')
        verify((1, 0, 0))
        added.unlink()
        marker = original / 'closed'
        marker.write_text('different', encoding='utf-8')
        verify((0, 0, 1))
        marker.unlink()
        verify((0, 1, 0))
        for candidate in (original, root):
            before = {p.name: p.read_bytes() for p in candidate.iterdir()}
            result = call(repo, 'run', candidate)
            expected_type = 'InvalidOperationException'
            assert result.returncode == 2 and result.stdout == f'Launcher failed during guard ({expected_type}); no automatic retry.\n'
            assert not result.stderr and {p.name: p.read_bytes() for p in candidate.iterdir()} == before
        (root / 'attempt-started.txt').write_text('existing', encoding='utf-8')
        before = {p.name: p.read_bytes() for p in root.iterdir()}
        result = call(repo, 'run', root)
        assert result.returncode == 2 and result.stdout == 'Launcher failed during guard (InvalidOperationException); no automatic retry.\n' and not result.stderr
        assert {p.name: p.read_bytes() for p in root.iterdir()} == before
        result = subprocess.run(['dotnet', str(VERIFY), str(root)], capture_output=True, text=True, timeout=30)
        assert result.returncode == 1 and not result.stdout and result.stderr == 'Verification failed; no diagnostic payload disclosed.\n'
        assert {p.name: p.read_bytes() for p in root.iterdir()} == before
    print('PASS: CSV parsing, inventory equality and pruning, markers, help and launcher/exporter fake-repository rejection; files unchanged.')


if __name__ == '__main__':
    main()
