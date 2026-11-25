import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import * as wizardHelpers from './entryExtractionWizard.js';
import * as factHelpers from './factReview.js';
import * as clarificationHelpers from './entryClarifications.js';
import { createExtractionWizardSession, extractionWizardActions } from './entryExtractionWizard.js';

const entryId = '11111111-1111-1111-1111-111111111111';
const g1 = '22222222-2222-2222-2222-222222222222';
const q1 = '33333333-3333-3333-3333-333333333333';
const g2 = '44444444-4444-4444-4444-444444444444';
const q2 = '55555555-5555-5555-5555-555555555555';
const g3 = '66666666-6666-6666-6666-666666666666';
const fingerprint = 'a'.repeat(64), time = '2026-10-25T12:00:00Z';
const question = (id = q1, generationId = g1) => ({ id, generationId, questionKey: id, question: 'Which team?',
  answer: null, answeredById: null, answeredAtUtc: null, createdAtUtc: time, binding: 'CurrentQuestion', canAnswer: true });
const answered = (row, answer) => ({ ...row, answer, answeredById: entryId, answeredAtUtc: time, canAnswer: false });
const facts = (lifecycleState = 'NotGenerated', generationId = null) => ({ source: { entryId, timelineId: entryId,
  title: 'Saved source', content: 'Original', status: 'Draft', fingerprint }, lifecycleState, generationId,
  canEdit: true, canGenerate: generationId === null, canRegenerate: generationId !== null, refreshRequired: false,
  proposals: generationId ? [{ proposalId: generationId, state: 'Generated', sourceFingerprint: fingerprint,
    additions: [{ claim: 'A candidate', sourceQuote: 'Original', sourceKind: 'Entry' }] }] : [] });
const clarifications = (generationId = null, current = []) => ({ entryId, generationId,
  lifecycleState: current.length ? 'AwaitingClarification' : 'Completed', current, history: [], truncated: false,
  canAnswer: current.length > 0, canResume: current.length > 0 && current.every(row => row.answer !== null), refreshRequired: false });
/** Model independent fact and clarification endpoints and record what the wizard publishes. */
function setup() {
  let f = facts(), c = clarifications(), failure = null, afterResume = null;
  const calls = [], active = [], publications = [];
  const clients = {
    facts: { read: async () => { calls.push('facts GET'); return f; },
      generate: async () => { calls.push('generate'); if (failure) throw failure; f = facts('AwaitingClarification', g1); c = clarifications(g1, [question()]); return f; },
      regenerate: async () => { calls.push('regenerate'); if (failure) throw failure; return f = facts('Pending', g2); } },
    clarifications: { read: async () => { calls.push('questions GET'); return c; },
      answer: async (e, id, generation, answer) => { calls.push(['answer', id, generation, answer]); if (failure) throw failure;
        c = { ...c, current: c.current.map(row => row.id === id ? answered(row, answer) : row) };
        c.canResume = c.current.every(row => row.answer !== null); return c; },
      resume: async (e, generation) => { calls.push(['resume', generation]); if (failure) throw failure;
        if (afterResume) { [f, c] = afterResume; } else { f = facts('Pending', g2); c = clarifications(g2); } return f; }
    }
  };
  const session = createExtractionWizardSession(clients, { entryId, onActiveChange: value => active.push(value),
    onFacts: value => publications.push({ value, busy: session.snapshot().busy }) });
  session.permissions(true);
  return { session, clients, calls, active, publications, set: (nextF, nextC) => { f = nextF; c = nextC; }, fail: error => failure = error,
    nextRound: (nextF, nextC) => afterResume = [nextF, nextC] };
}
const writes = calls => calls.filter(call => Array.isArray(call) || !call.endsWith('GET'));

function rejectedFacts(kept = 17, excluded = 1) {
  const value = facts('NeedsCorrection', g1);
  value.proposals = [];
  value.canDiscardUnsupported = true;
  value.extractionFeedback = { generationId: g1, disposition: 'Rejected', candidateCount: kept + excluded,
    unsupportedCount: excluded, questionCount: 0, issues: ['Numeric'],
    findings: Array.from({ length: kept + excluded }, (_, candidateIndex) => ({ candidateIndex,
      claim: `Candidate ${candidateIndex}`, entityKey: '', entityType: '', claimedSourceQuote: 'Claimed citation',
      fullySupported: candidateIndex < kept, issues: candidateIndex < kept ? [] : ['Numeric'],
      evidence: [{ source: 'entry.content', sourceKind: 'Entry', start: 0, length: 8, text: 'Original' }] })) };
  return value;
}
/** Add a discard receipt and readback without introducing a generation call. */
function continuationSetup(kept = 17, excluded = 1) {
  const x = setup(); x.set(rejectedFacts(kept, excluded), clarifications(g1));
  x.clients.facts.discardUnsupported = async (id, generationId, options) => {
    x.calls.push(['discard', id, generationId]); assert.ok(options.signal);
    const value = facts(kept ? 'Pending' : 'Empty', g2);
    value.proposals[0].additions = rejectedFacts(kept, excluded).extractionFeedback.findings.slice(0, kept)
      .map(finding => ({ claim: finding.claim, sourceQuote: 'Original', sourceKind: 'Entry' }));
    x.set(value, clarifications(g2)); return value;
  };
  return x;
}

