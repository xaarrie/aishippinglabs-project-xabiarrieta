import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createFactReviewClient, canAcceptFactProposal, factReviewError } from './factReview.js';
import * as review from './factReview.js';

test('generation sends an explicit empty body or generation CAS and preserves cancellation', async () => {
  const calls = [], signal = new AbortController().signal;
  const client = createFactReviewClient(async (...args) => { calls.push(args); });
  await client.generate('entry /1', { signal });
  await client.regenerate('entry /1', 'generation-a', { signal });
  assert.equal(calls[0][0], '/api/entries/entry%20%2F1/fact-generation');
  assert.deepEqual(JSON.parse(calls[0][1].body), {});
  assert.deepEqual(JSON.parse(calls[1][1].body), { regenerate: true, expectedGenerationId: 'generation-a' });
  for (const [, options] of calls) { assert.equal(options.signal, signal); assert.equal(options.method, 'POST'); }
});

test('discard sends only the displayed generation CAS and preserves transport cancellation', async () => {
  const calls = [], signal = new AbortController().signal;
  const client = createFactReviewClient(async (...args) => calls.push(args));
  await client.discardUnsupported('entry /1', '22222222-2222-2222-2222-222222222222', { signal });
  assert.equal(calls[0][0], '/api/entries/entry%20%2F1/fact-generation/discard-unsupported');
  assert.equal(calls[0][1].method, 'POST');
  assert.equal(calls[0][1].signal, signal);
  assert.deepEqual(JSON.parse(calls[0][1].body), { expectedGenerationId: '22222222-2222-2222-2222-222222222222' });
});

test('candidate partition uses coherent current findings, not optional entity or coordinate metadata', () => {
  const finding = (candidateIndex, fullySupported) => ({ candidateIndex, fullySupported, claim: 'Claim',
    claimedSourceQuote: 'Assertion', entityKey: '', entityType: '', issues: [],
    evidence: [{ source: 'entry.content', sourceKind: 'Entry', text: 'Canonical source' }] });
  const extractionFeedback = { generationId: 'g', disposition: 'Rejected', candidateCount: 2, unsupportedCount: 1,
    questionCount: 0, issues: [], findings: [finding(0, true), finding(1, false)] };
  const state = { source: { entryId: 'e', timelineId: 't', title: '', content: '', status: 'Draft', fingerprint: 'a'.repeat(64) },
    generationId: 'g', lifecycleState: 'NeedsCorrection', extractionFeedback };
  const summary = review.currentCandidateContinuation(state);
  assert.equal(summary.kept.length, 1); assert.equal(summary.unsupported.length, 1);
  assert.deepEqual(summary.unsupported[0].issues, ['Unsupported'], 'false with no issue uses display fallback');
  assert.deepEqual(extractionFeedback.findings[1].issues, [], 'do not mutate immutable feedback');
  for (const feedback of [
    { ...extractionFeedback, findings: undefined }, { ...extractionFeedback, findings: [] },
    { ...extractionFeedback, candidateCount: 3 }, { ...extractionFeedback, unsupportedCount: 2 },
    { ...extractionFeedback, generationId: 'old' },
    { ...extractionFeedback, findings: [finding(0, true), finding(0, false)] },
    { ...extractionFeedback, findings: [finding(0, true), { ...finding(1, false), issues: ['invented'] }] },
    { ...extractionFeedback, findings: [{ ...finding(0, true), issues: ['Numeric'] }, finding(1, false)] }
  ]) assert.equal(review.currentCandidateContinuation({ ...state, extractionFeedback: feedback }), null);
  assert.equal(review.currentExtractionFeedback({ ...state, extractionFeedback: { ...extractionFeedback, findings: undefined } }).candidateCount, 2,
    'legacy feedback retains the old display fallback');
});

test('only the current Generated proposal supplies candidates, never history or effective facts', () => {
  const current = { proposalId: 'g2', state: 'Generated', additions: [] };
  const state = { generationId: 'g2', proposals: [{ proposalId: 'reconcile', state: 'Pending', additions: ['not candidates'] }, { proposalId: 'g1', state: 'Superseded', additions: ['old'] }, current], facts: ['effective'], candidates: ['wrong root'] };
  assert.equal(review.currentFactGeneration(state), current);
  assert.equal(review.currentFactGeneration({ ...state, generationId: 'missing' }), null);
  assert.equal(review.currentFactGeneration(null), null);
  assert.equal(review.currentFactGeneration({ generationId: 'reconcile', proposals: state.proposals }), null);
});

