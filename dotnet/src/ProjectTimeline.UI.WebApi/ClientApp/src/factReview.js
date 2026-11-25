/** Bind the shared API transport to entry-scoped fact read and write endpoints. */
export function createFactReviewClient(api) {
  const root = id => `/api/entries/${encodeURIComponent(id)}`;
  return {
    read: (id, options = {}) => api(`${root(id)}/facts`, options),
    generate: (id, options = {}) => api(`${root(id)}/fact-generation`, { ...options, method: 'POST', body: '{}' }),
    regenerate: (id, expectedGenerationId, options = {}) => api(`${root(id)}/fact-generation`, {
      ...options, method: 'POST', body: JSON.stringify({ regenerate: true, expectedGenerationId })
    }),
    discardUnsupported: (id, expectedGenerationId, options = {}) => api(`${root(id)}/fact-generation/discard-unsupported`, {
      ...options, method: 'POST', body: JSON.stringify({ expectedGenerationId })
    }),
    plan: (id, previousProposalId = null, answers = [], options = {}) => api(`${root(id)}/fact-proposals`, {
      ...options, method: 'POST', body: JSON.stringify({ previousProposalId, answers })
    }),
    accept: (id, proposalId, options = {}) => api(`${root(id)}/fact-proposals/${encodeURIComponent(proposalId)}/accept`, { ...options, method: 'POST' }),
    reconcileFact: (id, factId, { body, ...options } = {}) => api(`${root(id)}/fact-reconciliation/${encodeURIComponent(factId)}`, {
      ...options, method: 'POST'
    }),
    clarify: (id, factId, explanation, options = {}) => api(`${root(id)}/fact-reconciliation/${encodeURIComponent(factId)}/clarify`, {
      ...options, method: 'POST', body: JSON.stringify({ explanation })
    })
  };
}
/** Find the Generated proposal pinned to the current generation ID, not a historical draft. */
export function currentFactGeneration(state) {
  return state?.generationId ? state.proposals?.find(p => p.proposalId === state.generationId && p.state === 'Generated') ?? null : null;
}
/** Select the newest pending proposal, or the accepted proposal after reconciliation. */
export function currentFactReconciliation(state) {
  return state?.proposals?.find(p => p.state === (state.lifecycleState === 'Reconciled' ? 'Accepted' : 'Pending')) ?? null;
}
/** Return the saved source identity, or null if missing, malformed, or for another entry. */
export function savedFactSource(state, entryId = null) {
  const source = state?.source;
  return source && (!entryId || source.entryId === entryId) && source.entryId && source.timelineId
    && ['title', 'content', 'status'].every(key => typeof source[key] === 'string')
    && /^[a-f0-9]{64}$/i.test(source.fingerprint || '') ? source : null;
}
/** Compare entry scope and literal editable fields against the saved source. */
export function entryMatchesFactSource(entry, source) {
  return !!(entry && source && entry.id === source.entryId && entry.timelineId === source.timelineId
    && ['title', 'content', 'status'].every(key => entry[key] === source[key]));
}
/** Project persisted Draft and Conflict rows; null means the view is not safe to display. */
export function currentPersistedDrafts(state, entryId) {
  if (!entryId || !savedFactSource(state, entryId) || state.refreshRequired) return null;
  const facts = Array.isArray(state.pendingFacts) ? state.pendingFacts : [];
  return facts.filter(fact => fact && fact.entryId === entryId && ['Draft', 'Conflict'].includes(fact.status))
    .map(fact => {
      const isConflict = fact.status === 'Conflict';
      const relatedFacts = isConflict && Array.isArray(fact.relatedFacts) ? fact.relatedFacts : [];
      const relatedFactsState = !isConflict || !Array.isArray(fact.relatedFacts) || typeof fact.relatedFactsIncomplete !== 'boolean'
        ? 'unavailable' : fact.relatedFactsIncomplete ? 'incomplete' : 'complete';
      return { id: fact.id, claim: fact.claim, sourceQuote: fact.sourceQuote, sourceKind: fact.sourceKind, status: fact.status,
        conflictReason: isConflict ? fact.conflictReason ?? null : null, relatedFacts, relatedFactsState };
    });
}
/** Match .NET whitespace and count UTF-16 code units without altering the explanation. */
export function validFactExplanation(value) {
  return typeof value === 'string' && value.length <= 4000
    && !/^[\u0009-\u000d\u0020\u0085\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000]*$/u.test(value);
}
/** Validate a clarification receipt before reporting success; a fresh read still owns displayed state. */
export function validClarificationResult(value, expectedFactId) {
  const guid = id => typeof id === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id);
  const generatedId = id => guid(id) && !/^0{8}(-0{4}){3}-0{12}$/.test(id);
  if (!value || !guid(expectedFactId) || !guid(value.factId) || value.factId.toLowerCase() !== expectedFactId.toLowerCase()
    || !['Accepted', 'Conflict'].includes(value.status) || typeof value.changed !== 'boolean'
    || !generatedId(value.attemptId) || !(value.changed ? generatedId(value.factVersion) : guid(value.factVersion))
    || !(value.revisionId === null || generatedId(value.revisionId)) || (value.changed && value.revisionId === null)
    || !Array.isArray(value.relatedIds) || value.relatedIds.length > 200 || value.relatedIds.some(id => !guid(id))
    || !Number.isInteger(value.timelineRevision) || value.timelineRevision < -(2 ** 63) || value.timelineRevision > 2 ** 63) return false;
  const related = value.relatedIds.map(id => id.toLowerCase());
  if (new Set(related).size !== related.length || related.includes(value.factId.toLowerCase())) return false;
  return value.status === 'Accepted'
    ? value.changed && value.reason === null && related.length === 0
    : validFactExplanation(value.reason);
}
/** Validate one reconciliation receipt, including bounded search coverage and a coherent outcome. */
export function validFactReconciliationResult(value, expectedFactId) {
  const guid = id => typeof id === 'string' && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id);
  if (!value || !guid(expectedFactId) || !guid(value.factId) || value.factId.toLowerCase() !== expectedFactId.toLowerCase()
    || !['Accepted', 'Conflict'].includes(value.status) || !Array.isArray(value.relatedIds) || value.relatedIds.length > 200
    || value.relatedIds.some(id => !guid(id))) return false;
  const related = value.relatedIds.map(id => id.toLowerCase()), coverage = value.coverage;
  if (new Set(related).size !== related.length || related.includes(value.factId.toLowerCase()) || !coverage
    || !Number.isInteger(coverage.entries) || coverage.entries < 0 || coverage.entries > 2147483647
    || !Number.isInteger(coverage.entriesWithoutCompletedExtraction) || coverage.entriesWithoutCompletedExtraction < 0
    || coverage.entriesWithoutCompletedExtraction > coverage.entries
    || typeof coverage.currentExtractionState !== 'string' || !coverage.currentExtractionState
    || coverage.searchStatus !== 'BoundedLexicalSearchNotExhaustive') return false;
  return value.status === 'Accepted' ? value.reason === null && related.length === 0 : validFactExplanation(value.reason);
}
/** Offer reconciliation only for a current, source-matched Draft; the server still authorizes it. */
export function canReconcilePersistedFact(state, entry, fact, { canWrite = false, dirty = false, busy = false, blocked = false, conflict = false } = {}) {
  const source = savedFactSource(state, entry?.id);
  const current = state?.pendingFacts?.find(item => item.id === fact?.id && item.entryId === entry?.id);
  return !!(canWrite && !dirty && !busy && !blocked && !conflict && source && source.status !== 'Accepted'
    && entryMatchesFactSource(entry, source) && state.lifecycleState === 'Pending' && factGenerationMatchesSource(state)
    && fact?.status === 'Draft' && current?.status === 'Draft' && current.valid === true
    && current.creationReviewId && current.creationReviewId === state.generationId);
}
/** Offer clarification only for a current, source-matched Conflict; the server checks provenance. */
export function canClarifyPersistedFact(state, entry, fact, { canWrite = false, dirty = false, busy = false, blocked = false, conflict = false } = {}) {
  const source = savedFactSource(state, entry?.id);
  const current = state?.pendingFacts?.find(item => item.id === fact?.id && item.entryId === entry?.id);
  return !!(canWrite && !dirty && !busy && !blocked && !conflict && source && source.status !== 'Accepted'
    && entryMatchesFactSource(entry, source) && state.lifecycleState === 'Pending' && factGenerationMatchesSource(state)
    && fact?.status === 'Conflict' && current?.status === 'Conflict' && current.valid === true
    && current.creationReviewId && current.creationReviewId === state.generationId);
}
/** Check that the current generation uses the saved source fingerprint and requires no refresh. */
export function factGenerationMatchesSource(state) {
  const source = savedFactSource(state), generated = currentFactGeneration(state);
  return !!(source && !state.refreshRequired && generated && generated.sourceFingerprint === source.fingerprint);
}
/** Derive edit and write controls from the saved lifecycle and local interaction state. */
export function factReviewActions(state, { canWrite = false, dirty = false, busy = false, blocked = false, conflict = false } = {}) {
  const edit = !!(canWrite && state?.canEdit === true && savedFactSource(state) && !state.refreshRequired && state.lifecycleState !== 'Reconciled');
  const mutate = edit && !dirty && !busy && !blocked && !conflict;
  const completed = ['Pending', 'Empty'].includes(state?.lifecycleState) && factGenerationMatchesSource(state);
  return {
    edit,
    generate: !!(mutate && state.canGenerate === true && !state.generationId && state.lifecycleState === 'NotGenerated'),
    regenerate: !!(mutate && state.lifecycleState !== 'AwaitingClarification' && state.canRegenerate === true && state.generationId),
    reconcile: !!(mutate && completed)
  };
}
/** Return bounded verification feedback only when it applies to the current saved source. */
export function currentExtractionFeedback(state) {
  const value = state?.extractionFeedback;
  if (!savedFactSource(state) || state.refreshRequired || !value || value.generationId !== state.generationId
    || !['NeedsCorrection', 'AwaitingClarification'].includes(state.lifecycleState)
    || value.disposition !== (state.lifecycleState === 'NeedsCorrection' ? 'Rejected' : 'NeedsClarification')
    || !Number.isInteger(value.candidateCount) || value.candidateCount < 1 || value.candidateCount >= 200
    || !Number.isInteger(value.unsupportedCount) || value.unsupportedCount < 0 || value.unsupportedCount > value.candidateCount
    || !Number.isInteger(value.questionCount) || value.questionCount < 0 || value.questionCount > 20
    || (value.disposition === 'Rejected' ? value.questionCount !== 0 || value.unsupportedCount === 0 : value.questionCount === 0)
    || !Array.isArray(value.issues) || value.issues.length > 5
    || value.issues.some(issue => !['Numeric', 'Date', 'Actor', 'Negation', 'Unsupported'].includes(issue))) return null;
  return value;
}
/**
 * Partition complete, coherent candidate findings into supported and unsupported sets.
 * An older summary can still be displayed, but it cannot supply a discard confirmation.
 * The server still validates evidence and authorizes writes.
 */
