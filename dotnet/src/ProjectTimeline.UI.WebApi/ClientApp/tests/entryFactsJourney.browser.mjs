// Offline interaction test. Real React/Vite/Chromium; synthetic authorized API only.
// node tests/entryFactsJourney.browser.mjs <existing-playwright-index.mjs> <chrome.exe> [--persisted-drafts-only|--clarification-only]
import assert from 'node:assert/strict';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { readFileSync } from 'node:fs';
import { createHash } from 'node:crypto';
const fixtures = JSON.parse(readFileSync(new URL('./entryFactsJourney.fixtures.json', import.meta.url), 'utf8'));
import { createServer } from '../node_modules/vite/dist/node/index.js';
import react from '../node_modules/@vitejs/plugin-react/dist/index.js';

const { chromium } = await import(pathToFileURL(process.argv[2]).href);
const root = fileURLToPath(new URL('..', import.meta.url));
const server = await createServer({ root, configFile: false, envFile: false, plugins: [react()],
  cacheDir: 'C:/Windows/Temp/project-timeline-t74-ui-vite-cache',
  server: { host: '127.0.0.1', port: 5179, strictPort: true } });
let browser, releaseDraftRead, testFailure, testFailed = false;
const persistedOnly = process.argv[4] === '--persisted-drafts-only';
const clarificationOnly = process.argv[4] === '--clarification-only';
const reconciliationOnly = process.argv[4] === '--persisted-reconciliation-only';
try {
  await server.listen();
  browser = await chromium.launch({ executablePath: process.argv[3], headless: true });
  const context = await browser.newContext();
  const page = await context.newPage();
  const errors = [], calls = [], entries = new Map(), states = new Map();
  let nextEntry = 0, nextGeneration = 0, nextProposal = 0, failGeneration = false, emptyGeneration = false, readOnly = false;
  let releaseRead, delayedRead, releaseSave, delayedSave, notifySaved;
  let delayDraftRead, notifyDraftRead, notifyDraftSettled;
  let clarifyOutcome = 'unchanged', clarifyResponse, delayClarify, notifyClarify, releaseClarify;
  let reconcileOutcomes = [], delayReconcile, notifyReconcile, releaseReconcile, failReconcileRead = false;
  let delayGeneration, notifyGeneration, releaseGeneration;
  const reconFacts = ['30000000-0000-4000-8000-000000000011', '30000000-0000-4000-8000-000000000012'];
  const conflictId = '30000000-0000-4000-8000-000000000001';
  const auditId = '40000000-0000-4000-8000-000000000001';
  const revisionId = '50000000-0000-4000-8000-000000000001';
  const factVersion = '60000000-0000-4000-8000-000000000001';
  const entryId = number => `10000000-0000-4000-8000-${String(number).padStart(12, '0')}`;
  const generationId = number => `20000000-0000-4000-8000-${String(number).padStart(12, '0')}`;
  const coverage = { currentExtractionState: 'Completed', entriesWithoutCompletedExtraction: 0 };
  const candidate = claim => ({ claim, entityKey: 'atlas', entityType: 'Project', sourceQuote: claim, sourceKind: 'Entry' });
  /** Rebuild saved source identity from the mock entry so edits invalidate older proposals. */
  const sourceFor = id => {
    const entry = entries.get(id);
    const fingerprint = createHash('sha256').update(JSON.stringify({ Id: id, TimelineId: entry.timelineId,
      EntryNumber: entry.entryNumber, AuthorId: 'u', Title: entry.title, Content: entry.content })).digest('hex').toUpperCase();
    return { entryId: id, timelineId: entry.timelineId, title: entry.title, content: entry.content, status: entry.status, fingerprint };
  };
  const effective = new Map();
  entries.set('prior-entry', { id: 'prior-entry', timelineId: 't', entryNumber: 0, title: fixtures.prior.title, content: fixtures.prior.content, status: 'Draft', artifacts: [], author: { displayName: 'Offline user' } });
  const priorFact = { ...fixtures.prior.candidate, id: 'old-fact', entryId: 'prior-entry', valid: true, creationReviewId: 'prior-accepted', invalidationReviewId: null, extractionJobId: null, invalidatedByFactId: null };
  effective.set(priorFact.id, priorFact);
  const draft = (id, state, additions = [], extra = {}) => ({ proposalId: id, state, status: state, ready: false, additions, invalidations: [], questions: [], warnings: [], coverage, ...extra });
  const baseState = () => ({ source: null, refreshRequired: false, facts: [], proposals: [], candidates: [candidate('WRONG ROOT CANDIDATE')], processing: [], coverage, truncated: false, lifecycleState: 'NotGenerated', generationId: null, canEdit: true, canGenerate: true, canRegenerate: false });
  states.set('prior-entry', { ...baseState(), source: sourceFor('prior-entry'), lifecycleState: 'Reconciled', canEdit: false, canGenerate: false, facts: [priorFact],
    proposals: [draft('prior-accepted', 'Accepted', [fixtures.prior.candidate], { sourceFingerprint: sourceFor('prior-entry').fingerprint })] });
  const sourcePath = id => `/projects/p/timelines/t/entries/${/^e\d+$/.test(id) ? entryId(Number(id.slice(1))) : id}`;
  const origin = 'http://127.0.0.1:5179';
  page.on('pageerror', e => { errors.push(e.message); console.error('Browser error:', e.message); });
  await context.addInitScript(() => localStorage.setItem('projectTimelineToken', 'offline-synthetic-token'));
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname, method = request.method();
    if (url.origin !== origin) return route.abort();
    if (!path.startsWith('/api/')) return route.continue();
    calls.push({ path, method, body: request.postData() });
    const respond = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) });
    if (persistedOnly && method !== 'GET') { errors.push(`Unexpected write ${method} ${path}`); return respond({}, 405); }
    if (path === '/api/me') return respond({ id: 'u', email: 'offline@example.test', displayName: 'Offline user', roleCode: readOnly ? 'User' : 'Admin' });
    if (path === '/api/projects/p') return respond({ id: 'p', code: 'P', name: 'Offline project', ownerId: 'owner' });
    if (path === '/api/projects/p/participants') return respond([{ id: 'part', userId: 'u', projectRoleName: 'Reviewer' }]);
    if (path === '/api/projects') return respond([]);
    if (path === '/api/timelines/t') return respond({ id: 't', projectId: 'p', code: 'T', name: 'Offline timeline' });
    if (path === '/api/timelines/t/entries' && method === 'POST') {
      const id = entryId(++nextEntry), body = request.postDataJSON();
      const entry = { ...body, id, timelineId: 't', entryNumber: nextEntry, author: { displayName: 'Offline user' }, artifacts: [] };
      entries.set(id, entry); states.set(id, { ...baseState(), source: sourceFor(id) });
      if (delayedSave) { const wait = delayedSave; delayedSave = null; notifySaved(); await wait; }
      return respond(entry);
    }
    const match = path.match(/^\/api\/entries\/([^/]+)(.*)$/);
    if (!match) { errors.push(`Unexpected API ${method} ${path}`); return respond({}, 404); }
    const [, id, tail] = match, state = states.get(id);
    if (!tail && method === 'GET') return respond(entries.get(id));
    if (!tail && method === 'PUT') {
      assert.equal(state.canEdit, true, 'source cannot be saved after acceptance');
      Object.assign(entries.get(id), request.postDataJSON());
      state.proposals.forEach(p => { p.state = 'Superseded'; });
      Object.assign(state, { source: sourceFor(id), refreshRequired: false, lifecycleState: 'NotGenerated', generationId: null, canRegenerate: false });
      return respond(entries.get(id));
    }
    if (tail === '/facts') {
      if (reconciliationOnly && failReconcileRead) { failReconcileRead = false; return respond({}, 502); }
      const snapshot = structuredClone(state);
      // Bounded history still includes the active generated proposal if present.
      if (snapshot.proposals.length > 50) {
        const generated = snapshot.proposals.find(p => p.proposalId === snapshot.generationId && p.state === 'Generated');
        snapshot.proposals = snapshot.proposals.filter(p => p.proposalId !== generated?.proposalId).slice(0, generated ? 49 : 50).concat(generated ? [generated] : []);
        snapshot.truncated = true;
      }
      if (persistedOnly && id === 'draft-a' && delayDraftRead) {
        const wait = delayDraftRead; delayDraftRead = null; notifyDraftRead(); await wait;
        try { await respond(snapshot); } catch (error) {
          if (!request.failure()) errors.push(`Delayed response failed: ${error.message}`);
        } finally { notifyDraftSettled(); }
        return;
      }
      if (delayedRead) { const wait = delayedRead; delayedRead = null; await wait; }
      if (readOnly) Object.assign(snapshot, { canEdit: false, canGenerate: false, canRegenerate: false });
      return respond(snapshot);
    }
    if (tail === '/fact-clarifications' && method === 'GET') return respond({ entryId: id, generationId: state.generationId,
      lifecycleState: state.lifecycleState, current: [], history: [], truncated: false, canAnswer: false, canResume: false,
      refreshRequired: state.refreshRequired });
    if (clarificationOnly && method === 'POST' && /^\/fact-reconciliation\/[^/]+\/clarify$/.test(tail)) {
      assert.equal(id, 'draft-a'); assert.equal(tail, `/fact-reconciliation/${conflictId}/clarify`);
      const body = request.postDataJSON(); assert.deepEqual(Object.keys(body), ['explanation']);
      if (delayClarify) { const wait = delayClarify; delayClarify = null; notifyClarify(); await wait; }
      if (typeof clarifyOutcome === 'number') return respond({ detail: 'untrusted provider secret' }, clarifyOutcome);
      if (clarifyResponse) return respond(clarifyResponse);
      const fact = state.pendingFacts[0];
      if (clarifyOutcome === 'conflict') Object.assign(fact, { claim: 'Refreshed <b>conflict</b>', conflictReason: 'Refreshed <script>reason</script>' });
      if (clarifyOutcome === 'accepted') {
        state.pendingFacts = []; state.facts = [{ ...fact, status: 'Accepted', valid: true, claim: 'Authoritative accepted fact' }];
        state.lifecycleState = 'Reconciled'; state.canEdit = false; priorFact.valid = false;
      }
      return respond({ factId: fact.id, status: clarifyOutcome === 'accepted' ? 'Accepted' : 'Conflict',
        reason: clarifyOutcome === 'accepted' ? null : fact.conflictReason, relatedIds: [], attemptId: auditId,
        revisionId: clarifyOutcome === 'unchanged' ? null : revisionId, changed: clarifyOutcome !== 'unchanged',
        factVersion, timelineRevision: 1 });
    }
    if (reconciliationOnly && method === 'POST' && /^\/fact-reconciliation\/[^/]+$/.test(tail)) {
      assert.equal(request.postData(), null); const factId = tail.split('/').at(-1);
      const fact = state.pendingFacts.find(item => item.id === factId); assert.ok(fact);
      if (delayReconcile) { const wait = delayReconcile; delayReconcile = null; notifyReconcile(); await wait; }
      const outcome = reconcileOutcomes.shift() ?? 'Accepted';
      if (typeof outcome === 'number') return respond({}, outcome);
      if (outcome === 'malformed') return respond({ factId, status: 'Accepted' });
      if (outcome === 'read-failure') failReconcileRead = true;
      if (outcome === 'stale-generation') state.generationId = generationId(99);
      if (outcome === 'stale-source') state.source.fingerprint = 'F'.repeat(64);
      const status = outcome === 'Conflict' ? 'Conflict' : 'Accepted';
      if (outcome !== 'unchanged') {
        fact.status = status;
        if (status === 'Accepted') { state.pendingFacts = state.pendingFacts.filter(item => item !== fact); state.facts.push(fact); }
        else Object.assign(fact, { conflictReason: 'Conflict reason', relatedFacts: [], relatedFactsIncomplete: false });
        if (!state.pendingFacts.length && outcome !== 'truncated') { state.lifecycleState = 'Reconciled'; entries.get(id).status = 'Accepted'; state.source.status = 'Accepted'; }
      }
      return respond({ factId, status, reason: status === 'Conflict' ? 'Conflict reason' : null, relatedIds: [],
        coverage: { ...coverage, entries: 1, searchStatus: 'BoundedLexicalSearchNotExhaustive' } });
    }
    if (tail === '/fact-generation') {
      if (delayGeneration) { const wait = delayGeneration; delayGeneration = null; notifyGeneration(); await wait; }
      const body = request.postDataJSON();
      if (body.regenerate) assert.deepEqual(body, { regenerate: true, expectedGenerationId: state.generationId });
      else assert.deepEqual(body, {});
      assert.equal(readOnly, false);
      state.proposals.forEach(p => { p.state = 'Superseded'; });
      state.generationId = generationId(++nextGeneration); state.canRegenerate = true;
      if (failGeneration) {
        failGeneration = false; state.lifecycleState = 'Failed';
        state.processing = [{ id: state.generationId, kind: 'Extraction', state: 'Failed', attempts: 1, errorCode: 'Unavailable' }];
        return respond({ detail: 'untrusted provider secret must not appear' }, 502);
      }
      const saved = entries.get(id);
      const fixture = [fixtures.initial, fixtures.updated].find(x => x.content === saved.content);
      const additions = emptyGeneration ? [] : [fixture?.candidate ?? candidate(saved.content)];
      for (const addition of additions) {
        assert.equal(addition.sourceKind, 'Entry'); assert.ok(addition.entityKey && addition.entityType);
        assert.ok(saved.title.includes(addition.sourceQuote) || saved.content.includes(addition.sourceQuote));
      }
      state.source = sourceFor(id);
      state.lifecycleState = emptyGeneration ? 'Empty' : 'Pending'; emptyGeneration = false;
      state.proposals.unshift(draft(state.generationId, 'Generated', additions, { sourceFingerprint: state.source.fingerprint }));
      return respond(state);
    }
    if (tail === '/fact-proposals') {
      const body = request.postDataJSON(), generated = state.proposals.find(p => p.proposalId === state.generationId && p.state === 'Generated');
      assert.ok(generated, 'reconcile current stored generation only');
      state.proposals.filter(p => p.state === 'Pending').forEach(p => { p.state = 'Superseded'; });
      const answered = body.previousProposalId != null;
      if (answered) assert.deepEqual(body.answers, [{ questionIndex: 0, answer: 'Use the corrected source.' }]);
      else assert.deepEqual(body, { previousProposalId: null, answers: [] });
      assert.equal(generated.sourceFingerprint, state.source.fingerprint);
      const empty = generated.additions.length === 0, proposalId = `r${++nextProposal}`;
      const target = effective.get(priorFact.id);
      if (!empty) {
        assert.ok(target?.valid && target.creationReviewId === 'prior-accepted', 'invalidation target must be effective with prior accepted evidence');
        assert.notEqual(target.entryId, id);
        assert.equal(states.get(target.entryId).proposals[0].state, 'Accepted');
        assert.ok(entries.get(target.entryId).content.includes(target.sourceQuote));
      }
      const result = draft(proposalId, 'Pending', generated.additions, {
        sourceFingerprint: state.source.fingerprint, ready: answered || empty,
        questions: empty ? [] : [{ question: fixtures.clarification.question, answer: answered ? body.answers[0].answer : null }],
        invalidations: empty ? [] : [{ factId: target.id, claim: target.claim, sourceQuote: target.sourceQuote, sourceKind: target.sourceKind,
          reason: 'Explicit correction', invalidatingAdditionId: `addition-${proposalId}-0`, invalidatingAdditionIndex: 0, invalidatingClaim: generated.additions[0].claim }]
      });
      state.proposals.unshift(result); return respond(result);
    }
    if (/^\/fact-proposals\/[^/]+\/accept$/.test(tail)) {
      assert.equal(request.postData(), null, 'acceptance is bodyless');
      const proposalId = tail.split('/')[2], proposal = state.proposals.find(p => p.proposalId === proposalId);
      assert.equal(proposal.state, 'Pending'); assert.equal(proposal.ready, true);
      for (const [index, addition] of proposal.additions.entries()) {
        const fact = { ...addition, id: `addition-${proposalId}-${index}`, entryId: id, valid: true, creationReviewId: proposalId, invalidationReviewId: null, extractionJobId: null, invalidatedByFactId: null };
        effective.set(fact.id, fact); state.facts.push(fact);
      }
      for (const invalidation of proposal.invalidations) {
        const target = effective.get(invalidation.factId), replacement = effective.get(invalidation.invalidatingAdditionId);
        assert.ok(target?.valid && replacement?.valid); assert.equal(replacement.claim, invalidation.invalidatingClaim);
        Object.assign(target, { valid: false, invalidationReviewId: proposalId, invalidatedByFactId: replacement.id });
      }
      proposal.state = 'Accepted'; proposal.status = 'Accepted'; proposal.ready = false;
      Object.assign(state, { lifecycleState: 'Reconciled', canEdit: false, canGenerate: false, canRegenerate: false });
      return respond(proposal);
    }
    errors.push(`Unexpected API ${method} ${path}`); return respond({}, 404);
  });
  const visible = async text => { await page.getByText(text, { exact: true }).first().waitFor(); };
  const button = name => page.getByRole('button', { name, exact: true });
  const countGenerations = () => calls.filter(c => c.path.endsWith('/fact-generation')).length;
  const create = async (title, content) => {
    await page.goto(`${origin}/projects/p/timelines/t/entries/new`);
    await page.getByLabel('Title', { exact: true }).fill(title);
    await page.getByLabel('Content', { exact: true }).fill(content);
    // Two synchronous submissions exercise the handler lock, not just disabled UI.
    const expectedEntry = nextEntry + 1;
    await page.getByRole('form', { name: 'Create timeline entry', exact: true }).evaluate(form => { form.requestSubmit(); form.requestSubmit(); });
    await page.waitForURL(`${origin}${sourcePath(`e${expectedEntry}`)}`);
  };
  if (reconciliationOnly) {
    const id = entryId(1), gen = generationId(1);
    const entry = { id, timelineId: 't', entryNumber: 1, title: 'Persisted source', content: 'Two facts', status: 'Draft', artifacts: [], author: { displayName: 'Offline user' } };
    entries.set(id, entry);
    const fact = (factId, status = 'Draft') => ({ id: factId, entryId: id, status, valid: status !== 'Invalidated', creationReviewId: gen,
      claim: `Fact ${factId}`, sourceQuote: 'Two facts', sourceKind: 'Entry', conflictReason: status === 'Conflict' ? 'Conflict reason' : null,
      relatedFacts: [], relatedFactsIncomplete: false });
    const posts = () => calls.filter(call => call.method === 'POST' && call.path.includes('/fact-reconciliation/'));
    const reset = async (pending = reconFacts.map(x => fact(x)), resolved = []) => {
      entry.status = 'Draft'; const state = { ...baseState(), source: sourceFor(id), lifecycleState: 'Pending', generationId: gen,
        canEdit: false, pendingFacts: pending, facts: resolved };
      state.proposals = [draft(gen, 'Generated', pending.map(x => candidate(x.claim)), { sourceFingerprint: state.source.fingerprint })];
      states.set(id, state); reconcileOutcomes = []; failReconcileRead = false;
      await page.goto(`${origin}${sourcePath('e1')}`); await visible('Pending');
      return state;
    };
    const action = () => button('Reconcile current generation');
    const idle = () => page.waitForFunction(() => document.querySelector('section[aria-label="Fact review"]')?.getAttribute('aria-busy') === 'false');
    let state = await reset();
    const colors = new Map();
    const captureColors = async () => {
      for (const [status, color] of await page.locator('.fact-state-row').evaluateAll(rows => rows.map(row => [row.dataset.factState, getComputedStyle(row).backgroundColor]))) colors.set(status, color);
    };
    await captureColors();
    const factIds = () => page.locator('[data-fact-id]').evaluateAll(rows => rows.map(row => row.dataset.factId));
    const initialOrder = await factIds();
    assert.deepEqual(initialOrder, reconFacts);
    assert.equal(posts().length, 0, 'mount must not reconcile');
    await page.reload(); await visible('Pending'); assert.equal(posts().length, 0, 'reload must not reconcile');
    assert.equal(await action().isEnabled(), true, 'persisted Drafts remain actionable despite canEdit=false');
    reconcileOutcomes = ['Conflict', 'Accepted'];
    const entered = new Promise(resolve => { notifyReconcile = resolve; });
    delayReconcile = new Promise(resolve => { releaseReconcile = resolve; });
    await action().evaluate(element => { element.click(); element.click(); }); await entered;
    assert.equal(posts().length, 1); assert.equal(await action().isDisabled(), true);
    const activeRow = () => page.locator('[data-fact-id][aria-current="step"]');
    assert.equal(await activeRow().getAttribute('data-fact-id'), reconFacts[0]);
    await activeRow().getByText('Reconciling…', { exact: true }).waitFor();
    const releaseFirst = releaseReconcile;
    const secondEntered = new Promise(resolve => { notifyReconcile = resolve; });
    delayReconcile = new Promise(resolve => { releaseReconcile = resolve; });
    releaseFirst(); await secondEntered;
    assert.equal(await activeRow().getAttribute('data-fact-id'), reconFacts[1]);
    assert.equal(await page.locator(`[data-fact-id="${reconFacts[0]}"]`).getAttribute('data-fact-state'), 'Conflict');
    await captureColors();
    releaseReconcile(); await idle();
    assert.equal(await activeRow().count(), 0);
    assert.deepEqual(await factIds(), initialOrder, 'Accepted facts stay in the same list and position');
    assert.equal(await page.locator(`[data-fact-id="${reconFacts[1]}"]`).getAttribute('data-fact-state'), 'Accepted');
    assert.equal(posts().length, 2); assert.deepEqual(posts().map(p => p.path.split('/').at(-1)), reconFacts);
    const firstPost = calls.indexOf(posts()[0]), secondPost = calls.indexOf(posts()[1]);
    assert.ok(calls.slice(firstPost + 1, secondPost).some(c => c.method === 'GET' && c.path.endsWith('/facts')), 'fresh GET precedes second POST');
    assert.equal(state.pendingFacts[0].status, 'Conflict'); assert.equal(entry.status, 'Draft');
    assert.equal(calls.filter(c => c.path.endsWith('/fact-proposals')).length, 0);
    for (const resolved of [[], [fact('30000000-0000-4000-8000-000000000013', 'Invalidated')]]) {
      state = await reset(reconFacts.map(x => fact(x)), resolved); const before = posts().length;
      await action().click(); await idle(); assert.equal(posts().length, before + 2);
      assert.equal(state.lifecycleState, 'Reconciled'); assert.equal(entry.status, 'Accepted');
      await visible('Reconciled');
      await captureColors();
    }
    assert.equal(new Set(['Draft', 'Conflict', 'Accepted', 'Invalidated'].map(status => { assert.ok(colors.has(status), status); return colors.get(status); })).size, 4, 'Each fact state has a distinct color');
    state = await reset([fact(reconFacts[0], 'Conflict')]);
    const zero = posts().length; assert.equal(await action().isDisabled(), true); assert.equal(posts().length, zero);
    state = await reset([], [fact(reconFacts[0], 'Accepted')]);
    assert.equal(await action().isDisabled(), true); assert.equal(posts().length, zero, 'no Draft means no POST');
    state = await reset([fact(reconFacts[0])]); state.truncated = true;
    await button('Refresh fact state').click(); await visible('Fact/proposal/processing lists are truncated.');
    reconcileOutcomes = ['truncated']; await action().click(); await idle();
    assert.equal(posts().length, zero + 1); assert.equal(state.lifecycleState, 'Pending'); assert.equal(entry.status, 'Draft');
    assert.equal(await page.getByText('Reconciled', { exact: true }).count(), 0, 'truncated absence does not imply completion');
    for (const outcome of [409, 502, 'malformed', 'read-failure', 'unchanged', 'stale-generation', 'stale-source']) {
      state = await reset(); const before = posts().length; reconcileOutcomes = [outcome, 'Accepted'];
      await action().click(); await idle(); assert.equal(posts().length, before + 1, `${outcome}: stop without next POST`);
      assert.equal(await activeRow().count(), 0, `${outcome}: clear progress`);
      await page.reload(); await visible('Pending'); assert.equal(posts().length, before + 1, `${outcome}: reload does not replay`);
    }
    state = await reset(); const beforeNavigation = posts().length;
    const delayed = new Promise(resolve => { notifyReconcile = resolve; });
    delayReconcile = new Promise(resolve => { releaseReconcile = resolve; });
    await action().click(); await delayed;
    await page.goto(`${origin}/projects/p/timelines/t/entries/new`); releaseReconcile();
    await page.waitForTimeout(100); assert.equal(posts().length, beforeNavigation + 1, 'navigation stops loop');
    state = await reset(); state.refreshRequired = true; await button('Refresh fact state').click();
    await page.getByText('Saved source or fact evidence changed during the read. Refresh before reconciling.', { exact: true }).waitFor();
    assert.equal(await action().isDisabled(), true);
    readOnly = true; await page.reload(); await visible('Read-only fact access.'); assert.equal(await action().isDisabled(), true); readOnly = false;
    state = await reset(); state.source.fingerprint = 'F'.repeat(64);
    await button('Refresh fact state').click();
    await page.getByText('Current generation does not match the saved source identity. Refresh fact state before reconciling.', { exact: true }).waitFor();
    assert.equal(await action().isDisabled(), true);
    state = await reset(); state.canEdit = true; state.canRegenerate = true;
    await page.goto(`${origin}${sourcePath('e1')}/edit`); await visible('Pending');
    await page.locator('#edit-entry-content').fill('Unsaved source'); assert.equal(await action().isDisabled(), true);
    await page.locator('#edit-entry-content').fill(entry.content); assert.equal(await action().isEnabled(), true);
    const generating = new Promise(resolve => { notifyGeneration = resolve; });
    delayGeneration = new Promise(resolve => { releaseGeneration = resolve; });
    await button('Extract (model run)').click(); await generating;
    assert.equal(await action().isDisabled(), true, 'extraction activity blocks reconciliation');
    releaseGeneration(); await page.getByText('Generation:', { exact: false }).first().waitFor();
    assert.deepEqual(errors, []);
    console.log('PASS persisted reconciliation sequential mocked outcomes, freshness, failures and no replay');
  } else if (clarificationOnly) {
    const entry = (id, number) => ({ id, timelineId: 't', entryNumber: number, title: `Saved ${id}`, content: `Content ${id}`,
      status: 'Draft', artifacts: [], author: { displayName: 'Offline user' } });
    for (const [id, number] of [['draft-a', 1], ['draft-b', 2]]) entries.set(id, entry(id, number));
    const a = { ...baseState(), source: sourceFor('draft-a'), lifecycleState: 'Pending', generationId: 'g-draft', canEdit: false,
      pendingFacts: [{ id: conflictId, entryId: 'draft-a', status: 'Conflict', valid: true, creationReviewId: 'g-draft',
        claim: 'Original conflict', sourceQuote: 'Saved quote', sourceKind: 'Entry', conflictReason: 'Original reason', relatedFacts: [], relatedFactsIncomplete: false }] };
    a.proposals = [draft('g-draft', 'Generated', [candidate('Original conflict')], { sourceFingerprint: a.source.fingerprint })];
    states.set('draft-a', a);
    states.set('draft-b', { ...baseState(), source: sourceFor('draft-b'), lifecycleState: 'Pending',
      pendingFacts: [{ id: 'b', entryId: 'draft-b', status: 'Draft', claim: 'Entry B draft', sourceQuote: '', sourceKind: 'Entry' }] });
    const section = page.getByRole('region', { name: 'Entry facts', exact: true });
    const input = () => page.getByLabel(`Explanation for conflict ${conflictId}`, { exact: true });
    const submit = () => button('Clarify conflict');
    const posts = () => calls.filter(c => c.method === 'POST' && c.path.includes('/fact-reconciliation/'));
    const refresh = async () => {
      const response = page.waitForResponse(r => new URL(r.url()).pathname === '/api/entries/draft-a/facts');
      await button('Refresh fact state').click(); await response;
    };
    await page.goto(`${origin}${sourcePath('draft-a')}`); await section.waitFor();
    const invalidReceipts = [
      { factId: conflictId, status: 'Conflict', reason: 'Original reason', relatedIds: [], changed: true, attemptId: auditId, revisionId,
        factVersion: '00000000-0000-0000-0000-000000000000', timelineRevision: 1 },
      { factId: conflictId, status: 'Accepted', changed: true, attemptId: { bogus: 'not an audit ID' } },
      { factId: conflictId, status: 'Accepted', reason: null, relatedIds: [], changed: true, attemptId: auditId, revisionId, timelineRevision: 1 },
      { factId: conflictId, status: 'Conflict', reason: 'Original reason', relatedIds: ['bad-id'], changed: true, attemptId: auditId, revisionId, factVersion, timelineRevision: 1 }
    ];
    for (const receipt of invalidReceipts) {
      clarifyResponse = receipt; const text = '  Retain malformed receipt evidence  ', before = posts().length;
      await input().fill(text);
      const recovered = page.waitForResponse(r => new URL(r.url()).pathname === '/api/entries/draft-a/facts');
      await submit().click(); await recovered;
      await page.waitForFunction(() => document.querySelector('section[aria-label="Fact review"]')?.getAttribute('aria-busy') === 'false');
      assert.equal(await page.getByText('Clarification saved; the fact was accepted.', { exact: true }).count(), 0);
      assert.equal(await page.getByText('Clarification saved; the fact remains in conflict.', { exact: true }).count(), 0);
      await page.getByRole('alert').filter({ hasText: 'No clarification result was confirmed' }).waitFor();
      await page.getByRole('region', { name: 'Retained clarification drafts' }).getByText(text, { exact: true }).waitFor();
      assert.equal(posts().length, before + 1); assert.deepEqual(JSON.parse(posts().at(-1).body), { explanation: text });
      assert.equal(a.pendingFacts[0].status, 'Conflict'); assert.equal(priorFact.valid, true);
      await refresh(); await section.waitFor(); assert.equal(await input().inputValue(), text); assert.equal(posts().length, before + 1);
    }
    clarifyResponse = null; await input().fill('');
    assert.equal(await submit().isDisabled(), true);
    await input().fill('  \n '); assert.equal(await submit().isDisabled(), true); assert.equal(posts().length, invalidReceipts.length);
    await input().fill('x'.repeat(4001)); assert.equal(await submit().isDisabled(), true); assert.equal(posts().length, invalidReceipts.length);
    const literal = '  <script>literal</script>😀' + 'x'.repeat(3970) + '  ';
    assert.equal(literal.length, 4000); await input().fill(literal); assert.equal(await submit().isDisabled(), false);
    const readsBefore = calls.filter(c => c.path === '/api/entries/draft-a/facts').length;
    const entered = new Promise(resolve => { notifyClarify = resolve; });
    delayClarify = new Promise(resolve => { releaseClarify = resolve; });
    await submit().evaluate(element => { element.click(); element.click(); }); await entered;
    assert.equal(posts().length, invalidReceipts.length + 1); assert.deepEqual(JSON.parse(posts().at(-1).body), { explanation: literal });
    assert.equal(await button('Reconcile current generation').isDisabled(), true);
    releaseClarify();
    await page.getByText('Clarification audited; the fact and its revision are unchanged.', { exact: true }).waitFor();
    await section.waitFor();
    assert.equal(calls.filter(c => c.path === '/api/entries/draft-a/facts').length, readsBefore + 1);
    assert.equal(priorFact.valid, true); assert.equal(a.pendingFacts[0].claim, 'Original conflict');

    clarifyOutcome = 'conflict'; await input().fill('Use the later source.'); await submit().click();
    await page.getByText('Clarification saved; the fact remains in conflict.', { exact: true }).waitFor();
    await section.getByText('Conflict: Refreshed <b>conflict</b>', { exact: true }).waitFor();
    await section.getByText('Conflict reason: Refreshed <script>reason</script>', { exact: true }).waitFor();
    assert.equal(await section.locator('script, b').count(), 0); assert.equal(priorFact.valid, true);
    for (const status of [409, 502]) {
      clarifyOutcome = status; const value = `Retain literal ${status} <img src=x>`;
      await input().fill(value); const before = posts().length; await submit().click();
      await page.getByRole('alert').filter({ hasText: 'No clarification result was confirmed' }).waitFor();
      await page.getByRole('region', { name: 'Retained clarification drafts' }).getByText(value, { exact: true }).waitFor();
      assert.equal(posts().length, before + 1); assert.equal(priorFact.valid, true);
      await refresh(); await section.waitFor(); assert.equal(await input().inputValue(), value); assert.equal(posts().length, before + 1);
    }
    a.canEdit = true; // Exercise an editor already open before the authoritative source lock.
    await page.goto(`${origin}${sourcePath('draft-a')}/edit`); await section.waitFor();
    await page.locator('#edit-entry-content').fill('Unsaved content');
    assert.equal(await section.count(), 0); assert.equal(posts().length, invalidReceipts.length + 4);
    await page.locator('#edit-entry-content').fill(entries.get('draft-a').content); await section.waitFor();
    a.refreshRequired = true; await refresh(); await section.waitFor({ state: 'hidden' }); assert.equal(await section.count(), 0);
    a.refreshRequired = false; await refresh(); await section.waitFor();
    readOnly = true; await page.reload(); await page.getByText('Read-only fact access.', { exact: true }).waitFor();
    assert.equal(await submit().isDisabled(), true); readOnly = false;
    await page.reload(); await section.waitFor(); await input().fill('Delayed navigation');
    clarifyOutcome = 'conflict';
    const delayed = new Promise(resolve => { notifyClarify = resolve; });
    delayClarify = new Promise(resolve => { releaseClarify = resolve; });
    await submit().click(); await delayed;
    await page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate')); }, sourcePath('draft-b'));
    await section.getByText('Draft: Entry B draft', { exact: true }).waitFor(); releaseClarify();
    await page.waitForTimeout(100); assert.equal(await section.getByText('Draft: Entry B draft', { exact: true }).count(), 1);
    assert.equal(await page.getByText('Clarification saved; the fact remains in conflict.', { exact: true }).count(), 0);
    await page.goto(`${origin}${sourcePath('draft-a')}`); await section.waitFor();
    clarifyOutcome = 'accepted'; await input().fill('Resolved.'); await submit().click();
    await page.getByText('Clarification saved; the fact was accepted.', { exact: true }).waitFor();
    await page.getByText('Reconciled', { exact: true }).first().waitFor();
    await page.getByText('Accepted: Authoritative accepted fact', { exact: false }).waitFor();
    assert.equal(priorFact.valid, false); assert.equal(posts().length, invalidReceipts.length + 6); assert.deepEqual(errors, []);
    console.log('PASS clarification validation, literal body, double-click, outcomes, authoritative refresh, failures and navigation');
  } else if (persistedOnly) {
    const entry = (id, number) => ({ id, timelineId: 't', entryNumber: number, title: `Saved ${id}`, content: `Content ${id}`,
      status: 'Draft', artifacts: [], author: { displayName: 'Offline user' } });
    for (const [id, number] of [['draft-a', 1], ['draft-b', 2]]) entries.set(id, entry(id, number));
    const claim = '<img id="draft-injection" src=x onerror="window.draftInjected=1">';
    const reason = '<script>window.draftInjected=2</script>';
    const relatedClaim = '<svg id="related-injection" onload="window.draftInjected=3">';
    const related = { id: 'related-1', entryId: 'prior-entry', entryNumber: 7, claim: relatedClaim };
    const pending = (id, status, text, extra = {}) => ({ id, entryId: 'draft-a', status, claim: text,
      sourceQuote: 'Saved quote', sourceKind: 'Entry', ...extra });
    const a = { ...baseState(), source: sourceFor('draft-a'), lifecycleState: 'Pending', generationId: 'g-draft', canRegenerate: true,
      pendingFacts: [
        pending('draft', 'Draft', claim, { conflictReason: 'Draft reason must stay hidden' }),
        pending('empty', 'Conflict', 'Complete empty', { valid: true, creationReviewId: 'g-draft', conflictReason: reason, relatedFacts: [], relatedFactsIncomplete: false }),
        pending('partial-empty', 'Conflict', 'Incomplete empty', { relatedFacts: [], relatedFactsIncomplete: true }),
        pending('partial', 'Conflict', 'Incomplete list', { relatedFacts: [related], relatedFactsIncomplete: true }),
        pending('legacy', 'Conflict', 'Legacy unavailable'),
        pending('unknown', 'Conflict', 'Unknown completeness', { relatedFacts: [related], relatedFactsIncomplete: null })
      ] };
    a.proposals = [draft('g-draft', 'Generated', [candidate('Separate generated evidence')], { sourceFingerprint: a.source.fingerprint })];
    states.set('draft-a', a);
    states.set('draft-b', { ...baseState(), source: sourceFor('draft-b'), lifecycleState: 'Pending',
      pendingFacts: [{ ...pending('b', 'Draft', 'Entry B draft'), entryId: 'draft-b' }] });
    const section = page.getByRole('region', { name: 'Entry facts', exact: true });
    const rows = section.locator(':scope > ul > li');
    const row = text => rows.filter({ hasText: text });
    const refresh = async () => {
      const response = page.waitForResponse(r => new URL(r.url()).pathname === '/api/entries/draft-a/facts');
      await button('Refresh fact state').click(); await response;
    };
    await page.goto(`${origin}${sourcePath('draft-a')}/edit`);
    await section.waitFor();
    assert.equal(await rows.count(), 6);
    assert.equal(await section.getByLabel('Explanation for conflict empty', { exact: true }).count(), 1);
    assert.equal(await section.getByRole('button', { name: 'Clarify conflict', exact: true }).isDisabled(), true);
    assert.equal(await section.locator('a, input, select, form').count(), 0);
    assert.equal(await section.getByText(claim, { exact: false }).count(), 1);
    assert.equal(await section.getByText(reason, { exact: false }).count(), 1);
    assert.equal(await section.getByText(relatedClaim, { exact: false }).count(), 2);
    assert.equal(await section.getByText('Draft reason must stay hidden', { exact: false }).count(), 0);
    await row('Complete empty').getByText('No related facts supplied.', { exact: true }).waitFor();
    for (const label of ['Incomplete empty', 'Incomplete list']) {
      await row(label).getByText('Related facts are incomplete; this list is not exhaustive.', { exact: true }).waitFor();
      assert.equal(await row(label).getByText('No related facts supplied.', { exact: true }).count(), 0);
    }
    for (const label of ['Legacy unavailable', 'Unknown completeness'])
      await row(label).getByText('Related facts or their completeness are unavailable.', { exact: true }).waitFor();
    assert.equal(await row('Unknown completeness').getByText(relatedClaim, { exact: false }).count(), 1);
    assert.equal(await section.getByText('Separate generated evidence', { exact: true }).count(), 0);
    const generatedClaim = page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').locator('strong').filter({ hasText: 'Separate generated evidence' });
    assert.equal(await generatedClaim.isVisible(), false, 'persisted facts replace duplicate primary candidates');
    await page.getByRole('button', { name: 'View original extraction', exact: true }).click();
    const original = page.getByRole('dialog', { name: 'Original extraction', exact: true });
    await original.waitFor();
    await original.locator('strong').filter({ hasText: 'Separate generated evidence' }).waitFor();
    await page.keyboard.press('Escape');
    assert.equal(await original.isVisible(), false);
    assert.equal(await generatedClaim.isVisible(), false);
    assert.equal(await section.locator('#draft-injection, #related-injection, script, svg, img').count(), 0);
    assert.equal(await page.evaluate(() => window.draftInjected), undefined);

    await page.locator('#edit-entry-content').fill('Unsaved local content');
    await section.waitFor({ state: 'hidden' });
    await refresh();
    assert.equal(await page.locator('#edit-entry-content').inputValue(), 'Unsaved local content');
    assert.equal(await section.count(), 0);
    await page.locator('#edit-entry-content').fill(entries.get('draft-a').content);
    await section.waitFor();
    a.source = { ...a.source, title: 'Changed authoritative source', fingerprint: 'F'.repeat(64) };
    await refresh();
    await page.getByText('The saved source changed in another session. Your editor draft is retained; reload the saved source before saving or reconciling.', { exact: true }).waitFor();
    assert.equal(await section.count(), 0);
    a.source = sourceFor('draft-a'); await refresh(); await section.waitFor();
    a.refreshRequired = true; await refresh();
    await page.getByText('Saved source or fact evidence changed during the read. Refresh before reconciling.', { exact: true }).waitFor();
    assert.equal(await section.count(), 0);
    a.refreshRequired = false; await refresh(); await section.waitFor();

    const withDeadline = async (promise, label) => {
      let timer;
      try {
        return await Promise.race([promise, new Promise((_, reject) => {
          timer = setTimeout(() => reject(new Error(`Timed out waiting for ${label}`)), 30000);
        })]);
      } finally { clearTimeout(timer); }
    };
    const entered = new Promise(resolve => { notifyDraftRead = resolve; });
    const settled = new Promise(resolve => { notifyDraftSettled = resolve; });
    delayDraftRead = new Promise(resolve => { releaseDraftRead = resolve; });
    await button('Refresh fact state').click(); await withDeadline(entered, 'delayed draft read');
    await page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate')); }, sourcePath('draft-b'));
    await section.getByText('Draft: Entry B draft', { exact: true }).waitFor();
    releaseDraftRead(); await withDeadline(settled, 'delayed draft response settlement');
    assert.equal(await section.getByText('Draft: Entry B draft', { exact: true }).count(), 1);
    assert.equal(await section.getByText(claim, { exact: false }).count(), 0);
    assert.equal(calls.filter(c => c.method !== 'GET').length, 0, 'no generation, reconciliation or other writes');
    assert.deepEqual(errors, []);
    console.log('PASS persisted draft presentation, source fences and delayed navigation; synthetic GETs only');
  } else {
  await create('Atlas source', 'Atlas capacity is 20 units.');
  await visible('Atlas capacity is 20 units.');
  await page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').getByText('Atlas capacity is 20 units.', { exact: true }).first().waitFor({ state: 'attached' });
  assert.equal(nextEntry, 1); assert.equal(countGenerations(), 1);
  assert.equal(await page.getByText('WRONG ROOT CANDIDATE', { exact: true }).count(), 0);
  assert.equal(await button('Accept fact proposal').count(), 0, 'raw Generated draft cannot be accepted');
  await page.reload(); await visible('Pending'); assert.equal(countGenerations(), 1, 'reload must not regenerate');
  await button('Close extraction').click();
  await page.waitForFunction(() => [...document.querySelectorAll('a')].some(a => a.textContent === 'Edit source' && a.getAttribute('aria-disabled') === 'false'));
  await page.getByRole('link', { name: 'Edit source', exact: true }).click();
  await page.waitForURL(`${origin}${sourcePath('e1')}/edit`);
  await page.locator('#edit-entry-content').fill('Atlas capacity is 25 units.');
  assert.equal(await button('Extract (model run)').isDisabled(), true, 'dirty source blocks fact mutation');
  assert.equal(await button('Reconcile current generation').isDisabled(), true);
  await button('Refresh fact state').click();
  assert.equal(await page.locator('#edit-entry-content').inputValue(), 'Atlas capacity is 25 units.', 'read refresh retains dirty editor');
  await button('Save entry').click(); await page.waitForURL(`${origin}${sourcePath('e1')}`);
  await page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').getByText('Atlas capacity is 25 units.', { exact: true }).first().waitFor({ state: 'attached' });
  assert.equal(countGenerations(), 2, 'update auto-generates exactly once');
  await button('Close extraction').click();
  await button('Extract (model run)').evaluate(element => { element.click(); element.click(); });
  await page.locator('dialog[aria-label="Original extraction"] small').filter({ hasText: `Generation: ${generationId(3)}` }).waitFor({ state: 'attached' }); assert.equal(countGenerations(), 3);
  await button('Close extraction').click();
  const historyState = states.get(entryId(1));
  historyState.proposals.unshift(...Array.from({ length: 55 }, (_, i) => draft(`historical-${i}`, 'Superseded', [], { sourceFingerprint: historyState.source.fingerprint })));
  await button('Refresh fact state').click();
  await visible('Fact/proposal/processing lists are truncated.');
  assert.equal(await button('Reconcile current generation').isDisabled(), false, 'pinned generation remains actionable beyond the history cap');
  await button('Reconcile current generation').click();
  await visible('Facts to ADD'); await visible('Facts to INVALIDATE');
  assert.equal(await button('Accept fact proposal').isDisabled(), true, 'questions are not ready');
  await page.getByLabel('Which source should be used?', { exact: true }).fill('Use the corrected source.');
  await button('Submit answers for next proposal').click();
  await page.waitForFunction(() => ![...document.querySelectorAll('button')].find(b => b.textContent === 'Accept fact proposal')?.disabled);
  await button('Accept fact proposal').click(); await visible('Reconciled');
  assert.equal(priorFact.valid, false);
  const replacement = effective.get(priorFact.invalidatedByFactId);
  assert.equal(replacement.claim, fixtures.updated.candidate.claim);
  assert.equal(replacement.entryId, entryId(1)); assert.notEqual(replacement.creationReviewId, priorFact.creationReviewId);
  assert.equal(entries.get('prior-entry').content, fixtures.prior.content);
  assert.equal(await page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('aria-disabled'), 'true');
  await page.getByRole('link', { name: 'New correction entry', exact: true }).waitFor();
  // Unknown edit permission is not proof editable; then accepted state remains locked.
  delayedRead = new Promise(resolve => { releaseRead = resolve; });
  await page.goto(`${origin}${sourcePath('e1')}/edit`);
  await page.locator('#edit-entry-content').waitFor();
  assert.equal(await page.locator('#edit-entry-content').isDisabled(), true);
  releaseRead(); await visible('Reconciled');
  assert.equal(await button('Save entry').isDisabled(), true);
  console.log('PASS create/double-submit -> candidates -> reload read-only -> dirty edit/save -> regenerate CAS -> bounded-history questions/answers/preview -> bodyless accept with seeded cause -> locked source');

  failGeneration = true;
  await create('Provider failure source', 'Saved even if the provider is down.');
  await visible('Failed');
  await page.getByRole('alert').filter({ hasText: 'Entry saved. Fact provider unavailable.' }).waitFor();
  assert.equal(await page.getByText(/untrusted provider secret/).count(), 0);
  const failuresCount = countGenerations();
  await page.reload(); await visible('Failed'); assert.equal(countGenerations(), failuresCount);
  await button('Close extraction').click();
  emptyGeneration = true; await button('Extract (model run)').click(); await visible('Empty');
  await button('Close extraction').click();
  await page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]')
    .getByText('No candidates in this completed generation.', { exact: true }).waitFor({ state: 'attached' });
  await page.waitForFunction(() => [...document.querySelectorAll('a')].some(a => a.textContent === 'Edit source' && a.getAttribute('aria-disabled') === 'false'));
  await page.getByRole('link', { name: 'Edit source', exact: true }).click();
  await page.locator('#edit-entry-content').waitFor();
  await button('Reconcile current generation').click();
  await page.waitForFunction(() => ![...document.querySelectorAll('button')].find(b => b.textContent === 'Accept fact proposal')?.disabled);
  await button('Accept fact proposal').click(); await visible('Reconciled');
  assert.equal(await page.locator('#edit-entry-content').isDisabled(), true, 'empty accepted evidence immediately locks the mounted editor');
  assert.equal(await button('Save entry').isDisabled(), true);
  console.log('PASS provider failure preserves navigable source/error -> reload no POST -> empty generation -> explicit empty reconciliation/accept -> lock');

  // Leave a screen after persistence but before its response: no late generation
  // or navigation may be launched by the abandoned save action.
  await page.goto(`${origin}/projects/p/timelines/t/entries/new`);
  await page.getByLabel('Title', { exact: true }).fill('Abandoned saved source');
  await page.getByLabel('Content', { exact: true }).fill('Persisted before leaving the screen.');
  delayedSave = new Promise(resolve => { releaseSave = resolve; });
  const persisted = new Promise(resolve => { notifySaved = resolve; });
  const generationCountBeforeLeaving = countGenerations();
  await button('Create entry').click(); await persisted;
  await page.goto(`${origin}${sourcePath('e1')}`); await visible('Reconciled');
  releaseSave();
  await page.goto(`${origin}${sourcePath('e3')}`); await visible('NotGenerated');
  await visible('Abandoned saved source');
  assert.equal(countGenerations(), generationCountBeforeLeaving);
  console.log('PASS abandoned delayed save remains navigable; no late generation/navigation');

  // A second real tab saves/regenerates while the first tab stays mounted.
  // The API is still offline/mocked; candidate data contracts are replayed in .NET tests.
  const otherTab = await context.newPage();
  otherTab.on('pageerror', error => errors.push(error.message));
  const remoteEdit = async (title, content) => {
    const before = countGenerations();
    await otherTab.goto(`${origin}${sourcePath('e3')}/edit`);
    await otherTab.locator('#edit-entry-title').fill(title);
    await otherTab.locator('#edit-entry-content').fill(content);
    await otherTab.getByRole('button', { name: 'Save entry', exact: true }).click();
    await otherTab.waitForURL(`${origin}${sourcePath('e3')}`);
    await otherTab.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').getByText(content, { exact: true }).first().waitFor({ state: 'attached' });
    assert.equal(countGenerations(), before + 1, 'the other tab generates exactly once from its save');
  };
  await remoteEdit('Source edited in another tab', 'Atlas capacity is 30 units.');
  await button('Refresh fact state').click();
  await page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').getByText('Atlas capacity is 30 units.', { exact: true }).first().waitFor({ state: 'attached' });
  await page.getByText('Original saved source', { exact: true }).click();
  assert.equal(await page.locator('pre.entry-content').textContent(), 'Atlas capacity is 30 units.', 'new evidence must not be shown beside the old saved source');
  assert.equal(await page.getByRole('heading', { level: 1 }).textContent(), 'Source edited in another tab');
  assert.equal(await page.getByText('Persisted before leaving the screen.', { exact: true }).count(), 0);
  await page.getByRole('link', { name: 'Edit source', exact: true }).click();
  await page.locator('#edit-entry-content').fill('Unsaved local correction.');
  await remoteEdit('Source changed again elsewhere', 'Atlas capacity is 35 units.');
  await otherTab.close();
  await button('Refresh fact state').click();
  await page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]').getByText('Atlas capacity is 35 units.', { exact: true }).first().waitFor({ state: 'attached' });
  assert.equal(await page.locator('pre.entry-content').textContent(), 'Atlas capacity is 35 units.');
  assert.equal(await page.locator('#edit-entry-content').inputValue(), 'Unsaved local correction.', 'remote source refresh must not clobber a dirty draft');
  assert.equal(await button('Save entry').isDisabled(), true, 'stale editor must not overwrite a newer saved source');
  await button('Reload saved source (discard draft)').click();
  assert.equal(await page.locator('#edit-entry-content').inputValue(), 'Atlas capacity is 35 units.');
  states.get(entryId(3)).refreshRequired = true;
  await button('Refresh fact state').click();
  await page.getByText('Saved source or fact evidence changed during the read. Refresh before reconciling.', { exact: true }).waitFor();
  assert.equal(await button('Reconcile current generation').isDisabled(), true);
  states.get(entryId(3)).refreshRequired = false;
  states.get(entryId(3)).proposals[0].sourceFingerprint = 'F'.repeat(64);
  await button('Refresh fact state').click();
  assert.equal(await button('Reconcile current generation').isDisabled(), true, 'fingerprint mismatch must fail closed even without a refresh flag');
  assert.equal(countGenerations(), generationCountBeforeLeaving + 2, 'only the two explicit second-tab saves generate; first-tab refresh remains GET-only');
  console.log('PASS cross-session source/candidate refresh, dirty-draft preservation and mixed-source reconciliation gate');

  // Both retry/backoff and loading are read-only states on reload.
  for (const lifecycleState of ['Retry', 'Loading']) {
    Object.assign(states.get(entryId(2)), { lifecycleState, canEdit: true, canGenerate: true, canRegenerate: true,
      processing: [{ id: 'retry', kind: 'Extraction', state: lifecycleState, attempts: 2, errorCode: 'RateLimited', nextAttemptAtUtc: '2030-01-01T00:00:00Z' }] });
    await page.goto(`${origin}${sourcePath('e2')}`); await visible(lifecycleState);
    assert.equal(await button('Reconcile current generation').isDisabled(), true);
    assert.equal(countGenerations(), failuresCount + 3);
  }
  readOnly = true; await page.reload(); await visible('Read-only fact access.');
  assert.equal(await button('Extract (model run)').isDisabled(), true);
  assert.equal(await page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('aria-disabled'), 'true');
  assert.deepEqual(errors, []);
  console.log(`PASS retry/backoff/loading and read-only authorization; ${calls.length} mocked API requests; no browser errors; no live backend/model/database calls`);
  }
} catch (error) {
  testFailure = error; testFailed = true;
} finally {
  releaseDraftRead?.();
  const cleanupFailures = [];
  try { await browser?.close(); } catch (error) { cleanupFailures.push(error); }
  try { await server.close(); } catch (error) { cleanupFailures.push(error); }
  if (testFailed && cleanupFailures.length) throw new AggregateError([testFailure, ...cleanupFailures], 'Test and cleanup failed');
  if (testFailed) throw testFailure;
  if (cleanupFailures.length) throw new AggregateError(cleanupFailures, 'Cleanup failed');
}
