/** Maximum input size for one document conversion, in bytes. */
export const MAX_DOCUMENT_BYTES = 4 * 1024 * 1024;

/** Entry save limit in UTF-16 code units; this does not truncate the import preview. */
export const MAX_ENTRY_CONTENT_LENGTH = 20_000;

/** Append converted Markdown as literal text, adding a blank line between nonempty sources. */
export function appendDocumentMarkdown(content, markdown) {
  return markdown ? `${content}${content ? '\n\n' : ''}${markdown}` : content;
}

function importError(error) {
  if (error?.status === 413) return 'The document exceeds the 4 MiB upload or processing limit.';
  if (error?.status === 400 || error?.status === 415) return 'The document is empty, unreadable, unsupported, or does not match its extension. Use modern Word (.docx), a text PDF, or plain text.';
  if (error?.status === 401 || error?.status === 403) return 'Document import requires write access. Verify your sign-in and project permissions.';
  return 'Document conversion failed. Your text and imported originals are unchanged. Try again explicitly.';
}

/**
 * Own the editable source and original files for a new entry.
 * Cancelling invalidates the receipt but keeps the lock until conversion settles,
 * including when the transport ignores abort.
 */
export function createDocumentImportDraft({ convert, onChange = () => {}, makeId = () => crypto.randomUUID() }) {
  let state = { content: '', originals: [], pending: false, error: '', message: '' };
  let request = null, editable = true, disposed = false;
  const publish = patch => { state = { ...state, ...patch }; if (!disposed) onChange(state); };
  const cancel = () => {
    if (!request) return;
    request.abort();
    publish({ error: '', message: 'Import cancelled. Your text and originals are unchanged.' });
  };
  return {
    getSnapshot: () => state,
    setContent(content) { if (editable && !disposed) publish({ content }); },
    setEditable(value) { editable = value; if (!value && request && !request.signal.aborted) cancel(); },
    cancel,
    dispose() { cancel(); disposed = true; editable = false; },
    async importFile(file) {
      if (!file || request || !editable || disposed) return false;
      if (!Number.isFinite(file.size) || file.size < 1 || file.size > MAX_DOCUMENT_BYTES) {
        publish({ error: file.size > MAX_DOCUMENT_BYTES ? 'Choose one document of at most 4 MiB (4,194,304 bytes).' : 'Choose a non-empty document.', message: '' });
        return false;
      }
      const current = new AbortController(); request = current;
      publish({ pending: true, error: '', message: 'Converting document. You can keep typing.' });
      try {
        const result = await convert(file, { signal: current.signal });
        if (current.signal.aborted || disposed || !editable) return false;
        if (typeof result?.markdown !== 'string' || !result.markdown.length || !['Text', 'Docx', 'Pdf'].includes(result.documentType)) throw new Error('Invalid conversion receipt');
        // Append to the latest draft, not the text that existed when conversion began.
        const id = makeId();
        publish({ content: appendDocumentMarkdown(state.content, result.markdown),
          originals: [...state.originals, { id, file }], message: `Imported ${file.name}. Original retained in this draft until you save.` });
        return true;
      } catch (error) {
        if (!current.signal.aborted && !disposed && editable) publish({ error: importError(error), message: '' });
        return false;
      } finally {
        request = null;
        publish({ pending: false });
      }
    }
  };
}

const cancelled = () => new Error('Save cancelled. No further documents or generation were requested.');
const uncertainCreation = 'Entry creation outcome is uncertain. Check the project timeline before starting another entry; creation cannot safely be retried here. Your draft is retained.';

/**
 * Create an entry once and confirm its original files before returning it to the
 * generation workflow. Pin the File objects and IDs so an attachment retry can
 * reuse the saved entry and skip already-confirmed uploads.
 */
export function createDocumentAttachmentSave({ create, attach, getOriginals, onChange = () => {} }) {
  let state = { entry: null, pending: false, confirmedIds: [], activeDocumentId: null, creationUncertain: false, error: '' };
  let locked = false, handedOff = false, originals = null;
  const publish = patch => { state = { ...state, ...patch }; onChange(state); };
  return {
    getSnapshot: () => state,
    async run(values, { signal } = {}) {
      if (locked) throw new Error('A save is already in progress.');
      if (state.creationUncertain) throw new Error(uncertainCreation);
      if (handedOff) throw new Error('Entry already saved. Open the saved entry to continue.');
      if (signal?.aborted) throw cancelled();
      locked = true; publish({ pending: true, error: '' });
      try {
        if (!state.entry) {
          // Snapshot once per definitive create attempt, never rebuild after a receipt.
          originals = [...getOriginals()];
          let entry;
          try {
            entry = await create(values, { signal });
            if (!entry?.id) throw new Error('Missing creation receipt');
          } catch (error) {
            // Only a definitive client rejection allows another non-idempotent POST.
            const rejected = !signal?.aborted && [400, 401, 403, 404, 409, 413, 415, 422].includes(error?.status);
            if (!rejected) { publish({ creationUncertain: true }); throw new Error(uncertainCreation); }
            throw new Error('Entry creation was rejected. Verify your values and write access, then retry explicitly.');
          }
          publish({ entry });
        }
        if (signal?.aborted) throw cancelled();
        for (const document of originals) {
          if (state.confirmedIds.includes(document.id)) continue;
          if (signal?.aborted) throw cancelled();
          publish({ activeDocumentId: document.id });
          try {
            await attach(state.entry.id, document, { signal });
          } catch (error) {
            if (signal?.aborted) throw cancelled();
            const conflict = error?.status === 409 ? ' A document identifier conflicts with the server; contact an administrator if retry still conflicts.' : '';
            throw new Error(`Entry saved, but original documents are pending. Retry saving documents here; confirmed originals will not be uploaded again.${conflict}`);
          }
          // An aborted receipt is uncertain: retry the same UUID, not a new one.
          if (signal?.aborted) throw cancelled();
          publish({ confirmedIds: [...state.confirmedIds, document.id], activeDocumentId: null });
        }
        if (signal?.aborted) throw cancelled();
        handedOff = true;
        return state.entry;
      } catch (error) { publish({ error: error.message }); throw error; }
      finally { locked = false; publish({ pending: false, activeDocumentId: null }); }
    }
  };
}