test('discard confirmation cancels without writes; deliberate double activation writes once and publishes retained readback once', async () => {
  const x = continuationSetup(); await x.session.open(); x.publications.length = 0;
  assert.equal(extractionWizardActions(x.session.snapshot(), true).discardUnsupported, true);
  x.session.requestDiscard();
  assert.equal(x.session.snapshot().discardConfirmation.unsupportedCount, 1);
  assert.equal(x.session.snapshot().discardConfirmation.keptCount, 17);
  x.session.cancelDiscard(); await x.session.discardUnsupported(); assert.deepEqual(writes(x.calls), []);
  x.session.requestDiscard();
  await Promise.all([x.session.discardUnsupported(), x.session.discardUnsupported()]);
  assert.deepEqual(writes(x.calls), [['discard', entryId, g1]]);
  assert.equal(x.session.snapshot().facts.proposals[0].additions.length, 17);
  assert.equal(x.session.snapshot().facts.generationId, g2);
  assert.equal(x.publications.length, 1); assert.equal(x.publications[0].busy, false);
  assert.match(x.session.snapshot().message, /17.*pending review/);
  assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, true);
});

test('discard is fail-closed for legacy, capability, permissions, refresh and incoherent feedback', async () => {
  const rejected = rejectedFacts();
  for (const value of [
    { ...rejected, canDiscardUnsupported: false }, { ...rejected, canEdit: false },
    { ...rejected, refreshRequired: true },
    { ...rejected, extractionFeedback: { ...rejected.extractionFeedback, findings: undefined } },
    { ...rejected, extractionFeedback: { ...rejected.extractionFeedback, generationId: g3 } },
    { ...rejected, extractionFeedback: { ...rejected.extractionFeedback, candidateCount: 19 } }
  ]) {
    const x = continuationSetup(); x.set(value, clarifications(g1)); await x.session.open();
    assert.equal(extractionWizardActions(x.session.snapshot(), true).discardUnsupported, false);
    x.session.requestDiscard(); await x.session.discardUnsupported(); assert.deepEqual(writes(x.calls), []);
  }
});

test('confirmation is invalidated by refresh, close, dirty/permission epochs and sibling review/source evidence changes', async () => {
  for (const change of ['refresh', 'close', 'dirty', 'review', 'parent-source', 'parent-generation']) {
    const x = continuationSetup(); await x.session.open(); x.session.requestDiscard();
    if (change === 'refresh') await x.session.refresh(true);
    if (change === 'close') { x.session.close(); await x.session.open(); }
    if (change === 'dirty') { x.session.permissions(false); x.session.permissions(true); }
    if (change === 'review') { x.session.permissions(false, true); x.session.permissions(true); }
    if (change.startsWith('parent-')) {
      x.session.permissions(true, false, rejectedFacts());
      const changed = rejectedFacts();
      if (change === 'parent-source') changed.source = { ...changed.source, fingerprint: 'b'.repeat(64) };
      else changed.generationId = g3;
      x.session.permissions(true, false, changed);
    }
    await x.session.discardUnsupported(); assert.deepEqual(writes(x.calls), [], change);
  }
});

test('preflight never silently discards a changed generation, source, count or permission', async () => {
  for (const change of ['source', 'generation', 'count', 'permission']) {
    const x = continuationSetup(); await x.session.open(); x.session.requestDiscard();
    const changed = rejectedFacts();
    if (change === 'source') changed.source = { ...changed.source, fingerprint: 'b'.repeat(64) };
    if (change === 'generation') { changed.generationId = g3; changed.extractionFeedback.generationId = g3; }
    if (change === 'count') changed.extractionFeedback = rejectedFacts(16, 2).extractionFeedback;
    if (change === 'permission') changed.canEdit = false;
    x.set(changed, clarifications(changed.generationId));
    await x.session.discardUnsupported(); assert.deepEqual(writes(x.calls), [], change);
    assert.equal(x.session.snapshot().conflict, true);
  }
});