test('lifecycle actions fail closed and depend on server permissions, not proposal counts', () => {
  const fingerprint = 'A'.repeat(64);
  const pending = { source: { entryId: 'e', timelineId: 't', title: 'Source', content: 'Source', status: 'Draft', fingerprint }, refreshRequired: false,
    lifecycleState: 'Pending', generationId: 'g', canEdit: true, canGenerate: true, canRegenerate: true,
    proposals: [{ proposalId: 'g', state: 'Generated', sourceFingerprint: fingerprint, additions: [] }, { proposalId: 'r', state: 'Pending', sourceFingerprint: fingerprint, ready: true }] };
  const options = { canWrite: true };
  const allowed = review.factReviewActions(pending, options);
  assert.equal(allowed.edit, true); assert.equal(allowed.reconcile, true); assert.equal(allowed.regenerate, true);
  assert.equal(review.canAcceptCurrentFactProposal(pending, pending.proposals[1]), true);
  assert.equal(review.canAcceptCurrentFactProposal(pending, pending.proposals[0]), false);
  assert.equal(review.canAcceptCurrentFactProposal(pending, { proposalId: 'old', state: 'Pending', ready: true }), false);
  for (const state of [null, { ...pending, lifecycleState: 'Reconciled', canEdit: false, canGenerate: false, canRegenerate: false }]) {
    assert.deepEqual(review.factReviewActions(state, options), { edit: false, generate: false, regenerate: false, reconcile: false });
    assert.equal(review.canAcceptCurrentFactProposal(state, pending.proposals[1]), false);
  }
  for (const flags of [{ canWrite: false }, { canWrite: true, dirty: true }, { canWrite: true, busy: true }, { canWrite: true, blocked: true }, { canWrite: true, conflict: true }]) {
    const actions = review.factReviewActions(pending, flags);
    assert.equal(actions.generate, false); assert.equal(actions.regenerate, false); assert.equal(actions.reconcile, false);
  }
  for (const lifecycleState of ['NotGenerated', 'Loading', 'Retry', 'Failed']) assert.equal(review.factReviewActions({ ...pending, lifecycleState }, options).reconcile, false);
  assert.equal(review.factReviewActions({ ...pending, lifecycleState: 'Empty' }, options).reconcile, true);
  assert.equal(review.factReviewActions({ ...pending, canEdit: false }, options).edit, false);
});

test('NeedsCorrection exposes only current bounded feedback and requires explicit regeneration', () => {
  const extractionFeedback = { generationId: 'g', disposition: 'Rejected', candidateCount: 2, unsupportedCount: 1, issues: ['Unsupported'], questionCount: 0 };
  const state = { source: { entryId: 'e', timelineId: 't', title: 'Source', content: 'Source', status: 'Draft', fingerprint: 'a'.repeat(64) },
    generationId: 'g', lifecycleState: 'NeedsCorrection', canEdit: true, canGenerate: true, canRegenerate: true, extractionFeedback };
  assert.equal(review.currentExtractionFeedback(state), extractionFeedback);
  assert.deepEqual(review.factReviewActions(state, { canWrite: true }), { edit: true, generate: false, regenerate: true, reconcile: false });
  for (const feedback of [null, {}, { ...extractionFeedback, generationId: 'old' }, { ...extractionFeedback, issues: ['<script>invented</script>'] },
    { ...extractionFeedback, disposition: 'Approved' }, { ...extractionFeedback, candidateCount: 200 },
    { ...extractionFeedback, unsupportedCount: 0 }, { ...extractionFeedback, questionCount: 1 }]) {
    assert.equal(review.currentExtractionFeedback({ ...state, extractionFeedback: feedback }), null);
  }
  assert.equal(review.currentExtractionFeedback({ ...state, refreshRequired: true }), null);
  assert.equal(review.currentExtractionFeedback({ ...state, lifecycleState: 'Pending' }), null);
  const component = readFileSync(new URL('./FactReview.jsx', import.meta.url), 'utf8');
  assert.match(component, /NeedsCorrection:/);
  assert.match(component, /Verification feedback \(not evidence\)/);
  assert.match(component, /Nothing runs automatically/);
  assert.match(component, /callbacks.current.onRefreshClarifications\(\)/);
});

test('waiting for entry answers blocks generation and reconciliation even with incorrect write flags', () => {
  const state = { source: { entryId: 'e', timelineId: 't', title: '', content: '', status: 'Draft', fingerprint: 'a'.repeat(64) }, refreshRequired: false,
    lifecycleState: 'AwaitingClarification', generationId: 'g', canEdit: true, canGenerate: true, canRegenerate: true };
  const actions = review.factReviewActions(state, { canWrite: true });
  assert.equal(actions.regenerate, false); assert.equal(actions.generate, false); assert.equal(actions.reconcile, false);
});

test('source identity mismatches and mixed-read refresh gates block reconciliation and acceptance', () => {
  const fingerprint = 'A'.repeat(64);
  const source = { entryId: 'e', timelineId: 't', title: 'Current source', content: 'Current evidence.', status: 'Draft', fingerprint };
  const generated = { proposalId: 'g', state: 'Generated', sourceFingerprint: fingerprint, additions: [] };
  const ready = { proposalId: 'r', state: 'Pending', ready: true, sourceFingerprint: fingerprint };
  const state = { source, refreshRequired: false, lifecycleState: 'Pending', generationId: 'g', canEdit: true, canRegenerate: true, proposals: [ready, generated] };
  assert.equal(review.factReviewActions(state, { canWrite: true }).reconcile, true);
  assert.equal(review.canAcceptCurrentFactProposal(state, ready), true);
  for (const mixed of [
    { ...state, refreshRequired: true },
    { ...state, source: null },
    { ...state, proposals: [ready, { ...generated, sourceFingerprint: 'B'.repeat(64) }] },
    { ...state, source: { ...source, fingerprint: 'C'.repeat(64) } }
  ]) {
    assert.equal(review.factReviewActions(mixed, { canWrite: true }).reconcile, false);
    assert.equal(review.canAcceptCurrentFactProposal(mixed, ready), false);
  }
  assert.equal(review.canAcceptCurrentFactProposal({ ...state, proposals: [{ ...ready, sourceFingerprint: 'B'.repeat(64) }, generated] }, { ...ready, sourceFingerprint: 'B'.repeat(64) }), false);
});

