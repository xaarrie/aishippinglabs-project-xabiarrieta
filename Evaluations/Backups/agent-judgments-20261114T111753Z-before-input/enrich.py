"""One-off T5 operation; standard library only, no model/config/credential access.
Run from repository root with python -B. Artifacts stay in the authorized folders.
No automatic retry of apply; verify/inspect existing backups and receipt first.
"""
import collections
import contextlib
import csv
import ctypes
from ctypes import wintypes
import datetime
from decimal import Decimal
import hashlib
import io
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
import uuid

RUN = Path('Evaluations/JsonFiles/agent-judgments-20261114T111753Z')
BACK = Path('Evaluations/Backups/agent-judgments-20261114T111753Z-before-input')
META = RUN / 'input-enrichment'
NAMES = ('extraction.jsonl', 'verification.jsonl', 'pilot/extraction.jsonl', 'pilot/verification.jsonl')
SOURCES = (Path('Evaluations/extraction_evaluation_scenarios.csv'),
           Path('Evaluations/fact_validation_evaluation_scenarios.csv'),
           RUN / 'pilot/extraction.csv', RUN / 'pilot/verification.csv')
HASHES = ('44f28fe62b3847de92e956b31093fb677f055d3f38448acab28c63f6d560fef9',
          'cd937d96dd5c92847a52ef344b3a588f2b924e286c354b3252bf4e6713c40496',
          'b20a105dbaeda75c02bc849166d072917648c65b84b9c856c71f67e05bee5263',
          '48c071f4b19167e896d5e63c812fa7b3835498700ecfebef7843e46217d96050')
EXPECTED_PAIRS = (29, 45, 1, 1)
OWN_STAGES = set()
DECODER = json.JSONDecoder(parse_float=Decimal, parse_constant=lambda s: reject('Non-JSON number: ' + s))
WS = re.compile(r'[ \t\r\n]*')


def reject(message):
    raise ValueError(message)