test('uncertain committed discard, malformed receipt and 409 recover via GET without replay or success claims', async () => {
  for (const mode of ['committed', 'malformed', 'malformed-additions', '409', 'other-generation', 'failed-read']) {
    const x = continuationSetup(); await x.session.open(); x.publications.length = 0; x.session.requestDiscard();
    const discard = x.clients.facts.discardUnsupported;
    x.clients.facts.discardUnsupported = async (...args) => {
      const value = await discard(...args);
      if (mode === 'failed-read') x.clients.facts.read = async () => { throw new Error('offline'); };
      if (mode === 'other-generation') x.set(facts('Pending', g3), clarifications(g3));
      if (mode === 'malformed') return { ...value, proposals: [] };
      if (mode === 'malformed-additions') return { ...value,
        proposals: [{ ...value.proposals[0], additions: 'x'.repeat(17) }] };
      if (mode === 'other-generation') return value;
      throw Object.assign(new Error('unsafe response'), { status: mode === '409' ? 409 : 502 });
    };
    await x.session.discardUnsupported();
    assert.equal(writes(x.calls).length, 1);
    assert.doesNotMatch(x.session.snapshot().message, /17.*pending review/);
    if (mode !== 'other-generation') assert.equal(x.session.snapshot().conflict, true);
    if (mode !== 'failed-read') {
      assert.equal(x.session.snapshot().facts.generationId, mode === 'other-generation' ? g3 : g2);
      assert.equal(x.publications.length, 1);
    }
    x.session.close(); await x.session.open(); await x.session.discardUnsupported();
    assert.equal(writes(x.calls).length, 1);
    assert.doesNotMatch(x.session.snapshot().error, /unsafe response/);
  }
});

test('zero kept produces explicit Empty; late permission/source epochs and disposal cannot publish a discard receipt', async () => {
  const empty = continuationSetup(0, 2); await empty.session.open(); empty.session.requestDiscard(); await empty.session.discardUnsupported();
  assert.equal(empty.session.snapshot().facts.lifecycleState, 'Empty');
  assert.match(empty.session.snapshot().message, /0.*Empty/);
  for (const mode of ['dispose', 'permission', 'source']) {
    const x = continuationSetup(); await x.session.open(); x.publications.length = 0; x.session.requestDiscard();
    let release, signal;
    x.clients.facts.discardUnsupported = (id, generation, options) => {
      x.calls.push(['discard', id, generation]); signal = options.signal;
      return new Promise(resolve => release = resolve);
    };
    const pending = x.session.discardUnsupported();
    while (!release) await Promise.resolve();
    if (mode === 'dispose') x.session.dispose();
    if (mode === 'permission') { x.session.permissions(false); x.session.permissions(true); }
    if (mode === 'source') {
      const changed = rejectedFacts(); changed.source = { ...changed.source, fingerprint: 'b'.repeat(64) };
      x.session.permissions(true, false, changed); x.set(changed, clarifications(g1));
    }
    release(facts('Pending', g2)); await pending;
    assert.equal(signal.aborted, mode === 'dispose');
    assert.equal(writes(x.calls).length, 1);
    assert.doesNotMatch(x.session.snapshot().message, /17.*pending review/);
    if (mode === 'dispose') assert.equal(x.publications.length, 0);
    else assert.equal(x.session.snapshot().facts.generationId, g1, 'fresh GET wins over obsolete receipt');
  }
});

/** Model focus and key events without starting a browser. */
function keyboardFixture() {
  const document = { activeElement: null, defaultView: { getComputedStyle: node => ({ visibility: node.visibility }) } };
  const control = (tabIndex = 0) => ({ tabIndex, disabled: false, hidden: false, rendered: true, visibility: 'visible',
    matches: function (selector) { assert.equal(selector, ':disabled'); return this.disabled; },
    closest: function (selector) { assert.equal(selector, '[hidden], [inert]'); return this.hidden; },
    getClientRects: function () { return this.rendered ? [{}] : []; },
    focus: function () { document.activeElement = this; } });
  const first = control(), middle = control(), last = control();
  const dialog = { ownerDocument: document, controls: [first, middle, last],
    querySelectorAll: function () { return this.controls; }, focus() { document.activeElement = this; } };
  const press = (active, options = {}) => {
    document.activeElement = active;
    const event = { key: 'Tab', currentTarget: dialog, defaultPrevented: false,
      preventDefault() { this.defaultPrevented = true; }, ...options };
    wizardHelpers.handleExtractionWizardTab(event);
    return { prevented: event.defaultPrevented, active: document.activeElement };
  };
  return { control, document, dialog, first, middle, last, press };
}

