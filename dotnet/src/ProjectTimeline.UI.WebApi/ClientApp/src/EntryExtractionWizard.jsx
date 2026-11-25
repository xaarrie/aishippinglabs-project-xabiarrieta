import React, { useEffect, useId, useRef, useState } from 'react';
import { api } from './api.js';
import EntryClarifications from './EntryClarifications.jsx';
import { createClarificationClient } from './entryClarifications.js';
import { createFactReviewClient, currentCandidateContinuation, currentExtractionFeedback, currentFactGeneration, factGenerationMatchesSource, factReviewActions } from './factReview.js';
import { createExtractionWizardSession, extractionWizardActions, handleExtractionWizardTab } from './entryExtractionWizard.js';

const clients = { facts: createFactReviewClient(api), clarifications: createClarificationClient(api) };
const candidateLabel = count => `${count} unsupported candidate${count === 1 ? '' : 's'}`;
/** Show each candidate's claimed citation separately from its verified source evidence. */
function CandidateFindings({ label, findings, unsupported = false }) {
  return <section aria-label={label}><h4>{label}</h4>
    <ul>{findings.map(finding => <li key={finding.candidateIndex} data-candidate-index={finding.candidateIndex}>
      <strong>{finding.claim}</strong>
      {typeof finding.entityKey === 'string' && finding.entityKey && <p>Entity: {finding.entityKey} {finding.entityType}</p>}
      {unsupported && <p>Reasons: {finding.issues.join(', ')}</p>}
      <p>Claimed citation (not verified evidence)</p><blockquote>{finding.claimedSourceQuote}</blockquote>
      <p>Canonical source/answer evidence</p>
      {finding.evidence.map((evidence, index) => <div key={index}><small>{evidence.sourceKind}: {evidence.source}</small><blockquote>{evidence.text}</blockquote></div>)}
      {!finding.evidence.length && <p>No canonical source/answer evidence attached.</p>}
    </li>)}</ul>
  </section>;
}
/**
 * Present one entry's extraction session in a native dialog. Opening is read-only;
 * model requests require explicit actions and continue if the dialog closes.
 */
