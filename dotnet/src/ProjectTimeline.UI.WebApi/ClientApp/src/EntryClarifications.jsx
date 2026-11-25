import React from 'react';
import { clarificationActions } from './entryClarifications.js';

/** Render current and historical questions using the parent dialog's existing session and drafts. */
export default function EntryClarifications({ view: current, session, canWrite, blocked = false, actions: suppliedActions }) {
  const state = current.state;
  const actions = suppliedActions ?? clarificationActions(current, canWrite && !blocked);
  const renderRow = row => <li key={row.id} data-clarification-id={row.id}>
    <h4>{row.question}</h4>
    <small>{row.binding} · Origin generation: {row.generationId} · Asked: {row.createdAtUtc}</small>
    {row.answer !== null ? <><p>Saved human answer (immutable)</p><blockquote className="entry-content">{row.answer}</blockquote><small>Answered by {row.answeredById} · {row.answeredAtUtc}</small></>
      : <p>No saved answer.</p>}
    {canWrite && row.binding === 'CurrentQuestion' && row.answer === null && <>
      <label htmlFor={`clarification-answer-${row.id}`}>Your answer: {row.question}</label>
      <textarea id={`clarification-answer-${row.id}`} maxLength={4000} disabled={!actions.answer(row)} value={current.drafts[row.id] ?? ''} onChange={event => session.draft(row.id, event.target.value)} />
      <button type="button" className="secondary" aria-label={`Save answer: ${row.question}`} disabled={!actions.answer(row) || !current.drafts[row.id]?.trim() || current.drafts[row.id].length > 4000} onClick={() => session.save(row.id)}>Save answer</button>
    </>}
  </li>;
  // Keep text that lost its writable question visible without presenting it as evidence.
  const retained = Object.entries(current.drafts).filter(([id]) => !state?.current.some(row => row.id === id && row.answer === null && row.binding === 'CurrentQuestion'));
  return <section className="card" aria-label="Entry extraction clarifications" aria-busy={current.busy || current.loading}>
    <h3>Entry extraction clarifications</h3>
    <p>Questions about missing source information are separate from reconciliation questions. Answer in your own words. Saving an answer does not run a model or change the original saved source.</p>
    {!canWrite && <p role="status">Read-only clarification access.</p>}
    {blocked && <p role="status">Clarification writes are paused while source changes or another request is active. Drafts are retained.</p>}
    {state?.refreshRequired && <p role="alert">Source proof requires refresh. Answers and extraction are disabled.</p>}
    {state && <>
      <p role="status">Extraction: {state.lifecycleState} · Current generation: {state.generationId ?? 'None'}</p>
      <section aria-label="Current extraction questions and answers"><h4>Current questions and carried answers</h4>
        {state.current.length ? <ul>{state.current.map(renderRow)}</ul> : <p>No current extraction clarifications.</p>}
      </section>
      <section aria-label="Extraction clarification history"><h4>Clarification history (read-only)</h4>
        {state.history.length ? <ul>{state.history.map(renderRow)}</ul> : <p>No historical clarifications in this view.</p>}
        {state.truncated && <p role="status">History is truncated to the newest 100 rows. Older answers may not be shown.</p>}
      </section>
    </>}
    {retained.length > 0 && <section aria-label="Retained unsaved clarification drafts"><h4>Retained unsaved drafts (not evidence)</h4><p>These drafts were not confirmed saved for the current questions. Inspect before using them again.</p><ul>{retained.map(([id, answer]) => <li key={id}>{id}<blockquote className="entry-content">{answer}</blockquote></li>)}</ul></section>}
    <p className="muted">Partial answers can be saved without generating. Save and continue in this dialog resumes only after all required answers are persisted and the server confirms readiness. New candidates still require reconciliation and explicit acceptance.</p>
  </section>;
}
