"""Prepare and optionally verify a secret-free, manifest-only Docker export.

Run with --help. Runtime mode creates isolated Docker resources and retains volumes.
Never pass credentials on the command line or run against an existing Compose project.
"""
import argparse
import json
import os
from pathlib import Path, PurePosixPath
import re
import secrets
import signal
import socket
import subprocess
import sys
import tempfile
import urllib.request

REPO = Path(__file__).resolve().parents[2]
EXTRAS = ('Makefile', 'compose.yaml', 'scripts/containers/test_context.py',
          'scripts/containers/update_context.py')
PRIVATE_NAME = re.compile(
    r'(^|/)(\.env|appsettings|[^/]*(?:secret|credential|auth)[^/]*\.json$)'
    r'|\.(?:pem|pfx|p12|key)$', re.I)


def git(*args):
    result = subprocess.run(['git', *args], cwd=REPO, stdout=subprocess.PIPE,
                            stderr=subprocess.DEVNULL, timeout=20, check=False)
    if result.returncode:
        raise RuntimeError('git inspection failed')
    return result.stdout


def resolve_revision(revision):
    oid = git('rev-parse', '--verify', '--end-of-options', revision + '^{commit}').decode('ascii').strip()
    if not re.fullmatch(r'(?:[0-9a-f]{40}|[0-9a-f]{64})', oid):
        raise RuntimeError('revision did not resolve to a full commit ID')
    return oid


def safe_environment(source):
    # ProgramFiles is needed by Docker Desktop's Windows CLI plugin discovery.
    keep = {'PATH', 'SYSTEMROOT', 'WINDIR', 'COMSPEC', 'PATHEXT', 'TEMP', 'TMP',
            'USERPROFILE', 'HOME', 'DOCKER_HOST', 'DOCKER_CONTEXT', 'PROGRAMFILES'}
    return {key: value for key, value in source.items() if key.upper() in keep}


def export_context(work, revision):
    manifest = git('show', revision + ':.dockerignore').decode('utf-8').splitlines()
    if [line for line in manifest if line and not line.startswith(('#', '!'))] != ['**']:
        raise RuntimeError('manifest is not deny-default')
    paths = [line[1:] for line in manifest if line.startswith('!')] + list(EXTRAS)
    if len(paths) != len(set(paths)):
        raise RuntimeError('duplicate manifest paths')
    tracked = {}
    for line in git('ls-tree', '-r', revision).decode('utf-8').splitlines():
        metadata, name = line.split('\t', 1)
        mode, kind, _ = metadata.split()
        tracked[name] = (mode, kind)
    for name in paths:
        parts = name.split('/')
        if (not name or name.startswith('/') or any(p in ('', '.', '..') for p in parts)
                or any(c in name for c in '*?[]\\:') or PRIVATE_NAME.search(name)
                or tracked.get(name) not in (('100644', 'blob'), ('100755', 'blob'))):
            raise RuntimeError('unsafe or untracked manifest path: ' + name)
    # Validate the entire list before creating the export or reading any input blob.
    root = work / 'export'
    root.mkdir()
    for name in paths:
        destination = root.joinpath(*PurePosixPath(name).parts)
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(git('show', revision + ':' + name))
    return root, len(paths)


def capture_process(command, cwd, env, seconds):
    # OS-managed temporary files are closed/deleted immediately after capture; unlike
    # pipes, inherited descendant handles cannot block the parent's bounded wait.
    with tempfile.TemporaryFile(mode='w+b') as stdout_file, tempfile.TemporaryFile(mode='w+b') as stderr_file:
        proc = subprocess.Popen(command, cwd=cwd, env=env, stdout=stdout_file, stderr=stderr_file,
                                creationflags=subprocess.CREATE_NEW_PROCESS_GROUP if os.name == 'nt' else 0,
                                start_new_session=os.name != 'nt')
        timed_out = False
        tree_terminated = False
        termination = ''
        try:
            proc.wait(timeout=seconds)
        except subprocess.TimeoutExpired:
            timed_out = True
            try:
                if os.name == 'nt':
                    taskkill = str(Path(os.environ['SYSTEMROOT']) / 'System32' / 'taskkill.exe')
                    killed = subprocess.run([taskkill, '/PID', str(proc.pid), '/T', '/F'],
                                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                            timeout=15, check=False)
                    termination = f'taskkill /T /F exit {killed.returncode}'
                    tree_terminated = killed.returncode == 0
                else:
                    os.killpg(proc.pid, signal.SIGKILL)
                    termination = 'process group SIGKILL'
                    tree_terminated = True
            except (OSError, subprocess.TimeoutExpired) as exc:
                termination = 'tree termination failed (' + type(exc).__name__ + ')'
            if not tree_terminated and proc.poll() is None:
                try:
                    proc.kill()
                    termination += '; direct kill fallback'
                except OSError:
                    termination += '; direct kill failed'
            try:
                proc.wait(timeout=15)
            except subprocess.TimeoutExpired:
                termination += '; parent wait timed out'
                tree_terminated = False
        stdout_file.seek(0)
        stderr_file.seek(0)
        return {'stdout': stdout_file.read(), 'stderr': stderr_file.read(),
                'timed_out': timed_out, 'tree_terminated': tree_terminated,
                'termination': termination, 'returncode': proc.returncode}


