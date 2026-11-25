# Entry document import

## Objective
Allow the New Entry draft editor to import one document at a time, append its Markdown to the existing text, and retain original documents as entry artifacts when the user explicitly saves.

## Requirements and boundaries
- Maximum actual file size: 4 MiB (4,194,304 bytes); validate contents server-side, never trust extensions/MIME alone.
- Supported: Word `.docx` (explicit user selection; legacy `.doc` excluded), PDF with extractable text, plain text including Markdown.
- A portable library owns a type detector, one Markdown converter interface, and separate Word/PDF/text converter classes. No application/storage/domain dependencies in converters.
- The application owns authorization, upload orchestration, and retaining/linking originals. Conversion alone never creates an entry, persists entry content, or invokes fact generation.
- Sequential uploads append in order without losing typed text; reject concurrent uploads and preserve the draft on errors.
- Originals remain in browser draft state until explicit save. Partial attachment failures must be recoverable without duplicate entries or already confirmed attachments.
- Keep the existing 20,000-character entry limit. Show imported text without silent truncation and allow manual editing before save; enforce the limit at save.
- No OCR, legacy Word support, existing-entry import redesign, database migrations, publishing or automatic commits.

## Existing state and safety
- Git root: parent of `dotnet/`; existing branch `feat/entry-extraction-wizard` has substantial unrelated dirty changes, including App.jsx, styles and extraction wizard. Preserve all of them.
- Existing artifact routes require an entry. Existing ArtifactStorage is extension-driven and defaults to 10 MiB; new document import must not inherit that trust boundary.
- RDD switch observed off (global). No native review transaction should be started while off.
- Subagent runner fails under Node 22.12.0. Read-only exploration succeeded through a bounded Pi CLI child using installed Node 24.19.0, without changing environment/configuration; use this fallback for bounded work.
- No commits have been requested. Do not stage/commit/push; commit evidence remains pending explicit authorization.

## Tasks
- [x] T1 (done): Implement the isolated conversion library and deterministic format/security/conversion tests, plus reusable API documentation.
- [x] T2 (done): Add authenticated bounded document conversion and original-attachment orchestration with HTTP/storage tests; leave converters storage-free.
- [x] T3 (done): Integrate sequential imports, append-only editor updates and recoverable original attachment saving; run frontend, backend and browser verification.

- [x] T4 (done): Resolve two outdated hosted-UI source-contract assertions while preserving duplicate-submit and extraction/clarification integration guarantees; rerun full verification.

## Acceptance and checks
- Genuine DOCX/PDF/text succeeds; renamed binaries, fake PDF/ZIP/Word containers, invalid encodings, oversized/empty/malformed/encrypted documents fail visibly.
- Bound ZIP decompression/XML parsing and converter output. No external resources, embedded execution, or filesystem writes in conversion classes.
- Focused observed RED then GREEN for each runnable behavior; negative/alternate cases and regression checks after changes.
- Backend: `dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -p:SkipClientBuild=true` with appropriate focused filters during tasks.
- Frontend: Node 24 `--test src/*.test.js` from ClientApp; isolated Vite output must not touch existing wwwroot.
- Browser: actual New Entry textarea; sequential uploads append, rejected imports preserve text, no create/generate during conversion, explicit save retains originals, retry does not recreate entry.
- Run native read-only ASSESS after delegated writes and follow its verification plan. Functional checks remain required regardless of assessment/review state.

## Evidence
- Exploration: EntryComposer App.jsx:440-455 is currently uncontrolled; existing UploadForm:401-408 applies to saved entries; factReview.js:71-87 owns save then generation.
- Documentation checked: PdfPig official API through Context7; NuGet stable PdfPig 0.1.16 is available. DOCX can use bounded standard ZIP/XML APIs without a storage/application dependency.
- T1 independent verification: focused DocumentConversion tests passed 55/55 (676 ms), no skipped tests. Exact command: `dotnet test tests/ProjectTimeline.Tests/ProjectTimeline.Tests.csproj -p:SkipClientBuild=true --filter FullyQualifiedName~DocumentConversion --logger "console;verbosity=minimal"`.
- T1 writer process reached 1200-second limit without a final handoff; process was no longer running. RED evidence was not recovered and must not be claimed. A separate verifier inspected the library and observed GREEN.
- Native ASSESS returned unassessable because of existing undeclared untracked files; plan explicitly required independent verification, satisfied for T1. RDD remains off.
- T1 library API: namespace DocumentConversion; DocumentToMarkdownConverter.ConvertAsync(Stream, CancellationToken) returns DocumentConversionResult(DocumentType, Markdown); DocumentTypeDetector.DetectAsync; IDocumentToMarkdownConverter and Word/PDF/Text implementations. Streams remain caller-owned. Application must check extension/type agreement.
- T2 writer: observed RED (37 absent-route behavioral failures), GREEN 61/61, including a 256-character filename regression fixed to the 255-character database bound. Independent verifier reran 61/61 (5 seconds) and found no severe defect. Relational PostgreSQL concurrency remains untested (EF InMemory fixtures).
- T2 API: POST `/api/timelines/{timelineId}/document-imports` returns markdown/documentType/fileName/contentType/length without persistence; PUT `/api/entries/{entryId}/documents/{documentId}` retains original under stable UUID and compares original bytes on retries. Envelope cap 4 MiB + 64 KiB, one file, authorization before parsing. Existing artifacts remain unchanged.
- Verifier flagged fixture-owned temporary outputs as outside its literal output list; those roots are intentional in the T2 writer test authorization. Final full verification must explicitly authorize fixture-owned temporary roots as well as ignored build outputs.
- T3 writer observed RED (missing helper/control), GREEN 149/149 Node tests and 15/15 actual Chrome import scenarios plus isolated Vite build. Independent final verification confirmed those results and 37/37 extraction Chrome scenarios.
- Full backend verification: 1,890 passed, 2 failed, 23 skipped (1,915 total). Blockers: HostedUiTests.cs:252 expects the former literal locked-only submit guard; :318 expects standalone EntryClarifications where the existing editor uses EntryExtractionWizard. No runtime defect identified. Do not claim a green full suite until corrected checks pass.
- Final verifier observed unchanged repository inventory before/after, no whitespace errors and preserved wwwroot. Browser APIs stubbed; backend uses real converters with TestServer/InMemory. Six PostgreSQL and seventeen live-model tests skipped. Nonfatal module-type/Vite chunk-size warnings remain.
- T4 observed RED: HostedUi focused tests 2 failed/4 passed before correction; GREEN 6/6 afterward. Assertions now explicitly cover optional disabled default, duplicate-submission locks and wizard-owned clarification permissions without weakening source/review boundaries.
- Final independent backend rerun: 1,892 passed, 0 failed, 23 skipped (1,915 total, 23 seconds). Independent verifier found no material blocker; source inventory unchanged by verification. The two earlier failures are resolved, not remaining failures.
- Work-unit commits: not created; pending explicit user request.

## Next step
Implementation complete and independently verified. Next: normal application rebuild/start to serve the new client bundle (existing wwwroot was intentionally preserved). Optional PostgreSQL/live-model checks require their existing opt-in environment. No remaining functional blocker. Commit/publish only if explicitly requested. Parent owns this document, memory mirror and todo projection.