def require(condition, message):
    if not condition:
        reject(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def safe(path):
    p = Path(path).absolute()
    for item in [p, *p.parents]:
        try:
            st = item.lstat()
        except FileNotFoundError:
            continue
        require(not (st.st_file_attributes & 0x400), 'Observed reparse/link: ' + str(item))
    return p


def read(path):
    return safe(path).read_bytes()


def parse(text):
    return DECODER.decode(text)


def encode(value):
    return (json.dumps(value, ensure_ascii=True, indent=2) + '\n').encode('utf-8')


def create(path, data):
    safe(path)
    with open(path, 'xb') as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    require(read(path) == data, 'Create/flush verification failed: ' + str(path))


def root(text):
    """Return only root value spans; nested Response.Input is never a patch target."""
    p = WS.match(text).end()
    require(text[p:p+1] == '{', 'JSONL root must be object')
    p += 1
    spans = {}
    while True:
        p = WS.match(text, p).end()
        if text[p:p+1] == '}':
            close = p
            p += 1
            break
        key, p = DECODER.raw_decode(text, p)
        require(isinstance(key, str) and key not in spans, 'Duplicate/nonstring root property')
        p = WS.match(text, p).end()
        require(text[p:p+1] == ':', 'Missing colon')
        start = WS.match(text, p+1).end()
        _, end = DECODER.raw_decode(text, start)
        spans[key] = (start, end)
        p = WS.match(text, end).end()
        if text[p:p+1] == '}':
            close = p
            p += 1
            break
        require(text[p:p+1] == ',', 'Missing comma')
        p = WS.match(text, p+1).end()
        require(text[p:p+1] != '}', 'Trailing comma')
    require(WS.match(text, p).end() == len(text), 'Trailing JSON data')
    return parse(text), spans, close


def kind(value):
    if value is None:
        return 'null'
    if type(value) is bool:
        return 'boolean'
    if isinstance(value, (int, Decimal)):
        return 'number'
    return {dict: 'object', list: 'array', str: 'string'}[type(value)]


def same(a, b):
    if kind(a) != kind(b):
        return False
    if isinstance(a, dict):
        return a.keys() == b.keys() and all(same(a[k], b[k]) for k in a)
    if isinstance(a, list):
        return len(a) == len(b) and all(same(x, y) for x, y in zip(a, b))
    return a == b


def compact(cell):
    """Remove JSON whitespace only; preserve ALL numeric and string lexemes."""
    if not cell.strip():
        return 'null'
    parse(cell)
    result, quoted, escaped = [], False, False
    for c in cell:
        if quoted:
            result.append(c)
            if escaped:
                escaped = False
            elif c == '\\':
                escaped = True
            elif c == '"':
                quoted = False
        elif c == '"':
            quoted = True
            result.append(c)
        elif c not in ' \t\r\n':
            result.append(c)
    result = ''.join(result)
    require(same(parse(cell), parse(result)), 'Compaction changed source value')
    return result


def patch(line, lexeme):
    text = line.decode('utf-8')
    bom = '\ufeff' if text.startswith('\ufeff') else ''
    text = text[len(bom):]
    obj, spans, close = root(text)
    target = parse(lexeme)
    if 'Input' in spans:
        if obj['Input'] is not None:
            require(same(obj['Input'], target), 'Conflicting existing Input')
            return line
        if target is None:
            return line
        a, b = spans['Input']
        updated = text[:a] + lexeme + text[b:]
    else:
        updated = text[:close] + (',' if spans else '') + '"Input":' + lexeme + text[close:]
    return (bom + updated).encode('utf-8')


def raw_fields(data):
    result = []
    for line in data.splitlines(keepends=True):
        text = line.decode('utf-8').removeprefix('\ufeff')
        if not text.strip():
            result.append(None)
            continue
        _, spans, _ = root(text)
        result.append([(k, text[a:b]) for k, (a, b) in spans.items() if k != 'Input'])
    return result


def annotations(data):
    counts = collections.Counter()
    for line in data.decode('utf-8-sig').splitlines():
        if not line.strip():
            continue
        obj = parse(line)
        role = obj['JudgeType']
        counts[role + '.entries'] += 1
        for field in ('Rating', 'Correction', 'Explanation'):
            counts[role + '.' + field + '.nonempty'] += int(obj[field] not in (None, ''))
    return dict(sorted(counts.items()))


def load_csv(path, expected_hash):
    data = read(path)
    require(sha(data) == expected_hash, 'Wrong CSV hash: ' + str(path))
    reader = csv.DictReader(io.StringIO(data.decode('utf-8-sig'), newline=''), strict=True)
    require(reader.fieldnames == ['Number', 'Question', 'Category', 'Type', 'Input', 'Expected', 'SourceReferences', 'Assertions'], 'Unexpected CSV headers')
    rows = {}
    for row in reader:
        require(None not in row and all(v is not None for v in row.values()), 'Wrong CSV width')
        number = int(row['Number'])
        require(0 < number <= 2147483647 and number not in rows, 'Invalid/duplicate CSV Number')
        rows[number] = {k: row[k] for k in ('Question', 'Category', 'Type')}
        rows[number]['lexeme'] = compact(row['Input'])
    return rows


def plan(data, rows, expected_pairs):
    output, seen, kinds, changed = [], {}, collections.Counter(), 0
    for line in data.splitlines(keepends=True):
        text = line.decode('utf-8').removeprefix('\ufeff')
        if not text.strip():
            output.append(line)
            continue
        obj, _, _ = root(text)
        number, role = obj['Number'], obj['JudgeType']
        require(type(number) is int and number in rows, 'Missing CSV Number')
        require(role in ('Human', 'LLM') and (number, role) not in seen, 'Invalid/duplicate identity')
        row = rows[number]
        for entry_key, csv_key in (('Question', 'Question'), ('Category', 'Category'), ('ScenarioType', 'Type')):
            require(obj[entry_key] == row[csv_key], 'CSV metadata mismatch')
        seen[number, role] = obj
        updated = patch(line, row['lexeme'])
        changed += updated != line
        kinds[kind(parse(row['lexeme']))] += 1
        output.append(updated)
    numbers = sorted({n for n, _ in seen})
    require(len(numbers) == expected_pairs and len(seen) == expected_pairs * 2, 'Coverage/count changed')
    for n in numbers:
        require((n, 'Human') in seen and (n, 'LLM') in seen, 'Unpaired entries')
        require(same(seen[n, 'Human']['Response'], seen[n, 'LLM']['Response']), 'Pair Response mismatch')
    result = b''.join(output)
    require(raw_fields(data) == raw_fields(result), 'Existing raw field tokens/order changed')
    require(annotations(data) == annotations(result), 'Annotations changed')
    return result, {'entries': len(seen), 'pairs': len(numbers), 'numbers': numbers,
                    'changedEntries': changed, 'nativeKinds': dict(kinds), 'annotations': annotations(data)}


# Win32 share=0, OPEN_EXISTING is equivalent to FileMode.Open/ReadWrite/FileShare.None.
KERNEL = ctypes.WinDLL('kernel32', use_last_error=True)
KERNEL.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p, wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
KERNEL.CreateFileW.restype = wintypes.HANDLE
KERNEL.CloseHandle.argtypes = [wintypes.HANDLE]
KERNEL.ReadFile.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p]
KERNEL.SetFilePointer.argtypes = [wintypes.HANDLE, wintypes.LONG, ctypes.c_void_p, wintypes.DWORD]
KERNEL.SetFilePointer.restype = wintypes.DWORD
INVALID = ctypes.c_void_p(-1).value