test('Tab boundaries wrap both directions, leaving interior navigation and text entry native', () => {
  const { first, middle, last, press } = keyboardFixture();
  assert.deepEqual(press(last), { prevented: true, active: first });
  assert.deepEqual(press(first, { shiftKey: true }), { prevented: true, active: last });
  assert.deepEqual(press(middle), { prevented: false, active: middle });
  assert.deepEqual(press(middle, { shiftKey: true }), { prevented: false, active: middle });
  for (const key of ['Escape', 'a', 'ArrowLeft', 'Enter']) {
    assert.deepEqual(press(last, { key }), { prevented: false, active: last });
  }
  for (const modifier of ['ctrlKey', 'altKey', 'metaKey', 'defaultPrevented']) {
    const result = press(last, { [modifier]: true });
    assert.equal(result.active, last, `${modifier} must not move focus`);
    assert.equal(result.prevented, modifier === 'defaultPrevented');
  }
});

test('Tab boundaries recalculate visible enabled tabbables on every keydown', () => {
  const { dialog, first, middle, last, press } = keyboardFixture();
  const skipped = [first, middle, last].map(node => ({ ...node }));
  skipped[0].hidden = true; skipped[1].rendered = false; skipped[2].visibility = 'hidden';
  const negative = { ...middle, tabIndex: -1 }, disabled = { ...last, disabled: true };
  dialog.controls = [first, ...skipped, negative, middle, disabled, last];
  assert.deepEqual(press(last), { prevented: true, active: first });
  last.disabled = true;
  assert.deepEqual(press(middle), { prevented: true, active: first });
  last.disabled = false; first.visibility = 'collapse';
  assert.deepEqual(press(middle, { shiftKey: true }), { prevented: true, active: last });
  assert.deepEqual(press(first), { prevented: true, active: middle }, 'recover from a no-longer-tabbable active element');
});

test('Tab handles one or zero controls and honors positive tabindex ordering', () => {
  const { control, dialog, first, middle, last, press } = keyboardFixture();
  dialog.controls = [middle];
  for (const shiftKey of [false, true]) assert.deepEqual(press(middle, { shiftKey }), { prevented: true, active: middle });
  dialog.controls = [];
  for (const shiftKey of [false, true]) assert.deepEqual(press(dialog, { shiftKey }), { prevented: true, active: dialog });
  const positive = control(1);
  dialog.controls = [first, middle, positive, last];
  assert.deepEqual(press(last), { prevented: true, active: positive });
  assert.deepEqual(press(positive, { shiftKey: true }), { prevented: true, active: last });
});

test('explicit Extract starts once; close/reopen is GET-only and retains drafts', async () => {
  const x = setup();
  await Promise.all([x.session.start('generate'), x.session.start('generate')]);
  assert.deepEqual(writes(x.calls), ['generate']);
  assert.equal(x.session.snapshot().open, true);
  x.session.draft(q1, 'Human draft'); x.session.close(); await x.session.open();
  assert.deepEqual(writes(x.calls), ['generate']); assert.equal(x.session.snapshot().drafts[q1], 'Human draft');
});

test('opening after createEntrySaveAction or reloading saved answers never generates', async () => {
  const x = setup(); x.set(facts('AwaitingClarification', g1), clarifications(g1, [answered(question(), 'Persisted')]));
  await x.session.open(); assert.deepEqual(writes(x.calls), []);
  assert.equal(x.session.snapshot().state.current[0].answer, 'Persisted');
  x.session.close(); await x.session.open(); assert.deepEqual(writes(x.calls), []);
});

test('Save and continue serially persists every typed answer before one server-ready resume', async () => {
  const x = setup(); x.set(facts('AwaitingClarification', g1), clarifications(g1, [question(), question(q2)]));
  await x.session.open(); x.session.draft(q1, 'First'); x.session.draft(q2, 'Second');
  await Promise.all([x.session.saveAndContinue(), x.session.saveAndContinue()]);
  assert.deepEqual(writes(x.calls), [['answer', q1, g1, 'First'], ['answer', q2, g1, 'Second'], ['resume', g1]]);
  assert.equal(x.session.snapshot().facts.generationId, g2); assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, true);
});

test('partial saves do not generate, and server readiness cannot be inferred from filled drafts', async () => {
  const x = setup(); x.set(facts('AwaitingClarification', g1), clarifications(g1, [question(), question(q2)]));
  await x.session.open(); x.session.draft(q1, 'First'); await x.session.saveAndContinue();
  assert.deepEqual(writes(x.calls), [['answer', q1, g1, 'First']]);
  assert.equal(x.session.snapshot().state.current[1].answer, null);
  x.session.draft(q2, 'Second'); await x.session.save(q2);
  assert.equal(writes(x.calls).length, 2, 'individual partial save never resumes even when ready');
  x.set(facts('AwaitingClarification', g1), { ...clarifications(g1, [answered(question(), 'First'), answered(question(q2), 'Second')]), canResume: false });
  await x.session.refresh(true); await x.session.saveAndContinue(); assert.equal(writes(x.calls).length, 2);
});

