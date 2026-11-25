import React, { useEffect, useRef, useState } from 'react';
import { api } from './api.js';
import './factStates.css';
import { canAcceptFactProposal, canAcceptCurrentFactProposal, canClarifyPersistedFact, canReconcilePersistedFact, validFactReconciliationResult, validFactExplanation, validClarificationResult, createFactReviewClient, createFactRequestFence, createFactRefreshQueue, currentFactGeneration, currentFactReconciliation, currentExtractionFeedback, currentPersistedDrafts, savedFactSource, entryMatchesFactSource, factGenerationMatchesSource, factReviewActions, factReviewError, factInvalidationText, proposalInvalidationText } from './factReview.js';

const client = createFactReviewClient(api);
// Labels describe the next safe action; actual eligibility is computed from saved state.
const lifecycleText = {
  NotGenerated: 'Not generated. Save or explicitly generate pending candidates.',
  Loading: 'Generation in progress. Candidates are not active facts. No automatic refresh; use Refresh fact state to check saved progress.',
  Retry: 'Generation is waiting for retry/backoff. No automatic refresh; use Refresh fact state and inspect before explicitly retrying.',
  AwaitingClarification: 'Extraction is waiting for entry clarification answers. Open extraction to save answers and explicitly continue.',
  NeedsCorrection: 'Semantic verification rejected this generation. No automatic correction or retry will run. Explicitly regenerate to use feedback, or edit the source first.',
  Failed: 'Generation failed. The saved entry is retained; explicitly regenerate to try again.',
  Empty: 'Generation completed with no candidates. Nothing has been activated. Reconcile explicitly even for empty evidence.',
  Pending: 'Pending candidates or unresolved facts. Check the current saved facts and reconcile explicitly.',
  Reconciled: 'Reconciliation accepted. Source editing is locked, including empty accepted evidence. Corrections require a new entry.'
};

/**
 * Review persisted entry facts and conflict explanations for the saved source.
 * Keep legacy proposals available when there are no persisted facts, and let
 * the sibling extraction dialog block overlapping writes without losing drafts.
 */
