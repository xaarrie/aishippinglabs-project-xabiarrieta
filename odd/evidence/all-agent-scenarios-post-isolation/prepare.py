"""Freeze a fresh corpus and check application prerequisites without model calls."""
import csv, datetime, hashlib, json, pathlib, shutil, subprocess, uuid
repo = pathlib.Path.cwd().resolve()
artifacts = repo / 'dotnet/.verification-artifacts/all-agent-scenarios'
reference = artifacts / 'prepared.json'
if reference.exists():
    raise SystemExit('Preparation already exists; inspect it rather than creating another run.')
names = ['extraction_evaluation_scenarios.csv', 'fact_validation_evaluation_scenarios.csv', 'search_facts_evaluation_scenarios.csv', 'reconciliation_judgment_scenarios.csv', 'isolated_reconciliation_scenarios.csv', 'regeneration_scenarios.csv', 'guided_pair_judgment_scenarios.csv']
expected = [30, 53, 50, 3, 3, 3, 3]
root = repo / 'Evaluations' / ('all-agents-isolated-' + datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:6])
root.mkdir(exist_ok=False)
manifest = {}
for name, count in zip(names, expected):
    source = repo / 'Evaluations' / name
    with source.open(encoding='utf-8-sig', newline='') as stream:
        assert len(list(csv.DictReader(stream))) == count
    shutil.copyfile(source, root / name)
    digest = hashlib.sha256(source.read_bytes()).hexdigest()
    assert hashlib.sha256((root / name).read_bytes()).hexdigest() == digest
    manifest[name] = {'count': count, 'sha256': digest}
launcher = artifacts / 'build/bin/Launcher/debug/Launcher.dll'
binaries = {str(p.relative_to(repo)): hashlib.sha256(p.read_bytes()).hexdigest() for p in launcher.parent.glob('*.dll')}
prepared = {'root': str(root), 'launcher': str(launcher), 'testId': 'all-agents', 'corpora': manifest, 'binaries': binaries}
reference.write_text(json.dumps(prepared, indent=2))
(root / 'preparation.json').write_text(json.dumps(prepared, indent=2))
help_result = subprocess.run(['dotnet', str(launcher.parent / 'ProjectTimeline.JudgeTestRunner.dll'), '--help'], capture_output=True, text=True)
(artifacts / 'help.stdout').write_text(help_result.stdout)
(artifacts / 'help.stderr').write_text(help_result.stderr)
if help_result.returncode != 0:
    raise SystemExit(help_result.returncode)
print('Frozen seven corpora, 145 scenarios. New root:', root, flush=True)
result = subprocess.run(['dotnet', str(launcher), str(repo), str(root), 'check', 'extraction'])
(root / 'preflight.json').write_text(json.dumps({'exit': result.returncode, 'modelCalls': 0}))
raise SystemExit(result.returncode)
