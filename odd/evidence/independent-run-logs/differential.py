import json
import os
import pathlib
import subprocess
import sys
import tempfile

BASE = '21975177cdff79e3e1fb7f0b5e0e7cc59f372f0e'
REPO = pathlib.Path.cwd()
EVIDENCE = REPO / 'odd/evidence/independent-run-logs/differential-result.json'
LOG = REPO / 'odd/evidence/independent-run-logs/differential-commands.txt'
WORK = pathlib.Path(tempfile.mkdtemp(prefix='independent-run-differential-'))
EVAL = 'dotnet/src/ProjectTimeline.Evaluation/'
PARSERS = ['dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchJudgeCommand.cs',
           'dotnet/src/ProjectTimeline.JudgeTestRunner/Search/Calibration/SearchManagedCommand.cs']
PROGRAM = r'''using System.Text.Json;
using System.Security.Cryptography;
using ProjectTimeline.Evaluation;
using ProjectTimeline.SearchFactsJudge;

if (args[0] == "help") { Console.Write(SearchJudgeCommand.Usage); return; }
if (args[0] == "parser")
{
    foreach (var command in new[] {
        new[] { "--test-id", "case", "--judge", "human", "--model", "offline", "--timeout-seconds", "17" },
        new[] { "--test-id", "case", "--judge", "wrong" },
        new[] { "--actor-id", "not-guid" },
        new[] { "--model", "offline", "--timeout-seconds", "0" },
        new[] { "--test-id", "case", "--test-id", "other" } })
    {
        try { var value = SearchManagedCommand.Parse(command, null); Console.WriteLine($"ok:{value.TestId}:{value.Role}:{value.Model}:{value.TimeoutSeconds}"); }
        catch (ArgumentException e) { Console.WriteLine("error:" + e.Message); }
    }
    foreach (var command in new[] {
        new[] { "--comparison", "input.jsonl", "--model", "offline" },
        new[] { "--comparison", "input.jsonl", "--input", "other", "--model", "offline" },
        new[] { "--comparison", "input.jsonl", "--model", "offline", "--timeout-seconds", "601" } })
    {
        try { var value = SearchJudgeCommand.Parse(command); Console.WriteLine($"ok:{Path.GetFileName(value.Comparison)}:{value.Model}:{value.TimeoutSeconds}"); }
        catch (ArgumentException e) { Console.WriteLine("error:" + e.Message); }
    }
    return;
}
var root = args[1]; Directory.CreateDirectory(root);
const string csv = "Number,Question,Category,Type\n1,First,category,scenario\n2,Second,category,scenario\n";
foreach (var name in EvaluationTestRun.CorpusFiles.Values) await File.WriteAllTextAsync(Path.Combine(root, name), csv);
if (args[0] == "v1")
{
    var test = Path.Combine(root, "run"); Directory.CreateDirectory(test);
    var corpora = new Dictionary<string, string>();
    foreach (var name in EvaluationTestRun.CorpusFiles.Values)
    {
        File.Copy(Path.Combine(root, name), Path.Combine(test, name));
        corpora[name] = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(test, name))));
    }
    foreach (var suite in EvaluationTestRun.CorpusFiles.Keys)
    {
        var dir = Path.Combine(test, suite); Directory.CreateDirectory(dir);
        foreach (var name in new[] { "human.jsonl", "llm.jsonl", "comparison.jsonl" }) await File.WriteAllTextAsync(Path.Combine(dir, name), "");
        var empty = Convert.ToHexString(SHA256.HashData([]));
        await File.WriteAllTextAsync(Path.Combine(dir, "run.log.json"), JsonSerializer.Serialize(new {
            Format = "evaluation-test-v1", TestId = "run", Suite = suite, CreatedUtc = DateTimeOffset.UnixEpoch,
            Corpora = corpora, HumanSha256 = empty, LlmSha256 = empty }));
    }
}
foreach (var suite in EvaluationTestRun.CorpusFiles.Keys.Order(StringComparer.Ordinal))
{
    var run = await EvaluationTestRun.OpenAsync(root, "run", suite);
    EvaluationEntry Entry(int n, JudgeType role = JudgeType.Human) => EvaluationEntry.FromText(
        DateTimeOffset.UnixEpoch, n, "question", "category", "scenario", role, "answer",
        rating: role == JudgeType.LLM ? EvaluationRating.Good : null);
    await run.PublishCaseAsync(Entry(1));
    var store = new EvaluationFileStore(run.ComparisonPath);
    await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Bad, "first"), (await store.ReadAsync()).Version);
    await run.PublishCaseAsync(Entry(1, JudgeType.LLM));
    var child = await run.OpenScenarioAsync(2, ["target-2"]);
    await child.WriteLogSectionAsync("target-2", new { Status = "Completed" });
    await child.PublishCaseWithEvidenceAsync(Entry(2), new { Proof = "fixed" });
    await run.ConsolidateScenarioAsync(2);
    var snapshot = await store.ReadAsync();
    await store.EditAnnotationAsync(new HumanRatingEdit(2, EvaluationRating.Good, "second"), snapshot.Version);
    snapshot = await store.ReadAsync();
    var stale = false;
    try { await store.EditAnnotationAsync(new HumanRatingEdit(1, EvaluationRating.Good, "bad"), "stale"); }
    catch (EvaluationConcurrencyException) { stale = true; }
    await run.PublishCaseAsync(Entry(1));
    var reopened = await EvaluationTestRun.OpenAsync(root, "run", suite);
    var again = await reopened.ReadAsync();
    var phase = await reopened.ReadLogSectionAsync<JsonElement>("target-2");
    var evidence = await reopened.ReadLogSectionAsync<JsonElement>(EvaluationTestRun.CaseEvidenceKey(JudgeType.Human, 2));
    Console.WriteLine(JsonSerializer.Serialize(new {
        suite, stale, versionPreserved = again.Version == snapshot.Version,
        phase = phase.GetProperty("Status").GetString(), evidence = evidence.GetProperty("Proof").GetString(),
        human = Convert.ToBase64String(await File.ReadAllBytesAsync(run.HumanPath)),
        llm = Convert.ToBase64String(await File.ReadAllBytesAsync(run.LlmPath)),
        comparison = Convert.ToBase64String(await File.ReadAllBytesAsync(run.ComparisonPath)),
        ratings = again.Entries.Select(e => new { e.Number, e.JudgeType, e.Rating, e.Explanation }).ToArray()
    }));
}
'''