test('a second verifier clarification round stays in the same session and uses the new generation', async () => {
  const x = setup(); await x.session.start('generate'); x.session.draft(q1, 'First round');
  x.nextRound(facts('AwaitingClarification', g2), clarifications(g2, [question(q2, g2)]));
  await x.session.saveAndContinue(); assert.equal(x.session.snapshot().state.generationId, g2);
  assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, false);
  x.session.draft(q2, 'Second round'); x.nextRound(facts('Empty', g3), clarifications(g3)); await x.session.saveAndContinue();
  assert.deepEqual(writes(x.calls).slice(-2), [['answer', q2, g2, 'Second round'], ['resume', g2]]);
  assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, true);
});

test('uncertain answer outcomes stop the batch and never replay on reopen or background refresh', async () => {
  const x = setup(); x.set(facts('AwaitingClarification', g1), clarifications(g1, [question(), question(q2)]));
  await x.session.open(); x.session.draft(q1, 'Retain'); x.session.draft(q2, 'Later'); x.fail(new Error('offline'));
  await x.session.saveAndContinue(); x.session.close(); await x.session.open(); await x.session.refresh(); await x.session.saveAndContinue();
  assert.deepEqual(writes(x.calls), [['answer', q1, g1, 'Retain']]);
  assert.equal(x.session.snapshot().conflict, true); assert.equal(x.session.snapshot().drafts[q1], 'Retain');
});

test('uncertain paid outcomes require explicit refresh then a new explicit action, never automatic replay', async () => {
  for (const kind of ['generate', 'resume', 'regenerate']) {
    const x = setup();
    if (kind === 'resume') x.set(facts('AwaitingClarification', g1), clarifications(g1, [answered(question(), 'Saved')]));
    if (kind === 'regenerate') x.set(facts('NeedsCorrection', g1), clarifications(g1));
    x.fail(new Error('unknown outcome'));
    if (kind === 'resume') { await x.session.open(); await x.session.saveAndContinue(); } else await x.session.start(kind);
    x.session.close(); await x.session.open(); await x.session.refresh();
    if (kind === 'resume') await x.session.saveAndContinue(); else await x.session.start(kind);
    assert.equal(writes(x.calls).length, 1); assert.equal(x.session.snapshot().conflict, true);
    x.fail(null); await x.session.refresh(true);
    if (kind === 'resume') await x.session.saveAndContinue(); else await x.session.start(kind);
    assert.equal(writes(x.calls).length, 2);
  }
});

test('uncertain resume after confirmed saves does not claim that no model run was requested', async () => {
  const x = setup(); await x.session.start('generate'); x.session.draft(q1, 'Saved first');
  x.clients.clarifications.resume = async () => { x.calls.push(['resume', g1]); throw new Error('unknown'); };
  await x.session.saveAndContinue();
  assert.deepEqual(writes(x.calls), ['generate', ['answer', q1, g1, 'Saved first'], ['resume', g1]]);
  assert.equal(x.session.snapshot().conflict, true);
  assert.doesNotMatch(x.session.snapshot().message, /No model run was requested/);
});

test('closing during paid processing does not abort it or permit a duplicate on reopen', async () => {
  const x = setup(); let release, signal;
  x.clients.facts.generate = async (id, options) => { x.calls.push('generate'); signal = options?.signal; return new Promise(resolve => release = resolve); };
  const pending = x.session.start('generate');
  while (!release) await Promise.resolve();
  x.session.close(); await x.session.open(); await x.session.start('generate');
  assert.equal(signal?.aborted ?? false, false); assert.deepEqual(writes(x.calls), ['generate']);
  x.set(facts('Pending', g1), clarifications(g1)); release(facts('Pending', g1)); await pending;
  assert.equal(x.session.snapshot().busy, false); assert.equal(x.session.snapshot().facts.generationId, g1);
  assert.deepEqual(x.active, [true, false]);
});