def lock_bytes(handle):
    require(KERNEL.SetFilePointer(handle, 0, None, 0) != 0xffffffff, 'Lock seek failed')
    chunks = []
    while True:
        buf, count = ctypes.create_string_buffer(4096), wintypes.DWORD()
        require(KERNEL.ReadFile(handle, buf, 4096, ctypes.byref(count), None), 'Lock read failed')
        if not count.value:
            return b''.join(chunks)
        chunks.append(buf.raw[:count.value])


@contextlib.contextmanager
def locked(paths):
    handles = {}
    deadline = time.monotonic() + 15
    try:
        for path in paths:
            path = safe(path)
            require(path.is_file(), 'Existing lock required: ' + str(path))
            while True:
                h = KERNEL.CreateFileW(str(path), 0xc0000000, 0, None, 3, 0x80, None)
                if h != INVALID:
                    handles[path.as_posix()] = h
                    break
                error = ctypes.get_last_error()
                if error not in (32, 33) or time.monotonic() >= deadline:
                    raise OSError(error, 'Bounded exclusive-lock acquisition failed', str(path))
                time.sleep(0.025)
        yield handles
    finally:
        for h in reversed(list(handles.values())):
            KERNEL.CloseHandle(h)


def digest(path, handles=None):
    key = safe(path).as_posix()
    return sha(lock_bytes(handles[key])) if handles and key in handles else sha(read(path))


def history_paths(folder=RUN):
    # Check each directory before traversing: never follow an observed junction.
    result = []
    def walk(directory):
        safe(directory)
        for p in directory.iterdir():
            safe(p)
            if p == META:
                continue
            if p.is_dir():
                walk(p)
            elif p.is_file() and p not in [RUN / n for n in NAMES]:
                if p in OWN_STAGES:
                    continue
                require(not p.name.endswith('.input-enrichment.tmp'), 'Unexpected prior staging file')
                result.append(p)
    walk(folder)
    return sorted(result)


def snapshot(handles=None):
    return {p.as_posix(): digest(p, handles) for p in history_paths()}


def check_history(expected, handles=None):
    require(snapshot(handles) == expected, 'Immutable run history drift')
    for path, expected_hash in zip(SOURCES, HASHES):
        require(digest(path) == expected_hash, 'CSV binding drift')


def bindings():
    manifest = parse(read(RUN / 'run-manifest.json').decode('utf-8-sig'))
    for i in range(2):
        source = manifest['inputs'][i]
        require(source['path'] == SOURCES[i].as_posix() and source['sha256'] == HASHES[i], 'Manifest main source mismatch')
    for i, label in enumerate(('extraction', 'verification'), 2):
        pilot = manifest['pilots'][label]
        require(Path(pilot['csv']).absolute() == SOURCES[i].absolute() and pilot['sha256'] == HASHES[i], 'Manifest pilot source mismatch')
        require(pilot['Number'] == (305 if i == 2 else 303) and pilot['rowCount'] == 1, 'Manifest pilot Number mismatch')
    for command in manifest['commands']:
        if 'report' not in command:
            continue
        require(digest(Path(command['report'])) == command['reportSha256'], 'Manifest report hash mismatch')
        require(command['inputSha256'] in HASHES, 'Unexpected manifest input binding')
    all_rows, reports = [], []
    for i, name in enumerate(NAMES):
        rows = load_csv(SOURCES[i], HASHES[i])
        require(len(rows) == (30, 53, 1, 1)[i], 'CSV row count mismatch')
        if i >= 2:
            require(set(rows) == {305 if i == 2 else 303}, 'Pilot mapping mismatch')
        pair_reports = []
        for suffix in ('.target-report.json', '.judge-report.json'):
            path = RUN / name.replace('.jsonl', suffix)
            report = parse(read(path).decode('utf-8-sig'))
            require(report['SchemaVersion'] == 1 and report['Status'] == 'Completed' and report['Published'] is True, 'Unpublished/nonlegacy report')
            require(report['CsvSha256'] == HASHES[i], 'Report CSV mismatch')
            require(report['Mode'] == (('Extract' if i % 2 == 0 else 'Validate') if suffix.startswith('.target') else ('JudgeExtract' if i % 2 == 0 else 'JudgeValidate')), 'Report mode mismatch')
            success = [r for r in report['Rows'] if r['Status'] == 'Answer']
            require(len(success) == EXPECTED_PAIRS[i], 'Report success count mismatch')
            for r in report['Rows']:
                require(r['Number'] in rows, 'Report Number not in source')
                row = rows[r['Number']]
                require((r['Question'], r['Category'], r['ScenarioType']) == (row['Question'], row['Category'], row['Type']), 'Report metadata mismatch')
            pair_reports.append({'path': path.as_posix(), 'sha256': digest(path),
                                 'HumanContentDigest': report['HumanContentDigest'],
                                 'answerNumbers': sorted(r['Number'] for r in success)})
        require(pair_reports[0]['answerNumbers'] == pair_reports[1]['answerNumbers'], 'Target/judge answer mismatch')
        all_rows.append(rows)
        reports.append(pair_reports)
    return all_rows, reports