# Stub only the judge model constant to compile the real public search parser sources;
# parser cases supply --model explicitly. No runner/provider or application configuration is loaded.
STUB = 'namespace ProjectTimeline.SearchFactsJudge; internal static class SearchResponseJudge { public const string DefaultModel = "unused"; }'
PROPS = '<TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
commands = []
result = {'base_commit': BASE, 'scratch': str(WORK), 'comparisons': {}, 'limitations': [
    'Storage API differential covers seven suites and two formats, not paid runner execution.',
    'Search comparison covers the original public parser classes and usage text with a model-constant stub; it is not a full CLI executable.',
    'Extraction, validation and additional CLI dispatch were not executed; their full build requires non-C#/project assets outside the authorized source-copy list.',
    'Whole valid journal suffix removal is not detected by a hash chain.']}

def run(cmd, cwd=REPO, env=None, label='command', timeout=600):
    commands.append({'label': label, 'argv': [str(c) for c in cmd], 'cwd': str(cwd), 'timeout_seconds': timeout})
    try:
        p = subprocess.run([str(c) for c in cmd], cwd=cwd, env=env, text=True, capture_output=True, timeout=timeout)
        value = {'exit': p.returncode, 'stdout': p.stdout, 'stderr': p.stderr, 'timeout': False}
    except subprocess.TimeoutExpired as e:
        value = {'exit': None, 'stdout': (e.stdout or b'').decode(errors='replace') if isinstance(e.stdout, bytes) else (e.stdout or ''),
                 'stderr': (e.stderr or b'').decode(errors='replace') if isinstance(e.stderr, bytes) else (e.stderr or ''), 'timeout': True}
    commands[-1]['observed'] = value
    return value

def require(value, label):
    if value['exit'] != 0 or value['timeout']:
        raise RuntimeError(label + ' failed; see recorded command output')

def source(mode, name):
    if mode == 'base':
        p = subprocess.run(['git', 'show', BASE + ':' + name], cwd=REPO, capture_output=True, timeout=60)
        if p.returncode: raise RuntimeError('git show failed: ' + name)
        return p.stdout
    return (REPO / name).read_bytes()

