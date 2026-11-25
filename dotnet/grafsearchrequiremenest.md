# Graph Search — Requirements

**Status: proposal, not an implementation or an approved database migration.**

Add mandatory **hybrid retrieval (full text + embeddings)** wherever the application currently performs full-text search, and additionally support graph-enhanced timeline fact retrieval: identify entities in accepted facts, record directed relationships supported by those facts, and use up to two relationship hops to discover additional relevant facts. Keep PostgreSQL, existing authorization, fact history, and grounded answer generation.

**User-confirmed requirements:** embedding-based retrieval is not optional and is not limited to graph seed selection. With graph traversal disabled, search must still combine full-text and embedding candidates. Graph hops are an additional retrieval channel, not a substitute for either base channel.

The information-search agent must become a **model-driven tool loop that searches only facts**, with a **hard maximum of 6 logical searches per user question** and an explicit no-information answer when no relevant fact evidence is found. It must not fetch original entries. The requested model for tool decisions and final synthesis is **GPT 6 Luna**; its provider and exact model/deployment identifier remain to be confirmed before implementation.

The requested filename is intentionally preserved as `dotnet/grafsearchrequiremenest.md`. Paths and links below are relative to `dotnet/`. This assessment describes the **current working tree**, including pre-existing changes, rather than only committed code.

## 1. Executive recommendation

1. Add a **project-scoped graph projection of facts**, not a second source of truth. Facts and their evidence remain authoritative.
2. Extend extraction, semantic verification, **reconciliation and acceptance**. Changing only the extraction and search agents would miss the publication boundary and invalidation lifecycle.
3. Keep entity and relationship-type identity project-scoped, but keep retrieval **timeline-scoped** unless cross-timeline search is separately approved.
4. Implement a bounded **mandatory full-text + vector hybrid pipeline in every existing full-text search path**, then add graph candidates where graph mode is enabled. Fuse and deduplicate candidates before the final result limit.
5. Enrich existing facts through a dedicated, resumable backfill. Do not regenerate facts, auto-accept proposals, or rewrite historical evidence.
6. Make hybrid retrieval the target baseline after controlled rollout, with graph traversal as an additional explicit opt-in. Disabling or lacking graph coverage must leave hybrid search operating; full-text-only operation is a clearly reported degraded/rollback state, not the target implementation.
7. Replace the current fixed planning/search/source-fetch/synthesis sequence with the requested GPT 6 Luna facts-only tool loop. Enforce six searches in server code, omit entry-fetch tools and synthesize only supported fact evidence.

**Two corrections to the initial assumptions:**

- In the inspected .NET implementation, embeddings are stored, but active retrieval is **full-text search, not vector or hybrid search**. Vector retrieval and eligible-fact embedding generation must therefore be implemented as mandatory hybrid-search work, independently of graph seeds.
- The proposed `hecho_entidad` self-join finds facts sharing an entity. It traverses **no relationship edges** and therefore is not one-hop or two-hop relationship search.

RAG means retrieving evidence before generation. The existing search agent already follows that pattern; this feature adds graph-enhanced retrieval, not RAG from scratch. This proposal does not include community detection, graph summaries, or a separate graph database.

## 2. Evidence and verification boundary

### 2.1 What was inspected

Read-only exploration covered the current entities/mappings/migrations, extraction and verification contracts, generated proposals, reconciliation/acceptance, invalidation, workers, full-text retrieval, search orchestration, API/UI consumers, and test touchpoints. Source references are collected in section 15.

### 2.2 Live database inspection

**Live inspection succeeded** against the configured application database using the existing PostgreSQL client outside `PATH`. It executed metadata/aggregate queries inside `BEGIN READ ONLY` / `ROLLBACK`, with connection, statement and process timeouts. Connection details were supplied privately and are intentionally omitted.

| Live observation | Result |
|---|---|
| PostgreSQL / enabled vector extension | PostgreSQL **18.6**; pgvector **0.8.7** enabled in the inspected database. |
| Ownership and IDs | `public.Projects`, `Timelines`, `TimelineEntries`, `TimelineEntryFacts`; UUID IDs, entry→timeline→project ownership, timeline `FactRevision bigint`. |
| Fact embedding | Nullable `Embedding vector(1536)`, plus model/date metadata. |
| Fact indexes | FTS GIN over `Claim`, `EntityKey`, `EntityType`; B-tree origin, entry/validity and invalidation indexes. No vector similarity index on the inspected tables. |
| Graph storage | No public table names matched entity/entities/relation; inspected fact metadata remains `EntityKey`/`EntityType`. `InvalidatedByFactId` is a correction link, not a domain graph edge. |
| Constraints | Fact origin/invalidation-cause checks; six fact foreign keys, all restricted deletion, including entry, origin and correction references. |
| Data inventory | **1 project, 1 timeline, 10 entries, 65 facts**: 57 with `Valid = true`, 8 with `Valid = false`. These are flag counts, not a separately verified effective-fact count. |
| Embedding coverage | **65 NULL embeddings, 0 populated embeddings**. Vector seeding cannot contribute from the current data without eligible-fact embedding generation. |
| Database routines | No non-system routine names matched search/fact. This does not exclude differently named routines or application-issued SQL. |

The following migrations were observed in `public."__EFMigrationsHistory"`:

```text
202610010001_InitialCreate
202610020001_NormalizeUserRoleCatalog
202610020002_ProjectPrimaryTimeline
20261011085524_TimelineEntrySnapshotsModel
20261018000100_TimelineFacts
20261018000200_DirectTimelineFactExtraction
20261018000300_FactInvalidationCause
20261025163000_TimelineFactFullTextIndex
20261025223000_EntryExtractionClarifications
20261025233000_ClarificationExtractionInputs
20261026000100_ExtractionGenerationFeedback
```

These are **live observations**, unlike the source-only behavior descriptions in section 3. Older operational documentation still describes database activation as pending and is stale for this inspected database. Recheck metadata and coverage before deployment because this is a point-in-time inventory.

Starting the application is not a read-only inspection: its initialization applies migrations. No migration, database mutation, backfill, fact extraction, paid model evaluation, build, or functional test was executed for this document. Search execution/planner behavior, application compatibility and model quality remain unverified; model calls were unnecessary for establishing these structural requirements.

## 3. Current implementation and gaps

