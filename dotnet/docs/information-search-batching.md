# Information research: batched searches

## Contract

Current `SearchEntriesAgent` registers `search_accepted_facts` as its read-only model tool. The model may make multiple single-expression searches within one operation. Each expression is validated, the search is authorized and bounded, and only facts actually emitted to the model enter the citation ledger. A final answer cites those facts; context citations are rejected. The selected model is `AgentModelPolicy.ChatModel`. With an embedding client, retrieval can combine lexical and semantic results; otherwise it uses lexical search.

`search_facts_batch(queries, limit = 10)`, `fetch_source_entry(entryIds)` and `FetchEmittedSourcesAsync()` remain compatibility APIs; they are not the tools registered for the current model loop. The batch validates all supplied expressions, groups results by expression and can reuse equivalent normalized queries within that batch. The source-fetch API validates the complete distinct entry-ID set derived from emitted facts before returning bounded source contexts. A context is not itself proof of a fact.

## Safe closure

The standalone gate counts tool and search attempts before allowing more work, including malformed binding. The server validates current authorization, revision and emitted facts again before releasing a response. A fatal tool error is retained even if the SDK catches it. The model cannot cite an unknown or unreturned fact; an answer also cannot cite a source context.

Default operation ceilings are 20 provider calls, 20 tool attempts, four attempted searches (or a lower tool limit), 10 hits per search, 40 distinct facts, 32,000 serialized evidence characters, 1,500 output tokens per model call and 60 seconds. Budget exhaustion is not an empty successful result. If the provider-call limit is reached before the final answer, the server can return revalidated available evidence without an unfinished narrative. No eligible facts skips remote agent creation.

This description follows `SearchEntriesAgent.cs`, `TimelineFactInformationTools.cs` and `TimelineFactResearchOptions.cs`; it does not establish a deployed configuration or live-model quality.

## Historical verification (superseded behavior)

The evidence below records an earlier adaptive implementation and its subsequent checkpoint, not a fresh verification of the current search loop. Independent verification remains parent-owned.

### Prior runs

All commands used `--no-restore --configuration Release -p:SkipClientBuild=true`. No live provider or PostgreSQL opt-in was enabled.

- RED command: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearchBatchTests|FullyQualifiedName~Actual_SDK_query_exhaustion"` — 5 failed, 0 passed: default4, missing batch tool, early query exhaustion and missing SDK closure.
- Same command after initial implementation — 4 passed, 1 failed: cached empty results incorrectly threw after exhaustion. Fixed without hiding exhaustion.
- Focused command: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true --filter "FullyQualifiedName~TimelineFactResearch|FullyQualifiedName~TimelineFactInformation"` — progression: 121 passed/7 failed (old tool/default/closure expectations), then 139 passed, 142 passed, and 143 passed, zero skips on passing runs.
- Required full command: `dotnet test dotnet/tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj --no-restore --configuration Release -p:SkipClientBuild=true` — initial 1295 passed/1 failed/23 skipped; final 1299 passed/1 failed/23 skipped (1323 total). The sole failure is the parent-identified unrelated `TimelineFactReviewToolsTests.Invalid_batches_fail_before_any_backend_work(kind: "oversize")`; it remains untouched. Skips are live-provider and PostgreSQL tests.

Coverage includes eight-query bounds, ninth uncached rejection, normalized repeats and effective-limit keys, empty-result caching versus failed attempts, overlapping batches, aggregate evidence accounting and allowlist exclusion, current cache authority/source checks, permanent fatal retention after restoration, actual SDK batch/single-query closure with and without evidence, stale partial evidence rejection, prior unknown-ID recovery, scope and cancellation behavior.

Limitations: no live latency measurement or PostgreSQL execution was attempted. Backend ranked-query avoidance follows the cache-hit branch; tests verify query debits and behavior rather than instrumenting SQL execution counts. Independent candidate review and the ODD task checklist remain parent-owned; the full suite is not green because of the named out-of-scope failure.