export function currentCandidateContinuation(state) {
  const feedback = currentExtractionFeedback(state), findings = feedback?.findings;
  const codes = ['Numeric', 'Date', 'Actor', 'Negation', 'Unsupported'];
  if (feedback?.disposition !== 'Rejected' || !Array.isArray(findings) || findings.length !== feedback.candidateCount) return null;
  const indexes = new Set();
  for (const finding of findings) {
    if (!finding || !Number.isInteger(finding.candidateIndex) || finding.candidateIndex < 0
      || finding.candidateIndex >= findings.length || indexes.has(finding.candidateIndex)
      || typeof finding.claim !== 'string' || typeof finding.claimedSourceQuote !== 'string'
      || typeof finding.fullySupported !== 'boolean' || !Array.isArray(finding.issues)
      || finding.issues.some(issue => !codes.includes(issue)) || (finding.fullySupported && finding.issues.length > 0)
      || !Array.isArray(finding.evidence) || finding.evidence.some(item => !item
        || !['source', 'sourceKind', 'text'].every(key => typeof item[key] === 'string'))) return null;
    indexes.add(finding.candidateIndex);
  }
  const kept = findings.filter(finding => finding.fullySupported);
  const unsupported = findings.filter(finding => !finding.fullySupported)
    .map(finding => ({ ...finding, issues: finding.issues.length ? finding.issues : ['Unsupported'] }));
  return unsupported.length === feedback.unsupportedCount ? { feedback, kept, unsupported } : null;
}
/** Verify that a displayed ready proposal is still bound to the current generation and source. */
export function canAcceptCurrentFactProposal(state, proposal) {
  return !!(state?.canEdit === true && ['Pending', 'Empty'].includes(state.lifecycleState)
    && factGenerationMatchesSource(state) && currentFactReconciliation(state)?.proposalId === proposal?.proposalId
    && proposal?.sourceFingerprint === state.source.fingerprint
    && canAcceptFactProposal(currentFactReconciliation(state)) && canAcceptFactProposal(proposal));
}
/**
 * Serialize explicit saves, then request generation only after persistence succeeds.
 * A generation failure is recorded on the saved receipt instead of masking the save.
 */