| Area | Current source behavior | Requirement impact |
|---|---|---|
| Ownership | Project → Timeline → TimelineEntry → TimelineFact. Projects can have multiple timelines. Facts reference entries, not projects directly. | Resolve project ownership from the real chain; do not trust caller/model project identifiers. |
| Identifiers | Entity identifiers are .NET `Guid` / PostgreSQL `uuid`. | Adapt the illustrative `bigserial`/`bigint` schema; do not copy it verbatim. |
| Fact table | CLR `TimelineFact` maps to `TimelineEntryFacts`. | Preserve table names, fact IDs, claims, quotes, origin and invalidation history. |
| Entity metadata | Each fact currently carries `EntityKey` and `EntityType` strings. No normalized entity/link/relation/type registry was found in the inspected model. | Add graph tables; keep current fields/API behavior during compatibility rollout. |
| Generation | Tool-free extraction returns typed claims and questions. Current generation persists `Generated` proposals/additions; reconciliation produces `Pending` proposals. | Graph annotations from generation are provisional, not effective searchable evidence. |
| Publication | Acceptance publishes facts and invalidations atomically and queues embeddings. Historical completed-extraction facts remain supported. | Publish accepted graph support with stable final fact IDs; support both eligible historical origins. |
| Effective facts | Require `Valid`, authorized timeline/project, and completed-extraction or accepted-review provenance. | `Valid = true` alone is insufficient, including for intermediate edges. |
| Embeddings | Source configures `text-embedding-3-small`, `vector(1536)`, and vector validation. | Storage does not establish active vector retrieval, complete coverage, a live extension, or an ANN index. |
| Retrieval | PostgreSQL `simple` FTS on `Claim`, `EntityKey`, `EntityType`; OR terms; `ts_rank`, entry-number and fact-ID ordering. | There is no existing hybrid SQL function/CTE to simply extend in the inspected .NET path. |
| Search agent | Tool-free query planning → server-owned retrieval/source collection → tool-free synthesis → evidence revalidation. | Replace fixed orchestration with the requested facts-only model tool loop; C# still enforces permissions, six-search budget and bounded retrieval/traversal. |
| Contracts | Search returns content, facts, citations, coverage and additive source/research metadata. Source-entry context is distinct from accepted-fact proof. | Preserve fact grounding/citations; target search must not retrieve entry contexts. Legacy context fields, if retained for compatibility, stay empty or explicitly not requested. |
| Review retrieval | Entry-anchored chronological and frozen-snapshot retrieval is separate from general information search. | Add the vector channel to full-text review retrieval and keep its frozen counterpart consistent; preserve chronology, authorization and immutable evidence. Graph expansion remains outside review scope initially. |
| Operations | Durable extraction/embedding jobs exist; extraction initialization is not graph enrichment. | Add a separate graph-enrichment work kind or processor with its own idempotency/versioning. |

Some older documentation describes direct-effective extraction. The current service and persistence guards take precedence over that description. See [existing operational documentation](docs/timeline-facts.md) and the current service references in section 15.

## 4. Scope, use cases and non-goals

### In scope

- Multiple grounded entities per fact, canonical project identity, aliases and ambiguity handling.
- Project-specific relationship types discoverable and reusable through a bounded agent-facing capability.
- Directed, fact-supported relationships and their publication/invalidation lifecycle.
- Mandatory full-text + embedding hybrid retrieval across existing full-text call sites, including general information search, research and entry-anchored fact review.
- Consistent hybrid retrieval over frozen review evidence without replacing the snapshot with live data.
- One- and two-hop relationship retrieval as an additional channel on top of the mandatory hybrid baseline.
- Historical enrichment, coverage reporting, observability, deterministic tests and PostgreSQL verification.
- A model-driven, facts-only search-tool loop using the requested GPT 6 Luna model, with at most six logical searches per question and explicit no-information outcomes.
- API/UI changes to select retrieval mode, explain partial coverage and remove reliance on original-entry contexts in search answers.

### Representative acceptance scenario

Within one timeline, effective facts support `BillingService --USES--> PaymentsDatabase` and `PaymentsDatabase --HOSTED_ON--> ClusterA`. A query whose seed fact identifies BillingService can discover a fact linked to ClusterA through **two supported edges**. Results retain fact citations and the supporting path internally. If the only support for `HOSTED_ON` is invalidated, that path must no longer qualify.

A fact that merely mentions both BillingService and ClusterA must not cause an invented relationship. A similarly named entity in another project or timeline must not provide a shortcut.

### Out of scope for the first release

- Automatic cross-project or cross-timeline retrieval, global entity/type catalogs, and external knowledge ingestion.
- Replacing PostgreSQL with Neo4j or another graph database.
- Unbounded traversal, arbitrary model-generated SQL, community summaries and exhaustive completeness claims.
- Automatic entity merges, rewriting accepted facts, inferring new facts from transitive paths, or retroactively accepting pending work.
- A graph visualization/editor, unless separately requested. Search coverage and evidence remain necessary.

## 5. Data model requirements

### 5.1 Suggested logical tables

Names are illustrative English names consistent with the application; final DDL belongs to implementation design.

| Proposed table | Required responsibility |
|---|---|
| `ProjectEntities` | UUID identity, `ProjectId`, display name, normalized identity key, entity type, optional qualifier/namespace, creation/audit metadata. |
| `ProjectEntityAliases` | Project-scoped alternate names pointing to a canonical entity, with provenance and explicit ambiguity rules. |
| `ProjectRelationTypes` | UUID identity, `ProjectId`, stable canonical key, display label, description, direction semantics, optional endpoint-type constraints and aliases. |
| `TimelineFactGraphProjections` | Per-fact enrichment version/input fingerprint, model/prompt/schema identity, processing status, completion evidence and current-publication marker. |
| `TimelineFactEntities` | Fact ↔ entity links, tied to a published projection; optionally the entity's grounded role/mention evidence. |
| `TimelineFactRelations` | Directed source/target entity IDs, relation-type ID, supporting **fact ID**, projection identity, evidence references and supported qualifiers. |
| Graph enrichment work records | Durable scope, cursor/work identity, attempt/lease/retry state, fingerprints, progress, errors and cancellation. Reuse existing job infrastructure only with an explicit new work contract. |

A separate logical-edge table plus a support junction is an alternative, not a requirement. **One relation-support row per supporting fact is sufficient initially**: equivalent rows can form a logical edge during retrieval. This avoids losing provenance when multiple facts support the same edge.

### 5.2 Mandatory integrity invariants

- **DM-01 — Scope:** entity endpoints, relation type, projection and supporting fact must belong to the same project. The supporting fact's entry/timeline determines its actual ownership.
- **DM-02 — Database enforcement:** independent foreign keys do not prove DM-01. Use composite ownership constraints where possible and an explicit database-enforced ownership mechanism for the indirect fact→entry→timeline→project chain. Application guards alone are insufficient. Do not add an unconstrained `ProjectId` copy to facts.
- **DM-03 — Identity:** entity uniqueness must include project, type, normalized key and any necessary qualified scope. `UNIQUE(type, normalized_name)` without project is incorrect. Homonyms must be representable without forced merging.
- **DM-04 — Idempotency:** enforce unique fact/entity membership and unique per-projection relation support, including meaningful qualifiers where they distinguish assertions. Retries cannot duplicate graph support.
- **DM-05 — History:** invalidation disables support for retrieval but preserves the relation row and fact evidence. A relationship remains usable if another eligible fact in the requested timeline supports the same compatible assertion.
- **DM-06 — Current projection:** retain old enrichment versions for audit, but query at most one successful current projection per fact. Publish a replacement projection atomically; never expose a partially written version.
- **DM-07 — Direction and qualifiers:** distinguish `A USES B` from `B USES A`. Preserve explicitly stated time, conditions, negation and uncertainty. Do not silently reduce incompatible assertions to the same positive timeless edge.
- **DM-08 — Lifecycle:** graph FKs must respect existing restricted evidence deletion. Do not add cascading deletion paths that erase retained review/fact history.
- **DM-09 — Empty graph:** a successfully inspected fact with no supported entities/relations must be distinguishable from an unprocessed or failed fact.

### 5.3 Normalization and resolution

Specify one versioned normalization policy for Unicode, whitespace, casing, punctuation and accents. Use normalized keys for lookup, not as proof of real-world identity. Keep display names and literal evidence intact.

Resolution must consider entity type and qualified context, reuse an unambiguous existing entity, and otherwise retain separate identities or surface ambiguity. Alias collisions, multilingual names and incompatible types must not trigger silent merges. Automatic fuzzy/embedding similarity may propose candidates, but cannot establish identity by itself.

