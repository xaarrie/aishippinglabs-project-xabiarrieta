"""Invoke only named, not-yet-attempted suites; pause on every nonzero exit."""
import hashlib, json, pathlib, subprocess, sys
repo = pathlib.Path.cwd().resolve()
prepared = json.loads((repo / 'dotnet/.verification-artifacts/all-agent-scenarios/prepared.json').read_text())
root = pathlib.Path(prepared['root'])
allowed = {'extraction', 'validation', 'search', 'reconciliation', 'isolated-reconciliation', 'regeneration', 'guided-pair'}
suites = sys.argv[1:]
assert suites and len(suites) == len(set(suites)) and set(suites) <= allowed, 'Explicit unique suite selection required'
assert root.parent == repo / 'Evaluations' and root.name.startswith('all-agents-isolated-')
assert json.loads((root / 'preflight.json').read_text()) == {'exit': 0, 'modelCalls': 0}
for name, entry in prepared['corpora'].items():
    assert hashlib.sha256((root / name).read_bytes()).hexdigest() == entry['sha256'], 'Frozen corpus changed'
for name, digest in prepared['binaries'].items():
    assert hashlib.sha256((repo / name).read_bytes()).hexdigest() == digest, 'Frozen executable changed'
for suite in suites:
    assert not (root / f'attempt-started-{suite}.txt').exists(), 'Suite already attempted; no retry'
    assert not (root / f'invocation-{suite}.json').exists(), 'Existing evidence; inspect without rerunning'
for suite in suites:
    print('Starting suite:', suite, flush=True)
    result = subprocess.run(['dotnet', prepared['launcher'], str(repo), str(root), 'run', suite])
    print('Finished suite:', suite, 'exit:', result.returncode, flush=True)
    if result.returncode != 0:
        print('Paused for parent inspection. No retry and no subsequent suite invoked.', flush=True)
        raise SystemExit(result.returncode)
    evidence = json.loads((root / f'invocation-{suite}.json').read_text())
    assert evidence['suite'] == suite and evidence['exit'] == 0, 'Invocation evidence mismatch'
print('All selected suites returned success.', flush=True)
