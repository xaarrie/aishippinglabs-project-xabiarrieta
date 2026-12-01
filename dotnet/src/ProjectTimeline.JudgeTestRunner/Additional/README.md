# Additional managed evaluations

Run a managed additional suite with a test ID to capture and judge cases against the frozen corpus. Each case persists its response, evidence, and attempt state independently before consolidation into the existing viewer files.

## Visibility and recovery

The viewer sees aggregate results only after local case execution and verified consolidation. A failed aggregate write reports a technical gap and retains local data for resume. Cancellation stops without forcing consolidation or cleanup. A Started or failed attempt is not replayed; use a new test ID for an independently authorized retry.

After verification, cleanup removes only files owned by the consolidated case. Interrupted cleanup resumes safely; startup never deletes files by wildcard. Existing annotations and historical runs are preserved, and missing or invalid provenance fails closed.
