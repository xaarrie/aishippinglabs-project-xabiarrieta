# Search agent: bounded tool use and grounded answers
[README](../README.md) · [Español](search-agent-es.md)

## What runs

[SearchEntriesAgent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs) lets the model invoke **one read-only tool**, `search_accepted_facts`. The server controls authorization, retrieval implementation, budgets, evidence tracking and final validation. Older descriptions of tool-free planning/synthesis do not describe this hosted loop.

```mermaid
flowchart TD
    Q[Question and optional history] --> A[Resolve actor and authorized timeline]
    A --> C{Eligible facts?}
    C -- No --> Empty[Fixed empty response; no model call]
    C -- Yes --> M[Model chooses search or safe refusal]
    M --> T[search_accepted_facts]
    T --> R[Lexical or hybrid retrieval]
    R --> L[Bounded accepted facts only]
    L --> M
    M --> S[Structured answer with citation IDs]
    S --> V[Revalidate revision, ledger and fingerprints]
    V --> O[Publish answer, evidence and coverage]
```

Model citations must belong to the current emitted evidence. Membership checks do not constitute semantic proof that every sentence follows from that evidence. Missing matches are not proof that something never happened.

For example, a question about a project's budget may return an ownership fact but no budget fact. The agent should identify the missing support rather than turn the ownership result into a budget answer. A citation identifies an emitted fact to inspect; it does not by itself establish that the answer interpreted it correctly.

## Inputs

[GET endpoint](../dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs): `/api/timelines/{id}/entry-search?text=...`. [POST conversation endpoint](../dotnet/src/ProjectTimeline.UI.WebApi/TimelineFactConversationEndpoints.cs) uses the same route. Scope and admin status are resolved from the authenticated actor and database, not trusted from caller assertions.

The agent receives `question`, server-derived `coverage`, and optional `history`. The question contract is 300 characters; do not attribute enforcement solely to `ValidateQuestion`, which delegates tokenization.

Each [history item](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactConversation.cs) has `role` and `content`. Completed pairs alternate user/assistant. Limits: 20 messages, 4,000 UTF-16 units per message and 32,000 UTF-8 content bytes total.

History resolves conversational references but is untrusted, not evidence; previous citations confer no authority. Every follow-up needs fresh retrieval.

## Tool contract and restrictions

[Tool implementation](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs):

`search_accepted_facts(query: string, limit: integer = 10)`

`query` is required; unknown schema properties are rejected. The model chooses expressions and invocation order within server limits. The server returns accepted fact claims and entry references as provenance, not entry title/content or source/review text. Source authorization and fingerprint checks remain server-side. Repeated searches still return matching facts and charge each serialized reply; no cross-call deduplication is applied. Legacy batch/fetch declarations elsewhere are not additional tools exposed by this hosted loop.

| Tool output | Meaning |
|---|---|
| `Status` | Tool operation status |
| `Results[].Query` | Executed query |
| `Results[].Facts` | Retrieved effective facts |
| `Results[].Truncated` | Result clipping |
| `RemainingSearchQueries` | Remaining search allowance |
| `Truncated` | Overall clipping |
| `Contexts` | Empty compatibility array |
| `OmittedEntryIds` | Empty compatibility array; source context is intentionally excluded |
| `RetrievalWarnings` | Optional fallback/coverage caveats |

Model-facing facts expose only `Id`, `EntryId`, `EntryNumber`, `Claim`, `EntityKey` and `EntityType`. `SourceQuote`, `SourceKind` and `ClarificationEvidence` are not model evidence. The public `Facts` metadata remains unchanged for compatibility. Legacy batch/fetch consumers retain their own projections.

## PostgreSQL knowledge retrieval

[Lexical retrieval](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactInformationSearch.cs) searches effective valid facts with qualifying provenance, including historical direct-extraction facts, accepted reviews and reconciled generated facts; newly generated draft facts and pending changes are excluded. It uses PostgreSQL simple whole lexemes, the first 12 distinct searchable terms and OR matching, with relevance then newer entry number/fact ID ordering. It is bounded and has no stemming, typo correction, synonym expansion or accent folding.

[Hybrid retrieval](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactInformationHybridSearch.cs), when an embedding client is injected, merges up to 100 lexical and 100 compatible cosine-ranked candidates using equal-weight reciprocal rank fusion. Missing/incompatible vectors or query-embedding failures yield warnings and lexical fallback. Similarity is not evidence of truth. Having hybrid search does not prove it outperforms alternatives: comparative evaluation is separate evidence.

## Model and public outputs

The model returns `decision`, `content`, `citedFactIds`, `citedContextEvidenceIds`, `refusalReason`. `citedContextEvidenceIds` must be empty; entry references are provenance, not additional evidence. A safe refusal must happen before tool use. A normal answer requires tool use and valid distinct fact citations. Unsupported subquestions must be identified as insufficient evidence.

[Public response definitions](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactInformationResult.cs):

| Field | Meaning |
|---|---|
| `Content` | Answer or fixed server message for incomplete/empty/refused research |
| `Facts` | All revalidated available facts, not only cited ones |
| `Citations` | Fact references used by the answer |
| `Coverage` | Scope completeness and caveats |
| `SourceContexts` | Empty for standalone facts-only search |
| `ContextCitations` | Empty; context citations are rejected |
| `Research` | Optional execution status, usage and limits |

Each fact citation has `FactId`, `EntryId`, `EntryNumber`, nullable `CreationReviewId` and nullable `ExtractionJobId`. Legacy source-context types remain available to other consumers; this search does not populate them. Do not invent creation-review IDs for directly extracted facts.

`Coverage`: `Entries` (scope entry count), `EntriesWithoutCompletedExtraction`, `PendingReviews`, `AcceptedValidFacts` (legacy field name for effective valid facts), `Truncated`, `Warnings`.

`Research`: `Status`, nullable `StopReason`, `ModelCalls` (provider admissions), `ToolCalls`, `SearchQueries`, `EvidenceTruncated`, `BudgetExhausted`, `Warnings`, `Limits`.

`Limits`: `MaxModelCalls`, `MaxToolCalls`, nullable `MaxSearchQueries`, `MaxDistinctFacts`, `MaxHitsPerSearch`, `MaxSourceContexts`, `MaxCharsPerContext`, `MaxTotalSourceContextChars`, `MaxTotalSerializedToolEvidenceChars`, `MaxOutputTokens`, `DeadlineSeconds`. Context-related exposed fields derive from legacy bounds; they are not independent standalone context caps.

## Budgets and framework use

[Research options](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs) bound provider admissions to 20, tool calls to 20, standalone searches to **four**, distinct facts to 40, hits/search to 10, serialized tool evidence to 32,000 characters, output to 1,500 tokens/call and elapsed time to 60 seconds. Configuration may lower limits; invalid attempts count.

The agent uses `LocalCustomHarnessAgent`, `CustomOpenAIClient`, typed structured responses, function-call tracking, execution budgets and host telemetry options. A reused agent instance is gated during the loop. Before publication, the server revalidates authorization-dependent evidence, revision and source fingerprints. Budget interruption does not authorize publication of an unfinished model narrative. Provider operations require `OPENAI_API_KEY`; hybrid search may incur embedding charges as well.