test('a pinned current generation preserves ready acceptance and answers in a full bounded history', () => {
  const fingerprint = 'A'.repeat(64);
  const generated = { proposalId: 'g', state: 'Generated', sourceFingerprint: fingerprint, additions: [] };
  const ready = { proposalId: 'r', state: 'Pending', ready: true, sourceFingerprint: fingerprint, questions: [{ question: 'Confirmed?', answer: 'Yes' }] };
  const state = { lifecycleState: 'Empty', generationId: 'g', canEdit: true, truncated: true, refreshRequired: false,
    source: { entryId: 'e', timelineId: 't', title: 'Source', content: 'Source', status: 'Draft', fingerprint },
    proposals: [ready, ...Array.from({ length: 48 }, (_, i) => ({ proposalId: `old-${i}`, state: 'Superseded' })), generated] };
  assert.equal(state.proposals.length, 50);
  assert.equal(review.factReviewActions(state, { canWrite: true }).reconcile, true);
  assert.equal(review.canAcceptCurrentFactProposal(state, ready), true);
  assert.equal(review.currentFactReconciliation(state), ready);
  const unanswered = { ...ready, ready: false, questions: [{ question: 'Confirmed?', answer: null }] };
  assert.equal(review.factReviewActions({ ...state, proposals: [unanswered, ...state.proposals.slice(1)] }, { canWrite: true }).reconcile, true, 'clarification submission remains enabled with pinned evidence');
  assert.equal(review.canAcceptCurrentFactProposal({ ...state, proposals: [unanswered, ...state.proposals.slice(1)] }, unanswered), false);
});

test('one save action serializes double submits and generates once after persistence', async () => {
  const calls = []; let release;
  const saving = new Promise(resolve => { release = resolve; });
  const action = review.createEntrySaveAction({ generate: async (id, options) => { calls.push(['generate', id, options.signal]); return { lifecycleState: 'Pending' }; } });
  const signal = new AbortController().signal;
  const save = async options => { calls.push(['save', options.signal]); await saving; return { id: 'saved' }; };
  const first = action.run(save, { signal });
  await action.run(save, { signal });
  assert.equal(calls.length, 1);
  release();
  const result = await first;
  assert.equal(result.entry.id, 'saved'); assert.equal(result.facts.lifecycleState, 'Pending');
  assert.deepEqual(calls, [['save', signal], ['generate', 'saved', signal]]);
});

test('generation failure never turns a successful source save into a failed save', async () => {
  const action = review.createEntrySaveAction({ generate: async () => { throw { status: 502 }; } });
  const result = await action.run(async () => ({ id: 'saved' }));
  assert.equal(result.entry.id, 'saved'); assert.equal(result.facts, null);
  assert.match(result.generationError, /saved.*provider unavailable/i);
  await assert.rejects(action.run(async () => { throw new Error('save failed'); }), /save failed/);
});

test('save failures never generate and a later explicit retry remains possible', async () => {
  let saves = 0, generations = 0;
  const action = review.createEntrySaveAction({ generate: async () => { generations++; return { lifecycleState: 'Empty' }; } });
  const save = async () => { if (++saves === 1) throw new Error('persistence failed'); return { id: 'saved-on-retry' }; };
  await assert.rejects(action.run(save), /persistence failed/);
  assert.equal(generations, 0);
  const result = await action.run(save);
  assert.equal(result.entry.id, 'saved-on-retry'); assert.equal(generations, 1);
});

test('saved receipts retain HTTP-success failure/retry/empty lifecycle without automatic retry', async () => {
  for (const lifecycleState of ['Failed', 'Retry', 'Empty']) {
    let generations = 0;
    const action = review.createEntrySaveAction({ generate: async () => { generations++; return { lifecycleState }; } });
    const result = await action.run(async () => ({ id: 'saved' }));
    assert.equal(result.entry.id, 'saved'); assert.equal(result.facts.lifecycleState, lifecycleState);
    assert.equal(result.generationError, ''); assert.equal(generations, 1);
  }
});

test('abandoned save screens do not launch generation after a delayed save', async () => {
  const controller = new AbortController(); let generated = 0;
  const action = review.createEntrySaveAction({ generate: async () => { generated++; } });
  await action.run(async () => { controller.abort(); return { id: 'persisted' }; }, { signal: controller.signal });
  assert.equal(generated, 0);
});