export default function EntryExtractionWizard({ entryId, facts, canWrite, dirty = false, blocked = false,
  initialOpen = false, editSourceHref, onEditSource, onFacts, onActiveChange, onContinue }) {
  const [, setView] = useState(null);
  const dialog = useRef(null), opener = useRef(null), openButton = useRef(null), callbacks = useRef({});
  const cancelDiscard = useRef(null), discardButton = useRef(null), previousConfirmation = useRef(null);
  // A stable session can call the latest parent callbacks without being recreated.
  callbacks.current = { onFacts, onActiveChange, onContinue };
  const titleId = useId(), helpId = useId();
  const [session] = useState(() => createExtractionWizardSession(clients, { entryId, onChange: setView,
    onFacts: value => callbacks.current.onFacts?.(value), onActiveChange: value => callbacks.current.onActiveChange?.(value) }));
  const allowed = canWrite && !dirty && !blocked;
  session.permissions(allowed, blocked, facts);
  const current = session.snapshot();
  const actions = extractionWizardActions(current, allowed);
  const sourceActions = factReviewActions(facts, { canWrite, dirty, blocked, busy: current.busy || current.loading });
  useEffect(() => {
    if (initialOpen) session.open(); // Creation already generated; this is GET-only, even for an uncertain receipt.
    return () => session.dispose();
  }, [session]);
  useEffect(() => {
    if (current.open && !dialog.current.open) {
      opener.current = document.activeElement;
      dialog.current.showModal();
    } else if (!current.open && dialog.current.open) dialog.current.close();
  }, [current.open]);
  useEffect(() => {
    if (current.discardConfirmation) cancelDiscard.current?.focus();
    else if (previousConfirmation.current && current.open) {
      (discardButton.current ?? dialog.current?.querySelector('button'))?.focus();
    }
    previousConfirmation.current = current.discardConfirmation;
  }, [current.discardConfirmation, current.open]);
  const close = (continueToReview = false) => {
    session.close(); dialog.current.close();
    const target = opener.current?.isConnected && opener.current !== document.body ? opener.current : openButton.current;
    target?.focus();
    if (continueToReview) callbacks.current.onContinue?.();
  };
  const generated = factGenerationMatchesSource(current.facts) && ['Pending', 'Empty'].includes(current.facts.lifecycleState)
    && current.state?.generationId === current.facts.generationId && !current.state.refreshRequired
    ? currentFactGeneration(current.facts) : null;
  const feedback = currentExtractionFeedback(current.facts);
  const continuation = currentCandidateContinuation(current.facts);
  const confirmation = current.discardConfirmation;
  return <section aria-label="Entry extraction">
    <div className="action-bar">
      <button type="button" className="primary" disabled={!(sourceActions.generate || sourceActions.regenerate) || current.conflict}
        onClick={() => session.start(sourceActions.generate ? 'generate' : 'regenerate', facts)}>Extract (model run)</button>
      <button ref={openButton} type="button" className="secondary" onClick={() => session.open()}>Open extraction</button>
    </div>
    <p className="muted">Extract runs a model and may incur billing. Open extraction only refreshes saved progress.</p>
    {current.busy && !current.open && <p role="status">Extraction request is still processing. Reopen to inspect; closing does not cancel a model run.</p>}
    <dialog ref={dialog} className="extraction-dialog" aria-labelledby={titleId} aria-describedby={helpId}
      tabIndex={-1} onKeyDown={handleExtractionWizardTab}
      onCancel={event => { event.preventDefault(); close(); }} onClose={() => { if (!dialog.current.open && session.snapshot().open) close(); }}>
      <header className="action-bar"><h2 id={titleId}>Entry extraction</h2><button type="button" className="secondary" autoFocus onClick={() => close()}>Close extraction</button></header>
      <p id={helpId}>Extract and Save and continue may incur model cost. Saving partial answers is free of model runs. Closing does not cancel processing. Reopening never starts or repeats a model request.</p>
      {dirty && <p role="status">Save or discard source changes first. Answers are retained.</p>}
      {current.loading && <p role="status">Refreshing server progress...</p>}
      {current.busy && <p role="status">Processing your explicit request. You can safely close this dialog.</p>}
      {current.facts && <><p role="status">Extraction: {current.facts.lifecycleState}</p>
        <details><summary>Saved source for extraction</summary><h3>{current.facts.source.title}</h3><pre className="entry-content">{current.facts.source.content}</pre></details>
      </>}
      {current.error && <p role="alert">{current.error}</p>}
      {current.message && <p role="status">{current.message}</p>}
      {feedback && <section aria-label="Verification feedback"><h3>Verification feedback (not evidence)</h3>
        <p>{feedback.unsupportedCount} of {feedback.candidateCount} candidates flagged. Findings: {feedback.issues.join(', ') || 'None'}.</p>
      </section>}
      {continuation && <section aria-label="Candidate verification review"><h3>Candidate verification review (nothing accepted)</h3>
        <p>{`${continuation.kept.length} candidates kept pending review; ${candidateLabel(continuation.unsupported.length)} to discard.`}</p>
        <CandidateFindings label="Supported candidates kept pending review" findings={continuation.kept} />
        <CandidateFindings label="Unsupported candidates to discard" findings={continuation.unsupported} unsupported />
        {!continuation.kept.length && <p role="status">Discarding all unsupported candidates will produce an Empty generation with 0 kept candidates. The source is not deleted.</p>}
        <p>Only unsupported candidates will be discarded. The original rejected feedback remains in immutable history. No model run, regeneration, reconciliation or activation is requested.</p>
        {actions.discardUnsupported && !confirmation && <button ref={discardButton} type="button" className="primary" onClick={() => session.requestDiscard()}>
          {`Discard ${candidateLabel(continuation.unsupported.length)} and continue`}</button>}
        {confirmation && actions.discardUnsupported && <section aria-label="Confirm candidate discard"><h4>Confirm candidate discard</h4>
          <p>{`Discard ${candidateLabel(confirmation.unsupportedCount)} and keep ${confirmation.keptCount} pending review?`}</p>
          <p>Generation: {confirmation.generationId}. This does not delete the source or accept facts.</p>
          <div className="action-bar">
            <button ref={cancelDiscard} type="button" className="secondary" onClick={() => session.cancelDiscard()}>Cancel discard</button>
            <button type="button" className="primary" onClick={() => session.discardUnsupported()}>{`Confirm discard of ${candidateLabel(confirmation.unsupportedCount)}`}</button>
          </div>
        </section>}
      </section>}
      {current.facts?.lifecycleState === 'NeedsCorrection' && !continuation && <p role="status">Semantic verification rejected this generation. Refresh to inspect current feedback, edit the source or explicitly regenerate with feedback. Nothing runs automatically.</p>}
      {['Loading', 'Retry', 'Failed'].includes(current.facts?.lifecycleState) && <p role="status">No automatic refresh or retry. Wait for the current request to finish, then use Refresh server state or reopen to inspect saved progress before explicitly retrying extraction.</p>}
      {current.state && <EntryClarifications view={current} session={session} canWrite={allowed} blocked={!actions.edit}
        actions={actions} />}
      {generated && <section aria-label="Extraction results"><h3>Extraction results (not acceptance)</h3>
        {(current.facts?.pendingFacts?.length || current.facts?.facts?.length)
          ? <p>{generated.additions.length} candidates generated. Saved facts are shown in the reconciliation review.</p>
          : <ul>{generated.additions.map((fact, index) => <li key={index}><strong>{fact.claim}</strong><blockquote>{fact.sourceQuote}</blockquote><small>Evidence: {fact.sourceKind}</small></li>)}</ul>}
        {!generated.additions.length && <p>No candidates in this completed generation.</p>}
        <p>Continue to the existing review to reconcile and explicitly accept. Continuing does not run reconciliation or activate facts.</p>
      </section>}
      <div className="action-bar">
        <button type="button" className="secondary" disabled={current.busy || current.loading} onClick={() => session.refresh(true)}>Refresh server state</button>
        {actions.generate && <button type="button" onClick={() => session.start('generate')}>Extract (model run)</button>}
        {actions.regenerate && <button type="button" onClick={() => session.start('regenerate')}>Regenerate (model run)</button>}
        {current.facts?.lifecycleState === 'AwaitingClarification' && <button type="button" className="primary" disabled={!actions.saveAndContinue} onClick={() => session.saveAndContinue()}>Save and continue</button>}
        {actions.edit && !current.busy && !current.loading && (editSourceHref ? <a className="secondary" href={editSourceHref} onClick={() => close()}>Edit source</a>
          : onEditSource && <button type="button" className="secondary" disabled={current.busy} onClick={() => { close(); onEditSource(); }}>Edit source</button>)}
        <button type="button" className="primary" disabled={!actions.continue} onClick={() => close(true)}>Continue to reconciliation</button>
      </div>
    </dialog>
  </section>;
}
