# GNU Make clean-context verification

Earlier T6, S1–S2 preparation: The earlier worker observed a 491-file manifest-subset export from HEAD `965d0d6a9324ca2aa31cff1885b13fb59b610605`; its OS temporary paths are no longer accessible to the parent. They cannot be used as a runtime artifact. No Make target, Docker mutation, public runtime check, or paid call was executed in that preparation.

`scripts/containers/verify_make.py` is the durable replacement. It resolves `--revision` (default `HEAD`) once to a full commit ID and validates the complete literal deny-default `.dockerignore` manifest and four explicit Make/Compose/helper paths against tracked regular files at that commit before exporting any of them. It excludes appsettings, environment files and credential JSON; the two credential-named test `.cs` files are code explicitly allowed for this export. The result is a clean **Docker-context subset**, not a full checkout or clean physical host. The original deny-default `.dockerignore` remains in the context.

The harness requires a parent-owned empty directory below OS temp and optionally supports `--prepare-only` without Docker. Runtime mode uses newly generated synthetic credentials only in process memory/environment, a random Compose project, and a temporary **empty** file solely to satisfy Make's `ENV_FILE` check. It strips ambient provider and Compose variables. It plans guarded `judge`, `up`, public health/login/demo and empty-entry reads, bounded `logs -f`, offline `test`, `down`, a second `up` with ID comparison, and final `down`. Each Make invocation captures stdout and stderr in OS-managed temporary files, waits for the process (and bounded tree termination on timeout), then closes the capture files and writes separately sanitized output under numbered names in the parent-owned directory. `verification-result.txt` records their paths, exit or timeout/termination details, and test counts. Raw capture may exist briefly in the OS temporary directory and is not published as evidence. Generated credentials, bearer tokens, JWT-shaped strings and email addresses are redacted before output is saved; HTTP responses are not saved. Following logs passes only when a recognizable app startup or completed HTTP 200 line and a database readiness line were captured before successful bounded termination. Docker volumes are not removed. At preparation time, Make compatibility, target results and clean-host reproduction remained unverified; see job-13 below.

After confirming the executable and authorizing the mutations, example PowerShell invocation (choose a fresh empty directory in the OS temporary directory; the Make location is reported, not independently checked):

```powershell
$work = Join-Path ([IO.Path]::GetTempPath()) ('timeline-make-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
python scripts/containers/verify_make.py --work-dir $work --make-path 'C:/Program Files (x86)/GnuWin32/bin/make.exe'
```

To prepare without mutations, use the same invocation with `--prepare-only` and omit `--make-path`. Optionally add `--revision <commit>` to select a commit; the resolved ID is printed and recorded in runtime evidence. The export and sanitized report remain in the parent-owned temporary directory for review. Retain newly created volumes; transfer reviewed results here after execution.

## Parent-observed job-13

The parent reports exit 0, `Overall: PASS`, using GNU Make 3.81 and a 491-file clean manifest-subset export of revision `965d0d6a9324ca2aa31cff1885b13fb59b610605`, with a unique new Compose project and fresh volumes. This is not a full checkout or a clean physical host. Evidence directory: `C:/Users/biarunxa/AppData/Local/Temp/gpoXVytr/timeline-make-parent-tail-gkj3djch` (external and retained).

- `make judge`: exit 2, expected refusal guard; no paid call.
- `make up`: exit 0; public readiness, login, demo, primary MAIN and empty entries passed.
- `make logs`: app HTTP 200 and database readiness observed; intentional 10-second bounded termination yielded exit 1, an expected follow termination, not a failure.
- `make test`: exit 0; 5,806 passed, 27 skipped, 0 failed.
- `make down` and subsequent `make up`: both exit 0; public checks and project/timeline ID persistence passed. Final `make down`: exit 0; volumes retained.

Earlier job10 Compose plugin discovery, job11 log-capture and job12 log-assertion failures remain documented below; job-13 used the corrected helper and supersedes their failed outcomes for this run. No credential or token was recorded here.

## Compose discovery diagnosis

The parent reports job10: `make judge` guard passed; `make up` and `make down` exited 2, with Docker reporting `unknown flag: --env-file` despite the expected `docker compose --env-file ...` command. No successful lifecycle is claimed from that job.

Read-only `docker compose version` probes, each with `DOCKER_CONFIG` pointed to the same fresh empty temporary directory to avoid developer configuration, returned: normal inherited environment exit 0 (`Docker Compose version v5.7.1`); previous filtered environment exit 1 (`docker: unknown command: docker compose`); previous filter plus Windows `ProgramFiles` exit 0; previous filter plus `APPDATA`/`LOCALAPPDATA` exit 1. In separate probes `ProgramW6432` alone also restored discovery, whereas `ProgramFiles(x86)` alone did not. The revised filter preserves `ProgramFiles` and the direct `docker compose version` probe using that exact filter returned exit 0, version v5.7.1. This establishes a local plugin-discovery cause for the reproduced filtered failure, not a successful rerun of job10's Make targets. No Docker mutations were run in these probes.

Focused offline `python -B -m unittest discover -s scripts/containers -p test_verify_make.py`: initial RED exit 1 (four errors for absent revised interfaces); GREEN exit 0 (four tests). Tests use synthetic Git responses, reject a private candidate without changing the work directory, and verify the selected environment excludes ambient credential and Compose variables. No private configuration is read.

## Job11 log-follow investigation

The parent reports job11 `make up` exit 0, public readiness/login/demo checks passed, and cleanup `make down` exit 0. The following-logs check failed: timeout at 10 seconds; `taskkill /T /F` exit 0; inherited pipe handles prevented output collection finishing, leaving no exit status or captured app/db lines. This is parent-reported evidence, not an independently observed log-follow pass. No volumes were removed.

The harness now captures with temporary files instead of pipes and uses bounded process-tree termination and `wait`; Windows uses the native System32 `taskkill.exe` directly. Raw temporary capture is closed after reading and sanitized before durable output is written. Offline test `python -B -m unittest discover -s scripts/containers -p test_verify_make.py` RED exit 1 (two missing capture-interface errors; four tests passed), then GREEN exit 0 (six tests passed). The new timeout test uses a synthetic child inheriting both output handles; no Docker execution occurred.

## Job12 log-follow assertion

The parent reports job12 bounded log termination returned an exit status with `taskkill /T /F` exit 0 and database readiness present, but the harness rejected the output because the app startup line was absent. The parent reports the captured app lines included a completed login HTTP 200; startup can roll out of `--tail=100` after public checks. The harness now accepts a recognizable app startup **or completed HTTP 200** line, alongside database readiness and successful bounded termination. It still rejects missing service evidence, unsuccessful requests and silent timeouts.

Focused offline `python -B -m unittest discover -s scripts/containers -p test_verify_make.py`: RED exit 1 (three new tests, ten missing-interface errors including subtests), GREEN exit 0 (nine tests). The prior startup-line case remains covered. No live Docker lifecycle was run by this worker; the revised live assertion and remaining lifecycle were subsequently verified by the parent in job-13.