test('request fence rejects stale reads after edits, newer requests, and unmount', () => {
  const fence = review.createFactRequestFence();
  const old = fence.begin(); const current = fence.begin();
  assert.equal(fence.isCurrent(old), false); assert.equal(fence.isCurrent(current), true);
  fence.cancel(); assert.equal(fence.isCurrent(current), false); assert.equal(current.signal.aborted, true);
  const next = fence.begin(); assert.equal(fence.isCurrent(next), true);
});

/** Hold a read at a known point while the test changes the write or navigation state. */
const deferred = () => {
  let resolve;
  const promise = new Promise(done => resolve = done);
  return { promise, resolve };
};

test('refresh joiners share a slow GET and preserve explicit conflict-clear intent', async () => {
  const response = deferred(), values = [], signals = []; let cleared = 0;
  const queue = review.createFactRefreshQueue({
    read: async signal => { signals.push(signal); return response.promise; },
    onValue: value => values.push(value), onExplicit: () => cleared++, onError: assert.fail
  });
  const first = queue.refresh();
  const manual = queue.refresh(true); const automatic = queue.refresh();
  assert.equal(signals.length, 1); assert.equal(signals[0].aborted, false);
  response.resolve('settled'); await Promise.all([first, manual, automatic]);
  assert.deepEqual(values, ['settled']); assert.equal(cleared, 1);
});

test('write holds fence old reads without abort and queue exactly one post-write recovery', async () => {
  const old = deferred(), fresh = deferred(), values = [], signals = []; let cleared = 0;
  const queue = review.createFactRefreshQueue({
    read: signal => { signals.push(signal); return signals.length === 1 ? old.promise : fresh.promise; },
    onValue: value => values.push(value), onExplicit: () => cleared++, onError: assert.fail
  });
  const pending = queue.refresh(); queue.hold(true);
  const manual = queue.refresh(true); queue.refresh();
  queue.hold(false);
  assert.equal(signals.length, 1); assert.equal(signals[0].aborted, false);
  old.resolve('pre-write'); await Promise.resolve(); await Promise.resolve();
  assert.deepEqual(values, []); assert.equal(signals.length, 2);
  fresh.resolve('post-write'); await Promise.all([pending, manual]);
  assert.deepEqual(values, ['post-write']); assert.equal(cleared, 1);
});

test('a manual refresh before a write cannot acknowledge that later write failure', async () => {
  const old = deferred(), values = []; let reads = 0, error = '', conflict = false, cleared = 0;
  const queue = review.createFactRefreshQueue({ read: () => ++reads === 1 ? old.promise : 'recovered',
    onValue: value => values.push(value), onExplicit: () => { error = ''; conflict = false; cleared++; }, onError: assert.fail });
  const pending = queue.refresh(true);
  queue.hold(true); // A later explicit plan or accept starts.
  error = 'The later write failed'; conflict = true;
  queue.hold(false); old.resolve('pre-write'); await pending;
  assert.deepEqual(values, ['recovered']); assert.equal(reads, 2);
  assert.equal(error, 'The later write failed', 'a GET-only recovery is not fresh user acknowledgment');
  assert.equal(conflict, true); assert.equal(cleared, 0);
  await queue.refresh(true);
  assert.equal(error, ''); assert.equal(conflict, false); assert.equal(cleared, 1);
});

test('a read settling during a write stays fenced until one fresh read after release', async () => {
  const old = deferred(), values = []; let reads = 0, cleared = 0;
  const queue = review.createFactRefreshQueue({ read: () => ++reads === 1 ? old.promise : 'fresh',
    onValue: value => values.push(value), onExplicit: () => cleared++, onError: assert.fail });
  const pending = queue.refresh(); queue.hold(true); queue.refresh(true);
  old.resolve('old'); await pending;
  assert.deepEqual(values, []); assert.equal(reads, 1); assert.equal(cleared, 0);
  await queue.hold(false);
  assert.deepEqual(values, ['fresh']); assert.equal(reads, 2); assert.equal(cleared, 1);
});

test('a failed refresh never retries automatically or clears conflict for an explicit joiner', async () => {
  const failure = deferred(), errors = []; let reads = 0, cleared = 0;
  const queue = review.createFactRefreshQueue({ read: async () => { reads++; await failure.promise; throw new Error('offline'); },
    onValue: assert.fail, onExplicit: () => cleared++, onError: error => errors.push(error.message) });
  const first = queue.refresh(); queue.refresh(true); failure.resolve(); await first;
  assert.deepEqual(errors, ['offline']); assert.equal(reads, 1); assert.equal(cleared, 0);
});

test('navigation cancels a refresh and fences abort-ignorant late responses', async () => {
  const response = deferred(), values = []; let signal;
  const queue = review.createFactRefreshQueue({ read: token => { signal = token; return response.promise; },
    onValue: value => values.push(value), onError: assert.fail });
  const pending = queue.refresh(); queue.cancel();
  assert.equal(signal.aborted, true); response.resolve('old entry'); await pending;
  await queue.refresh(); assert.deepEqual(values, []);
});

test('fact review effects have no polling or dirty-driven request/lock resets', () => {
  const component = readFileSync(new URL('./FactReview.jsx', import.meta.url), 'utf8');
  assert.doesNotMatch(component, /setInterval|clearInterval|\[entry\.id, dirty\]/);
});