def replace_plans(items, guard=lambda: None, fail_after=None):
    """Backups already verified. Stage all; rollback only still-owned new bytes."""
    staged, applied = [], []
    try:
        for item in items:
            require(read(item['backup']) == item['before'], 'Backup verification failed')
            temp = item['path'].with_name(item['path'].name + '.' + uuid.uuid4().hex + '.input-enrichment.tmp')
            create(temp, item['after'])
            OWN_STAGES.add(temp)
            staged.append((item, temp))
        guard()
        for item, temp in staged:
            guard()
            require(read(item['path']) == item['before'], 'Canonical version changed before replace')
            os.replace(temp, item['path'])
            applied.append(item)
            require(read(item['path']) == item['after'], 'Post-replace bytes differ')
            if fail_after == len(applied):
                raise RuntimeError('Intentional synthetic post-replace failure')
        guard()
        return applied
    except BaseException:
        for item in reversed(applied):
            require(read(item['path']) == item['after'], 'Rollback refused: unrelated current changes')
            require(read(item['backup']) == item['before'], 'Rollback refused: backup drift')
            temp = item['path'].with_name(item['path'].name + '.' + uuid.uuid4().hex + '.input-enrichment.tmp')
            create(temp, item['before'])
            os.replace(temp, item['path'])
            require(read(item['path']) == item['before'], 'Rollback verification failed')
        raise
    finally:
        # Deliberately retain any unconsumed owned staging for inspection; no deletion.
        pass