export default function FactReview({ entry, canWrite, dirty = false, displayDirty = dirty, blocked = false, onActiveChange = () => {}, onStateChange = () => {}, onRefreshClarifications = () => {}, refreshKey = 0 }) {
  const [state, setState] = useState(null);
  const originalExtraction = useRef(null);
  const factOrder = useRef({ identity: null, ids: [] });
  const [proposal, setProposal] = useState(null);
  // Local snapshots keep their original proposal/question identity, never an index alone.
  const [drafts, setDrafts] = useState([]);
  const [clarificationDrafts, setClarificationDrafts] = useState([]);
  const [clarificationMessage, setClarificationMessage] = useState('');
  const applied = useRef({ count: 0, state: null });
  const [busy, setBusy] = useState(false);
  const [reconcilingFactId, setReconcilingFactId] = useState(null);
  const [error, setError] = useState('');
  const [conflict, setConflict] = useState(false);
  useEffect(() => {
    if (originalExtraction.current?.open) {
      originalExtraction.current.close();
      document.querySelector('section[aria-label="Fact review"]')?.focus();
    }
  }, [entry.id, entry.title, entry.content, state?.generationId, state?.source?.fingerprint, state?.refreshRequired, displayDirty, conflict]);
  const lock = useRef(false), reads = useRef(null), externallyBlocked = useRef(blocked);
  externallyBlocked.current = blocked;
  const live = useRef(null);
  live.current = { entry, canWrite, dirty, blocked };
  const [fence] = useState(createFactRequestFence);
  const callbacks = useRef({ onActiveChange, onStateChange, onRefreshClarifications });
  callbacks.current = { onActiveChange, onStateChange, onRefreshClarifications };

  const applyState = response => {
    const value = savedFactSource(response, entry.id) ? response : { ...response, source: null, refreshRequired: true };
    applied.current = { count: applied.current.count + 1, state: value };
    setState(value); callbacks.current.onStateChange(value);
    const next = currentFactReconciliation(value);
    setProposal(next);
  };
  const refresh = (explicit = false) => reads.current?.refresh(explicit);
  useEffect(() => {
    lock.current = false; setBusy(false); setReconcilingFactId(null); setState(null); setProposal(null); setDrafts([]); setClarificationDrafts([]);
    setError(''); setConflict(false); setClarificationMessage('');
    const queue = createFactRefreshQueue({
      read: signal => client.read(entry.id, { signal }), onValue: applyState,
      onExplicit: () => { setError(''); setConflict(false); callbacks.current.onRefreshClarifications(); },
      onError: e => { setError(factReviewError(e)); setConflict(true); }
    });
    reads.current = queue;
    queue.hold(externallyBlocked.current); queue.refresh();
    // Dirty drafts change action guards, not request lifetime or write ownership.
    return () => { queue.cancel(); fence.cancel(); callbacks.current.onActiveChange(false); };
  }, [entry.id]);

  useEffect(() => { reads.current?.hold(blocked || lock.current); }, [blocked]);
  useEffect(() => {
    if (refreshKey) refresh();
    // Optional read-only invalidation; do not remount or reset proposal drafts.
  }, [refreshKey]);

  const activeDrafts = drafts.filter(draft => draft.proposalId === proposal?.proposalId
    && draft.generationId === state?.generationId && draft.sourceFingerprint === state?.source?.fingerprint
    && draft.question === proposal?.questions[draft.questionIndex]?.question
    && proposal.questions[draft.questionIndex].answer == null);
  const answers = Object.fromEntries(activeDrafts.map(draft => [draft.questionIndex, draft.answer]));
  const retainedDrafts = drafts.filter(draft => !activeDrafts.includes(draft));
  const actions = factReviewActions(state, { canWrite, dirty, busy, blocked, conflict });
  const persistedFactsExist = !!(state?.facts?.length || state?.pendingFacts?.length);
  const eligibleDraft = state?.pendingFacts?.some(fact => canReconcilePersistedFact(state, entry, fact, { canWrite, dirty, busy, blocked, conflict }));
  // Each per-fact receipt needs a matching readback before advancing to another draft.
  const reconcileDrafts = async () => {
    if (lock.current || !eligibleDraft) return;
    const request = fence.begin(), queue = reads.current, generationId = state.generationId, fingerprint = state.source.fingerprint;
    const attempted = new Set(); let current = state;
    lock.current = true; queue.hold(true); setBusy(true); callbacks.current.onActiveChange(true); setError('');
    try {
      while (fence.isCurrent(request)) {
        const now = live.current;
        if (!now.canWrite || now.dirty || now.blocked || !entryMatchesFactSource(now.entry, current.source)
          || current.generationId !== generationId || current.source?.fingerprint !== fingerprint || !factGenerationMatchesSource(current)) throw new Error('Stale state');
        const next = current.pendingFacts?.find(fact => !attempted.has(fact.id)
          && canReconcilePersistedFact(current, now.entry, fact, { canWrite: now.canWrite }));
        if (!next) break;
        attempted.add(next.id);
        setReconcilingFactId(next.id);
        const result = await client.reconcileFact(entry.id, next.id, { signal: request.signal });
        if (!fence.isCurrent(request)) return;
        if (!validFactReconciliationResult(result, next.id)) throw new Error('Unconfirmed receipt');
        const fresh = await client.read(entry.id, { signal: request.signal });
        if (!fence.isCurrent(request)) return;
        const source = savedFactSource(fresh, entry.id);
        if (!source || fresh.refreshRequired || fresh.generationId !== generationId || source.fingerprint !== fingerprint
          || !factGenerationMatchesSource(fresh) || !Array.isArray(fresh.pendingFacts) || !Array.isArray(fresh.facts)) throw new Error('Stale read');
        const observed = result.status === 'Conflict' ? fresh.pendingFacts.find(fact => fact.id === next.id)
          : fresh.facts.find(fact => fact.id === next.id);
        if (observed?.status !== result.status || fresh.pendingFacts.some(fact => fact.id === next.id && fact.status === 'Draft')) throw new Error('Unconfirmed read');
        current = fresh; applyState(fresh); setReconcilingFactId(null);
        if (fresh.lifecycleState === 'Reconciled') break;
      }
      setConflict(false);
    } catch (e) {
      if (fence.isCurrent(request)) { setError('Reconciliation stopped. Refresh fact state before deciding whether to try again; no request is replayed automatically.'); setConflict(true); }
    } finally {
      if (fence.isCurrent(request)) {
        setReconcilingFactId(null);
        queue.hold(false); await queue.refresh();
        if (fence.isCurrent(request)) {
          lock.current = false; setBusy(false); callbacks.current.onActiveChange(false);
          queue.hold(externallyBlocked.current); callbacks.current.onRefreshClarifications();
        }
      }
    }
  };
  const run = async action => {
    if (!['reconcile', 'answers', 'accept'].includes(action) || lock.current || !canWrite || dirty || blocked) return;
    if (action === 'accept' ? !actions.reconcile || !canAcceptCurrentFactProposal(state, proposal)
      : action === 'answers' ? !actions.reconcile || proposal?.state !== 'Pending'
      : !actions[action]) return;
    const request = fence.begin(), signal = request.signal, queue = reads.current;
    lock.current = true; queue.hold(true); setBusy(true); callbacks.current.onActiveChange(true); setError('');
    try {
      let result;
      if (action === 'accept') result = await client.accept(entry.id, proposal.proposalId, { signal });
      else {
        const indexedAnswers = Object.entries(answers).filter(([, value]) => value.trim()).map(([index, answer]) => ({ questionIndex: Number(index), answer }));
        result = await client.plan(entry.id, action === 'answers' ? proposal.proposalId : null, action === 'answers' ? indexedAnswers : [], { signal });
      }
      if (!fence.isCurrent(request)) return;
      setProposal(result); setConflict(false);
      // Only a confirmed answer submission consumes its sent snapshots. A new
      // plan (including uncertain success) must retain text it never submitted.
      if (action === 'answers') setDrafts(current => current.filter(draft => !activeDrafts.includes(draft) || !draft.answer.trim()));
      // Acceptance must lock the editor even if the following refresh fails.
      if (action === 'accept') applyState({ ...state, lifecycleState: 'Reconciled', canEdit: false, canGenerate: false, canRegenerate: false, proposals: [result] });
    } catch (e) {
      if (fence.isCurrent(request)) { setError(factReviewError(e)); setConflict(true); }
    } finally {
      if (fence.isCurrent(request)) {
        // Recover successful AND uncertain writes once with GET, never replay.
        queue.hold(false); await queue.refresh();
        if (fence.isCurrent(request)) {
          lock.current = false; setBusy(false); callbacks.current.onActiveChange(false);
          queue.hold(externallyBlocked.current);
          callbacks.current.onRefreshClarifications();
        }
      }
    }
  };
  const clarify = async fact => {
    const flags = { canWrite, dirty, busy, blocked, conflict };
    const draft = clarificationDrafts.find(item => item.factId === fact.id && item.fingerprint === state?.source?.fingerprint);
    if (lock.current || !canClarifyPersistedFact(state, entry, fact, flags) || !validFactExplanation(draft?.text)) return;
    const request = fence.begin(), queue = reads.current, before = applied.current.count;
    let confirmed = false;
    lock.current = true; queue.hold(true); setBusy(true); callbacks.current.onActiveChange(true); setError(''); setClarificationMessage('');
    try {
      const result = await client.clarify(entry.id, fact.id, draft.text, { signal: request.signal });
      if (!fence.isCurrent(request)) return;
      if (!validClarificationResult(result, fact.id)) throw new Error('Unconfirmed result');
      confirmed = true; setConflict(false);
      setClarificationMessage(!result.changed ? 'Clarification audited; the fact and its revision are unchanged.'
        : result.status === 'Accepted' ? 'Clarification saved; the fact was accepted.' : 'Clarification saved; the fact remains in conflict.');
    } catch (e) {
      if (fence.isCurrent(request)) {
        setError('No clarification result was confirmed. Refresh fact state before deciding whether to try again; your explanation is retained.');
        setConflict(true);
      }
    } finally {
      if (fence.isCurrent(request)) {
        queue.hold(false); await queue.refresh();
        if (fence.isCurrent(request)) {
          if (confirmed && applied.current.count > before && !applied.current.state?.refreshRequired
            && applied.current.state?.source?.fingerprint === draft.fingerprint)
            setClarificationDrafts(current => current.filter(item => item !== draft));
          lock.current = false; setBusy(false); callbacks.current.onActiveChange(false);
          queue.hold(externallyBlocked.current); callbacks.current.onRefreshClarifications();
        }
      }
    }
  };
  const source = savedFactSource(state, entry.id);
  // Completion can update the saved entry status before the parent entry refreshes.
  // This is a display-only allowance: source content and all mutation guards remain unchanged.
  const displaySourceMatches = entryMatchesFactSource(entry, source)
    || (state?.lifecycleState === 'Reconciled' && entryMatchesFactSource({ ...entry, status: source?.status }, source));
  const persistedDrafts = !displayDirty && (!blocked || busy) && !conflict && displaySourceMatches
    ? currentPersistedDrafts(state, entry.id) : null;
  // Cache identity/order only: every displayed value comes from the latest authoritative read.
  const identity = !source ? null : JSON.stringify([entry.id, source?.fingerprint, state?.generationId]);
  const currentFacts = new Map(persistedDrafts === null ? [] : [
    ...(state?.facts || []).map(fact => [fact.id, fact]),
    ...(persistedDrafts || []).map(fact => [fact.id, fact])
  ]);
  if (factOrder.current.identity !== identity) factOrder.current = { identity, ids: [] };
  const ids = persistedDrafts === null ? factOrder.current.ids : factOrder.current.ids.filter(id => currentFacts.has(id));
  const known = new Set(ids);
  for (const id of currentFacts.keys()) if (!known.has(id)) ids.push(id);
  factOrder.current.ids = ids;
  const displayedFacts = persistedDrafts === null ? [] : ids.map(id => currentFacts.get(id));
  const generated = factGenerationMatchesSource(state) ? currentFactGeneration(state) : null;
  const previewMatchesSource = source && !state.refreshRequired && proposal?.sourceFingerprint === source.fingerprint;
  const feedback = currentExtractionFeedback(state);
  return <section className="card" aria-label="Fact review" aria-busy={busy} tabIndex={-1}>
    <h3>Review entry facts</h3>
    <p>Generated candidates are not active facts. Explicitly reconcile current persisted drafts one at a time; conflicts need clarification. Older proposal workflows remain available when no persisted facts exist. Original title and content are never rewritten by fact review.</p>
    <details><summary>Original saved source</summary>{source ? <><h4>{source.title}</h4><pre className="entry-content">{source.content}</pre><small>Source identity: {source.fingerprint}</small></> : <p>Loading authoritative saved source...</p>}</details>
    {dirty && <p role="status">Save or discard editor changes before reviewing the saved source. Your unsaved draft is retained.</p>}
    {!canWrite && <p role="status">Read-only fact access.</p>}
    {busy && <p role="status">Processing fact request. No new acceptance is implied.</p>}
    {!state && <p role="status">Loading fact lifecycle and source permissions...</p>}
    {state?.refreshRequired && <p role="alert">Saved source or fact evidence changed during the read. Refresh before reconciling.</p>}
    {state && !state.refreshRequired && state.generationId && ['Pending', 'Empty'].includes(state.lifecycleState) && !generated && <p role="alert">Current generation does not match the saved source identity. Refresh fact state before reconciling.</p>}
    {state && <p role="status"><strong>{state.lifecycleState}</strong>: {lifecycleText[state.lifecycleState] || 'Unknown state. Refresh before taking action.'}</p>}
    {feedback && <section aria-label="Current extraction feedback"><h4>Verification feedback (not evidence)</h4>
      <p>{feedback.unsupportedCount} of {feedback.candidateCount} candidates were unsupported or flagged. Questions: {feedback.questionCount}.</p>
      <p>Findings: {feedback.issues.join(', ') || 'No issue flags'}. Model scores are not acceptance thresholds.</p>
      <p>{feedback.disposition === 'Rejected' ? 'Open extraction to explicitly regenerate with predecessor feedback. Nothing runs automatically.' : 'Open extraction to save genuine missing-information answers, then explicitly continue.'}</p>
    </section>}
    <div className="action-bar">
      <button type="button" className="secondary" disabled={persistedFactsExist ? !eligibleDraft : !actions.reconcile}
        onClick={() => persistedFactsExist ? reconcileDrafts() : run('reconcile')}>Reconcile current generation</button>
      <button type="button" className="secondary" disabled={busy} onClick={() => refresh(true)}>Refresh fact state</button>
    </div>
    <p className="muted">Generation and reconciliation may incur model billing. Regeneration supersedes the current draft; it never activates facts.</p>
    {error && <p role="alert" className="request-feedback request-error">{error}</p>}
    {clarificationMessage && <p role="status">{clarificationMessage}</p>}
    {displayedFacts.length > 0 && <section aria-label="Entry facts">
      <h4>Facts and current state</h4>
      <ul>{displayedFacts.map(fact => <li key={fact.id} className="fact-state-row" data-fact-id={fact.id}
        data-fact-state={fact.valid === false ? 'Invalidated' : fact.status} aria-current={reconcilingFactId === fact.id ? 'step' : undefined}>
        <p role={reconcilingFactId === fact.id ? "status" : undefined} className="fact-evaluating" aria-hidden={reconcilingFactId !== fact.id}>{reconcilingFactId === fact.id ? "Reconciling…" : " "}</p>
        <strong>{fact.valid === false ? 'Invalidated' : fact.status || 'Unknown'}: {fact.claim}</strong>
        {fact.valid === false && <p>{factInvalidationText(fact, state.facts)}</p>}<blockquote>{fact.sourceQuote}</blockquote><small>Source: {fact.sourceKind}</small>
        {fact.status === 'Conflict' && fact.relatedFacts && <div hidden={busy}>
          {fact.conflictReason && <p>Conflict reason: {fact.conflictReason}</p>}
          {fact.relatedFactsState === 'incomplete' && <p role="status">Related facts are incomplete; this list is not exhaustive.</p>}
          {fact.relatedFactsState === 'unavailable' && <p role="status">Related facts or their completeness are unavailable.</p>}
          {fact.relatedFactsState === 'complete' && fact.relatedFacts.length === 0 && <p>No related facts supplied.</p>}
          {fact.relatedFacts.length > 0 && <ul aria-label="Related facts">{fact.relatedFacts.map(related => <li key={related.id}>
            Entry {related.entryNumber} ({related.entryId}), fact {related.id}: {related.claim}
          </li>)}</ul>}
          {canClarifyPersistedFact(state, entry, fact, { canWrite: true }) && <>
            <label>Explanation for conflict {fact.id}<textarea aria-label={`Explanation for conflict ${fact.id}`} disabled={!canClarifyPersistedFact(state, entry, fact, { canWrite, dirty, busy, blocked, conflict })}
              value={clarificationDrafts.find(item => item.factId === fact.id && item.fingerprint === source.fingerprint)?.text ?? ''}
              onChange={event => {
                const text = event.target.value;
                setClarificationDrafts(current => [...current.filter(item => !(item.factId === fact.id && item.fingerprint === source.fingerprint)),
                  { factId: fact.id, fingerprint: source.fingerprint, text }].filter(item => item.text.length));
              }} /></label>
            <p className="muted">Explain the conflict (1–4,000 UTF-16 characters). The explanation is sent literally and may incur model billing.</p>
            <button type="button" className="secondary" disabled={!canClarifyPersistedFact(state, entry, fact, { canWrite, dirty, busy, blocked, conflict })
              || !validFactExplanation(clarificationDrafts.find(item => item.factId === fact.id && item.fingerprint === source.fingerprint)?.text)}
              onClick={() => clarify(fact)}>Clarify conflict</button>
          </>}
        </div>}
      </li>)}</ul>
    </section>}
    {clarificationDrafts.some(item => !persistedDrafts?.some(fact => fact.id === item.factId && source?.fingerprint === item.fingerprint)) &&
      <section aria-label="Retained clarification drafts"><h4>Retained clarification drafts (not confirmed)</h4>
        <p>Check the current saved fact before explicitly submitting again. Navigating away loses these local drafts.</p>
        {clarificationDrafts.filter(item => !persistedDrafts?.some(fact => fact.id === item.factId && source?.fingerprint === item.fingerprint))
          .map(item => <div key={`${item.fingerprint}-${item.factId}`}><small>Fact {item.factId}</small><pre className="entry-content">{item.text}</pre></div>)}
      </section>}
    {state && <>
      <button type="button" className="secondary" disabled={!generated || displayDirty || busy || conflict || !displaySourceMatches || state.refreshRequired}
        onClick={() => originalExtraction.current?.showModal()}>View original extraction</button>
      <dialog ref={originalExtraction} className="extraction-dialog" aria-label="Original extraction">
        <h3>Original extraction</h3>
        <p>Original model output for this generation, not the current fact states or an extraction history.</p>
        <button type="button" className="secondary" autoFocus onClick={() => originalExtraction.current?.close()}>Close original extraction</button>
        <section aria-label="Original extracted candidates">
          {generated && <><small>Generation: {state.generationId}</small>
            <ul>{generated.additions.map((fact, i) => <li key={i}><strong>{fact.claim}</strong><blockquote>{fact.sourceQuote}</blockquote><small>Evidence: {fact.sourceKind}</small></li>)}</ul>
            {!generated.additions.length && <p>No candidates in this completed generation.</p>}</>}
        </section>
      </dialog>
      <p role="status">Extraction: {state.coverage.currentExtractionState}. Entries without completed extraction: {state.coverage.entriesWithoutCompletedExtraction}.</p>
      {state.coverage.entriesWithoutCompletedExtraction > 0 && <p role="status">Incomplete history. Explicit backfill may be needed; absence of results does not prove absence of conflicts.</p>}
      {state.truncated && <p role="status">Fact/proposal/processing lists are truncated.</p>}
      <details><summary>Processing state</summary><ul>{state.processing.map(job => <li key={job.id}>{job.kind}: {job.state} (attempts {job.attempts}) {job.errorCode}{job.nextAttemptAtUtc && <> · Next attempt: {job.nextAttemptAtUtc}</>}</li>)}</ul></details>
      <details><summary>Proposal history (read-only)</summary><ul>{state.proposals.map(item => <li key={item.proposalId}>{item.state}: {item.proposalId}</li>)}</ul></details>
    </>}
    {proposal && !persistedFactsExist && previewMatchesSource && <section aria-label="Reconciliation preview">
      <h4>{proposal.state}: {proposal.status}</h4>
      {proposal.warnings.map((warning, i) => <p role="status" key={i}>{warning}</p>)}
      <h4>Facts to ADD</h4><ul>{proposal.additions.map((fact, i) => <li key={i}><strong>Addition {i + 1}: {fact.claim}</strong><blockquote>{fact.sourceQuote}</blockquote><small>Evidence: {fact.sourceKind}</small></li>)}</ul>
      <h4>Facts to INVALIDATE</h4><ul>{proposal.invalidations.map(fact => <li key={fact.factId}>
        <strong>{fact.claim}</strong><blockquote>{fact.sourceQuote}</blockquote><p>Reason: {fact.reason}</p><p>{proposalInvalidationText(fact)}</p>
      </li>)}</ul>
      {proposal.questions.map((question, i) => <label key={`${proposal.proposalId}-${i}`}>{question.question}<textarea maxLength={4000} disabled={!actions.reconcile || proposal.state !== 'Pending' || question.answer != null} value={question.answer ?? answers[i] ?? ''} onChange={event => {
        const answer = event.target.value;
        setDrafts(current => [...current.filter(draft => !(draft.proposalId === proposal.proposalId
          && draft.generationId === state.generationId && draft.sourceFingerprint === source.fingerprint
          && draft.questionIndex === i && draft.question === question.question)),
          { proposalId: proposal.proposalId, generationId: state.generationId, sourceFingerprint: source.fingerprint,
            questionIndex: i, question: question.question, answer }].filter(draft => draft.answer.length > 0));
      }} /></label>)}
      <div className="action-bar">
        {proposal.state === 'Pending' && proposal.questions.length > 0 && <button type="button" disabled={!actions.reconcile || !Object.values(answers).some(x => x.trim())} onClick={() => run('answers')}>Submit answers for next proposal</button>}
        <button type="button" className="primary" disabled={busy || blocked || !canWrite || dirty || conflict || !canAcceptFactProposal(proposal) || !canAcceptCurrentFactProposal(state, proposal)} onClick={() => run('accept')}>Accept fact proposal</button>
      </div>
      {proposal.state === 'Accepted' && <p role="status">Facts accepted by the server. Original entry and title are unchanged. Corrections require a new entry.</p>}
    </section>}
    {retainedDrafts.length > 0 && <section aria-label="Retained reconciliation drafts">
      <h4>Retained reconciliation drafts (not evidence)</h4>
      <p>Read-only local snapshots, not confirmed as submitted answers. Review the original context before explicitly copying text into a current question. Nothing is reused automatically. Reloading or navigating away loses these unsaved drafts.</p>
      <ul>{retainedDrafts.map((draft, i) => <li key={i}>
        <h5>{draft.question}</h5><pre className="entry-content">{draft.answer}</pre>
        <small>Original proposal: {draft.proposalId} · Question: {draft.questionIndex + 1} · Generation: {draft.generationId} · Source identity: {draft.sourceFingerprint}</small>
      </li>)}</ul>
    </section>}
  </section>;
}
