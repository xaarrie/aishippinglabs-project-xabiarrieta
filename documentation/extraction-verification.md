# Extraction and semantic verification
[Project README](../README.md) · [Español](extraction-verification-es.md)

## Responsibility and orchestration

Extraction proposes self-contained facts from an entry. Independent semantic verification checks whether the same frozen source supports every proposed fact. **Both agents have no tools.** The application sequences them; this is not an autonomous multi-tool workflow.

Sources: [extraction agent](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactExtractionAgent.cs), [verifier](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSemanticVerifierAgent.cs), [provider/orchestrator](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactOpenAIProvider.cs).

```mermaid
flowchart TD
    S[Frozen entry and actual clarification answers] --> E[Extraction model]
    E --> Q{Questions?}
    Q -- Yes --> U[Ask user; no completion candidates]
    Q -- No --> C{Any candidates?}
    C -- No --> Empty[Return empty result; no verifier call]
    C -- Yes --> V[Independent verifier; same frozen evidence]
    V --> D{Server-derived disposition}
    D -- Approved --> P[Reconstruct literal quotes from source spans]
    D -- Rejected or needs clarification --> F[Persist feedback; no completion candidates]
    F --> Later[Later generation may receive feedback]
    P --> Worker[Worker validates and persists completion]
```

Feedback is correction guidance, not additional evidence. The provider does not autonomously loop until approval. Completion saves a generated proposal and physical draft facts for nonempty results; it neither makes them effective nor queues embeddings. Review and explicit acceptance are separate. An empty result marks the entry accepted without creating facts.

For example, if an entry states that a tank holds 24 liters, extraction may propose that quantity as a claim. The verifier then assesses the claim against the same source; changing the quantity to 25 would require support that the example source does not provide. After approval, the application reconstructs the quote from source spans rather than trusting a quote invented by the model. This separation is a check on the proposal, not proof that the original entry itself is true.

A frozen source is the captured entry and applicable answers held fixed for this operation. Both agents see that same snapshot, so the verifier is not checking the proposal against a later edit. The fingerprint identifies the relevant source version; it is not a judgment of truth.

## Shared input dictionary

Source: [processing types](../dotnet/src/ProjectTimeline.BusinessLogic/TimelineFactProcessing.cs), [source spans](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactSourceEvidence.cs), [frozen input](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineEntryClarifications.cs).

| Field | Meaning / constraint |
|---|---|
| `source.title` | Original title; non-null, at most 200 characters |
| `source.content` | Original text; non-null, at most 20,000 characters |
| `source.entryId` | Trusted source-entry identity |
| `source.input` | Optional server-validated extraction input; never bind directly from an untrusted request |
| `sourceSpans[].id` | Identifier used to cite a source window |
| `sourceSpans[].source` | Source location designation |
| `sourceSpans[].start` | Window offset in UTF-16 code units |
| `sourceSpans[].length` | Window length in UTF-16 code units |
| `sourceSpans[].text` | Literal window text |
| `sourceSpans[].sourceKind` | Entry or clarification provenance |
| `sourceSpans[].answerId` | Nullable clarification-answer identity |
| `extractionFeedback` | Extraction-only prior correction guidance; untrusted, not evidence |
| `candidates[].candidateIndex` | Verification-only zero-based candidate identity |
| `candidates[].candidate` | Candidate with the four extraction fields below |

Frozen `source.input` fields:

| Field | Meaning |
|---|---|
| `JobId` | Extraction job owning the frozen input |
| `SourceFingerprint` | Fingerprint of original source alone |
| `EffectiveFingerprint` | Fingerprint including applicable actual answers |
| `Answers` | Ordered immutable answer snapshot; maximum 20 |

Each answer contains `Id` (clarification row), `EntryId` (source), `GenerationId` (job asking the question), `SourceFingerprint` (source at question creation), `QuestionKey` (generation-local key), `Question` (original wording), `Answer` (actual user response), `AnsweredById` (account), and `AnsweredAtUtc` (UTC timestamp). IDs and keys must be unique within the snapshot, source identity/fingerprint must match, question key is bounded to 100 characters, question to 2,000 and answer to 4,000. Missing, foreign or malformed evidence is rejected.

