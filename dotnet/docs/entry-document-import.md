# Import documents into a New Entry

New Entry can append one document at a time to its editable Content field. Importing does **not** save an entry, persist an original, or request fact generation. Originals are attached only when the user explicitly saves; generation waits for every original upload to be confirmed.

## Quick path

1. Open **New conversation entry** with project write access. Type a title and optional source text.
2. Use **Import document** to select modern Word (`.docx`), a PDF with extractable text, or plain text (including `.md`). Each file must be nonempty and at most **4 MiB (4,194,304 bytes)**.
3. Keep typing during conversion. Successful imports append to the latest Content value, in selection order, with a blank line between nonempty sources. The title is unchanged. The picker resets, so the same filename can be selected again.
4. Review the entire imported text. Above **20,000 characters**, all text remains visible and editable, but creation is disabled until the content is reduced to the limit or below. Nothing is silently truncated.
5. Choose **Create entry**. The existing JSON endpoint saves the source; retained originals upload sequentially; only then does the existing fact-generation and navigation flow continue to the extraction wizard. Fact acceptance remains explicit.

The ordered **Imported originals** list distinguishes draft-only files, pending uploads, active uploads, and confirmed originals. Import and save states are accessible via busy/status/error feedback. Import is single-file and synchronously locked; double activation cannot start a second conversion or save writer.

## Recovery: keep the draft page open

| Situation | What remains / next action |
|---|---|
| Conversion rejected or too large | Text and all earlier successful originals remain unchanged. Correct the file and select again. Extension/MIME hints are not security checks; the server validates actual contents. |
| Cancel import | Abort and fence the response. A late completion cannot append text or retain an original. The picker is locked until the current request settles. |
| Original upload fails or its receipt is uncertain | **The entry is already saved.** Source editing and further imports stop. Use **Retry saving documents** on this page. Confirmed originals are skipped; the uncertain file uses the same UUID and original bytes. No duplicate entry is created and generation has not started. |
| Document UUID conflict (409) | The same saved entry and UUID remain pinned. Retry explicitly; contact an administrator if the conflict persists. Do not work around it by recreating the entry. |
| Creation is definitively rejected (for example, validation 400) | Draft text and originals remain available for an explicit corrected retry. |
| Creation outcome is ambiguous (transport loss, server failure, or missing receipt) | No success is invented. Creation is disabled because the existing POST is not idempotent. Check the project timeline before starting another entry. |
| Generation fails after originals are confirmed | Existing saved-entry generation recovery and extraction wizard behavior are unchanged. No originals or entry creation are replayed. |
| Navigate away, unmount, or change access context | Abort/fence outstanding work. No next original, generation, navigation, or automatic retry is started by a stale receipt. Already persisted server writes are not rolled back. |

**Draft Files and their UUIDs live only in browser memory on this page.** Reloading or leaving discards unconfirmed originals and the in-page retry session. The **Open saved entry** link is available as soon as creation is confirmed, even if documents are pending. On a later visit, inspect existing artifacts before manually attaching missing originals with the existing saved-entry upload control. That control is not a cross-reload same-UUID recovery mechanism: an uncertain original may already exist, so verify before reattaching. This feature adds no browser persistence or automatic recovery/replay.

## Conversion fidelity and boundaries

- Word conversion extracts supported document structure into Markdown; it is not a page-layout replica. Legacy `.doc` is unsupported.
- PDF extraction depends on an existing text layer. Reading order, columns, tables, and visual formatting may need manual correction. **No OCR** is performed; scanned/image-only PDFs are unsupported.
- Plain Markdown/text stays literal editable text. The New Entry textarea does not render Markdown or execute imported active markup.
- The backend owns format/content agreement, encoding, bounded archive/XML/PDF processing, authorization, and upload limits. Corrupt, encrypted, unsupported, or mismatched files fail without changing the draft. Errors shown here are reconstructed safe messages, not raw response bodies.
- Conversion remains storage-free. Original attachment storage is application-owned, using the existing artifact list/download URLs. Existing-entry import and the existing generic artifact picker are not redesigned.

## Implementation and reuse

| Surface | Responsibility |
|---|---|
| `ClientApp/src/entryDocumentImport.js` | React-free import mutex, latest-text append, abort fencing, retained Files/UUIDs, and create-once sequential attachment session. Remembers the actual entry before the first attachment await. |
| `ClientApp/src/EntryDocumentUpload.jsx` | Single picker, ordered status list, and per-composer hook. Memoizes the creation-plus-attachment callback supplied to the existing save action. |
| `ClientApp/src/App.jsx` | New Entry controlled textarea, character-limit feedback, recovery link, and editor freeze. Shared `ManagedForm` has optional submit disabling and recovery text; defaults preserve other forms. No nested forms. |
| Existing `factReview.js` and extraction wizard | Unchanged save → generation → review/recovery contract. Generation receives an entry only after all original PUT receipts are confirmed. |

APIs used:

- `POST /api/timelines/{timelineId}/document-imports`: multipart, exactly one `file`; returns Markdown/type/filename/content type/length, with no persistence.
- Existing `POST /api/timelines/{timelineId}/entries`: JSON source creation.
- `PUT /api/entries/{entryId}/documents/{documentId}`: multipart, exactly one `file`; the browser selects `crypto.randomUUID()` once per successfully imported original. Matching retries return the same artifact.

## Verification

From `dotnet/`, with the already installed tools (no dependency installation):

```bash
cd src/ProjectTimeline.UI.WebApi/ClientApp && /c/Users/biarunxa/AppData/Local/nvm/v24.19.0/node.exe --test src/*.test.js
```

```bash
cd src/ProjectTimeline.UI.WebApi/ClientApp && /c/Users/biarunxa/AppData/Local/nvm/v24.19.0/node.exe tests/entryDocumentImport.browser.mjs C:/Users/biarunxa/AppData/Local/npm-cache/_npx/9833c18b2d85bc59/node_modules/playwright/index.mjs 'C:/Program Files/Google/Chrome/Application/chrome.exe'
```

The browser harness runs the actual React App and textarea with offline API stubs, validates multipart requests and stable retry IDs, and checks generation ordering plus wizard handoff. Synthetic Word/PDF responses test frontend orchestration, **not conversion fidelity**; real-format and security coverage belongs to the existing backend converter/API tests. Live provider, relational concurrency, and end-to-end deployed storage are not exercised here.

Vite uses a strict isolated localhost port with `configFile:false`, `envDir:false`, and `envFile:false`. Cache and production build output go only to a fresh fixture-owned OS temporary root and are cleaned with fixture browser resources. No project environment/config import, install, `wwwroot` update, or backend suite is required by this frontend harness.
