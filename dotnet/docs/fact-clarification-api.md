# Fact clarification API

`POST /api/entries/{entryId}/fact-reconciliation/{factId}/clarify` accepts an authenticated project writer's JSON body `{ "explanation": "..." }`. The explanation must contain non-whitespace text and be at most 4,000 UTF-16 characters; it is retained literally as untrusted evidence. Unknown request properties are rejected. The existing bodyless reconciliation endpoint is unchanged.

Each clarification starts fresh: the server sends only the current fact, current explanation and source to regenerate the same-ID fact. A separate per-fact reconciliation loop searches earlier effective Accepted facts from the regenerated claim, then produces an Accepted or Conflict decision. It permits at most four attempted searches (including invalid attempts), ten hits per search and 40 distinct facts. Search results are bounded, not exhaustive; only actually returned IDs may be selected. Every emitted fact and its source are revalidated before the guarded save. Server-side audit validation authenticates current evidence without replaying prior explanations to the model.

A Conflict persists its changed content, reason and related facts without invalidating Accepted facts. An Accepted result atomically persists the revision, explicitly justified and authorized invalidations, embedding job and last-pending entry transition. Original extraction evidence remains unchanged. Repeated identical results create an audit attempt without another fact revision or effects. Technical failures do not become Accepted decisions.

## Historical review: partial implementation

The historical delivery path remains separate from the verified isolated operation. Its `Clarified_generated_historical_context_delivers_full_authenticated_explanation` test still fails with `Fact review serialized byte limit exceeded`; the delivery contract below is not a claim that this path is complete.

For a later historical review, each applicable clarification explanation is delivered as literal Answer passages, separately from the original extraction answers. The ordinary passage's `AnswerReference` labels the same fact, original generation and addition, audit attempt and its revision (`none` for an attempt against the original version); its enclosing context identifies the entry and source fingerprint. Guided historical passages also carry these values in `clarificationOrigin`. Complete historical scope requires all passages in the same conversation. The origin is authenticated against the immutable revision chain and is not an extraction-answer or Accepted-review identity; existing byte and request limits still apply.

## Responses and verification scope

Independent native-wire tests with InMemory persistence verify the isolated draft/clarification flow. They do not establish PostgreSQL behavior, live-model quality or completion of the conflict UI. Skipped checks remain unverified.

A successful response includes `factId`, `status`, `reason`, `relatedIds`, `attemptId`, `revisionId`, `changed`, `factVersion` and `timelineRevision`. A null `revisionId` denotes an unchanged attempt against the original version before any clarification revision. Existing authorization applies. Invalid requests return 400, unauthenticated requests 401, unauthorized requests 403, missing facts 404, stale state 409 and provider failures 502. Cancellation and technical, refused or malformed provider responses do not create attempts or fact effects. The fact API's general request-body cap is 65,536 bytes.