test('fact review uses stored proposal IDs and indexed answers, never PUT', async () => {
  const calls = [];
  const client = createFactReviewClient(async (url, options = {}) => { calls.push([url, options]); return {}; });
  await client.read('entry');
  await client.plan('entry', 'previous', [{ questionIndex: 2, answer: 'Alice' }]);
  await client.accept('entry', 'server-id');
  assert.equal(calls[0][0], '/api/entries/entry/facts');
  assert.equal(calls[1][0], '/api/entries/entry/fact-proposals');
  assert.deepEqual(JSON.parse(calls[1][1].body), { previousProposalId: 'previous', answers: [{ questionIndex: 2, answer: 'Alice' }] });
  assert.equal(calls[2][0], '/api/entries/entry/fact-proposals/server-id/accept');
  assert.equal(calls[2][1].body, undefined);
  assert.ok(calls.every(([, o]) => o.method !== 'PUT'));
});

test('only ready pending persisted proposals can be explicitly accepted', () => {
  assert.equal(canAcceptFactProposal({ proposalId: 'id', ready: true, state: 'Pending' }), true);
  for (const proposal of [{ ready: true, state: 'Pending' }, { proposalId: 'id', ready: false, state: 'Pending' }, { proposalId: 'id', ready: true, state: 'Accepted' }]) assert.equal(canAcceptFactProposal(proposal), false);
  assert.match(factReviewError({ status: 409 }), /regenerate/i);
  assert.match(factReviewError({ status: 502, message: 'secret provider body' }), /provider unavailable/i);
  assert.doesNotMatch(factReviewError({ status: 502, message: 'secret provider body' }), /secret/);
});

test('failed acceptance propagates without activating a pending proposal', async () => {
  const pending = { proposalId: 'server-id', state: 'Pending', ready: true };
  const client = createFactReviewClient(async () => { throw Object.assign(new Error('untrusted error'), { status: 409 }); });
  await assert.rejects(client.accept('entry', pending.proposalId), { status: 409 });
  assert.equal(pending.state, 'Pending');
});

test('stored invalidation identifies the actual cause even if that cause is now invalid', () => {
  const fact = { id: 'old', valid: false, invalidatedByFactId: 'cause' };
  const facts = [fact, { id: 'cause', valid: false, claim: 'Atlas car C-7 is red.' }, { id: 'newest', valid: true, claim: 'Not the cause' }];
  assert.equal(review.factInvalidationText(fact, facts), 'Invalidated by fact cause: Atlas car C-7 is red.');
  assert.equal(review.factInvalidationText({ valid: true }, facts), null);
  assert.equal(review.factInvalidationText({ valid: false, invalidatedByFactId: null }, facts), 'Replacement fact was not recorded (legacy history).');
  assert.equal(review.factInvalidationText({ valid: false }, facts), 'Replacement fact was not recorded (legacy history).');
  assert.equal(review.factInvalidationText(fact, []), 'Invalidated by fact cause. Replacement claim is not loaded in this bounded view.');
});

test('proposal preview labels intended addition, not a persisted invalidating fact', () => {
  const invalidation = { invalidatingAdditionId: 'addition-b', invalidatingAdditionIndex: 0, invalidatingClaim: 'Atlas car C-7 is red.' };
  assert.equal(review.proposalInvalidationText(invalidation), 'Intended replacement addition 1 (addition-b): Atlas car C-7 is red.');
  assert.doesNotMatch(review.proposalInvalidationText(invalidation), /Invalidated by fact/);
  assert.equal(review.proposalInvalidationText({ invalidatingAdditionId: 'stable-id' }), 'Intended replacement addition stable-id. Replacement claim is not loaded.');
  assert.equal(review.proposalInvalidationText({}), 'Replacement addition was not recorded (legacy proposal).');
});

test('component renders cause projections as plain text without changing acceptance rules', () => {
  const component = readFileSync(new URL('./FactReview.jsx', import.meta.url), 'utf8');
  assert.match(component, /factInvalidationText\(fact, state\.facts\)/);
  assert.match(component, /proposalInvalidationText\(fact\)/);
  assert.doesNotMatch(component, /dangerouslySetInnerHTML/);
  assert.match(component, /!canWrite \|\| dirty \|\| conflict \|\| !canAcceptFactProposal/);
});