def rehearse():
    fixture = BACK / 'synthetic'
    safe(fixture).mkdir(exist_ok=False)
    base = ('\ufeff{ "Date":"20261114-12:00:00", "Number":1,"Question":"q",'
            '"Category":"c","ScenarioType":"t","JudgeType":"Human",'
            '"Rating":"Good","Correction":null,"Explanation":"Actual annotation \\u00e9",'
            '"Response":{"Input":"nested stays", "n":1.23456789012345678901234567890} }\r\n').encode('utf-8')
    cases = [' { "n": 1.23456789012345678901234567890, "unicode":"é" } ',
             '[0,false,{"x":1}]', '"JSON string"', '"line1\\nline2\\r\\n"',
             'null', '', '""', '0', 'false', '123456789012345678901234567890.12345678901234567890']
    for index, cell in enumerate(cases):
        value = compact(cell)
        result = patch(base, value)
        require(raw_fields(base) == raw_fields(result), 'Synthetic raw preservation failed')
        require(result.endswith(b'\r\n') and result.startswith(b'\xef\xbb\xbf'), 'BOM/CRLF changed')
        require(same(parse(result.decode('utf-8-sig'))['Input'], parse(value)), 'Synthetic native kind failed')
        require(patch(result, value) == result, 'Synthetic idempotency failed')
        create(fixture / ('native-' + str(index) + '.jsonl'), result)
    def expect_reject(action, label):
        try:
            action()
        except ValueError:
            return
        reject('Expected synthetic rejection: ' + label)
    expect_reject(lambda: patch(b'{"Input":1}', '2'), 'conflicting Input')
    expect_reject(lambda: patch(b'{"Input":null,"Input":null}', '2'), 'duplicate root Input')
    expect_reject(lambda: load_csv(SOURCES[0], '0' * 64), 'wrong CSV hash')
    expect_reject(lambda: plan(base, {}, 1), 'missing Number')
    null_base = base.replace(b'"Response":', b'"Input":null,"Response":')
    require(raw_fields(patch(null_base, '{"ok":true}')) == raw_fields(base), 'Null replacement changed originals')
    lock = fixture / 'compatible.lock'
    create(lock, b'preserve-lock-content\r\n')
    with locked([lock]) as handles:
        command = "$ErrorActionPreference='Stop'; try { $s=[System.IO.File]::Open($args[0],[System.IO.FileMode]::Open,[System.IO.FileAccess]::ReadWrite,[System.IO.FileShare]::None); $s.Dispose(); exit 9 } catch [System.IO.IOException] { if (($_.Exception.HResult -band 65535) -in 32,33) { exit 0 }; exit 8 }"
        # -Command argument handling is avoided: quote the owned fixture path literally.
        command = command.replace('$args[0]', "'" + str(lock.absolute()).replace("'", "''") + "'")
        probe = subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command', command], capture_output=True, text=True, timeout=15)
        require(probe.returncode == 0, 'Compatible .NET lock contention failed: ' + probe.stderr)
        require(sha(lock_bytes(next(iter(handles.values())))) == sha(b'preserve-lock-content\r\n'), 'Held lock bytes changed')
        items = []
        for i in range(2):
            path, backup = fixture / ('rollback-' + str(i) + '.jsonl'), fixture / ('rollback-' + str(i) + '.backup')
            create(path, base)
            create(backup, base)
            items.append({'path': path, 'backup': backup, 'before': base, 'after': patch(base, '{"ok":true}')})
        try:
            replace_plans(items, fail_after=1)
        except RuntimeError as error:
            require(str(error) == 'Intentional synthetic post-replace failure', 'Wrong injected failure')
        else:
            reject('Rollback injection did not fail')
        require(all(read(item['path']) == base for item in items), 'Synthetic rollback failed')
        # Successful replacement of both files exercises the normal path too.
        replace_plans(items)
        require(all(read(item['path']) == item['after'] for item in items), 'Synthetic atomic apply failed')
    require(read(lock) == b'preserve-lock-content\r\n', 'Released lock bytes changed')
    evidence = {'nativeCases': len(cases), 'rawFieldsBOMCRLFNestedInputPreserved': True,
                'wrongHashMissingNumberConflictDuplicateRejected': True, 'matchingInputIdempotent': True,
                'injectedFailureRolledBack': True, 'normalAtomicApply': True,
                'dotnetFileShareNoneContenderExit': probe.returncode, 'lockBytesPreserved': True}
    create(BACK / 'rehearsal.json', encode(evidence))
    print(json.dumps(evidence))


def triangulate():
    fixture = BACK / 'synthetic-alternate'
    safe(fixture).mkdir(exist_ok=False)
    path, backup = fixture / 'guarded.jsonl', fixture / 'guarded.backup'
    before, after, unrelated = b'{"Input":null}\n', b'{"Input":0}\n', b'{"Input":false}\n'
    create(path, before)
    create(backup, before)
    item = {'path': path, 'backup': backup, 'before': before, 'after': after}
    def drift_before():
        reject('Intentional immutable binding drift')
    try:
        replace_plans([item], drift_before)
    except ValueError as error:
        require(str(error) == 'Intentional immutable binding drift', 'Unexpected precommit error')
    else:
        reject('Precommit drift was not rejected')
    require(read(path) == before, 'Precommit guard wrote canonical data')
    checks = 0
    def unrelated_after():
        nonlocal checks
        checks += 1
        if checks == 3:  # Initial guard, per-replace guard, then post-replace guard.
            external = fixture / 'simulated-unrelated.input-enrichment.tmp'
            create(external, unrelated)
            os.replace(external, path)
            reject('Intentional postcommit unrelated write')
    try:
        replace_plans([item], unrelated_after)
    except ValueError as error:
        require(str(error) == 'Rollback refused: unrelated current changes', 'Rollback did not refuse unrelated bytes')
    else:
        reject('Unrelated change was not rejected')
    require(read(path) == unrelated and read(backup) == before, 'Rollback clobbered unrelated data')
    result = {'precommitBindingDriftRejectedWithoutCanonicalWrite': True,
              'rollbackRefusedUnrelatedCurrentChange': True, 'originalBackupUnchanged': True}
    create(BACK / 'triangulation.json', encode(result))
    print(json.dumps(result))


