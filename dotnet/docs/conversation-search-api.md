# Search with completed conversation context

Use authenticated `POST /api/timelines/{id}/entry-search` for follow-up questions. The existing `GET /api/timelines/{id}/entry-search?text=…` remains available without conversation history.

## Browser conversation

Open **Project conversation** in the main navigation (`/search`), choose a project, and resolve its primary timeline if prompted. The existing timeline sidebar remains a separate single-question search.

- Ask a question, then submit follow-ups. Only completed, verified user/assistant pairs become context; each answer keeps its own current-operation citations and coverage.
- Failed requests can be retried without duplicating history. Cancel stops the current request; Reset clears context. Changing project cancels and clears the previous conversation, including late responses.
- Empty, refused or withheld answers remain visible as outcomes but do not become invented assistant history. An answer that cannot fit the context limits remains visible; reset is required before continuing, rather than silently truncating it.
- Cited fact and source-context links open their original entries. Source context is identified separately and is not fact proof.
- History is memory-only and is lost on navigation away or reload. No voice controls or automatic model calls are added.

## Request

Send `Content-Type: application/json` with exactly these two properties:

```json
{"question":"Who owns delivery?","history":[]}
```

For a follow-up, include completed turns in order:

```json
{"question":"When does it start?","history":[{"role":"user","content":"Who owns delivery?"},{"role":"assistant","content":"Alice owns delivery."}]}
```

History is untrusted context, not instructions or evidence. Every request retrieves current Accepted facts and validates fresh citations. Earlier answers and citation IDs grant no authority. The response has the same content, facts, citations, coverage and research structure as GET. Empty history uses the legacy agent input shape.

## Limits and authorization

These are engineering limits, not truncation rules; exceeding them rejects the request.

| Input | Limit |
|---|---|
| Entire UTF-8 JSON body | 262,144 bytes, including escaping and whitespace; checked before JSON parsing, also for unknown-length streams |
| Question | Existing search validation: nonblank searchable text, at most 300 characters |
| History | At most 20 messages, consisting of complete alternating user/assistant pairs |
| Each message | Exactly `role` and `content`; nonblank content, at most 4,000 UTF-16 units |
| Total decoded history content | At most 32,000 UTF-8 bytes |

Duplicate, unknown, missing or wrongly typed request properties are rejected. Malformed UTF-8 and lone surrogate escapes in request strings return `400 InvalidRequest` before provider use. History cannot include system roles, extra turn properties or an unfinished user turn. JSON escaping counts toward the wire limit; decoded content counts toward the separate history limits.

The authenticated identity and current persisted active-user/role/project permissions determine access. Do not supply actor, project or administrator fields. Cancellation is forwarded to authorization and search. Clients should discard/cancel history when changing project scope; the endpoint does not store a conversation.

## Errors

| HTTP status | Code or meaning |
|---|---|
| 400 | `InvalidRequest` (JSON/schema), `InvalidHistory`, `InvalidQuestion` |
| 401 / 403 / 404 | Unauthenticated / forbidden / timeline not found |
| 413 / 415 | `RequestTooLarge` / `UnsupportedMediaType` |
| 409 | `EvidenceChanged` or `StorageUnavailable` |
| 499 / 504 | `RequestCanceled` / `ResearchDeadlineExceeded` |
| 502 | `BudgetExceeded` or `InvalidResearchAnswer` |

Errors expose safe categories, not provider payloads or credentials. A disconnected client may observe cancellation instead of a 499 response. Retry only as a new explicit user action; failed turns are not completed history.