test('only source-matched completed Generated or Empty evidence permits handoff, never planning/acceptance', async () => {
  const x = setup();
  for (const lifecycle of ['Pending', 'Empty', 'NeedsCorrection', 'AwaitingClarification', 'Loading', 'Retry', 'Failed', 'Reconciled']) {
    x.set(facts(lifecycle, g1), clarifications(g1)); await x.session.open();
    assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, ['Pending', 'Empty'].includes(lifecycle));
  }
  for (const bad of [{ ...facts('Pending', g1), refreshRequired: true }, { ...facts('Pending', g1), source: null },
    { ...facts('Pending', g1), proposals: [{ ...facts('Pending', g1).proposals[0], sourceFingerprint: 'b'.repeat(64) }] }]) {
    x.set(bad, clarifications(g1)); await x.session.refresh(true); assert.equal(extractionWizardActions(x.session.snapshot(), true).continue, false);
  }
  assert.deepEqual(writes(x.calls), []);
});

test('dirty/permission changes and mixed generation reads fail closed, retaining drafts', async () => {
  const x = setup(); await x.session.start('generate'); x.session.draft(q1, 'Keep');
  x.session.permissions(false); await x.session.saveAndContinue(); assert.deepEqual(writes(x.calls), ['generate']);
  x.session.permissions(true); x.set(facts('AwaitingClarification', g2), clarifications(g1, [question()]));
  await x.session.refresh(true); await x.session.saveAndContinue();
  assert.deepEqual(writes(x.calls), ['generate']); assert.equal(x.session.snapshot().drafts[q1], 'Keep');
  assert.equal(extractionWizardActions(x.session.snapshot(), true).saveAndContinue, false);
});

test('unconfirmed answer receipts and permission changes during writes never advance or resume', async () => {
  for (const mode of ['unconfirmed', 'permission', 'source']) {
    const x = setup(); await x.session.start('generate'); x.session.draft(q1, 'Keep');
    x.clients.clarifications.answer = async () => {
      x.calls.push('answer');
      if (mode === 'permission') { x.session.permissions(false); x.session.permissions(true); }
      if (mode === 'source') x.set({ ...facts('AwaitingClarification', g1), source: { ...facts().source, fingerprint: 'b'.repeat(64) } }, clarifications(g1, [answered(question(), 'Keep')]));
      return clarifications(g1, [answered(question(), mode === 'unconfirmed' ? 'Different' : 'Keep')]);
    };
    await x.session.saveAndContinue(); assert.deepEqual(writes(x.calls), ['generate', 'answer']);
    assert.equal(x.session.snapshot().conflict, true);
    if (mode !== 'source') assert.equal(x.session.snapshot().drafts[q1], 'Keep');
  }
});

test('Extract is fenced to the source and generation displayed when clicked, even on first open', async () => {
  for (const changed of [
    { ...facts(), source: { ...facts().source, fingerprint: 'b'.repeat(64) } },
    facts('NeedsCorrection', g1)
  ]) {
    const x = setup(); x.set(changed, clarifications(changed.generationId));
    await x.session.start('generate', facts());
    assert.deepEqual(writes(x.calls), []); assert.equal(x.session.snapshot().conflict, true);
  }
});

test('a known successful first answer stays persisted if the second save becomes uncertain', async () => {
  const x = setup(); x.set(facts('AwaitingClarification', g1), clarifications(g1, [question(), question(q2)]));
  await x.session.open(); x.session.draft(q1, 'First'); x.session.draft(q2, 'Second');
  const answer = x.clients.clarifications.answer;
  x.clients.clarifications.answer = async (...args) => {
    if (args[1] === q2) { x.calls.push(['answer', q2]); throw new Error('connection lost'); }
    return answer(...args);
  };
  await x.session.saveAndContinue();
  assert.equal(x.session.snapshot().state.current[0].answer, 'First');
  assert.equal(x.session.snapshot().drafts[q1], undefined); assert.equal(x.session.snapshot().drafts[q2], 'Second');
  assert.equal(x.session.snapshot().conflict, true);
  x.session.close(); await x.session.open(); assert.equal(writes(x.calls).length, 2);
});