export function createEntrySaveAction(client) {
  let locked = false;
  return { async run(save, { signal, onSaved } = {}) {
    if (locked || signal?.aborted) return;
    locked = true;
    try {
      const entry = await save({ signal });
      const receipt = { entry, facts: null, generationError: '' };
      if (signal?.aborted) return receipt;
      onSaved?.(entry);
      try { receipt.facts = await client.generate(entry.id, { signal }); }
      catch (error) { receipt.generationError = `Entry saved. ${factReviewError(error)}`; }
      return receipt;
    } finally { locked = false; }
  } };
}
/** Track which fact request may publish, even when a replaced request ignores abort. */
export function createFactRequestFence() {
  let current;
  return {
    begin() { current?.abort(); current = new AbortController(); return current; },
    isCurrent: request => current === request && !request.signal.aborted,
    cancel() { current?.abort(); current = null; }
  };
}
/**
 * Coalesce reads and discard pre-write snapshots when a write takes the queue's hold.
 * Releasing the hold allows a fresh read; cancellation ends the queue's lifetime.
 */
export function createFactRefreshQueue({ read, onValue, onError, onExplicit = () => {} }) {
  const lifetime = new AbortController();
  let reading = null, held = false, pending = false, explicit = false, version = 0;
  const refresh = (manual = false) => {
    if (lifetime.signal.aborted) return;
    explicit ||= manual;
    if (reading) return reading;
    pending = true;
    if (held) return;
    reading = (async () => {
      while (pending && !held && !lifetime.signal.aborted) {
        pending = false;
        const started = version;
        try {
          const value = await read(lifetime.signal);
          if (lifetime.signal.aborted || held || started !== version) continue;
          onValue(value);
          if (explicit) onExplicit();
          explicit = false;
        } catch (error) {
          if (!lifetime.signal.aborted && !held && started === version) {
            explicit = false; onError(error);
          }
        }
      }
    })().finally(() => { reading = null; });
    return reading;
  };
  return {
    refresh,
    hold(value) {
      if (held === value || lifetime.signal.aborted) return;
      held = value;
      // An earlier manual read cannot acknowledge errors from this later write.
      // Manual joiners in the new epoch still acknowledge its settled GET.
      if (held) { version++; pending = true; explicit = false; }
      else if (pending) return refresh();
    },
    cancel() { lifetime.abort(); pending = false; }
  };
}
/** Check a proposal's stored readiness; callers must separately verify that it is current. */
export function canAcceptFactProposal(proposal) {
  return !!proposal?.proposalId && proposal.state === 'Pending' && proposal.ready === true;
}
/** Describe the recorded invalidating fact using only the available bounded history. */
export function factInvalidationText(fact, facts = []) {
  if (fact.valid) return null;
  if (!fact.invalidatedByFactId) return 'Replacement fact was not recorded (legacy history).';
  const cause = facts.find(item => item.id === fact.invalidatedByFactId);
  return cause?.claim
    ? `Invalidated by fact ${fact.invalidatedByFactId}: ${cause.claim}`
    : `Invalidated by fact ${fact.invalidatedByFactId}. Replacement claim is not loaded in this bounded view.`;
}
/** Describe the proposed replacement addition without implying that it was persisted. */
export function proposalInvalidationText(invalidation) {
  if (!invalidation.invalidatingAdditionId) return 'Replacement addition was not recorded (legacy proposal).';
  const index = invalidation.invalidatingAdditionIndex;
  const label = Number.isInteger(index) && index >= 0
    ? `${index + 1} (${invalidation.invalidatingAdditionId})` : invalidation.invalidatingAdditionId;
  return invalidation.invalidatingClaim
    ? `Intended replacement addition ${label}: ${invalidation.invalidatingClaim}`
    : `Intended replacement addition ${label}. Replacement claim is not loaded.`;
}
/** Map a failed fact request to recovery guidance without claiming acceptance. */
export function factReviewError(error) {
  if (error?.status === 409) return 'Fact state is stale or clarification is incomplete. Refresh and regenerate before accepting.';
  if (error?.status === 502) return 'Fact provider unavailable. Retry later; no acceptance was confirmed.';
  if (error?.status === 401 || error?.status === 403) return 'Fact review access is unavailable. Sign in and verify write permission.';
  return 'Fact request failed. Refresh to confirm the server state; no acceptance was confirmed.';
}
