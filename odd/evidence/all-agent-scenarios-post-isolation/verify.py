"""Read-only result inventory; never recover or consolidate evaluation files."""
import collections, csv, hashlib, json, pathlib
repo = pathlib.Path.cwd().resolve()
prepared = json.loads((repo / 'dotnet/.verification-artifacts/all-agent-scenarios/prepared.json').read_text())
root = pathlib.Path(prepared['root'])
suites = [('extraction','extraction','extraction_evaluation_scenarios.csv','fact-target-'),('validation','verification','fact_validation_evaluation_scenarios.csv','fact-target-'),('search','search','search_facts_evaluation_scenarios.csv','search-target-'),('reconciliation','reconciliation','reconciliation_judgment_scenarios.csv','additional-target-'),('isolated-reconciliation','isolated-reconciliation','isolated_reconciliation_scenarios.csv','additional-target-'),('regeneration','regeneration','regeneration_scenarios.csv','additional-target-'),('guided-pair','guided-pair','guided_pair_judgment_scenarios.csv','additional-target-')]
result = {'root':str(root), 'suites':{}, 'integrityErrors':[]}
for suite, directory, source, prefix in suites:
    assert hashlib.sha256((root/source).read_bytes()).hexdigest() == prepared['corpora'][source]['sha256']
    with (root/source).open(encoding='utf-8-sig',newline='') as stream:
        records = list(csv.reader(stream))
        # Search's legacy CSV wraps each complete record in one CSV field.
        if len(records[0]) == 1:
            records = [next(csv.reader([row[0]])) for row in records]
        number_column = [name.lower() for name in records[0]].index('number')
        expected = {int(row[number_column]) for row in records[1:]}
    folder = root/'all-agents'/directory
    roles = {'human':{}, 'llm':{}}
    aggregate = {}
    for role in roles:
        for file in sorted(folder.rglob(role+'.jsonl')):
            entries = [json.loads(line) for line in file.read_text().splitlines() if line.strip()]
            if file.parent == folder: aggregate[role] = len(entries)
            for entry in entries:
                number = entry['Number']
                assert number in expected
                old = roles[role].get(number)
                if old and any(old.get(k) != entry.get(k) for k in ('Input','Response')):
                    result['integrityErrors'].append(f'{suite}:{role}:{number}:conflicting duplicate')
                roles[role][number] = entry
    phases = {}
    pending = []
    for file in folder.rglob('run.log.json'):
        log = json.loads(file.read_text())
        if log.get('Pending') is not None: pending.append(str(file.relative_to(root)))
        for key, value in log.items():
            if key.startswith(prefix) and isinstance(value,dict):
                number = int(key[len(prefix):])
                state = value.get('State',value.get('Status'))
                phases[number] = {'state':state, 'failureCode':value.get('FailureCode')}
    pairs = sorted(set(roles['human']) & set(roles['llm']))
    for number in pairs:
        if any(roles['human'][number].get(k) != roles['llm'][number].get(k) for k in ('Input','Response')):
            result['integrityErrors'].append(f'{suite}:{number}:pair mismatch')
    rated = [n for n,e in roles['human'].items() if e.get('Rating') is not None]
    if rated: result['integrityErrors'].append(f'{suite}:unexpected Human ratings')
    invocation = root/f'invocation-{suite}.json'
    metadata = json.loads(invocation.read_text()) if invocation.exists() else None
    retained = sorted(p.name for p in (folder/'.scenarios').iterdir() if p.is_dir()) if (folder/'.scenarios').exists() else []
    result['suites'][suite] = {'expected':len(expected),'invocation':metadata,'aggregateRows':aggregate,'uniqueHuman':len(roles['human']),'uniqueLlm':len(roles['llm']),'identicalPairs':len(pairs),'llmRatings':dict(collections.Counter(e.get('Rating') for e in roles['llm'].values())),'ratedHuman':rated,'missingHuman':sorted(expected-set(roles['human'])),'humanWithoutLlm':sorted(set(roles['human'])-set(roles['llm'])),'targetStates':dict(collections.Counter(p['state'] for p in phases.values())),'missingTargetPhase':sorted(expected-set(phases)),'targetFailures':{n:p for n,p in phases.items() if p['state'] not in ('Ready','Completed','NoModel')},'retainedChildren':retained,'pendingLogs':pending}
output = repo/'odd/evidence/all-agent-scenarios-post-isolation/result.json'
output.write_text(json.dumps(result,indent=2))
for suite, data in result['suites'].items():
    print(suite, 'exit', data['invocation']['exit'] if data['invocation'] else 'not invoked', 'Human',data['uniqueHuman'],'LLM',data['uniqueLlm'],'pairs',data['identicalPairs'],'retained',len(data['retainedChildren']),'missing target phases',data['missingTargetPhase'])
print('Integrity errors:',result['integrityErrors'])
raise SystemExit(1 if result['integrityErrors'] else 0)
