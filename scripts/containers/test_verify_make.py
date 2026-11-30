"""Focused offline checks; no Docker commands or real configuration files."""
import importlib.util
import os
from pathlib import Path
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('verify_make', Path(__file__).with_name('verify_make.py'))
verify = importlib.util.module_from_spec(spec)
spec.loader.exec_module(verify)


class VerificationPreparationTests(unittest.TestCase):
    def test_revision_resolves_to_full_commit_once(self):
        oid = 'a' * 40
        with patch.object(verify, 'git', return_value=(oid + '\n').encode()) as git:
            self.assertEqual(verify.resolve_revision('HEAD'), oid)
            git.assert_called_once_with('rev-parse', '--verify', '--end-of-options', 'HEAD^{commit}')

    def test_export_uses_resolved_revision_for_all_inputs(self):
        oid = 'b' * 40
        manifest = '# generated\n**\n!.dockerignore\n!Dockerfile\n'
        paths = ['.dockerignore', 'Dockerfile', *verify.EXTRAS]
        tree = ''.join('100644 blob ' + 'c' * 40 + '\t' + p + '\n' for p in paths).encode()
        calls = []
        def fake_git(*args):
            calls.append(args)
            if args == ('show', oid + ':.dockerignore'):
                return manifest.encode()
            if args == ('ls-tree', '-r', oid):
                return tree
            if args[0] == 'show' and args[1].startswith(oid + ':'):
                return b'synthetic content'
            self.fail('unexpected git operation')
        with tempfile.TemporaryDirectory() as tmp, patch.object(verify, 'git', side_effect=fake_git):
            root, count = verify.export_context(Path(tmp), oid)
            self.assertEqual(count, len(paths))
            self.assertEqual((root / 'Dockerfile').read_bytes(), b'synthetic content')
            self.assertEqual(len(calls), 2 + len(paths))
            self.assertTrue(all(oid in args[-1] for args in calls))

    def test_rejected_private_path_leaves_workdir_unchanged(self):
        oid = 'd' * 40
        manifest = b'**\n!dotnet/appsettings.json\n'
        tree = ('100644 blob ' + 'e' * 40 + '\tdotnet/appsettings.json\n').encode()
        def fake_git(*args):
            return manifest if args[0] == 'show' else tree
        with tempfile.TemporaryDirectory() as tmp, patch.object(verify, 'git', side_effect=fake_git):
            root = Path(tmp)
            with self.assertRaises(RuntimeError):
                verify.export_context(root, oid)
            self.assertEqual(list(root.iterdir()), [])

    def test_timeout_captures_both_streams_with_inherited_child_handles(self):
        code = ("import subprocess,sys,time; "
                "subprocess.Popen([sys.executable,'-c','import time; time.sleep(60)']); "
                "print('app-1 | Application started',flush=True); "
                "print('db-1 | database system is ready to accept connections',file=sys.stderr,flush=True); "
                "time.sleep(60)")
        with tempfile.TemporaryDirectory() as tmp:
            start = time.monotonic()
            result = verify.capture_process([sys.executable, '-c', code], Path(tmp),
                                            verify.safe_environment(os.environ), 3)
            self.assertLess(time.monotonic() - start, 20)
            self.assertTrue(result['timed_out'])
            self.assertTrue(result['tree_terminated'])
            self.assertIsNotNone(result['returncode'])
            self.assertIn(b'app-1 | Application started', result['stdout'])
            self.assertIn(b'db-1 | database system is ready to accept connections', result['stderr'])
            self.assertEqual(list(Path(tmp).iterdir()), [])

    def test_normal_process_captures_separate_streams_and_exit(self):
        code = "import sys; print('out'); print('err',file=sys.stderr); sys.exit(7)"
        with tempfile.TemporaryDirectory() as tmp:
            result = verify.capture_process([sys.executable, '-c', code], Path(tmp),
                                            verify.safe_environment(os.environ), 10)
            self.assertFalse(result['timed_out'])
            self.assertEqual(result['returncode'], 7)
            self.assertEqual(result['stdout'].strip(), b'out')
            self.assertEqual(result['stderr'].strip(), b'err')
            self.assertEqual(list(Path(tmp).iterdir()), [])

    def test_follow_accepts_tail_with_completed_login_and_database(self):
        result = {'timed_out': True, 'tree_terminated': True, 'returncode': 1}
        tail = ('app-1 | info: Microsoft.AspNetCore.Hosting.Diagnostics[2]\n'
                'app-1 | Request finished HTTP/1.1 POST http://localhost:8080/api/auth/login - 200 application/json 1ms\n'
                'db-1 | database system is ready to accept connections\n')
        self.assertEqual(verify.follow_log_evidence(result, tail), (True, True, True))

    def test_follow_rejects_missing_service_failed_request_and_silent_timeout(self):
        result = {'timed_out': True, 'tree_terminated': True, 'returncode': 1}
        app = 'app-1 | Request finished HTTP/1.1 POST http://localhost:8080/api/auth/login - 200 application/json 1ms\n'
        db = 'db-1 | database system is ready to accept connections\n'
        for output, expected in [(app, (False, True, False)), (db, (False, False, True)),
                                 ('', (False, False, False)),
                                 (app.replace(' - 200 ', ' - 401 ') + db, (False, False, True)),
                                 ('app-1 | arbitrary output\n' + db, (False, False, True))]:
            with self.subTest(output=output):
                self.assertEqual(verify.follow_log_evidence(result, output), expected)
        for changed in ({'timed_out': False}, {'tree_terminated': False}, {'returncode': None}):
            with self.subTest(changed=changed):
                self.assertEqual(verify.follow_log_evidence({**result, **changed}, app + db), (False, True, True))

    def test_follow_still_accepts_startup_and_database(self):
        result = {'timed_out': True, 'tree_terminated': True, 'returncode': 1}
        output = 'app-1 | Application started\ndb-1 | database system is ready to accept connections\n'
        self.assertEqual(verify.follow_log_evidence(result, output), (True, True, True))

    def test_environment_preserves_plugin_path_and_drops_credentials(self):
        source = {'Path': 'synthetic-path', 'ProgramFiles': 'synthetic-program-files',
                  'OPENAI_API_KEY': 'synthetic-secret', 'COMPOSE_PROJECT_NAME': 'other'}
        self.assertEqual(verify.safe_environment(source),
                         {'Path': 'synthetic-path', 'ProgramFiles': 'synthetic-program-files'})


if __name__ == '__main__':
    unittest.main()