def prepare():
    require(not META.exists(), 'Metadata exists: inspect before any retry')
    require(not any((BACK / n).exists() for n in NAMES), 'Canonical backups already exist: inspect, never overwrite')
    rows, reports = bindings()
    history = snapshot()
    require(len(history) == 36, 'Unexpected historical run inventory')
    summaries = []
    for name, source_rows, count, report in zip(NAMES, rows, EXPECTED_PAIRS, reports):
        before = read(RUN / name)
        after, summary = plan(before, source_rows, count)
        require(summary['numbers'] == report[0]['answerNumbers'], 'Canonical/report Number mismatch')
        summaries.append(dict(path=(RUN / name).as_posix(), beforeSha256=sha(before), afterSha256=sha(after), **summary))
    check_history(history)
    create(BACK / 'preflight.json', encode({'history': history, 'plans': summaries, 'reports': reports}))
    print(json.dumps(summaries, indent=2))


def apply(resume=False):
    require(not META.exists(), 'Metadata exists: inspect; no blind retry')
    if resume:
        require((BACK / 'recovery.json').is_file(), 'Explicit inspected recovery evidence required')
    else:
        require(not any((BACK / n).exists() for n in NAMES), 'Backups exist: inspect; no blind retry')
    preflight = parse(read(BACK / 'preflight.json').decode())
    require(parse(read(BACK / 'rehearsal.json').decode())['injectedFailureRolledBack'], 'Rehearsal required')
    lock_paths = [RUN / (n + '.lock') for n in NAMES]
    with locked(lock_paths) as handles:
        check_history(preflight['history'], handles)
        rows, reports = bindings()
        items, summaries = [], []
        # All four current plans and bindings must pass BEFORE backups or canonical writes.
        for name, source_rows, count, report in zip(NAMES, rows, EXPECTED_PAIRS, reports):
            path = RUN / name
            before = read(path)
            after, summary = plan(before, source_rows, count)
            require(summary['numbers'] == report[0]['answerNumbers'], 'Current canonical/report mismatch')
            summary.update(path=path.as_posix(), sourceCsv=SOURCES[len(items)].as_posix(),
                           sourceCsvSha256=HASHES[len(items)], beforeSha256=sha(before), afterSha256=sha(after),
                           backupPath=(BACK / name).as_posix(), backupSha256=sha(before),
                           annotationsBefore=summary.pop('annotations'))
            summary['annotationsAfter'] = annotations(after)
            items.append({'path': path, 'backup': BACK / name, 'before': before, 'after': after})
            summaries.append(summary)
        if resume:
            for item, initial in zip(items, preflight['plans']):
                require(sha(item['before']) == initial['beforeSha256'], 'Recovery refuses intervening canonical changes')
                require(read(item['backup']) == item['before'], 'Recovery refuses changed/unknown backup')
        else:
            safe(BACK / 'pilot').mkdir(exist_ok=False)
            for item in items:
                create(item['backup'], item['before'])
        require(all(read(i['backup']) == read(i['path']) == i['before'] for i in items), 'Backup not byte-identical')
        guard = lambda: check_history(preflight['history'], handles)
        replace_plans(items, guard)
        # All post-apply checks remain under all four exclusive handles.
        try:
            for item, source_rows, count in zip(items, rows, EXPECTED_PAIRS):
                current = read(item['path'])
                second, detail = plan(current, source_rows, count)
                require(second == current and detail['changedEntries'] == 0, 'Second plan not idempotent')
                require(current == item['after'], 'Applied bytes differ from plan')
                reconstructed, _ = plan(read(item['backup']), source_rows, count)
                require(current == reconstructed, 'Not an exact Input-only patch of backup bytes')
                require(raw_fields(current) == raw_fields(read(item['backup'])), 'Raw preservation failed')
            guard()
            safe(META).mkdir(exist_ok=False)
            receipt = {
                'schemaVersion': 1, 'operation': 'offline-original-scenario-input-enrichment',
                'provenance': 'Input reconstructed from original hash-bound CSV cells by declared Number; NOT recaptured model payload.',
                'timeUtc': datetime.datetime.now(datetime.timezone.utc).isoformat(),
                'tool': {'path': (BACK / 'enrich.py').as_posix(), 'sha256': digest(BACK / 'enrich.py'), 'python': sys.version, 'platform': sys.platform},
                'scope': 'Four existing canonical JSONL only; no model calls, judgments, runtime evidence or historical digests regenerated.',
                'locking': 'All four existing sidecars held via Win32 CreateFileW OPEN_EXISTING GENERIC_READ|GENERIC_WRITE share=0, equivalent to .NET FileShare.None; 15-second bounded acquisition.',
                'publication': 'Create-new sibling stages, flush/fsync, version checks and same-directory os.replace; verified backups held under locks; not crash-atomic across four files.',
                'preservation': 'Every pre-existing non-Input root field name/order/raw value preserved; complete planned bytes verified (including whitespace, encoding, dates, Response and annotations). Matching nonnull Input remains byte-identical.',
                'historicalEvidence': 'Original run inventories/reports remain historical, not descriptions of enriched bytes. SchemaVersion 1 HumanContentDigest omits Input; RuntimeDigest unchanged. No native authority/signature claim.',
                'coverage': {'mainExtraction': '29/30', 'mainVerification': '45/53', 'mainPairs': '74/83', 'pilotPairs': 2, 'missingMainCasesNotInvented': 9},
                'files': summaries, 'legacyReports': reports,
                'immutableHistorySha256': preflight['history'],
                'rehearsal': {'path': (BACK / 'rehearsal.json').as_posix(), 'sha256': digest(BACK / 'rehearsal.json')},
                'triangulation': {'path': (BACK / 'triangulation.json').as_posix(), 'sha256': digest(BACK / 'triangulation.json')},
                'recovery': {'path': (BACK / 'recovery.json').as_posix(), 'sha256': digest(BACK / 'recovery.json')} if resume else None,
                'readOnlySecondPlanChangedEntries': 0,
                'limits': 'Cooperating FileStore writers only; rejects observed links/reparse paths, not malicious/noncooperating races or hardlink aliases. No process stopped. Restart an older web binary; reload latest before saving stale browser drafts.'}
            receipt_bytes = encode(receipt)
            inventory = {'schemaVersion': 1, 'kind': 'derived-as-of-input-enrichment', 'timeUtc': receipt['timeUtc'],
                         'historicalInventoriesUnmodified': True,
                         'exclusions': ['This inventory excludes itself to avoid a hash cycle.', 'Backup operational fixtures/helpers are not run artifacts.'],
                         'files': {**preflight['history'], **{i['path'].as_posix(): sha(i['after']) for i in items},
                                   (META / 'receipt.json').as_posix(): sha(receipt_bytes)},
                         'backups': {i['backup'].as_posix(): sha(i['before']) for i in items},
                         'sourceCsvSha256': {p.as_posix(): h for p, h in zip(SOURCES, HASHES)}}
            # Publish receipt last. On metadata errors, rollback only our canonical versions.
            create(META / 'inventory.json', encode(inventory))
            create(META / 'receipt.json', receipt_bytes)
            guard()
        except BaseException:
            # Original backup cannot serve as a backup of enriched bytes: explicit guarded rollback.
            for item in reversed(items):
                require(read(item['path']) == item['after'], 'Postcheck rollback refused unrelated changes')
                require(read(item['backup']) == item['before'], 'Postcheck rollback backup drift')
                temp = item['path'].with_name(item['path'].name + '.' + uuid.uuid4().hex + '.input-enrichment.tmp')
                create(temp, item['before'])
                os.replace(temp, item['path'])
                require(read(item['path']) == item['before'], 'Postcheck rollback verification failed')
            raise
    print('APPLIED: 152 entries; four verified backups; all locks released unchanged; second plan 0 changes')
    print('receipt SHA256', digest(META / 'receipt.json'))
    print('inventory SHA256', digest(META / 'inventory.json'))