test('persisted draft presentation separates conflict details from generated proposal evidence', () => {
  assert.equal(typeof review.currentPersistedDrafts, 'function');
  const source = { entryId: 'e', timelineId: 't', title: 'Saved', content: 'Source', status: 'Draft', fingerprint: 'a'.repeat(64) };
  const related = { id: 'r', entryId: 'other', entryNumber: 42, claim: '<img src=x onerror=alert(1)>' };
  const draft = { id: 'd', entryId: 'e', claim: 'Draft', sourceQuote: 'Quote', sourceKind: 'Entry', status: 'Draft', conflictReason: 'must not display' };
  const conflict = { id: 'c', entryId: 'e', claim: '<script>claim</script>', sourceQuote: 'Quote', sourceKind: 'Entry', status: 'Conflict',
    conflictReason: '<b>untrusted reason</b>', relatedFacts: [related], relatedFactsIncomplete: false };
  const state = { source, refreshRequired: false, pendingFacts: [draft, conflict], proposals: [{ additions: [{ claim: 'proposal only' }] }] };
  assert.deepEqual(review.currentPersistedDrafts(state, 'e'), [
    { id: 'd', claim: 'Draft', sourceQuote: 'Quote', sourceKind: 'Entry', status: 'Draft', conflictReason: null, relatedFacts: [], relatedFactsState: 'unavailable' },
    { id: 'c', claim: '<script>claim</script>', sourceQuote: 'Quote', sourceKind: 'Entry', status: 'Conflict', conflictReason: '<b>untrusted reason</b>', relatedFacts: [related], relatedFactsState: 'complete' }
  ]);
  assert.equal(state.pendingFacts[0].conflictReason, 'must not display', 'projection must not mutate the server response');
});

test('persisted draft presentation fails closed on stale or mismatched saved source', () => {
  assert.equal(typeof review.currentPersistedDrafts, 'function');
  const source = { entryId: 'e', timelineId: 't', title: '', content: '', status: 'Draft', fingerprint: 'a'.repeat(64) };
  const state = { source, pendingFacts: [{ id: 'd', entryId: 'e', status: 'Draft', claim: 'saved', sourceQuote: '', sourceKind: 'Entry' }] };
  assert.equal(review.currentPersistedDrafts(state, 'e').length, 1);
  for (const [value, entryId] of [[null, 'e'], [{ ...state, refreshRequired: true }, 'e'], [state, 'other'],
    [{ ...state, source: null }, 'e'], [{ ...state, source: { ...source, fingerprint: 'bad' } }, 'e']]) {
    assert.equal(review.currentPersistedDrafts(value, entryId), null);
  }
  assert.deepEqual(review.currentPersistedDrafts({ ...state, pendingFacts: [{ ...state.pendingFacts[0], entryId: 'other' }] }, 'e'), []);
});

test('conflict related facts distinguish complete, incomplete and unavailable without inventing evidence', () => {
  assert.equal(typeof review.currentPersistedDrafts, 'function');
  const source = { entryId: 'e', timelineId: 't', title: '', content: '', status: 'Draft', fingerprint: 'a'.repeat(64) };
  const conflict = { id: 'c', entryId: 'e', status: 'Conflict', claim: 'Claim', sourceQuote: '', sourceKind: 'Entry' };
  const related = { id: 'r', entryId: 'other', entryNumber: 1, claim: 'Related' };
  const project = extra => review.currentPersistedDrafts({ source, pendingFacts: [{ ...conflict, ...extra }] }, 'e')[0];
  for (const extra of [{}, { relatedFacts: null, relatedFactsIncomplete: null }, { relatedFacts: [], relatedFactsIncomplete: null },
    { relatedFactsIncomplete: false }]) {
    assert.equal(project(extra).relatedFactsState, 'unavailable');
    assert.equal(project(extra).conflictReason, null);
  }
  assert.deepEqual(project({ relatedFacts: [], relatedFactsIncomplete: false }).relatedFacts, []);
  assert.equal(project({ relatedFacts: [], relatedFactsIncomplete: false }).relatedFactsState, 'complete');
  for (const facts of [[], [related]]) {
    const value = project({ relatedFacts: facts, relatedFactsIncomplete: true });
    assert.equal(value.relatedFactsState, 'incomplete'); assert.deepEqual(value.relatedFacts, facts);
  }
  assert.equal(project({ relatedFacts: [related], relatedFactsIncomplete: null }).relatedFactsState, 'unavailable');
  assert.deepEqual(review.currentPersistedDrafts({ source }, 'e'), [], 'old APIs may omit pendingFacts');
  assert.deepEqual(review.currentPersistedDrafts({ source, pendingFacts: [{ ...conflict, status: 'Accepted' }] }, 'e'), []);
});

test('clarification posts only the literal explanation to encoded entry and fact IDs', async () => {
  const calls = [], signal = new AbortController().signal;
  const client = createFactReviewClient(async (...args) => { calls.push(args); return { status: 'Conflict' }; });
  const explanation = '  <script>literal</script>\n😀  ';
  assert.deepEqual(await client.clarify('entry /?', 'fact /?', explanation, { signal }), { status: 'Conflict' });
  assert.equal(calls.length, 1);
  assert.equal(calls[0][0], '/api/entries/entry%20%2F%3F/fact-reconciliation/fact%20%2F%3F/clarify');
  assert.equal(calls[0][1].method, 'POST'); assert.equal(calls[0][1].signal, signal);
  assert.deepEqual(JSON.parse(calls[0][1].body), { explanation });
});