test('actual modal renders escaped source support, Empty, read-only results and fenced correction controls', () => {
  const require = createRequire(import.meta.url), React = require('react');
  const { renderToStaticMarkup } = require('react-dom/server'), { transformSync } = require('esbuild');
  const f = facts('Pending', g1);
  f.proposals[0].additions[0] = { claim: '<script>candidate</script>', sourceQuote: '<img src=x>', sourceKind: 'Entry' };
  const view = { entryId, facts: f, state: clarifications(g1), drafts: {}, open: true, busy: false, loading: false, conflict: false };
  const session = { snapshot: () => view, permissions() {} };
  const load = filename => {
    const code = transformSync(readFileSync(new URL(filename, import.meta.url), 'utf8'), { loader: 'jsx', format: 'cjs' }).code;
    const module = { exports: {} };
    const fakeRequire = name => name === './api.js' ? { api: () => { throw new Error('No provider calls'); } }
      : name === './factReview.js' ? factHelpers : name === './entryClarifications.js' ? clarificationHelpers
      : name === './entryExtractionWizard.js' ? { ...wizardHelpers, createExtractionWizardSession: () => session }
      : name === './EntryClarifications.jsx' ? load(name) : require(name);
    new Function('require', 'module', 'exports', code)(fakeRequire, module, module.exports);
    return module.exports;
  };
  const Component = load('./EntryExtractionWizard.jsx').default;
  const render = canWrite => renderToStaticMarkup(React.createElement(Component, { entryId, facts: view.facts, canWrite }));
  const approved = render(true);
  assert.match(approved, /&lt;script&gt;candidate/); assert.match(approved, /&lt;img src=x&gt;/); assert.doesNotMatch(approved, /<script>/);
  assert.match(approved, /aria-labelledby=/); assert.match(approved, /model cost/);
  assert.doesNotMatch(approved, /disabled=""[^>]*>Continue to reconciliation/);
  assert.match(render(false), /&lt;script&gt;candidate/, 'readers still see source support');
  view.facts = facts('Empty', g1); view.facts.proposals[0].additions = [];
  assert.match(render(true), /No candidates in this completed generation/);
  view.facts = facts('NeedsCorrection', g1);
  const rejected = render(true); assert.match(rejected, /Semantic verification rejected/);
  assert.match(rejected, /Regenerate \(model run\)/); assert.match(rejected, /disabled=""[^>]*>Continue to reconciliation/);
  assert.doesNotMatch(rejected, /<strong>A candidate/);
  view.facts = rejectedFacts();
  view.facts.extractionFeedback.findings[17].claim = '<img src=x onerror="alert(1)">';
  view.facts.extractionFeedback.findings[17].claimedSourceQuote = '<script>citation</script>';
  view.facts.extractionFeedback.findings[17].evidence[0].text = '<svg onload="alert(1)">';
  const partial = render(true);
  assert.match(partial, /17 candidates kept pending review/);
  assert.match(partial, /Discard 1 unsupported candidate and continue/);
  assert.match(partial, /Numeric/); assert.match(partial, /Claimed citation \(not verified evidence\)/);
  assert.match(partial, /Canonical source\/answer evidence/);
  assert.match(partial, /&lt;img src=x/); assert.match(partial, /&lt;script&gt;citation/); assert.match(partial, /&lt;svg/);
  assert.doesNotMatch(partial, /<img|<script>|<svg/);
  view.facts = rejectedFacts(0, 2);
  assert.match(render(true), /0 candidates kept pending review/);
  assert.match(render(true), /Empty/);
  view.conflict = true;
  assert.doesNotMatch(render(true), />Regenerate \(model run\)</);
});

test('transactions publish facts once after settlement, not preflight or intermediate receipts', async () => {
  const x = setup();
  await x.session.start('generate');
  assert.equal(x.publications.length, 1);
  assert.equal(x.publications[0].busy, false);
  assert.equal(x.publications[0].value.generationId, g1);
  x.publications.length = 0; x.session.draft(q1, 'Saved');
  await x.session.saveAndContinue();
  assert.equal(x.publications.length, 1);
  assert.equal(x.publications[0].busy, false);
  assert.equal(x.publications[0].value.generationId, g2);
});

test('explicit refresh joining an automatic read clears conflict without another GET', async () => {
  const x = setup(); x.fail(new Error('uncertain')); await x.session.start('generate');
  assert.equal(x.session.snapshot().conflict, true);
  let resolve; const response = new Promise(done => resolve = done);
  const reads = x.calls.length;
  x.clients.facts.read = async () => { x.calls.push('facts GET'); return response; };
  const automatic = x.session.refresh(); const manual = x.session.refresh(true);
  resolve(facts()); await Promise.all([automatic, manual]);
  assert.equal(x.calls.length - reads, 2, 'one facts GET and one questions GET');
  assert.equal(x.session.snapshot().conflict, false);
});

test('uncertain writes publish only the settled GET recovery, never replay', async () => {
  const x = setup(); x.fail(new Error('unknown'));
  await x.session.start('generate');
  assert.deepEqual(writes(x.calls), ['generate']);
  assert.equal(x.publications.length, 1); assert.equal(x.publications[0].busy, false);
  assert.equal(x.session.snapshot().conflict, true);
});