def stage_guard_rehearsal():
    fixture = BACK / 'synthetic-staging-guard'
    safe(fixture).mkdir(exist_ok=False)
    baseline, own, unknown = fixture / 'historical.json', fixture / 'own.input-enrichment.tmp', fixture / 'unknown.input-enrichment.tmp'
    create(baseline, b'{"historical":true}\n')
    create(own, b'{"Input":0}\n')
    OWN_STAGES.add(own)
    require(history_paths(fixture) == [baseline], 'Owned stage leaked into history inventory')
    create(unknown, b'{"unknown":true}\n')
    try:
        history_paths(fixture)
    except ValueError as error:
        require(str(error) == 'Unexpected prior staging file', 'Wrong unowned-stage error')
    else:
        reject('Unowned staging must still be rejected')
    create(BACK / 'staging-guard-rehearsal.json', encode({'ownedStageExcluded': True, 'unownedStageRejected': True}))
    print('PASS: owned stages excluded, unknown stages still rejected; synthetic only')


def recover_precommit():
    # Exact create-new stages observed after our failed precommit guard; never discover/adopt arbitrary files.
    names = ('extraction.jsonl.fd23217ebdbf4bd6ae53243cdfaf8043.input-enrichment.tmp',
             'verification.jsonl.8e2d6c2325d94f499125f930fdcacc1c.input-enrichment.tmp',
             'pilot/extraction.jsonl.7f6ce6f3f399411a91b1a7a8ffcb4d1c.input-enrichment.tmp',
             'pilot/verification.jsonl.6724dc13da8140e9a829b46e6d23bcb1.input-enrichment.tmp')
    require(not META.exists(), 'Recovery refuses existing metadata')
    preflight = parse(read(BACK / 'preflight.json').decode())
    require(parse(read(BACK / 'staging-guard-rehearsal.json').decode())['ownedStageExcluded'], 'Regression rehearsal required')
    archive = BACK / 'precommit-staging-archive'
    with locked([RUN / (n + '.lock') for n in NAMES]) as handles:
        for name, initial in zip(NAMES, preflight['plans']):
            require(digest(RUN / name) == digest(BACK / name) == initial['beforeSha256'], 'Inspected recovery version differs')
        for name, initial in zip(names, preflight['plans']):
            require(digest(RUN / name) == initial['afterSha256'], 'Owned stage content differs')
        safe(archive).mkdir(exist_ok=False)
        moved = []
        for name, initial in zip(names, preflight['plans']):
            source, target = RUN / name, archive / Path(name).name
            require(not target.exists(), 'Recovery archive collision')
            os.rename(source, target)  # Windows rename fails rather than replacing an existing target.
            require(digest(target) == initial['afterSha256'], 'Archived stage hash differs')
            moved.append({'from': source.as_posix(), 'to': target.as_posix(), 'sha256': initial['afterSha256']})
        check_history(preflight['history'], handles)
        create(BACK / 'recovery.json', encode({
            'reason': 'Initial apply rejected its own stages as unexpected history before any canonical replacement.',
            'inspectedState': 'All four canonical files and backups equal original preflight bytes; no receipt/inventory; all history unchanged.',
            'fix': 'Exclude only explicitly registered create-new owned stages; continue rejecting unknown stages.',
            'canonicalWritesDuringFailedAttempt': 0, 'originalBackupsReusedWithoutRewrite': True,
            'archivedOwnedStages': moved, 'regressionEvidenceSha256': digest(BACK / 'staging-guard-rehearsal.json')}))
    print('RECOVERY INSPECTED: canonical/backup/history unchanged; four exact owned stages archived, none deleted')