test('clarification receipt requires every server-owned field and coherent outcomes', () => {
  const factId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
  const attemptId = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
  const revisionId = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
  const factVersion = 'dddddddd-dddd-4ddd-8ddd-dddddddddddd';
  const conflict = { factId, status: 'Conflict', reason: 'Still conflicting', relatedIds: [], attemptId,
    revisionId: null, changed: false, factVersion, timelineRevision: 0 };
  const accepted = { ...conflict, status: 'Accepted', reason: null, revisionId, changed: true, timelineRevision: 1 };
  for (const result of [conflict, { ...conflict, revisionId }, { ...conflict, revisionId, changed: true }, accepted])
    assert.equal(review.validClarificationResult(result, factId), true);
  for (const field of Object.keys(conflict)) {
    const result = { ...conflict }; delete result[field];
    assert.equal(review.validClarificationResult(result, factId), false, `missing ${field}`);
  }
  for (const result of [null, { ...accepted, attemptId: { bogus: 'not an audit ID' } },
    { ...accepted, factId: revisionId }, { ...accepted, status: 'Draft' }, { ...accepted, changed: 'true' },
    { ...accepted, revisionId: null }, { ...accepted, factVersion: 'not-a-guid' },
    { ...accepted, timelineRevision: 1.5 }, { ...accepted, timelineRevision: 1e30 },
    { ...accepted, reason: 'unexpected' }, { ...accepted, relatedIds: [revisionId] },
    { ...conflict, reason: null }, { ...conflict, relatedIds: [null] }, { ...conflict, relatedIds: [factId] }])
    assert.equal(review.validClarificationResult(result, factId), false);
});

test('changed clarification versions are nonempty while unchanged versions may be empty', () => {
  const factId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
  const empty = '00000000-0000-0000-0000-000000000000';
  const receipt = { factId, status: 'Conflict', reason: 'Still conflicting', relatedIds: [],
    attemptId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb', revisionId: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
    changed: false, factVersion: empty, timelineRevision: 1 };
  assert.equal(review.validClarificationResult(receipt, factId), true, 'unchanged keeps its previous version');
  assert.equal(review.validClarificationResult({ ...receipt, changed: true }, factId), false, 'changed conflict requires generated version');
  assert.equal(review.validClarificationResult({ ...receipt, status: 'Accepted', reason: null, changed: true }, factId), false, 'accepted revision requires generated version');
});

test('clarification validation accepts literal 4000 UTF-16 units and rejects blank or overlong input', () => {
  for (const value of ['', ' \n\u0085', 'x'.repeat(4001), '😀'.repeat(2001)])
    assert.equal(review.validFactExplanation(value), false);
  for (const value of [' x ', 'x'.repeat(4000), '😀'.repeat(2000)])
    assert.equal(review.validFactExplanation(value), true);
});

test('clarification eligibility uses current persisted conflict provenance, not source edit permission', () => {
  const source = { entryId: 'e', timelineId: 't', title: 'Saved', content: 'Source', status: 'Draft', fingerprint: 'a'.repeat(64) };
  const entry = { id: 'e', timelineId: 't', title: source.title, content: source.content, status: source.status };
  const fact = { id: 'f', entryId: 'e', status: 'Conflict', valid: true, creationReviewId: 'g' };
  const state = { source, lifecycleState: 'Pending', generationId: 'g', canEdit: false, pendingFacts: [fact],
    proposals: [{ proposalId: 'g', state: 'Generated', sourceFingerprint: source.fingerprint }] };
  const allowed = { canWrite: true };
  assert.equal(review.canClarifyPersistedFact(state, entry, fact, allowed), true);
  for (const flags of [{}, { canWrite: true, dirty: true }, { canWrite: true, busy: true },
    { canWrite: true, blocked: true }, { canWrite: true, conflict: true }])
    assert.equal(review.canClarifyPersistedFact(state, entry, fact, flags), false);
  for (const invalid of [{ ...fact, status: 'Draft' }, { ...fact, valid: false },
    { ...fact, creationReviewId: 'old' }, { ...fact, entryId: 'other' }])
    assert.equal(review.canClarifyPersistedFact({ ...state, pendingFacts: [invalid] }, entry, invalid, allowed), false);
  for (const invalid of [{ ...state, refreshRequired: true }, { ...state, source: { ...source, status: 'Accepted' } },
    { ...state, proposals: [] }, { ...state, pendingFacts: [] }])
    assert.equal(review.canClarifyPersistedFact(invalid, entry, fact, allowed), false);
  assert.equal(review.canClarifyPersistedFact(state, { ...entry, content: 'changed' }, fact, allowed), false);
});

test('per-fact reconciliation sends a bodyless POST to encoded IDs and forwards cancellation', async () => {
  const calls = [], signal = new AbortController().signal;
  const client = createFactReviewClient(async (...args) => { calls.push(args); return { status: 'Accepted' }; });
  assert.deepEqual(await client.reconcileFact('entry /?', 'fact /?', { signal, body: 'ignored' }), { status: 'Accepted' });
  assert.equal(calls.length, 1);
  assert.equal(calls[0][0], '/api/entries/entry%20%2F%3F/fact-reconciliation/fact%20%2F%3F');
  assert.equal(calls[0][1].method, 'POST'); assert.equal(calls[0][1].signal, signal);
  assert.equal(calls[0][1].body, undefined);
});

