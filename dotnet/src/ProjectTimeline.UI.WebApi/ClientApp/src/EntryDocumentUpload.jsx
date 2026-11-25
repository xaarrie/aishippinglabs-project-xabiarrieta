import React, { useId, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { api } from './api.js';
import { createEntrySaveAction } from './factReview.js';
import { createDocumentAttachmentSave, createDocumentImportDraft, MAX_ENTRY_CONTENT_LENGTH } from './entryDocumentImport.js';

const multipart = file => { const body = new FormData(); body.append('file', file); return body; };

/**
 * Keep the import draft, attachment receipts, and generation action together
 * for one mounted composer. Effects fence that lifetime; only user actions write.
 */
export function useEntryDocumentComposer({ timelineId, canWrite, factClient }) {
  const mounted = useRef(false), permission = useRef(canWrite), lifetime = useRef(null), locked = useRef(false);
  permission.current = canWrite;
  const submitted = useRef(null);
  const [draftState, setDraftState] = useState(null);
  const [attachmentState, setAttachmentState] = useState(null);
  const [saving, setSaving] = useState(false);
  const [generating, setGenerating] = useState(false);
  const [draft] = useState(() => createDocumentImportDraft({
    convert: (file, options) => api(`/api/timelines/${timelineId}/document-imports`, { ...options, method: 'POST', body: multipart(file) }),
    onChange: value => { if (mounted.current) setDraftState(value); }
  }));
  const [attachments] = useState(() => createDocumentAttachmentSave({
    create: (values, options) => api(`/api/timelines/${timelineId}/entries`, { ...options, method: 'POST', body: JSON.stringify({ ...values, status: 'Draft' }) }),
    attach: async (entryId, document, options) => {
      const receipt = await api(`/api/entries/${entryId}/documents/${document.id}`, { ...options, method: 'PUT', body: multipart(document.file) });
      if (receipt?.id !== document.id) throw new Error('Original upload receipt is uncertain');
    },
    getOriginals: () => draft.getSnapshot().originals,
    onChange: value => {
      if (value.entry || value.creationUncertain) draft.setEditable(false);
      if (mounted.current) setAttachmentState(value);
    }
  }));
  const [saveAction] = useState(() => createEntrySaveAction(factClient));
  const createWithDocuments = useMemo(() => options => attachments.run(submitted.current, options), [attachments]);
  useLayoutEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; draft.setEditable(false); lifetime.current?.abort(); };
  }, [draft]);
  useLayoutEffect(() => {
    const controller = new AbortController(); lifetime.current = controller;
    if (!canWrite) controller.abort();
    const saved = attachments.getSnapshot();
    draft.setEditable(canWrite && !locked.current && !saved.entry && !saved.creationUncertain);
    return () => { controller.abort(); draft.setEditable(false); };
  }, [canWrite, attachments, draft]);

  const state = draftState || draft.getSnapshot();
  const documents = attachmentState || attachments.getSnapshot();
  const oversize = state.content.length > MAX_ENTRY_CONTENT_LENGTH;
  const frozen = !!documents.entry || documents.creationUncertain || saving;
  const submit = async values => {
    // Guard programmatic submission as well as the visible disabled button.
    if (locked.current || !permission.current || lifetime.current?.signal.aborted) return;
    if (draft.getSnapshot().pending) throw new Error('Wait for the document import to finish, or cancel it before saving.');
    if (draft.getSnapshot().content.length > MAX_ENTRY_CONTENT_LENGTH) throw new Error('Content exceeds 20,000 characters. Edit it below the limit before saving.');
    if (attachments.getSnapshot().creationUncertain) throw new Error(attachments.getSnapshot().error);
    locked.current = true; setSaving(true); draft.setEditable(false);
    submitted.current = { ...values, content: draft.getSnapshot().content };
    const signal = lifetime.current.signal;
    try {
      const result = await saveAction.run(createWithDocuments, { signal, onSaved: () => { if (mounted.current) setGenerating(true); } });
      // createEntrySaveAction can return a cancelled receipt; never navigate on it.
      return !signal.aborted && mounted.current && permission.current ? result : undefined;
    } finally {
      locked.current = false;
      const saved = attachments.getSnapshot();
      if (mounted.current) {
        setSaving(false);
        draft.setEditable(permission.current && !saved.entry && !saved.creationUncertain);
      }
    }
  };
  return { draft, state, documents, saving, generating, frozen, oversize, submit,
    submitDisabled: state.pending || oversize || saving || !canWrite || documents.creationUncertain,
    importDisabled: frozen || !canWrite || state.pending };
}

/** Present document conversion and original-file status without submitting the entry. */
export default function EntryDocumentUpload({ editor }) {
  const id = useId();
  const { draft, state, documents, importDisabled } = editor;
  const status = document => documents.confirmedIds.includes(document.id) ? 'Original saved'
    : documents.activeDocumentId === document.id ? 'Saving original…'
    : documents.entry ? 'Original pending — retry saving documents' : 'Original retained in this draft — not saved yet';
  return <section className="entry-document-import" aria-label="Document import" aria-busy={state.pending}>
    <h2>Import a document</h2>
    <p id={`${id}-help`} className="muted">Append modern Word (.docx), PDF with extractable text, or plain text (including .md). One file at a time, at most 4 MiB (4,194,304 bytes). No OCR or legacy .doc. The server validates file contents.</p>
    <label htmlFor={id}>Import document<input id={id} type="file" disabled={importDisabled}
      accept=".docx,.pdf,.txt,.md,.markdown,.text,.csv,.log,.rst,.adoc,text/plain,text/markdown,application/pdf,application/vnd.openxmlformats-officedocument.wordprocessingml.document"
      aria-describedby={`${id}-help ${id}-status`} onChange={event => {
        const file = event.currentTarget.files?.[0];
        event.currentTarget.value = ''; // Same filename can be selected again, including after failure.
        void draft.importFile(file);
      }} /></label>
    <p id={`${id}-status`} role="status" className="request-feedback">{state.message || 'Import only appends editable text. Nothing is created, saved, or generated until you explicitly save the entry.'}</p>
    {state.pending && <button type="button" className="secondary" onClick={() => draft.cancel()}>Cancel import</button>}
    {state.error && <p role="alert" className="request-feedback request-error">{state.error}</p>}
    {state.originals.length > 0 && <><ol aria-label="Imported originals">{state.originals.map(document => <li key={document.id}><strong>{document.file.name}</strong><span>{status(document)}</span></li>)}</ol>
      <p className="muted">Original files are retained only on this page until confirmed saved. Keep this page open to retry pending documents. Leaving or reloading discards unsaved originals.</p></>}
  </section>;
}
