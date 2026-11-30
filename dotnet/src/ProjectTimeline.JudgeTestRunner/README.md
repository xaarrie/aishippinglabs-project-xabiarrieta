# JudgeTestRunner

From the repository root, inspect help offline:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- --help
```

Choose one suite and a fresh test ID. The runner captures one response per case, creates an unrated Human entry for **manual** review, and judges that same captured response for the LLM entry. It never performs the Human rating for you.

| Suite | Scenario CSV under `Evaluations/` |
| --- | --- |
| `extraction` | `extraction_evaluation_scenarios.csv` |
| `validation` | `fact_validation_evaluation_scenarios.csv` |
| `search` | `search_facts_evaluation_scenarios.csv` |
| `reconciliation` | `reconciliation_judgment_scenarios.csv` |
| `isolated-reconciliation` | `isolated_reconciliation_scenarios.csv` |
| `regeneration` | `regeneration_scenarios.csv` |
| `guided-pair` | `guided_pair_judgment_scenarios.csv` |

Set `OPENAI_API_KEY` in the launching environment, or pass `--config-file <path-to-web-config.json>` to explicitly load the same JSON configuration as the web application. The file can supply `OPENAI_API_KEY` and nested `ConnectionStrings:ProjectTimeline`; environment variables take precedence, with the latter mapped to `ConnectionStrings__ProjectTimeline`. Alternatively, pass an explicit `launchSettings.json`: the application selects the sole profile whose `environmentVariables` contains `OPENAI_API_KEY`, and reads `ConnectionStrings__ProjectTimeline` from that same profile if present. Multiple profiles containing the key are rejected as ambiguous, even when their values match; no profile is chosen. With no such profile, the key remains missing unless supplied by the environment. Only the application reads the file. Never put credential values in arguments or output. For example:

```sh
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- reconciliation --test-id example --config-file "<path-to-web-config.json>"
```

Extraction and validation need no search scope or database. For search, replace the illustrative IDs with your authorized scope; missing answers require an authorized read-only database connection. Obtain an authorized scope through your database administrator.

```sh
# Evaluations/extraction_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- extraction --test-id example --evaluations-root Evaluations
# Evaluations/fact_validation_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- validation --test-id example --evaluations-root Evaluations
# Evaluations/search_facts_evaluation_scenarios.csv
dotnet run --project dotnet/src/ProjectTimeline.JudgeTestRunner/ProjectTimeline.JudgeTestRunner.csproj -p:SkipClientBuild=true -- search --test-id example --evaluations-root Evaluations --actor-id 11111111-1111-1111-1111-111111111111 --timeline-id 22222222-2222-2222-2222-222222222222 --expected-project-id 33333333-3333-3333-3333-333333333333
```

The root defaults to `./Evaluations`. Managed judge mode reuses captured answers and captures missing answers before judging. The first invocation freezes all CSVs for the test ID; underlying runners own artifacts and preflight. Exit codes: 0 success, 2 invalid arguments or technical failure, 130 cancellation. Missing or unknown selection prints a diagnostic and help without running a suite.

Managed search filesystem failures return exit 2 with `reason=IO`, a numeric native error code and an allowlisted operation label (`Unknown` when unavailable). No exception messages, paths or arbitrary exception data are printed. Prior results remain preserved; there is no automatic retry. This diagnostic does not establish the cause of older runs that recorded only generic failures.

New managed search capture failures retain an optional `FailureCode` in `run.log.json`: `BudgetExceeded`, `Timeout`, `RateLimited`, `InvalidResponse`, `Unavailable` for normalized provider exceptions, otherwise `CaptureFailed`. Exception messages and arbitrary diagnostic data are never saved. Public failure output remains `CaptureFailed`; reopening any failed attempt still requires a new test ID and never repeats the call. Historical records without this field remain valid and their causes remain unknown. Exit 2 can also mean the suite finished with capture gaps, not necessarily a fatal interruption.

Legacy `search-evaluate` and `search-judge` subcommands, arbitrary input/comparison files and calibration modes are not exposed by this runner. Historical data remains untouched.