def follow_log_evidence(result, output):
    app = bool(re.search(
        r'(?im)^\s*app-1\s*\|[^\r\n]*(?:Now listening on:|Application started|Hosting environment:|'
        r'Request finished HTTP/\S+ (?:GET|POST|PUT|PATCH|DELETE|HEAD|OPTIONS) \S+ - 200(?:\s|$))', output))
    db = bool(re.search(r'(?im)^\s*db-1\s*\|[^\r\n]*database system is ready to accept connections', output))
    passed = bool(result['timed_out'] and result['tree_terminated'] and result['returncode'] is not None and app and db)
    return passed, app, db


def run_verify(root, work, make, revision):
    report = work / 'verification-result.txt'
    lines = ['Manifest subset verification, not a full checkout or clean host.',
             'Export revision: ' + revision,
             'No paid judge opt-in. Compose volumes are retained.']

    def record(line):
        lines.append(line)
        report.write_text('\n'.join(lines) + '\n', encoding='utf-8')
        print(line, flush=True)

    # Never forward ambient model keys, Compose variables, or credentials.
    env = safe_environment(os.environ)
    db_password, admin_password, signing_key = (secrets.token_hex(24) for _ in range(3))
    project = 'timeline-make-' + secrets.token_hex(8)
    with socket.socket() as listener:
        listener.bind(('127.0.0.1', 0))
        port = listener.getsockname()[1]
    env.update(POSTGRES_PASSWORD=db_password,
               CONNECTION_STRING='Host=db;Database=projecttimeline;Username=projecttimeline;Password=' + db_password,
               SIGNING_KEY=signing_key, ADMIN_PASSWORD=admin_password,
               PROJECT_TIMELINE_DEMO='true', APP_PORT=str(port),
               COMPOSE_PROJECT_NAME=project, PAID_JUDGE='')
    record('Compose project: ' + project)

    invocation = 0

    def sanitize(data):
        text = (data or b'').decode('utf-8', errors='replace')
        text = re.sub(r'\x1b\[[0-?]*[ -/]*[@-~]', '', text)
        for value in (db_password, admin_password, signing_key):
            text = text.replace(value, '[REDACTED]')
        text = re.sub(r'(?i)\bbearer\s+[^\s"\']+', 'Bearer [REDACTED]', text)
        text = re.sub(r'\beyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\b', '[REDACTED-TOKEN]', text)
        return re.sub(r'\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b', '[REDACTED-EMAIL]', text)

    def run(target, seconds, follow=False):
        nonlocal invocation
        invocation += 1
        prefix = f'{invocation:02d}-{target}'
        stdout_path = work / (prefix + '.stdout.log')
        stderr_path = work / (prefix + '.stderr.log')
        # Create both files before starting so every attempted invocation has evidence paths.
        stdout_path.write_text('', encoding='utf-8')
        stderr_path.write_text('', encoding='utf-8')
        paths = f'stdout={stdout_path.name}; stderr={stderr_path.name}'
        try:
            result = capture_process([str(make), target], root, env, seconds)
        except OSError as exc:
            record(f'make {target}: start failed ({type(exc).__name__}); {paths}')
            return False
        # Raw capture used OS-managed temporary files and is redacted before evidence is written.
        out_text, err_text = sanitize(result['stdout']), sanitize(result['stderr'])
        result['stdout'] = result['stderr'] = None
        stdout_path.write_text(out_text, encoding='utf-8')
        stderr_path.write_text(err_text, encoding='utf-8')
        output = out_text + '\n' + err_text
        counts = re.findall(r'(?:Passed|Failed|Skipped|Total):\s*\d+', output) if target == 'test' else []
        if result['timed_out']:
            # Startup may fall outside --tail=100; a completed HTTP 200 also proves app output.
            passed, app, db = follow_log_evidence(result, output)
            ok = follow and passed
            detail = f"timeout after {seconds}s; {result['termination']}; exit {result['returncode']}"
            if follow:
                detail += f'; app startup or HTTP 200 line={app}; db readiness line={db}'
        else:
            ok = (result['returncode'] != 0 and 'Set PAID_JUDGE=yes to acknowledge paid model calls' in output
                  if target == 'judge' else result['returncode'] == 0 and not follow)
            detail = 'exit ' + str(result['returncode'])
            if target == 'judge' and ok:
                detail += '; guard verified'
            if follow:
                detail += '; follow exited before bounded termination'
        record(f'make {target}: {detail}' + ('; ' + ', '.join(counts[-4:]) if counts else '')
               + f'; {paths}')
        return ok

    def request(path, body=None, token=None):
        headers = {'Content-Type': 'application/json'}
        if token:
            headers['Authorization'] = 'Bearer ' + token
        data = json.dumps(body).encode() if body is not None else None
        req = urllib.request.Request('http://127.0.0.1:' + str(port) + path, data=data, headers=headers)
        with urllib.request.urlopen(req, timeout=10) as response:
            if response.status != 200:
                raise RuntimeError('unexpected HTTP status')
            raw = response.read()
        return raw.decode() if path == '/health/ready' else json.loads(raw)

    def checks():
        if request('/health/ready') != 'ready':
            raise RuntimeError('readiness response mismatch')
        source = (root / 'dotnet/src/ProjectTimeline.Database/DatabaseSetup.cs').read_text(encoding='utf-8')
        identity = re.search(r'Email\s*=\s*"([^"\s]+)"', source).group(1)
        token = request('/api/auth/login', {'email': identity, 'password': admin_password})['token']
        projects = request('/api/projects', token=token)
        if len(projects) != 1 or projects[0]['code'] != 'SYNTHETIC-DEMO':
            raise RuntimeError('demo project mismatch')
        project_data = projects[0]
        timelines = request('/api/projects/' + project_data['id'] + '/timelines', token=token)
        if len(timelines) != 1 or timelines[0]['code'] != 'MAIN':
            raise RuntimeError('demo timeline mismatch')
        if timelines[0]['id'] != project_data['primaryTimelineId']:
            raise RuntimeError('primary timeline mismatch')
        if request('/api/timelines/' + timelines[0]['id'] + '/entries', token=token) != []:
            raise RuntimeError('demo entries are not empty')
        record('Public readiness/login/demo/MAIN/empty entries: passed')
        return project_data['id'], timelines[0]['id']

    success = False
    started = False
    # Make requires a file; it is empty and carries no credentials or synthetic values.
    with tempfile.TemporaryDirectory(prefix='timeline-empty-env-') as directory:
        env_file = Path(directory) / 'empty'
        env_file.write_text('', encoding='utf-8')
        env['ENV_FILE'] = env_file.as_posix()
        stage = 'judge guard'
        try:
            if not run('judge', 30):
                raise RuntimeError('judge guard')
            started = True
            stage = 'initial make up'
            if not run('up', 1200):
                raise RuntimeError('up')
            stage = 'initial public checks'
            ids = checks()
            stage = 'make logs'
            if not run('logs', 10, follow=True):
                raise RuntimeError('logs')
            stage = 'make test'
            if not run('test', 1800):
                raise RuntimeError('test')
            stage = 'make down'
            if not run('down', 180):
                raise RuntimeError('down')
            stage = 'second make up'
            if not run('up', 1200):
                raise RuntimeError('up')
            stage = 'public persistence checks'
            if checks() != ids:
                raise RuntimeError('persistence')
            record('Demo IDs persisted across make down/up: passed')
            success = True
        except Exception as exc:
            record('Verification failed at ' + stage + ': ' + type(exc).__name__ + '; see invocation logs when available')
        finally:
            if started:
                try:
                    if not run('down', 180):
                        success = False
                except Exception:
                    record('Final make down failed; containers may remain running')
                    success = False
    record('Overall: ' + ('PASS' if success else 'FAIL'))
    return success


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--work-dir', required=True, type=Path,
                        help='existing empty directory under the OS temporary directory; retained for inspection')
    parser.add_argument('--make-path', type=Path, help='absolute GNU Make executable path')
    parser.add_argument('--prepare-only', action='store_true', help='export only; do not invoke Make or Docker')
    parser.add_argument('--revision', default='HEAD', help='commit to export (default: HEAD)')
    args = parser.parse_args()
    work = args.work_dir.resolve(strict=True)
    temp = Path(tempfile.gettempdir()).resolve(strict=True)
    if not work.is_dir() or work == temp or not work.is_relative_to(temp) or any(work.iterdir()):
        parser.error('--work-dir must be an existing empty directory below the OS temp directory')
    if not args.prepare_only and (not args.make_path or not args.make_path.is_absolute() or not args.make_path.is_file()):
        parser.error('--make-path must name an existing absolute executable path')
    try:
        revision = resolve_revision(args.revision)
        root, count = export_context(work, revision)
        print('Export:', root, '; revision:', revision, '; validated files:', count, flush=True)
        if args.prepare_only:
            return 0
        return 0 if run_verify(root, work, args.make_path, revision) else 1
    except Exception as exc:
        print('Preparation failed:', type(exc).__name__, '(details withheld)', file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