## Extraction output

The strict wire response has `claims` and `questions`. Legacy inbound responses may omit questions; new schema requests both.

| Claim field | Meaning / constraint |
|---|---|
| `claim` | Self-contained statement, nonblank, maximum 4,000 characters |
| `entityKey` | Source-supported normalized entity identifier, nonblank, maximum 300 |
| `entityType` | Source-supported classification, nonblank, maximum 100 |
| `sourceQuote` | Proposed supporting quote, nonblank, maximum 20,000; not yet verified literal provenance |

Exact duplicates are rejected. Admission rejects **200 or more claims**, so the effective maximum is 199 even where the inferred schema shows 200. The internal candidate has provenance `SourceKind`; initial shape validation expects Entry, and verified evidence can subsequently establish actual provenance.

Each question contains `key` (unique, nonblank, max 100), `text` (nonblank, max 2,000, ends in `?`), `reason` (`MissingInformation` or `AmbiguousReference`), and `evidenceIds` (current source spans). Existing answers plus new questions cannot exceed 20. Neutral wording is requested by the prompt, not mechanically guaranteed. Questions pause completion and discard provisional candidates.

Sources: [output model](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactExtractionResult.cs), [question admission](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactClarificationQuestions.cs).

## Verification output

The response contains `assessments` and `questions`, with the same question contract.

| Assessment field | Meaning / constraint |
|---|---|
| `candidateIndex` | Exactly one assessment per input candidate; no duplicate or missing indices |
| `supported` | Model judgment about complete claim support |
| `supportScore` | Finite value in [0,1]; not a calibrated probability or acceptance threshold |
| `issues` | Up to five distinct values: Numeric, Date, Actor, Negation, Unsupported |
| `evidenceIds` | Current source-window IDs; supported claims need reconstructable evidence |

The server derives `NeedsClarification` when validated questions exist. Otherwise it derives `Approved` only when every assessment is supported with no issues; other batches are `Rejected`. An empty batch is approved without a model call. `VerifyAsync` throws for non-approval; `VerifyOutcomeAsync` exposes the disposition. Verification does not rewrite candidates.

Source: [verification model](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/AgentModels/TimelineFactSemanticVerificationResult.cs).

## Feedback dictionary

[Feedback types](../dotnet/src/ProjectTimeline.DataAccessLogic/TimelineFactGenerationFeedback.cs) bind diagnostics to the exact source: `Version` (format), `GenerationId` (job), `EntryId` (source), `SourceFingerprint` (source only), `EffectiveInputFingerprint` (source plus answers), `Disposition` (derived outcome), `Findings` and `Questions`.

Each finding contains `CandidateIndex`, the candidate's `Claim`, `EntityKey`, `EntityType`, diagnostic `SourceQuote`, and verifier `Supported`, `SupportScore`, `Issues`, `EvidenceIds`. A feedback question contains `Key`, `Text`, `Reason`, `EvidenceIds`. Diagnostic quotes are not substituted for literal provenance. The feedback codec rejects unknown fields, duplicate properties, noncanonical serialization, depth over 16 and serialized feedback exceeding 512 × 1024 UTF-16 code units.

## Execution boundaries

The agents use the common typed/structured agent infrastructure. Model names must be nonblank and no longer than 100 characters. Provider operations use a linked 90-second timeout. Admission bounds serialized input to 768 KiB UTF-8, response to 512 KiB UTF-8 and JSON depth to 16; strict output has a 12,000-token ceiling. Refusal, truncation and malformed response envelopes are rejected. These limits constrain execution, not model correctness or billing totals.

See [structured-response admission](../dotnet/src/ProjectTimeline.BusinessLogic/Agents/TimelineFactStructuredResponse.cs). Model-backed execution needs the launching process's `OPENAI_API_KEY`. This guide describes source behavior; it does not claim a new live evaluation was executed.