**Entity embeddings are optional; fact embeddings and hybrid fact retrieval are mandatory.** Generate missing eligible-fact embeddings for the base vector channel and graph seed selection. Do not add `vector(1536)` to every entity unless a measured entity-resolution/retrieval requirement justifies the generation cost, lifecycle, model compatibility and index maintenance.

### 5.4 Index requirements

Plan project-scoped unique identity/type indexes; membership lookup in both fact→entity and entity→fact directions; relation adjacency by source and, if reverse traversal is enabled, target; relation-type/support lookup; and work/checkpoint/current-projection indexes. Retain the existing FTS GIN expression/index agreement.

Vector retrieval is required; select exact nearest-neighbor search or an ANN index based on live data volume, recall requirements and query plans. Review lock time and index creation strategy on populated databases. An index declaration or `LIMIT` is not evidence of bounded execution cost.

## 6. Extraction, type discovery and publication

### 6.1 Structured extraction and semantic verification

- **EX-01:** extend typed output with entity candidates and directed relationship candidates, each referencing stable candidate identifiers rather than array position or model-invented database IDs.
- **EX-02:** attach each relationship to the specific candidate fact(s) that support it and to literal evidence/source spans. Co-occurrence alone is not a relation. Do not attach all entry relationships to every fact in that entry.
- **EX-03:** extend the independent semantic verifier to assess entity identity/type, endpoints, direction, relationship meaning, qualifiers and evidence. A model score alone is not acceptance proof.
- **EX-04:** preserve existing clarification/refusal/unsupported-output behavior. Unsupported relationships must be rejected or withheld without converting an otherwise supported fact into an invented assertion.
- **EX-05:** define strict schema versions, maximum entities/relations per fact and per generation, token/input limits, and behavior for truncated/refused/malformed outputs.

### 6.2 Project relationship-type capability

The requested type-registry capability is valid, but current extraction is tool-free. Adding a tool loop changes its execution contract and requires explicit orchestration and budget tests.

Proposed capabilities:

| Capability | Contract |
|---|---|
| `list_relation_types` / lookup | Server-bound project, bounded/filterable/paged canonical types, descriptions, direction, aliases and allowed endpoint types. No full unbounded project catalog in every prompt. |
| `get_or_create_relation_type` | Resolve canonical key/alias, return existing identity or stage a new type proposal. Validate schema, normalization and quotas; handle concurrent identical requests idempotently. |

- The model cannot choose another project, bypass authorization, write SQL, redefine existing type semantics or mutate unrelated entities.
- Prefer **staging new types with the proposal** and publishing canonical types only when accepted graph support uses them. If immediate registry writes are selected instead, unused/rejected entries, permissions and audit behavior require an explicit policy.
- Define how synonyms and inverse labels are handled. Never silently equate reversed meanings or allow `USES`, `uses` and an equivalent alias to grow separate uncontrolled catalogs.
- Require project-level limits, argument/output validation, call/token/deadline limits and a registry snapshot/version. Unique constraints must resolve concurrent creation across different timelines; timeline `FactRevision` alone cannot serialize a shared project registry.
- A bounded server-orchestrated discovery round, similar to search planning, is an acceptable alternative to a general model tool loop. The model must still receive relevant existing types and a controlled way to propose missing ones.

### 6.3 Reconciliation and acceptance

Graph annotations generated before acceptance are provisional. Reconciliation can drop, split, combine or rewrite candidate additions; it must carry or regenerate graph annotations for the **final supported claims**. Never transfer annotations by array index or blindly copy them to changed claims.

Recommended publication rule:

1. Complete model work and verification outside the database transaction.
2. Revalidate source fingerprints, proposal identity, permissions, registry assumptions and timeline revision.
3. In acceptance, atomically create final facts, resolve/stage canonical entities/types, publish verified graph support, apply invalidations and update relevant revisions.
4. Queue missing graph enrichment and **mandatory eligible-fact embedding generation** as separate bounded work. Missing graph coverage must be explicit; it must not turn pending candidates into searchable facts or disable the hybrid base channels. Track pending/failed embeddings and report vector degradation rather than silently labeling full-text-only results as hybrid.

Do not introduce remote model calls into Serializable acceptance transactions. Acceptance remains idempotent. Graph failures must either roll back that graph publication unit or leave an explicit unprocessed state, never publish dangling/partially verified support.

### 6.4 Graph mutation and revisions

Search final validation must include traversed support, not only returned facts. Define a timeline graph revision or extend the existing revision protocol so publication/replacement/removal of a usable projection invalidates relevant search snapshots. Project-wide canonical metadata changes need their own coordinated version semantics.

Retain internally the path's relation-support/projection/fact identities. Before answer publication, recheck authorization, effective support, current projections and revisions. An edge invalidated during synthesis must cause a refresh/conflict or removal followed by valid re-synthesis—not publication of a stale answer.

## 7. Retrieval requirements

### 7.1 Effective scope first

**SR-01:** derive the authenticated project/timeline on the server and apply the existing effective-fact predicate before seeding, relation traversal and destination selection. Enforce it again during final evidence validation.

Every path requires eligible seeds, usable fact/entity links, eligible support for **each edge**, and eligible destination facts. Invalidated or pending facts cannot act as invisible bridges between valid endpoints. Project-scoped entity identity must not make another timeline's relationship support visible.

### 7.2 Mandatory hybrid coverage and candidate channels

- **SR-02 — Mandatory hybrid baseline:** every existing full-text retrieval path must retrieve and fuse candidates from **both full text and embeddings**, regardless of whether graph traversal is enabled. Inventory all full-text call sites during implementation; none may be left lexical-only as the completed target behavior.
- **SR-03 — Covered paths:** apply the hybrid contract to information search, research batches/tools and entry-anchored review search. Preserve each path's existing authorized corpus, chronological cutoff, limits and evidence rules. This does not authorize searching raw entries as a fallback for accepted facts.
- **SR-04 — Frozen reviews:** keep the frozen-snapshot review counterpart consistent with hybrid retrieval, using only pinned snapshot facts/embeddings and a compatible query embedding/model. Generate query embeddings outside persistence transactions; never substitute live facts or silently fetch mutable evidence. Missing snapshot embeddings must produce explicit degraded coverage, not a falsely complete hybrid result.
- **SR-05 — Independent recall:** a valid query with zero full-text matches must still execute vector retrieval; a vector-only hit must be eligible for the final fused results. Likewise, a fact lacking an embedding may still appear through full text. Empty-retrieval/no-synthesis handling applies only after the available required base channels have been evaluated, not after full text alone.

Required channels:

- **Full text:** preserve current parameterization, `simple` configuration, term limits and searchable fields. Preserve lexical channel ordering; final hybrid ranking is intentionally allowed to differ from the old lexical-only result order.
- **Vector — mandatory:** implement query embedding generation and cosine-neighbor retrieval explicitly, using the same eligible corpus as full text. Validate dimension, finite/nonzero values and model/version compatibility. Missing/failed embeddings do not remove facts from FTS/graph eligibility, but must be measurable and reported. Cache within the operation and account for provider cost, cancellation and deadline.
- **Graph — additional:** expand a bounded set of hybrid-ranked initial fact seeds through their linked entities and one or two supported entity-relation edges. A seed linked to an entity is depth zero; fact/entity membership is not counted as a relationship hop. This channel is not required to execute when graph mode is disabled; both base channels remain required.

