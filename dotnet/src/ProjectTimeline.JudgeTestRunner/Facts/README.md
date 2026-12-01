# Fact evaluation runs

Use a test ID to capture fact responses and independently judge them against a frozen corpus. No application database is used.

## Quick path

1. Put the three evaluation CSVs in `Evaluations/` (or select another existing directory with `--evaluations-root`).
2. Run `dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner -- extraction --test-id pilot --evaluations-root Evaluations` or select `validation` instead. The test ID is required.
3. Each selection judges the chosen suite and captures missing target responses before judging.

The first invocation freezes all three CSVs under `<root>/<id>/`. Each suite has `human.jsonl`, `llm.jsonl`, derived `comparison.jsonl`, and `run.log.json`; `worker.lock` serializes fact workers. Human responses are unrated until labeled through the web. Published results and web annotations survive subsequent invocations. The current `Evaluations` corpora parse as 30 extraction and 53 verification scenarios.

Each scenario writes responses, provenance, and attempt state to an isolated workspace first. The viewer's aggregate files show those results only after local execution completes and verified consolidation succeeds. An aggregate write failure reports a technical gap and retains local data for a later resume; cancellation leaves local state in place without forcing consolidation.

Cleanup removes only the verified files owned by a consolidated scenario, never files selected by a startup wildcard. Interrupted cleanup resumes safely. Started or failed attempts are not automatically replayed: inspect the log and use a new test ID for an independently authorized retry. Missing or invalid source evidence fails closed. Technical failures are gaps, not Bad ratings. A verifier scenario requiring no model records a no-model diagnostic rather than an invented response.

## Runner options

Select `extraction` or `validation`, supply `--test-id`, and optionally set `--evaluations-root`. Set `OPENAI_API_KEY` in the launching process for authorized model calls; `--help` works offline.

Model overrides, timeout overrides and explicit input/output paths belong to the legacy library API. They are not options of the managed runner.
