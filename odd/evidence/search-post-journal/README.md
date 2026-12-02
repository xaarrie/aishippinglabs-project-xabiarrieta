# Search post-journal launcher

The preparation and one-shot execution boundary passed independent static review and offline guard checks. The read-only exporter passed independent partial-result and invalid-rating probes, preserving all 34/42 fixture files. This is preparation evidence, not proof of live success. A failed attempted run must never be retried automatically.

Parent execution sequence: `python -B odd/evidence/search-post-journal/prepare.py`, then `dotnet <built-Launcher.dll> <absolute-repository> run <printed-absolute-parent>` exactly once. Afterwards run `dotnet <built-Verify.dll> <absolute-parent>` and `python -B odd/evidence/search-post-journal/prepare.py verify-history <absolute-parent>`. Keep exit codes and distinguish partial results from audit failures.

## Offline checks

```text
dotnet build odd/evidence/search-post-journal/Launcher.csproj --artifacts-path C:/Data/formacion/aishippinglabs-project-xabiarrieta/dotnet/.verification-artifacts/search-post-journal/build -p:SkipClientBuild=true -p:RestoreSources=C:/Users/biarunxa/.nuget/packages -p:NuGetAudit=false -p:RestoreLockedMode=true -m:1
python odd/evidence/search-post-journal/guard-tests.py
```

The tests use synthetic files only. They exercise help, legacy CSV normalization, duplicate ID rejection, preservation inventory equality and pruning, and rejection of a fake repository by both executables. They do not invoke the live manifest-to-dispatch path or access private configuration. Separate independent probes exercised exporter success and rejection paths against synthetic results with the public corpus.

The preservation inventory covers `.json`, `.jsonl`, `.csv`, `.lock`, `.owner`, `closed`, and `attempt-started.txt` files except paths containing `secret`, `credential`, `config`, `password`, `token`, `auth`, `private`, `.env`, or `key` (case-insensitive). Matching directories and `.ssh` are pruned before traversal. It does not claim coverage of excluded files. History verification requires exact equality within that covered set after excluding the newly prepared root.

The exporter checks the current v2 manifest hash through the journal replay protocol; it cannot prove the manifest was never rewritten before that protocol's first frame. Its output and read-only behavior passed independent review and synthetic runtime probes.

`OfflineApiProbe.cs` remains a separate synthetic-only probe for dispatcher defaults and read-only logical inspection. It is not the launcher.