Recommended first traversal policy is directed **outgoing** edges. Incoming traversal can be added as an explicit server policy for inverse questions; if enabled, preserve the original edge direction and record traversal direction. Do not treat all edges as undirected by default. This choice requires confirmation before implementation.

### 7.3 CTE/query placement

The general-search integration point is `TimelineFactInformationSearch.SearchQuery` / `ResearchQuery`, **before final ranking and result limiting**. Add corresponding hybrid integration to the entry-anchored `TimelineFactSearch` paths and their frozen review counterpart; preserve their distinct chronology/snapshot contracts. There is no current SQL search function in the inspected general-search path.

Without graph mode, return the fused full-text/vector candidates. With graph mode, use that hybrid ranking to select seeds and add graph candidates before final fusion.

A fixed-depth CTE pipeline is suitable for two hops; recursive SQL is not mandatory:

```text
eligible_facts
  -> bounded lexical/vector candidates
  -> deduplicated/ranked fact seeds
  -> seed entities (depth 0)
  -> supported hop-1 edges
  -> supported hop-2 edges (cycle/fanout checks)
  -> eligible destination facts
  -> per-channel deduplication and ranks
  -> score fusion, stable order, final limit + truncation evidence
```

This is a logical plan, not executable migration SQL. Confirm whether EF/Npgsql translation can express it reliably; otherwise use parameterized SQL or a versioned database function with an explicit result contract. Neither model-generated identifiers nor unvalidated SQL fragments are allowed.

### 7.4 Fusion and deduplication

Do not directly add PostgreSQL `ts_rank`, cosine similarity and hop counts: their scales differ. A recommended baseline is weighted reciprocal-rank fusion:

```text
score(f) = w_text / (k + rank_text(f))
         + w_vector / (k + rank_vector(f))
         + w_graph / (k + rank_graph(f))
```

A fact absent from a channel contributes **zero** for that channel. In non-graph hybrid mode set the graph contribution to zero, but still run full-text and vector retrieval. Zero matches or an explicitly reported temporary vector failure must not be confused with making vector retrieval optional. Deduplicate by fact ID before assigning channel ranks. Graph ranking must be defined independently, for example using the best seed relevance with a depth decay, then deterministic ties. Multiple paths, duplicate supports, cycles and high-degree hubs must not multiply a fact's contribution.

Proposed tuning starting points are `k = 60`, equal text/vector weights, lower graph weight, and a hop decay such as `0.7`; these are hypotheses, not calibrated product defaults. Define whether/how initial seeds are retained, and evaluate the effect on direct-answer recall. After fusion use deterministic entry-number/fact-ID ties and one final limit. Respect existing per-expression and whole-operation fact/evidence limits.

### 7.5 Work budgets and failures

Set hard traversal limits separately from output limits. The **six-search limit is a user-confirmed hard requirement** for information search in both retrieval modes. Other proposed starting ceilings below require fixture/load validation and configuration review; **none is presented as current behavior**.

| Limit | Proposed starting ceiling |
|---|---:|
| Relationship depth | 2 |
| Distinct initial seeds per expression | 10 |
| Linked seed entities per fact | 8 |
| Adjacency candidates per visited entity | 25 |
| Distinct visited entities per search operation | 200 |
| Inspected relation-support rows per search operation | 400 |
| Distinct graph fact candidates per search operation | 100 |
| Logical fact-search queries per user question, across all loop turns and both retrieval modes | **6 — hard runtime limit** |
| Graph database time slice | 5 seconds, further capped by remaining operation deadline |

Bounds apply across all expression calls in the same operation where stated; retries/cache hits cannot reset the total budget. One logical query counts as **one search**, even though its backend executes full-text, vector and optional graph channels. If the tool retains batching, every query in a batch consumes one of the six slots; six tool calls containing many queries must not bypass the cap. Repeated/cached queries also consume a slot. Validate batch size and reserve the remaining budget before executing retrieval or query-embedding work; reject an oversized batch without silently executing extra queries. A seventh search must never run. Independently cap invalid tool attempts, model turns, tokens and deadline so malformed calls cannot create an unbounded loop.

The model may stop before six searches when it can answer or has no useful reformulation; six is a maximum, not a required number of calls. At exhaustion disable further search calls and require final synthesis from admitted facts, or the explicit no-information outcome when none is relevant. Exclude cyclic graph revisits using stable entity/path identities. Clip hubs with a specified deterministic order; report clipping as incomplete exploration, not proof that no other relations exist.

Existing research limits include 40 distinct emitted facts, 10 hits per expression, 32,000 serialized evidence characters and a 60-second operation deadline. Do not silently enlarge those limits when graph mode is selected. Propagate cancellation to query embedding, SQL, source loading and synthesis. Apply a database statement timeout within the remaining deadline.

Budget exhaustion with valid base-channel results may return a clearly marked partial result. Query-embedding provider failure or missing compatible fact embeddings may temporarily degrade to full text with explicit channel/coverage warnings and retryable work; this is not successful completion of the mandatory hybrid requirement. Invalid authorization/evidence is a hard failure, not a fallback opportunity. If the database itself is unavailable, do not manufacture an FTS fallback.

When successful bounded searches produce no facts relevant to the question, explicitly state that no relevant information was found in the available facts. Do not answer from general model knowledge, fall back to entry bodies or claim that the information does not exist anywhere. An empty authorized corpus may use a revision-validated deterministic no-information response without invoking the model. If retrieved evidence supports only part of the question, answer only that part and identify the gap. Timeout, cancellation, provider/database failure and an unexecuted search are not proof of no matches and must be reported distinctly.

## 8. API, agent and UI contracts

- **API-01:** add a validated retrieval mode, for example `hybrid` and `graphHybrid`, through endpoint → application → operation context → server retrieval. Both include full text + embeddings; only the latter adds graph hops. Names are provisional. Preserve existing request/response shapes, with `hybrid` as the target default after controlled rollout. Exact old lexical-only rankings are not a compatibility guarantee; an explicit full-text-only diagnostic/rollback mode does not satisfy the target requirement.
- **API-02:** models may formulate bounded search expressions, but cannot raise traversal depth, fanout, timeouts, tenant scope or server limits. Cache identity must include the original semantic query identity, scope, retrieval mode/bounds, embedding model/index versions and relevant fact/graph revisions. The existing first-12-lexical-term key is insufficient for hybrid search.
- **API-03:** preserve `Content`, `Facts`, `Citations` and `Coverage`, with additive metadata for retrieval channels, graph coverage, search count/remaining budget, depth, clipping and fallback reasons. Do not populate original-entry source contexts in the target search flow. If legacy `SourceContexts`/`ContextCitations` fields remain for compatibility, return empty/not-requested values and adapt UI/evaluator expectations; never fabricate contexts to satisfy the old contract.
- **API-04:** retain path support internally for validation. If path explanations are returned, expose authorized IDs and supported labels only; count this evidence against response/token budgets. A path used for discovery is not automatically a proven synthesized relationship chain.
- **API-05:** synthesis may assert a relationship only when its supplied facts support that assertion. Cite supporting facts for each asserted link; entry-source context must not masquerade as accepted-fact evidence.
- **UI-01:** provide minimal mode selection and truthful incomplete-enrichment/truncated-graph warnings. Preserve submit-only search, abort propagation, stale-request fencing and clearing results on timeline/project changes.
- **API-06:** extend entry-anchored review full-text retrieval with embeddings while preserving its chronology, authorization and frozen-evidence rules; do not add graph hops to review retrieval initially. Existing 501 project-RAG placeholders are not this feature's implementation and must not be enabled incidentally.
- **API-07:** expose an allowlisted fact-search capability to the information-search model and support iterative tool calls. C# validates every call and enforces the shared **6-search maximum**, deadline, evidence budgets and authorized scope; a prompt instruction alone is not enforcement.
- **API-08:** do not expose or invoke `fetch_source_entry`, `FetchEmittedSourcesAsync` or an equivalent entry-body/context retrieval path in the target information-search loop. Fact-stored claims, quotes, IDs and provenance remain usable evidence. Entry/timeline metadata may still establish scope/chronology; this is not permission to search or send original entry bodies to the model.
- **API-09:** configure the requested **GPT 6 Luna** model for the search tool loop and final fact synthesis only after resolving its exact provider/deployment identity and verifying tool-calling/structured-output support. Do not silently retain the current model, substitute another model, or treat the display name as a confirmed API identifier.