def resume():
    apply(resume=True)


def verify():
    receipt = parse(read(META / 'receipt.json').decode())
    inventory = parse(read(META / 'inventory.json').decode())
    rows, reports = bindings()
    check_history(receipt['immutableHistorySha256'])
    for path, expected in inventory['files'].items():
        require(digest(Path(path)) == expected, 'Derived inventory mismatch: ' + path)
    for entry, source_rows, count in zip(receipt['files'], rows, EXPECTED_PAIRS):
        before, current = read(entry['backupPath']), read(entry['path'])
        require(sha(before) == entry['backupSha256'] == entry['beforeSha256'], 'Backup hash mismatch')
        require(sha(current) == entry['afterSha256'], 'Canonical hash mismatch')
        reconstructed, _ = plan(before, source_rows, count)
        require(current == reconstructed, 'Not an exact Input-only patch of original backup bytes')
        require(raw_fields(before) == raw_fields(current), 'Pre-existing tokens/order mismatch')
        require(annotations(before) == annotations(current) == entry['annotationsBefore'] == entry['annotationsAfter'], 'Annotation counts mismatch')
        second, summary = plan(current, source_rows, count)
        require(second == current and summary['changedEntries'] == 0, 'Read-only idempotency failed')
        for line in current.decode('utf-8-sig').splitlines():
            if line.strip():
                obj = parse(line)
                require('Input' in obj and same(obj['Input'], parse(source_rows[obj['Number']]['lexeme'])), 'Input binding mismatch')
        print(entry['path'], 'PASS', summary['entries'], 'entries', summary['pairs'], 'pairs', summary['nativeKinds'], '0 changes')
    print('PASS: all 36 immutable historical files/locks and 4 CSV bindings unchanged; raw pre-existing fields and annotations preserved')
    print('receipt SHA256', digest(META / 'receipt.json'))
    print('inventory SHA256', digest(META / 'inventory.json'))


if __name__ == '__main__':
    require(os.name == 'nt', 'This operation requires Windows exclusive sharing semantics')
    modes = {'rehearse': rehearse, 'triangulate': triangulate, 'prepare': prepare, 'apply': apply,
             'stage-guard-rehearsal': stage_guard_rehearsal, 'recover-precommit': recover_precommit,
             'resume': resume, 'verify': verify}
    require(len(sys.argv) == 2 and sys.argv[1] in modes, 'Select an explicit documented operation mode')
    modes[sys.argv[1]]()