test('a slow paid request keeps publications deferred, including failed final recovery', async () => {
  const x = setup(); let resolve;
  x.clients.facts.generate = () => { x.calls.push('generate'); return new Promise(done => resolve = done); };
  const pending = x.session.start('generate');
  while (!resolve) await Promise.resolve();
  assert.equal(x.publications.length, 0); assert.equal(x.session.snapshot().busy, true);
  x.clients.facts.read = async () => { x.calls.push('facts GET'); throw new Error('recovery offline'); };
  resolve(facts('Pending', g1)); await pending;
  assert.equal(x.publications.length, 1); assert.equal(x.publications[0].busy, false);
  assert.equal(x.publications[0].value.generationId, g1);
  assert.deepEqual(writes(x.calls), ['generate']); assert.equal(x.session.snapshot().conflict, true);
});

test('navigation aborts wizard transport and ignores late facts from the previous entry', async () => {
  const x = setup(); let resolve, signal;
  x.clients.facts.read = (id, options) => { signal = options?.signal; return new Promise(done => resolve = done); };
  const pending = x.session.open(); x.session.dispose();
  assert.equal(signal?.aborted, true);
  resolve(facts()); await pending;
  assert.equal(x.publications.length, 0); assert.equal(x.session.snapshot().facts, null);
});

test('external writes and permission epochs fence late wizard reads, even while already read-only', async () => {
  for (const mode of ['write', 'permission', 'already-read-only']) {
    const x = setup(); let resolve, signal;
    if (mode === 'already-read-only') x.session.permissions(false);
    x.clients.facts.read = (id, options) => { signal = options.signal; return new Promise(done => resolve = done); };
    const pending = x.session.open(); x.session.close();
    if (mode === 'permission') {
      x.session.permissions(false); x.session.permissions(true);
    } else {
      x.session.permissions(false, true); // A sibling starts reconciliation/acceptance.
      x.session.permissions(mode !== 'already-read-only', false);
    }
    resolve(facts('Pending', g1)); await pending;
    assert.equal(signal.aborted, false, 'external writes fence results without transport cancellation');
    assert.equal(x.publications.length, 0, `${mode}: pre-write permissions must never reach App`);
    assert.equal(x.session.snapshot().facts, null);
    x.clients.facts.read = async () => ({ ...facts('Reconciled', g1), canEdit: false });
    x.set(facts('Reconciled', g1), clarifications(g1));
    await x.session.refresh(true);
    assert.equal(x.publications.length, 1, 'a new explicit GET can recover without replay');
    assert.equal(x.publications[0].value.canEdit, false);
    assert.deepEqual(writes(x.calls), []);
  }
});

test('an obsolete wizard read error cannot replace a later external-write epoch', async () => {
  const x = setup(); let reject;
  x.clients.facts.read = () => new Promise((_, fail) => reject = fail);
  const pending = x.session.open();
  x.session.permissions(false, true); x.session.permissions(true, false);
  reject(new Error('obsolete read failed')); await pending;
  assert.equal(x.session.snapshot().conflict, false);
  assert.equal(x.session.snapshot().error, '');
  assert.equal(x.publications.length, 0);
});

test('closing alone retains a legitimate read and publishes its saved recovery', async () => {
  const x = setup(); let resolve, signal;
  x.clients.facts.read = (id, options) => { signal = options.signal; return new Promise(done => resolve = done); };
  const pending = x.session.open(); x.session.close();
  resolve(facts()); await pending;
  assert.equal(signal.aborted, false);
  assert.equal(x.publications.length, 1);
  assert.equal(x.session.snapshot().open, false);
  assert.equal(x.session.snapshot().facts.lifecycleState, 'NotGenerated');
});

test('wizard has no periodic reads; Loading and Retry explain explicit manual recovery', () => {
  const modal = readFileSync(new URL('./EntryExtractionWizard.jsx', import.meta.url), 'utf8');
  assert.doesNotMatch(modal, /setInterval|clearInterval/);
  assert.match(modal, /[Nn]o automatic refresh/);
});

test('modal integration uses native dialog, same wizard after save, and no standalone clarification client', () => {
  const app = readFileSync(new URL('./App.jsx', import.meta.url), 'utf8');
  const modal = readFileSync(new URL('./EntryExtractionWizard.jsx', import.meta.url), 'utf8');
  assert.equal((app.match(/<EntryExtractionWizard/g) || []).length, 2);
  assert.doesNotMatch(app, /<EntryClarifications/);
  assert.match(modal, /<dialog/); assert.match(modal, /showModal\(\)/); assert.match(modal, /onCancel=/);
  assert.match(modal, /\.focus\(/); assert.match(modal, /does not cancel/);
  assert.match(modal, /Continue to reconciliation/); assert.match(modal, /Save and continue/);
  assert.match(app, /initialOpen=\{receipt\?\.id === id\}/);
  assert.doesNotMatch(modal, /\.plan\(|\.accept\(/);
});