### 8.1 Current search agent and tool ownership

`SearchEntriesAgent` currently uses **tool-free planning → server-executed retrieval → tool-free synthesis → evidence validation**, not an iterative model-driven tool loop.

`TimelineFactInformationTools.Functions` declares `search_facts_batch` and `fetch_source_entry` bindings, but neither model initialization receives that collection: both are initialized with an empty tool list. C# calls the corresponding capabilities at fixed orchestration points. This distinction applies to information search; it is not a statement that every agent in the project is tool-free.

The normal nonempty, successful flow is:

1. The application resolves identity/project/timeline access, and `SearchEntriesAgent.RunAsync` captures coverage and revision.
2. The planning model returns a structured decision and `Queries[]`; it does not execute a search.
3. C# calls `search_facts_batch(plan.Queries, limit, cancellationToken)` once for the planned batch. Each query reaches `TimelineFactInformationSearch.ResearchSearchAsync`, currently backed by full-text ranking.
4. If facts were emitted, C# calls `FetchEmittedSourcesAsync`, which derives the complete distinct source-entry set and invokes source collection. The model does not choose arbitrary source IDs.
5. A separately initialized synthesis model receives the question, coverage, retrieved matches and source contexts, then returns content and cited evidence IDs.
6. `ValidateLedgerAsync` rechecks effective facts, sources, fingerprints, authorization and revision; response construction rejects unknown/duplicate citations. This checks evidence identity/currentness, not semantic entailment of every generated sentence.

Empty coverage, refusal, no-hit and failure paths may stop earlier. The model can propose multiple queries in its plan, but cannot inspect a first search result and autonomously request another round of tools.

### 8.2 Target integration: GPT 6 Luna facts-only tool loop

**The user-selected target replaces the fixed orchestration described in section 8.1.** The model must receive the allowlisted fact-search tool, inspect its results and decide whether to reformulate/search again or produce a grounded final answer. C# still executes each requested tool and owns all permissions, counters and retrieval/traversal bounds; model-directed tool calling does not grant unrestricted database access.

```text
question + authorized scope + remaining search budget
  -> GPT 6 Luna: choose a fact-search query or finish
       -> tool request: search_facts_batch (or a narrow fact-search equivalent)
       -> C#: validate arguments and reserve search slots (maximum 6)
       -> full text + embeddings -> hybrid fusion
       -> optional bounded graph expansion -> final fusion/deduplication
       -> admitted facts + citations/provenance + truthful coverage/budget
  -> tool result returned to GPT 6 Luna
  -> repeat only while useful and within the same six-search budget
  -> final synthesis from admitted facts, or explicit no-information answer
  -> C#: final fact/access/revision/graph-support validation -> response
```

There is **no original-entry fetch or source-context collection stage**. A separate free-form graph exploration tool is unnecessary: graph expansion stays inside the authorized fact-search backend. Every model request can choose a new semantic query, but cannot select arbitrary projects, raise limits, retrieve entry bodies or reset the budget.

| Component | Required adaptation |
|---|---|
| `SearchEntriesAgent` | Replace the two isolated tool-free planning/synthesis stages with a bounded model-driven tool conversation using the requested GPT 6 Luna identity. The model can use preceding tool results to reformulate queries and then synthesize; it need not issue all six searches. |
| Tool exposure | Register only allowlisted fact-search capability, not the current collection containing `fetch_source_entry`. If `search_facts_batch` is retained, every expression counts against the shared six-query cap; serialize execution/budget admission so multiple requested calls cannot race past it. |
| `TimelineFactInformationSearch` | Implement mandatory text/vector fusion for direct and agent research search, plus graph expansion before admission when enabled. Embed the original semantic expression, not its truncated lexical terms. Return facts rather than original entry contexts. |
| Operation configuration | Carry authorized mode, hard six-search cap, remaining counter, traversal bounds, fusion policy and captured versions/revisions across all turns. Query-embedding calls, model turns and tool attempts have separately enforced cost/deadline limits; none resets the search budget. |
| Query cache | Use semantic query plus scope/policy/model/index/revision identity. Reread cached facts for currentness and count repeated/cached queries against the six-search allowance. |
| Entry retrieval | Remove `FetchEmittedSourcesAsync`/`fetch_source_entry` from this target route. Keep fact-stored quotes and entry IDs/numbers as provenance, not permission to load entry bodies. Do not change unrelated extraction/review workflows merely to remove their legitimate source inputs. |
| `ValidateLedgerAsync` | Adapt the old source-context dependency to a facts-only ledger while preserving access, fact identity, origin, fingerprint/revision and currentness safeguards. Add graph-support/projection checks. Do not retain full-entry retrieval just to satisfy the former source phase, or weaken evidence integrity when removing it. |
| Final response | Use only admitted effective facts for factual claims and citations. Assert a multi-link relationship only when its supporting facts are supplied/citable within budget. Return explicit no-information/partial-evidence outcomes rather than improvising an answer. |

The same model performs the search decisions and final fact synthesis. This does not make the search model an embedding model: query/fact embeddings retain their separately configured compatible model and vector dimension. If graph mode is disabled, the loop still searches with both full-text and embeddings. Traversing a graph path never creates a new accepted fact.

### 8.3 Separate review/optimization tool path

Unlike the **current** information-search baseline in section 8.1, `TimelineFactOptimizationAgent` already exposes review tools such as `search_facts_batch`, `fetch_facts`, `fetch_fact_contexts` and `expand_current_source`. Its retrieval uses `TimelineFactSearch`, including a frozen snapshot-local lexical branch that bypasses the live PostgreSQL full-text helper. The requested facts-only GPT 6 Luna loop is an information-search change, not authorization to replace all agents or remove source inputs from extraction/review.

Consequently, changing only `TimelineFactInformationSearch` or `TimelineFactFullTextSearch` is insufficient. Mandatory hybrid retrieval must also reach the review tools and frozen retrieval counterpart, preserving their chronological/frozen corpus and accounting rules. Graph expansion stays disabled there initially; the information-search orchestration must not be assumed to describe all other agents.

### 8.4 Model identity and explicit completion outcomes

**GPT 6 Luna is the user-provided model name, not a verified provider identifier.** Before implementing/configuring it, confirm provider, exact model/deployment ID, credentials/configuration surface, SDK integration and support for tool calls, tool-result continuation and the final structured/citation contract. Do not invent an identifier or silently fall back to the current `gpt-4o-mini`. This document authorizes no model execution or provider configuration change.