test('per-fact receipt requires the complete coherent server result and coverage', () => {
  const factId = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', related = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
  const coverage = { entries: 2, entriesWithoutCompletedExtraction: 1, currentExtractionState: 'Completed',
    searchStatus: 'BoundedLexicalSearchNotExhaustive' };
  const accepted = { factId, status: 'Accepted', reason: null, relatedIds: [], coverage };
  const conflict = { ...accepted, status: 'Conflict', reason: 'Conflicting evidence', relatedIds: [related] };
  for (const value of [accepted, conflict, { ...conflict, relatedIds: [] }])
    assert.equal(review.validFactReconciliationResult(value, factId.toUpperCase()), true);
  for (const field of Object.keys(accepted)) {
    const value = { ...accepted }; delete value[field];
    assert.equal(review.validFactReconciliationResult(value, factId), false, `missing ${field}`);
  }
  for (const field of Object.keys(coverage)) {
    const value = { ...coverage }; delete value[field];
    assert.equal(review.validFactReconciliationResult({ ...accepted, coverage: value }, factId), false, `missing coverage.${field}`);
  }
  for (const value of [null, { ...accepted, factId: related }, { ...accepted, factId: {} },
    { ...accepted, status: 'Draft' }, { ...accepted, reason: 'unexpected' }, { ...accepted, relatedIds: [related] },
    { ...conflict, reason: null }, { ...conflict, reason: ' '.repeat(2) }, { ...conflict, reason: 'x'.repeat(4001) },
    { ...conflict, relatedIds: [factId] }, { ...conflict, relatedIds: [related, related.toUpperCase()] },
    { ...conflict, relatedIds: [null] }, { ...conflict, relatedIds: Array(201).fill(related) },
    { ...accepted, coverage: null }, { ...accepted, coverage: { ...coverage, entries: -1 } },
    { ...accepted, coverage: { ...coverage, entries: 1.5 } },
    { ...accepted, coverage: { ...coverage, entriesWithoutCompletedExtraction: 3 } },
    { ...accepted, coverage: { ...coverage, currentExtractionState: null } },
    { ...accepted, coverage: { ...coverage, searchStatus: 'Complete' } }])
    assert.equal(review.validFactReconciliationResult(value, factId), false);
  assert.equal(review.validFactReconciliationResult(accepted, 'not-a-guid'), false);
});

test('per-fact Draft eligibility is independent of source edit lock and fenced to current visible generation', () => {
  const source = { entryId: 'e', timelineId: 't', title: 'Saved', content: 'Source', status: 'Draft', fingerprint: 'a'.repeat(64) };
  const entry = { id: 'e', timelineId: 't', title: source.title, content: source.content, status: source.status };
  const fact = { id: 'f', entryId: 'e', status: 'Draft', valid: true, creationReviewId: 'g' };
  const generated = { proposalId: 'g', state: 'Generated', sourceFingerprint: source.fingerprint };
  const state = { source, lifecycleState: 'Pending', generationId: 'g', canEdit: false, pendingFacts: [fact], proposals: [generated] };
  const allowed = { canWrite: true };
  assert.equal(review.canReconcilePersistedFact(state, entry, fact, allowed), true);
  assert.equal(review.canReconcilePersistedFact({ ...state, truncated: true }, entry, fact, allowed), true, 'visible fact can be evaluated without assuming the whole list was loaded');
  for (const flags of [{}, { canWrite: true, dirty: true }, { canWrite: true, busy: true },
    { canWrite: true, blocked: true }, { canWrite: true, conflict: true }])
    assert.equal(review.canReconcilePersistedFact(state, entry, fact, flags), false);
  for (const invalid of [{ ...fact, status: 'Conflict' }, { ...fact, valid: false },
    { ...fact, creationReviewId: 'old' }, { ...fact, entryId: 'other' }])
    assert.equal(review.canReconcilePersistedFact({ ...state, pendingFacts: [invalid] }, entry, invalid, allowed), false);
  for (const invalid of [{ ...state, refreshRequired: true }, { ...state, source: { ...source, status: 'Accepted' } },
    { ...state, lifecycleState: 'Empty' }, { ...state, proposals: [] }, { ...state, pendingFacts: [] },
    { ...state, proposals: [{ ...generated, sourceFingerprint: 'b'.repeat(64) }] }])
    assert.equal(review.canReconcilePersistedFact(invalid, entry, fact, allowed), false);
  assert.equal(review.canReconcilePersistedFact(state, { ...entry, content: 'changed' }, fact, allowed), false);
  assert.equal(review.canReconcilePersistedFact(state, { ...entry, timelineId: 'other' }, fact, allowed), false);
});

test('main entry screen uses fact review, not legacy review-to-PUT application', () => {
  const app = readFileSync(new URL('./App.jsx', import.meta.url), 'utf8');
  const component = readFileSync(new URL('./FactReview.jsx', import.meta.url), 'utf8');
  assert.match(app, /import FactReview from/);
  assert.doesNotMatch(app, /import EntryReview|applyReviewDraft|<EntryReview/);
  assert.doesNotMatch(component, /method: ['\"]PUT|onSave|applyReviewDraft/);
  assert.match(component, /Original saved source/);
  assert.match(component, /Accept fact proposal/);
});
