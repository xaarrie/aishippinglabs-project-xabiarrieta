# Offline recovery evidence

This one-run helper recovers saved publications through public storage APIs, without models. It is intentionally bound to the source run and scenario allowlists in the code; it is not a general recovery CLI.

1. Run `python odd/evidence/offline-evaluation-recovery/prepare.py` once to create an exclusive, hash-verified copy and preservation manifest.
2. Build `Recover.csproj` with isolated artifacts and the local package cache (see task evidence).
3. Run `dotnet <built-Recover.dll> <absolute-copy-parent>`.
4. Check the result using `python odd/evidence/offline-evaluation-recovery/verify.py <absolute-copy-parent>`.

Stop on any nonzero exit. Never repeat preparation or invoke initial mode on a modified copy as a substitute for diagnosing failure.

## Explicit continuation

`dotnet <built-Recover.dll> --resume <absolute-copy-parent>` requires a separately reviewed `resume-manifest.json` beside the initial manifest. It contains `workingFiles` (the complete current copy SHA-256 inventory) and `completed: { "verification": [<confirmed IDs>] }`.

Before producing that manifest, verify original hashes, preservation of every historical entry, and each completed checkpoint's owner hash, results, phases and cleanup. Archive the previous resume manifest. The executable independently checks the inventories and claimed checkpoints before skipping completed cases. Never auto-refresh hashes after failure or edit run logs. Other-suite continuation is intentionally unsupported.

`result.json` records the successful recovery and preceding failures. Access-denied failures remain unexplained at the OS level; successful continuation does not establish a storage fix. Completing the remaining captures or judgments requires separate model-call authorization.