The prompt must explain facts-only grounding, query reformulation, the six-search maximum, remaining budget and completion behavior. Server validation—not the prompt—is authoritative. After the last allowed search, reject further retrieval and allow only final synthesis from already admitted facts or the no-information outcome, within remaining deadline/model budgets.

If successful retrieval yields no relevant supported facts, return a localized equivalent of **“No relevant information was found in the available facts.”** Never answer from general knowledge or search original entries as a fallback. Preserve fact-level citations for any partial answer; a failed/unavailable search must instead report the actual limitation, not masquerade as an empty result.

## 9. Historical graph enrichment

A new process must enrich existing facts **entry by entry**, using existing accepted/effective facts and their actual evidence. The extraction initializer is not suitable: it skips entries with existing facts and follows a different publication lifecycle.

### Required process

1. Select an authorized project/timeline and a bounded entry range. Produce a dry-run inventory of facts, eligible origins, invalidated facts, existing projections and missing source evidence.
2. Freeze an entry's fact IDs, exact claims, validity/origin metadata, source fingerprints, clarification evidence and input version. Read original entry text only for grounding; do not re-extract/replace its facts.
3. Generate entity and relationship annotations for those existing facts; use the same type registry, resolution and independent semantic-verification rules as new work.
4. Revalidate source/fact state and permissions, then atomically upsert a versioned projection and advance durable progress for the successfully completed unit.
5. Resume from stable entry identity/number plus per-fact versioned work identity. Record per-entry failures; retry without duplicating canonical types, entities or support.

### Preservation and operational requirements

- **BF-01:** preserve fact IDs, claims, quotes, creation origin, validity, invalidation dates/causes and accepted proposals exactly. No reacceptance, deletion, raw-entry rewriting or automatic correction of existing facts.
- **BF-02:** include historical invalidated facts only as an explicitly selected audit-enrichment option; their graph rows remain non-traversable. Default prioritization should be effective facts so useful coverage appears first.
- **BF-03:** historical fingerprints/clarification evidence that cannot be validated produce a skipped/failed unit with an explanation. Never fabricate missing evidence.
- **BF-04:** durable checkpoints, leases, bounded concurrency, retry/backoff, cancellation, pause/resume, dry-run/apply distinction and model/token/cost ceilings are mandatory. Model work stays outside database transactions.
- **BF-05:** use input/model/prompt/schema fingerprints, not entry number alone, for idempotency. Reprocessing a changed enrichment version must publish a replacement atomically.
- **BF-06:** skip completed matching work, record zero-relationship successes, and avoid moving a single cursor past failed entries without a durable failure/retry record.
- **BF-07:** refresh/invalidate retrieval revisions when a projection becomes usable. Backfill must coexist safely with acceptance, invalidation and new entries.
- **BF-08:** publish counts for processed/remaining/skipped/failed facts and active graph coverage. “Backfill completed” must not imply extraction completeness or that every fact has relationships.
- **BF-09:** implement **mandatory eligible-fact embedding backfill and ongoing generation/retry** as a separate work stream from entity/relation enrichment. The inspected database has no populated fact embeddings. Use stable fact/content/model-version work identity, preserve original facts and recheck eligibility before publication. Entity/relation enrichment does not populate vectors automatically, and inactive facts must not be embedded merely to increase coverage. Report embedding readiness separately from graph readiness; a graph-complete but vector-empty database does not satisfy hybrid-search acceptance.

Schema migration and model-driven enrichment are separate operations. Migrations must not execute remote models. Backfill must be pausable independently of the normal application/background-processing switch.

## 10. Migration, rollout and rollback

1. **Preflight:** inspect the selected live database read-only: applied EF migrations, exact types/FKs/indexes/functions, `vector` availability, row counts, eligible embedding coverage and existing work. Resolve source/live drift before writing deployment SQL.
2. **Schema:** add forward EF migrations, mappings, frozen designer metadata/model snapshot and constraints. Never rewrite applied historical migrations. Review generated SQL offline; rehearse on an explicitly selected disposable database.
3. **Generation:** deploy new versioned extraction/verifier/registry contracts with graph retrieval disabled. Preserve existing response and acceptance compatibility.
4. **Embedding and graph backfill:** populate compatible embeddings for eligible existing facts as mandatory work, and independently pilot entity/relation enrichment. Measure both coverage streams, canonicalization/edge quality and cost before progressively processing authorized timelines.
5. **Retrieval:** implement/test full-text + vector hybrid retrieval in every current full-text path, plus graph CTEs where enabled. Run shadow/evaluator comparisons against the lexical baseline, including semantic matches with no shared query terms.
6. **Release:** after quality/latency/coverage validation, make hybrid retrieval the baseline and enable graph mode only for selected projects/timelines with truthful coverage. A temporary lexical-only rollout stage or zero eligible embeddings cannot be accepted as the completed feature. Making graph traversal the default remains a separate decision.

Rollback should disable graph retrieval/enrichment first and leave existing facts and historical graph evidence intact. Schema rollback must not silently discard populated audit data. Back up the selected database and verify the restore procedure before any separately approved destructive operation.

## 11. Verification and acceptance criteria

A documentation-only change has no meaningful RED/GREEN behavior test. The future implementation does: use deterministic test-first cases for mapping, extraction validation, lifecycle, traversal and ranking, then real PostgreSQL and opt-in live-model evaluation.

| ID | Required evidence |
|---|---|
| AC-01 | UUID mappings, new migrations and snapshots agree; both endpoint/type project mismatches and foreign fact ownership fail at the database boundary. |
| AC-02 | Existing entity/type reuse, qualified homonyms, alias collisions and concurrent type creation are deterministic and tenant-safe. |
| AC-03 | Extraction/verifier reject unsupported, reversed, negated-as-positive and malformed relations; stable candidate-to-final-fact mapping survives reorder/split/drop. |
| AC-04 | Generated/pending graph data is not searchable; accepted graph publication is atomic/idempotent and rolls back safely on failure. |
| AC-05 | Genuine directed one-hop and two-hop fixtures succeed; a co-membership-only fixture does not count as relationship traversal; a third hop is excluded. |
| AC-06 | Invalid seeds, intermediate support, destination facts and foreign timeline/project support cannot contribute. One remaining eligible support keeps an edge usable. |
| AC-07 | Cycles, self-loops, diamonds, duplicate supports and hubs cannot inflate scores or exceed deterministic traversal budgets. |
| AC-08 | Every former full-text path performs hybrid retrieval even with graph disabled. Semantic-only vector matches survive fusion; lexical hits remain eligible when their embeddings are missing. Dimension/model mismatch and provider failure produce explicit degraded behavior, not silent optional-vector operation. |
| AC-09 | Channel duplicates, missing channels, rank ties, hop decay, final limits and truncation follow the selected fusion contract exactly. |
| AC-10 | Invalidation, access revocation or projection replacement during synthesis cannot publish stale paths/facts. |
| AC-11 | Backfill retry/resume/cancellation and changed inputs preserve all original fact/proposal/history fields; zero-result success differs from missing work. |
| AC-12 | API/UI handle opt-in, strict metadata, citations, partial coverage, cancellation and stale requests without breaking existing consumers. |
| AC-13 | Real PostgreSQL tests execute the actual CTE/constraints/ranking and inspect representative query plans. InMemory/offline generated SQL alone is insufficient. |
| AC-14 | Fixed benchmark compares the historical FTS baseline, mandatory hybrid mode and hybrid-plus-graph mode for relevant-fact recall/precision, relationship direction correctness, grounding, p50/p95 latency and cost. Agree thresholds before releasing the hybrid baseline or changing graph defaults. |
| AC-15 | Information, research and entry-anchored/frozen review tests all verify hybrid coverage without broadening their authorized/chronological corpus or substituting live data for frozen evidence. |
| AC-16 | Eligible-fact embedding backfill and new-fact jobs are resumable/idempotent, preserve facts and report readiness separately from graph enrichment. Demonstrate populated compatible vectors and a real vector-only retrieval hit; zero embedding coverage is not a passing hybrid release. |
| AC-17 | A scripted model can call the exposed fact-search tool, inspect its results, reformulate and call again before final synthesis; no fixed tool-free plan/source-fetch pipeline is treated as the target. C# enforces scope, evidence limits, traversal bounds and final fact/support validation. |
| AC-18 | Hybrid cache tests distinguish semantic queries sharing lexical terms and prevent reuse across scope, mode/bounds, model/index or relevant revision changes. Query embeddings preserve the original expression rather than the truncated full-text token list. |
| AC-19 | Runtime tests prove at most six logical searches per user question across loop turns, batches, repeats/cache hits and both retrieval modes. Oversized batches and a seventh query cannot execute SQL/embedding retrieval; invalid tool attempts/model turns are separately bounded, and early completion remains possible. |
| AC-20 | Information search exposes no entry-fetch tool and never invokes the original-entry/source-context retrieval stage. Tool payloads and synthesis contain only admitted fact evidence/provenance; legacy context fields, if retained, are empty/not requested. |
| AC-21 | Successful no-match or irrelevant-only evidence produces an explicit no-information answer without fabricated claims/citations. Partial evidence is labeled; timeout/cancellation/provider/database errors are not reported as verified absence of information. |
| AC-22 | Before live implementation validation, resolve GPT 6 Luna's exact provider/model/deployment and verify tool-result continuation plus structured final/citation output. Unsupported or unresolved configuration fails clearly; no silent model substitution occurs. |

