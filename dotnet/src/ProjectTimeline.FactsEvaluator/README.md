# Fact evaluation runs

Use a test ID to capture fact responses and independently judge them against a frozen corpus. No application database is used.

## Quick path

1. Put the three evaluation CSVs in `Evaluations/` (or select another existing directory with `--evaluations-root`).
2. Run `FactsEvaluator extract --test-id pilot --evaluations-root Evaluations` or `FactsEvaluator validate --test-id pilot --evaluations-root Evaluations`. Omit `--test-id` for an interactive prompt.
3. Run `FactsEvaluator judge-extract --test-id pilot --evaluations-root Evaluations` or `judge-validate` with the same ID. Judge-first also captures missing target responses before judging.

The first invocation freezes all three CSVs under `<root>/<id>/`. Each suite has `human.jsonl`, `llm.jsonl`, derived `comparison.jsonl`, and `run.log.json`; `worker.lock` serializes fact workers. Human responses are unrated until labeled through the web. Published results and web annotations survive subsequent invocations. The current `Evaluations` corpora parse as 30 extraction and 53 verification scenarios.

The run log contains typed fact provenance and diagnostics. Missing or invalid source evidence fails closed. Failed or interrupted attempts are not automatically replayed; inspect the log and use a new test ID for an independently authorized retry. Technical failures are gaps, not Bad ratings. A verifier scenario requiring no model records a no-model diagnostic rather than an invented response.

## Options and legacy paths

`--model <id>` overrides the default `gpt-5.6-luna`; `--timeout-seconds <1..600>` defaults to 60. Set `OPENAI_API_KEY` only in the launching process when actual model calls are authorized. `--help` is offline.

Existing explicit `--input`/`--output` target invocations and `--input`/`--comparison`/`--source-report` judge invocations remain available, including `--report`. Do not mix those paths with managed options. Legacy reports remain separate and are never overwritten.