def cli_differential():
    import posixpath
    import xml.etree.ElementTree as ET

    previous = json.loads(EVIDENCE.read_text(encoding='utf-8'))
    prior_commands = json.loads(LOG.read_text(encoding='utf-8'))
    archive = REPO / 'dotnet/.verification-artifacts/independent-run-logs/differential'
    archive.mkdir(parents=True, exist_ok=True)
    (archive / 'storage-result.json').write_bytes(EVIDENCE.read_bytes())
    (archive / 'storage-commands.json').write_bytes(LOG.read_bytes())
    report = {'scratch': str(WORK), 'base_commit': BASE, 'cases': {}, 'source_assets': {}, 'status': 'fail'}
    main = 'dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj'
    families = ['search', 'extraction', 'validation', 'reconciliation', 'isolated-reconciliation', 'regeneration', 'guided-pair']
    cases = {'help': ['--help'], 'no-args': [], 'unknown-family': ['unknown']}
    for family in families:
        cases[family + '-unknown-option'] = [family, '--unknown', 'value']
        cases[family + '-missing-id'] = [family]
    cases['search-invalid-scope'] = ['search', '--test-id', 'fixed', '--actor-id', 'invalid']

    def list_files(mode, directory):
        if mode == 'base':
            args = ['git', 'ls-tree', '-r', '--name-only', BASE, directory]
        else:
            args = ['git', 'ls-files', '--cached', '--others', '--exclude-standard', '--', directory]
        p = subprocess.run(args, cwd=REPO, capture_output=True, text=True, timeout=60)
        if p.returncode: raise RuntimeError('source inventory failed: ' + directory)
        return sorted(set(p.stdout.splitlines()))

    def copy_bytes(target, name, content):
        path = target / pathlib.PurePosixPath(name)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)

    try:
        for mode in ('base', 'current'):
            target = WORK / mode
            target.mkdir(parents=True)
            seen, queue, copied = set(), [main], set()
            while queue:
                project = queue.pop()
                if project in seen: continue
                if not project.startswith('dotnet/src/') or not project.endswith('.csproj'):
                    raise RuntimeError('invalid project reference: ' + project)
                seen.add(project)
                content = source(mode, project)
                copy_bytes(target, project, content); copied.add(project)
                tree = ET.fromstring(content)
                for item in tree.iter():
                    if item.tag.split('}')[-1] == 'ProjectReference' and item.get('Include'):
                        reference = posixpath.normpath(posixpath.join(posixpath.dirname(project), item.get('Include').replace(chr(92), '/')))
                        queue.append(reference)
                directory = posixpath.dirname(project)
                for name in list_files(mode, directory + '/'):
                    suffix = pathlib.PurePosixPath(name).suffix.lower()
                    allowed = suffix in ('.cs', '.resx', '.cshtml', '.razor', '.props', '.targets')
                    if suffix == '.proto':
                        allowed = name.startswith('dotnet/src/ProjectTimeline.Telemetry/Telemetry/Protos/')
                    if name in ('dotnet/src/ProjectTimeline.EvaluationLabeler/wwwroot/labeler.js',
                                'dotnet/src/ProjectTimeline.EvaluationLabeler/wwwroot/labeler.css'):
                        allowed = True  # Explicit public embedded resources required by the project.
                    if posixpath.basename(name) == 'packages.lock.json':
                        allowed = True  # Public dependency lock metadata, not application settings.
                    if not allowed or '/obj/' in name or '/bin/' in name: continue
                    copy_bytes(target, name, source(mode, name)); copied.add(name)
            for name in ('dotnet/Directory.Build.props', 'dotnet/Directory.Build.targets'):
                if name in list_files(mode, name):
                    copy_bytes(target, name, source(mode, name)); copied.add(name)
            report['source_assets'][mode] = sorted(copied)
            config = target / 'NuGet.Config'
            config.write_text('<configuration><packageSources><clear/><add key="local" value="C:/Users/biarunxa/.nuget/packages" /></packageSources></configuration>')
            for name in ('appdata', 'localappdata', 'programdata'):
                (target / name).mkdir()
            env = {key: os.environ[key] for key in ('PATH', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP', 'DOTNET_ROOT', 'PATHEXT') if key in os.environ}
            env.update({'DOTNET_CLI_HOME': str(target), 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE': '1', 'DOTNET_CLI_TELEMETRY_OPTOUT': '1',
                        'DOTNET_GENERATE_ASPNET_CERTIFICATE': 'false', 'APPDATA': str(target / 'appdata'),
                        'LOCALAPPDATA': str(target / 'localappdata'), 'PROGRAMDATA': str(target / 'programdata'),
                        'ALLUSERSPROFILE': str(target / 'programdata'), 'ProgramFiles(x86)': str(target),
                        'ProgramFiles': str(target), 'USERPROFILE': str(target), 'NUGET_PACKAGES': 'C:/Users/biarunxa/.nuget/packages'})
            project, artifacts = target / pathlib.PurePosixPath(main), target / 'artifacts'
            props = ['-p:SkipClientBuild=true', '-p:NuGetAudit=false', '-p:RestoreLockedMode=true', '-p:TreatWarningsAsErrors=false', '-m:1']
            restore = run(['dotnet', 'restore', project, '--configfile', config, '--artifacts-path', artifacts, *props], cwd=target, env=env, label=mode + ' cli restore')
            require(restore, mode + ' cli restore')
            build = run(['dotnet', 'build', project, '--no-restore', '--artifacts-path', artifacts, *props, '--verbosity', 'quiet'], cwd=target, env=env, label=mode + ' cli build')
            require(build, mode + ' cli build')
            dll = artifacts / 'bin/ProjectTimeline.JudgeTestRunner/debug/ProjectTimeline.JudgeTestRunner.dll'
            for name, args in cases.items():
                observed = run(['dotnet', dll, *args], cwd=target, env=env, label=mode + ' cli ' + name)
                report['cases'].setdefault(name, {})[mode] = observed
                expected = 0 if name == 'help' else 2
                if observed['timeout'] or observed['exit'] != expected:
                    raise RuntimeError(mode + ' cli ' + name + ' returned unexpected exit')
        for name, pair in report['cases'].items():
            a, b = pair['base'], pair['current']
            pair['equal'] = (a['exit'], a['stdout'], a['stderr']) == (b['exit'], b['stdout'], b['stderr'])
            if not pair['equal']: raise RuntimeError('CLI output differs: ' + name)
        report['status'] = 'pass'
    except Exception as error:
        report['error'] = str(error)
    previous['cli_differential'] = report
    if report['status'] == 'pass':
        previous['limitations'] = [
            'CLI execution compares offline help and invalid-argument paths only; valid runner execution and providers were not exercised.'
            if item.startswith('Extraction, validation and additional CLI dispatch were not executed;') else item
            for item in previous['limitations']]
    EVIDENCE.write_text(json.dumps(previous, indent=2), encoding='utf-8')
    LOG.write_text(json.dumps(prior_commands + commands, indent=2), encoding='utf-8')
    print(json.dumps({'cli_status': report['status'], 'error': report.get('error'), 'scratch': str(WORK), 'cases': len(report['cases'])}))
    return 0 if report['status'] == 'pass' else 1

if sys.argv[1:] == ['--cli']:
    sys.exit(cli_differential())

try:
    tree = subprocess.run(['git', 'ls-tree', '-r', '--name-only', BASE, EVAL], cwd=REPO, text=True, capture_output=True, timeout=60)
    if tree.returncode: raise RuntimeError('git ls-tree failed')
    names = [name for name in tree.stdout.splitlines() if name.endswith('.cs')]
    result['copied_baseline_cs'] = names + PARSERS
    for mode in ('base', 'current'):
        directory = WORK / mode
        lib, probe = directory / 'lib', directory / 'probe'
        lib.mkdir(parents=True); probe.mkdir()
        for name in names:
            (lib / pathlib.Path(name).name).write_bytes(source(mode, name))
        if mode == 'current':
            (lib / 'EvaluationTestRun.Journal.cs').write_bytes(source(mode, EVAL + 'EvaluationTestRun.Journal.cs'))
        for name in PARSERS:
            (probe / pathlib.Path(name).name).write_bytes(source(mode, name))
        (lib / 'Library.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>' + PROPS + '</PropertyGroup></Project>')
        (probe / 'Probe.csproj').write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>' + PROPS + '<OutputType>Exe</OutputType></PropertyGroup><ItemGroup><ProjectReference Include="../lib/Library.csproj" /></ItemGroup></Project>')
        (probe / 'Program.cs').write_text(PROGRAM)
        (probe / 'SearchResponseJudge.cs').write_text(STUB)
        config = directory / 'NuGet.Config'
        config.write_text('<configuration><packageSources><clear/><add key="local" value="C:/Users/biarunxa/.nuget/packages" /></packageSources></configuration>')
        env = {key: os.environ[key] for key in ('PATH', 'SystemRoot', 'WINDIR', 'TEMP', 'TMP', 'DOTNET_ROOT', 'PATHEXT') if key in os.environ}
        for name in ('appdata', 'localappdata', 'programdata'):
            (directory / name).mkdir()
        env.update({'DOTNET_CLI_HOME': str(directory), 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE': '1', 'DOTNET_CLI_TELEMETRY_OPTOUT': '1',
                    'DOTNET_GENERATE_ASPNET_CERTIFICATE': 'false', 'APPDATA': str(directory / 'appdata'),
                    'LOCALAPPDATA': str(directory / 'localappdata'), 'PROGRAMDATA': str(directory / 'programdata'),
                    'ALLUSERSPROFILE': str(directory / 'programdata'), 'ProgramFiles(x86)': str(directory),
                    'ProgramFiles': str(directory), 'USERPROFILE': str(directory),
                    'NUGET_PACKAGES': 'C:/Users/biarunxa/.nuget/packages', 'NUGET_AUDIT_MODE': 'direct'})
        proj = probe / 'Probe.csproj'; artifacts = directory / 'artifacts'
        restore = run(['dotnet', 'restore', proj, '--configfile', config, '--artifacts-path', artifacts, '-p:NuGetAudit=false', '-m:1'], env=env, label=mode + ' restore')
        require(restore, mode + ' restore')
        build = run(['dotnet', 'build', proj, '--no-restore', '--artifacts-path', artifacts, '-m:1', '--verbosity', 'quiet'], env=env, label=mode + ' build')
        require(build, mode + ' build')
        dll = artifacts / 'bin/Probe/debug/Probe.dll'
        for case in ('v1', 'fresh', 'parser', 'help'):
            data = run(['dotnet', dll, case, directory / ('synthetic-' + case)], cwd=directory, env=env, label=mode + ' ' + case)
            result['comparisons'].setdefault(case, {})[mode] = data
            require(data, mode + ' ' + case)
            if data['stderr']: raise RuntimeError(mode + ' ' + case + ' wrote stderr')
    for case, pair in result['comparisons'].items():
        base, current = pair['base'], pair['current']
        actual = current['stdout']
        if case == 'help':
            old = 'Completed/previously attempted paid phases are not replayed; inspect run.log.json for gaps.'
            new = ('Completed/previously attempted paid phases are not replayed.\n'
                   'New runs: run.log.json is a manifest; state records are under .run-state/.\n'
                   'ReadLogSnapshotAsync reads logical state; legacy v1 keeps its mutable run.log.json.')
            if base['stdout'].count(old) != 1 or actual.count(new) != 1: raise RuntimeError('Unexpected search help delta')
            actual = actual.replace(new, old)
        pair['equal_after_declared_help_delta'] = (base['exit'], base['stderr'], base['stdout']) == (current['exit'], current['stderr'], actual)
        if not pair['equal_after_declared_help_delta']: raise RuntimeError(case + ' public output differs')
    result['status'] = 'pass'
except Exception as error:
    result['status'] = 'fail'; result['error'] = str(error)
finally:
    EVIDENCE.parent.mkdir(parents=True, exist_ok=True)
    EVIDENCE.write_text(json.dumps(result, indent=2), encoding='utf-8')
    LOG.write_text(json.dumps(commands, indent=2), encoding='utf-8')
    print(json.dumps({'status': result['status'], 'scratch': str(WORK), 'error': result.get('error'),
                      'cases': list(result['comparisons']), 'result': str(EVIDENCE), 'commands': str(LOG)}))
sys.exit(0 if result['status'] == 'pass' else 1)