Live-model evaluation must use bounded representative entries/questions with a labeled expected graph and answers. Record model/prompt/schema versions, tokens, cost, entity-linking errors, unsupported-edge rate and missed-edge rate. A successful model call is not proof of graph quality.

## 12. Observability and security

Track generation/verification failures, registry growth/reuse, ambiguous resolution, projection coverage/version lag, backfill attempts/cost, per-channel candidate counts, visited entities/edges, clipping, depth distribution, query/embedding latency and stale-evidence rejection. Separately track eligible-fact embedding coverage/model freshness, query-embedding failures, vector-only recall and degraded full-text-only responses for every hybrid search path.

Record authorized project/timeline/work correlation and model/schema versions without logging credentials, raw connection strings or unnecessarily exposing entry text, quotes or sensitive entity names. Treat source text and registry descriptions as untrusted model input. Apply the existing persisted-user/access checks to registry, enrichment and retrieval, not only to the HTTP endpoint.

## 13. Delivery plan — three increments

The agreed division is **three independently verifiable deliveries**, implemented in order. This is a delivery plan, **not completed work or authorization to implement**. Each delivery includes its applicable tests, API/UI integration, operational documentation and rollout checks; these must not all be deferred to the last delivery.

### Delivery 1 — Complete hybrid search, without graph traversal

**Outcome:** every current full-text search path combines full text + embeddings independently of graph persistence/traversal. Information search additionally uses the requested GPT 6 Luna facts-only tool loop, capped at six searches.

- Confirm the live baseline, inventory full-text call sites and establish lexical/hybrid benchmark fixtures.
- Implement query embeddings, vector retrieval, text/vector fusion and compatible caching in information, research and entry-anchored/frozen review paths, preserving scope, chronology and evidence rules.
- Backfill **eligible-fact embeddings** and maintain ongoing generation/retry, cancellation, cost controls and explicit degraded-coverage reporting.
- Convert information search to an allowlisted fact-search tool loop, enforce the six-query runtime budget, remove original-entry fetching and support explicit no-information/partial answers.
- Resolve the requested GPT 6 Luna provider/deployment identity and validate tool-calling/final-output compatibility before configuring it; keep embedding-model configuration separate.
- Integrate and validate the hybrid baseline and facts-only loop without requiring entity/relation tables or graph enrichment.

**Exit criteria:** demonstrate real vector-only matches, lexical matches and correct fusion with graph disabled; verify AC-08, AC-15–AC-22 plus applicable ranking, authorization and PostgreSQL checks. Zero populated eligible embeddings, silent lexical-only fallback, an unenforced search cap or an unresolved/substituted search model cannot close this delivery.

### Delivery 2 — Entities and relationships integrated with fact publication

**Outcome:** newly accepted facts can publish verified project-scoped entity links and directed relationship support without changing their authoritative content/history.

- Add forward database migrations, ownership constraints, entities/aliases, relationship types, projections, support tables and indexes.
- Extend extraction, bounded type discovery/resolution and independent semantic verification.
- Carry annotations through reconciliation and publish them atomically with final accepted fact IDs; preserve idempotency, invalidation, revisions and authorization.
- Keep generated/pending annotations non-searchable and the delivered hybrid baseline operational. Bulk historical graph enrichment and user-facing graph traversal remain for delivery 3.

**Exit criteria:** verify AC-01–AC-04 and applicable invalidation/concurrency checks, including multiple supporting facts, rejected unsupported relationships and no prematurely published graph data. Confirm migration behavior on PostgreSQL.

**Dependency:** delivery 1 remains usable throughout this work; the new graph lifecycle must not regress hybrid search.

### Delivery 3 — Historical graph backfill and bounded graph retrieval

**Outcome:** existing facts receive non-destructive entity/relation enrichment, and graph-enabled search adds up to two supported relationship hops on top of the hybrid baseline.

- Add dry-run, versioned work identity, durable checkpoints, retry/pause/resume/cancellation and model-cost controls for historical **entity/relation enrichment**.
- Implement bounded graph traversal over hybrid seeds, active support at every edge, deduplication, three-channel fusion and final path/evidence revalidation.
- Integrate graph mode, coverage/clipping warnings and evidence presentation without weakening non-graph hybrid behavior.
- Run representative backfill pilots and compare hybrid versus hybrid-plus-graph quality, grounding, latency and cost before opt-in rollout.

**Exit criteria:** verify AC-05–AC-07 and AC-09–AC-14, with real PostgreSQL traversal and labeled quality/performance evaluation. Preserve existing fact IDs, claims, validity and history; incomplete graph coverage must remain explicit.

**Dependencies:** delivery 1 supplies the hybrid baseline; delivery 2 supplies verified graph persistence and publication semantics. The graph backfill here does **not** postpone the embedding backfill required in delivery 1.

### Reviewable work-unit mapping

The three deliveries are milestones, not three oversized commits or reviews. Split their implementation into bounded work units:

| Work unit | Delivery | Outcome |
|---|---|---|
| Baseline/preflight | 1, refreshed before deployment | Confirm schema, full-text call sites, contracts and benchmark fixtures. |
| Mandatory hybrid baseline | 1 | Query/fact embeddings, embedding backfill/jobs, vector retrieval, fusion and per-path consistency. |
| Facts-only search tool loop | 1 | GPT 6 Luna identity/capability validation, iterative fact searches, hard six-query budget, no entry fetching, grounded synthesis and explicit no-information outcomes. |
| Graph persistence | 2 | Schema, ownership constraints, projections/support, indexes and migration tests. |
| Extraction and registry | 2 | Bounded type discovery, resolution, structured output and semantic verification. |
| Acceptance/lifecycle | 2 | Reconciliation, atomic publication, invalidation and revision semantics. |
| Historical graph backfill | 3 | Non-destructive versioned enrichment and resumable operational controls. |
| Graph retrieval | 3 | Two-hop SQL, active-support checks, three-channel fusion and graph budgets. |
| Integration and rollout | Each delivery | Applicable API/UI changes, evaluator comparisons, PostgreSQL checks and operator documentation alongside the delivered behavior. |

Likely change surfaces include DAL entities/mappings/guards, `ProjectTimeline.Database/Migrations`, extraction/result/verifier contracts, provider/processing/acceptance/reconciliation, information-search operations/tools/options, entry-anchored and frozen review retrieval/snapshots, embedding workers/query provider, information endpoints/contracts, minimal search UI, tests and a dedicated enrichment command/worker. Do not bundle all areas into one oversized review.

## 14. Decisions to confirm before implementation

| Decision | Recommended starting point |
|---|---|
| Identity vs truth scope | Project entities/types; timeline-only effective relationship support and results. Cross-timeline search is a separate feature. |
| Retrieval modes — confirmed scope | **Mandatory full text + embeddings in every current full-text path**, including graph-disabled searches. Graph hops are additional; only API naming and rollout details remain to be selected. |
| Search loop — confirmed scope | Model-driven fact-search tool calls, at most **6 logical searches per question**, no original-entry fetching, fact-grounded synthesis and explicit no-information outcomes. Limits are enforced in C#, not only in the prompt. |
| Search model — identity pending | User requests **GPT 6 Luna** for tool decisions and synthesis. Confirm provider, exact model/deployment ID and required capabilities; do not substitute another model or change the embedding model implicitly. |
| Traversal direction | Outgoing directed edges initially; evaluate explicit incoming traversal for inverse questions. Never silently undirect the graph. |
| Type creation | Proposal-staged get-or-create, published only when accepted support uses it; bounded registry lookup. |
| Missing graph output | Keep valid fact acceptance/search working, expose missing enrichment and queue graph work; do not publish unverified edges. |
| Entity ambiguity | Preserve qualified separate identities and evidence; no automatic similarity-only merge. |
| Historical enrichment | Prioritize effective facts; optional inactive-history annotation without activation. |
| Qualifiers | Positive explicitly supported edges only for default traversal; preserve negative/conditional/temporal evidence without inventing applicability rules. |
| Ranking and budgets | Use the proposed bounded/fusion baseline only after deterministic and quality/latency validation. |
| Release bar | Agree benchmark thresholds and cost/latency ceilings before enabling graph mode by default. |

Hybrid retrieval, the facts-only model tool loop, the six-search hard cap and explicit no-information handling are user-confirmed requirements, not open architecture options. GPT 6 Luna is the requested search model, with exact provider identity still unresolved. Other recommended decisions above are not yet established product behavior. The document can be reviewed without resolving every tuning parameter immediately; implementation must freeze the contracts that affect correctness and acceptance tests first.

## 15. Source evidence and existing test touchpoints

References point to the inspected working tree; line positions may change with ongoing work.

| Topic | Source |
|---|---|
| Ownership | [Entities.cs:3](src/ProjectTimeline.DataAccessLogic/Entities.cs#L3) |
| Fact fields and effective predicate | [TimelineFacts.cs:29](src/ProjectTimeline.DataAccessLogic/TimelineFacts.cs#L29) |
| Table/vector/index mapping | [TimelineFactModel.cs:14](src/ProjectTimeline.DataAccessLogic/TimelineFactModel.cs#L14) |
| Immutability/publication guards | [TimelineFactGuards.cs:343](src/ProjectTimeline.DataAccessLogic/TimelineFactGuards.cs#L343) |
| Extraction schema | [TimelineFactExtractionResult.cs:5](src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactExtractionResult.cs#L5) |
| Extraction prompt/tools | [TimelineFactExtractionAgent.cs:67](src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs#L67) |
| Semantic verification orchestration | [TimelineFactOpenAIProvider.cs:23](src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs#L23) |
| Generation/acceptance | [TimelineFactService.cs:61](src/ProjectTimeline.BusinessLogic/TimelineFactService.cs#L61) |
| Reconciliation snapshot | [TimelineFactReviewSnapshot.cs:12](src/ProjectTimeline.BusinessLogic/TimelineFactReviewSnapshot.cs#L12) |
| Worker lifecycle/backfill distinction | [TimelineFactProcessing.cs:115](src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs#L115) |
| Full-text implementation | [TimelineFactFullTextSearch.cs:12](src/ProjectTimeline.BusinessLogic/TimelineFactFullTextSearch.cs#L12) |
| Entry-anchored/frozen review retrieval | [TimelineFactSearch.cs:20](src/ProjectTimeline.BusinessLogic/TimelineFactSearch.cs#L20) |
| Eligible candidates/query integration | [TimelineFactInformationSearch.cs:91](src/ProjectTimeline.BusinessLogic/TimelineFactInformationSearch.cs#L91) |
| Server-owned search stages | [SearchEntriesAgent.cs:131](src/ProjectTimeline.BusinessLogic/Agents/SearchEntriesAgent.cs#L131) |
| Evidence/source revalidation | [TimelineFactInformationTools.cs:160](src/ProjectTimeline.BusinessLogic/Agents/Tools/TimelineFactInformationTools.cs#L160) |
| Existing research bounds | [TimelineFactResearchOptions.cs:19](src/ProjectTimeline.BusinessLogic/TimelineFactResearchOptions.cs#L19) |
| Search endpoint | [TimelineFactInformationEndpoints.cs:34](src/ProjectTimeline.UI.WebApi/TimelineFactInformationEndpoints.cs#L34) |
| Migration/startup behavior | [DatabaseSetup.cs:8](src/ProjectTimeline.Database/DatabaseSetup.cs#L8) |
| FTS deployment contract | [fact-fulltext-search.md](docs/fact-fulltext-search.md) |
| Mapping/migration tests | [TimelineFactModelTests.cs](tests/ProjectTimeline.Tests/TimelineFactModelTests.cs) |
| SQL/full-text tests | [TimelineFactFullTextSearchTests.cs](tests/ProjectTimeline.Tests/TimelineFactFullTextSearchTests.cs) |
| PostgreSQL integration fixture | [TimelineFactPostgresTests.cs:22](tests/ProjectTimeline.Tests/TimelineFactPostgresTests.cs#L22) |
| Authorization/provenance tests | [TimelineFactInformationTests.cs](tests/ProjectTimeline.Tests/TimelineFactInformationTests.cs) |
| Search batch/ledger tests | [TimelineFactResearchBatchTests.cs](tests/ProjectTimeline.Tests/TimelineFactResearchBatchTests.cs) |
| Search prompt contracts | [SearchEntriesPromptContractTests.cs](tests/ProjectTimeline.Tests/SearchEntriesPromptContractTests.cs) |
| Frontend evidence/cancellation tests | [timelineSearch.test.js](src/ProjectTimeline.UI.WebApi/ClientApp/src/timelineSearch.test.js) |

**Next step:** review the proposed correctness/scope decisions and authorize bounded implementation slices; recheck the recorded live baseline before deployment. No application behavior or database schema is changed by this document.
