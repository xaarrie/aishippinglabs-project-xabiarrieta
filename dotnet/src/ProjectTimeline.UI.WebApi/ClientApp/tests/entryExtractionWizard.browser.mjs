// Offline browser contract against the actual React app, not a component replica.
// From ClientApp: node tests/entryExtractionWizard.browser.mjs <existing-playwright-index.mjs> <chrome.exe>
// No repository installs, backend, provider, screenshots, or default build output.
import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer } from '../node_modules/vite/dist/node/index.js';
import react from '../node_modules/@vitejs/plugin-react/dist/index.js';

assert.ok(process.argv[2] && process.argv[3], 'Supply an existing Playwright module and Chrome executable');
const { chromium } = await import(pathToFileURL(process.argv[2]).href);
const root = fileURLToPath(new URL('..', import.meta.url));
const origin = 'http://127.0.0.1:5187';
const cacheDir = join(tmpdir(), `entry-extraction-wizard-${randomUUID()}`);
const cacheModulePrefix = `/@fs/${cacheDir.replaceAll('\\', '/')}/deps/`;
const server = await createServer({
  root, configFile: false, envDir: false, envFile: false, plugins: [react()], cacheDir,
  server: { host: '127.0.0.1', port: 5187, strictPort: true, hmr: false },
});
const entryId = '11111111-1111-4111-8111-111111111111';
const userId = '22222222-2222-4222-8222-222222222222';
const sourcePath = `/projects/p/timelines/t/entries/${entryId}`;
const time = '2026-10-25T12:00:00Z';
const questions = ['Which team owns Atlas?', 'Which unit is used?'];
const finalClaim = 'Atlas capacity is 20 units.';
const uncertainty = 'The request failed or its outcome is uncertain.';
let browser;
const results = [];

/** Model one scenario's saved entry, generation transitions, and request history. */
function createStore() {
  const entry = { id: entryId, timelineId: 't', entryNumber: 1, title: 'Atlas source',
    content: finalClaim, status: 'Draft', author: { displayName: 'Offline user' }, artifacts: [] };
  const store = { entry, facts: null, current: [], history: [], calls: [], unexpected: [], cancelled: [],
    generationResults: ['AwaitingClarification'], resumeResults: ['AwaitingClarification', 'Pending'],
    generationCount: 0, resumeCount: 0, saveCount: 0, saveFailure: null, saveFailureAt: 1, resumeFailure: null,
    generationFailure: null, delay: null, readOnly: false, clarificationGeneration: undefined };
  store.source = () => ({ entryId, timelineId: 't', title: entry.title, content: entry.content,
    status: entry.status, fingerprint: createHash('sha256').update(JSON.stringify(entry)).digest('hex') });
  store.row = (question, generationId) => ({ id: randomUUID(), generationId, questionKey: question,
    question, answer: null, answeredById: null, answeredAtUtc: null, createdAtUtc: time,
    binding: 'CurrentQuestion', canAnswer: true });
  store.transition = (lifecycleState, requestedQuestions = questions) => {
    const previous = store.current;
    const generationId = lifecycleState === 'NotGenerated' ? null : randomUUID();
    store.current = previous.filter(row => row.answer !== null).map(row => ({ ...row, binding: 'CarriedAnswer', canAnswer: false }));
    store.history.push(...previous.filter(row => row.answer === null).map(row => ({ ...row, binding: 'History', canAnswer: false })));
    if (lifecycleState === 'AwaitingClarification') {
      store.current.push(...requestedQuestions.map(question => store.row(question, generationId)));
    }
    const source = store.source();
    const completed = ['Pending', 'Empty', 'Reconciled'].includes(lifecycleState);
    const additions = lifecycleState === 'Empty' ? [] : [{ claim: finalClaim, sourceQuote: finalClaim,
      sourceKind: 'Entry', entityKey: 'atlas', entityType: 'Project' }];
    store.facts = { source, lifecycleState, generationId, refreshRequired: false,
      canEdit: lifecycleState !== 'Reconciled', canGenerate: generationId === null,
      canRegenerate: generationId !== null && lifecycleState !== 'Reconciled',
      facts: [], processing: [], truncated: false,
      coverage: { currentExtractionState: completed ? 'Completed' : lifecycleState, entriesWithoutCompletedExtraction: completed ? 0 : 1 },
      proposals: completed ? [{ proposalId: generationId, state: 'Generated', status: 'Generated',
        ready: false, sourceFingerprint: source.fingerprint, additions, invalidations: [], questions: [], warnings: [] }] : [],
      extractionFeedback: lifecycleState === 'NeedsCorrection' ? { generationId, disposition: 'Rejected',
        candidateCount: 1, unsupportedCount: 1, questionCount: 0, issues: ['Numeric'] } : null };
  };
  store.rejectBatch = (kept = 17, excluded = 1) => {
    store.transition('NeedsCorrection');
    store.facts.canDiscardUnsupported = true;
    const findings = Array.from({ length: kept + excluded }, (_, candidateIndex) => ({ candidateIndex,
      claim: candidateIndex < kept ? `Kept candidate ${candidateIndex + 1}` : '<img src=x onerror="window.claimExecuted=true"> Unsupported capacity 999',
      entityKey: '', entityType: '', claimedSourceQuote: '<script>unverified citation</script>',
      fullySupported: candidateIndex < kept, issues: candidateIndex < kept ? [] : ['Numeric'],
      evidence: [{ source: 'entry.content', sourceKind: 'Entry', start: 0, length: finalClaim.length, text: finalClaim }] }));
    store.facts.extractionFeedback = { generationId: store.facts.generationId, disposition: 'Rejected', candidateCount: findings.length,
      unsupportedCount: excluded, questionCount: 0, issues: ['Numeric'], findings };
  };
  store.clarifications = () => {
    const awaiting = store.facts.lifecycleState === 'AwaitingClarification';
    return { entryId, generationId: store.clarificationGeneration ?? store.facts.generationId,
      lifecycleState: awaiting ? 'AwaitingClarification' : store.facts.lifecycleState,
      current: store.current, history: store.history, truncated: false,
      canAnswer: awaiting && !store.readOnly,
      canResume: awaiting && !store.readOnly && store.resumeReady !== false && store.current.every(row => row.answer !== null),
      refreshRequired: store.facts.refreshRequired };
  };
  store.writes = () => store.calls.filter(call => call.method !== 'GET');
  store.paid = () => store.writes().filter(call => /fact-generation$|\/resume$/.test(call.path));
  store.transition('NotGenerated');
  return store;
}

/** Route allowed API calls to the scenario store and log unexpected browser traffic. */
async function installNetwork(context, store) {
  context.on('requestfailed', request => { if (new URL(request.url()).pathname.endsWith('/facts')) store.cancelled.push(request.url()); });
  await context.addInitScript(() => localStorage.setItem('projectTimelineToken', 'offline-synthetic-token'));
  await context.route('**/*', async route => {
    const request = route.request();
    const url = new URL(request.url());
    const { pathname: path } = url;
    const method = request.method();
    const reject = reason => { store.unexpected.push(reason); return route.abort('blockedbyclient'); };
    if (url.origin !== origin) return reject(`Unexpected origin: ${method} ${url.origin}${path}`);
    if (!path.startsWith('/api/')) {
      // Only the real app document and Vite's local module graph may reach the server.
      const document = request.isNavigationRequest() && /^\/projects\/p\/timelines\/t\/entries\/(new|[0-9a-f-]+)(\/edit)?$/.test(path);
      const cachedDependency = path.startsWith(cacheModulePrefix) && /^[\w.-]+\.js$/.test(path.slice(cacheModulePrefix.length));
      const module = method === 'GET' && (cachedDependency || /^\/(src\/|node_modules\/|@vite\/|@react-refresh$|@id\/)/.test(path) || path === '/favicon.ico');
      return document || module ? route.continue() : reject(`Unexpected local resource: ${method} ${path}`);
    }
    store.calls.push({ path, method, body: request.postData() === null ? null : request.postDataJSON() });
    const respond = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) });
    const fail = () => respond({ detail: 'synthetic provider detail must never be rendered' }, 502);
    try {
      if (method === 'GET' && path === '/api/me') return respond({ id: userId, email: 'offline@example.test', displayName: 'Offline user', roleCode: store.readOnly ? 'User' : 'Admin' });
      if (method === 'GET' && path === '/api/projects/p') return respond({ id: 'p', code: 'P', name: 'Offline project', ownerId: 'owner' });
      if (method === 'GET' && path === '/api/projects/p/participants') return respond([{ id: 'participant', userId, projectRoleName: 'Reviewer' }]);
      if (method === 'GET' && path === '/api/timelines/t') return respond({ id: 't', projectId: 'p', code: 'T', name: 'Offline timeline' });
      if (method === 'POST' && path === '/api/timelines/t/entries') {
        const body = request.postDataJSON();
        assert.deepEqual(body, { title: 'Atlas source', content: finalClaim, status: 'Draft' });
        Object.assign(store.entry, body);
        store.transition('NotGenerated');
        return respond(store.entry);
      }
      const prefix = `/api/entries/${entryId}`;
      if (method === 'GET' && path === prefix) {
        assert.equal(url.searchParams.get('projectId'), 'p');
        assert.equal(url.searchParams.get('timelineId'), 't');
        return respond(store.entry);
      }
      if (method === 'GET' && path === `${prefix}/facts`) {
        const facts = structuredClone(store.facts);
        if (store.readOnly) Object.assign(facts, { canEdit: false, canGenerate: false, canRegenerate: false });
        const failure = store.factReadFailure; store.factReadFailure = false;
        if (store.factReadDelay) { const delay = store.factReadDelay; store.factReadDelay = null; delay.enter(); await delay.wait; }
        if (failure) return fail();
        return respond(facts);
      }
      if (method === 'GET' && path === `${prefix}/fact-clarifications`) return respond(store.clarifications());
      if (method !== 'POST' || !path.startsWith(prefix)) return reject(`Unexpected API: ${method} ${path}`);
      assert.equal(store.readOnly, false, 'read-only identity must never send writes');
      if (path === `${prefix}/fact-generation`) {
        const body = request.postDataJSON();
        if (store.facts.generationId) assert.deepEqual(body, { regenerate: true, expectedGenerationId: store.facts.generationId });
        else assert.deepEqual(body, {});
        store.generationCount++;
        if (store.delay) { const delay = store.delay; store.delay = null; delay.enter(); await delay.wait; }
        if (store.generationFailure) { store.transition('Failed'); return fail(); }
        store.transition(store.generationResults.shift() ?? 'Pending');
        return respond(store.facts);
      }
      if (path === `${prefix}/fact-generation/discard-unsupported`) {
        const original = structuredClone(store.facts.extractionFeedback);
        assert.deepEqual(request.postDataJSON(), { expectedGenerationId: original.generationId });
        if (store.discardDelay) { const delay = store.discardDelay; store.discardDelay = null; delay.enter(); await delay.wait; }
        if (store.discardFailure === '409') return respond({ error: 'Fact state changed. Refresh before discarding unsupported candidates.' }, 409);
        const retained = original.findings.filter(finding => finding.fullySupported && finding.issues.length === 0);
        store.transition(retained.length ? 'Pending' : 'Empty');
        store.facts.proposals[0].additions = retained.map(finding => ({ claim: finding.claim, sourceQuote: finalClaim, sourceKind: 'Entry' }));
        store.rejectedHistory = original;
        if (store.failReadAfterDiscard) store.factReadFailure = true;
        if (store.discardFailure === 'after') return fail();
        if (store.discardFailure === 'receipt') return respond({ ...store.facts, proposals: [] });
        return respond(store.facts);
      }
      const answer = path.match(/\/fact-clarifications\/([0-9a-f-]+)\/answer$/);
      if (answer) {
        const body = request.postDataJSON();
        assert.deepEqual(Object.keys(body).sort(), ['answer', 'expectedGenerationId']);
        assert.equal(body.expectedGenerationId, store.facts.generationId);
        assert.ok(body.answer.trim() && body.answer.length <= 4000);
        const row = store.current.find(item => item.id === answer[1]);
        assert.ok(row && row.answer === null && row.binding === 'CurrentQuestion');
        store.saveCount++;
        const failure = store.saveCount === store.saveFailureAt ? store.saveFailure : null;
        if (failure === 'before') { store.saveFailure = null; return fail(); }
        Object.assign(row, { answer: body.answer, answeredById: userId, answeredAtUtc: time, canAnswer: false });
        if (failure === 'after') { store.saveFailure = null; return fail(); }
        return respond(store.clarifications());
      }
      if (path === `${prefix}/fact-clarifications/resume`) {
        assert.deepEqual(request.postDataJSON(), { expectedGenerationId: store.facts.generationId });
        assert.equal(store.clarifications().canResume, true, 'resume only after every answer is persisted');
        store.resumeCount++;
        if (store.resumeFailure === 'before') { store.resumeFailure = null; return fail(); }
        store.transition(store.resumeResults.shift() ?? 'Pending', ['What is the effective date?']);
        if (store.resumeFailure === 'after') { store.resumeFailure = null; return fail(); }
        return respond(store.facts);
      }
      // Review writes are enabled only in dedicated explicit-review scenarios.
      if (store.allowReview && path === `${prefix}/fact-proposals`) {
        const questions = structuredClone(store.reviewQuestions ?? []);
        const proposal = { ...store.facts.proposals.find(item => item.state === 'Generated'),
          proposalId: randomUUID(), state: 'Pending', status: 'Ready',
          ready: questions.every(question => question.answer != null), questions };
        store.facts.proposals.unshift(proposal);
        if (store.reviewFailure) return fail();
        return respond(proposal);
      }
      if (store.allowReview && /\/fact-proposals\/[^/]+\/accept$/.test(path)) {
        const proposal = store.facts.proposals[0]; proposal.state = 'Accepted';
        Object.assign(store.facts, { lifecycleState: 'Reconciled', canEdit: false, canGenerate: false, canRegenerate: false });
        if (store.reviewFailure) return fail();
        if (store.failReadAfterAccept) store.factReadFailure = true;
        return respond(proposal);
      }
      return reject(`Unexpected write (including automatic plan/accept): ${method} ${path}`);
    } catch (error) {
      store.unexpected.push(`Mock contract: ${method} ${path}: ${error.message}`);
      return respond({ detail: 'Mock contract violation' }, 500);
    }
  });
}

async function until(check, message) {
  const deadline = Date.now() + 5000;
  while (Date.now() < deadline) {
    if (await check()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  assert.fail(message);
}

async function scenario(name, run) {
  const store = createStore();
  const context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage();
  page.setDefaultTimeout(5000);
  page.setDefaultNavigationTimeout(15000);
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await installNetwork(context, store);
  const dialog = page.getByRole('dialog', { name: 'Entry extraction', exact: true });
  const button = (name, scope = page) => scope.getByRole('button', { name, exact: true });
  const ready = async () => {
    await dialog.waitFor();
    await dialog.getByRole('region', { name: 'Entry extraction clarifications', exact: true }).waitFor();
    await until(() => dialog.getByRole('region', { name: 'Entry extraction clarifications', exact: true })
      .getAttribute('aria-busy').then(value => value === 'false'), 'wizard request should settle');
  };
  const visit = async (edit = false) => {
    await page.goto(`${origin}${sourcePath}${edit ? '/edit' : ''}`);
    if (edit) await until(() => page.locator('#edit-entry-content').isEnabled(), 'saved source should enable the editor');
    else await until(() => page.getByRole('link', { name: 'Edit source', exact: true })
      .getAttribute('aria-disabled').then(value => value === 'false'), 'saved source permissions should settle');
  };
  const open = async () => { await button('Open extraction').click(); await ready(); };
  const refresh = async () => { await button('Refresh server state', dialog).click(); await ready(); };
  const close = async () => { await button('Close extraction', dialog).click(); await dialog.waitFor({ state: 'hidden' }); };
  const answer = question => dialog.getByLabel(`Your answer: ${question}`, { exact: true });
  const row = question => dialog.locator('li[data-clarification-id]').filter({ has: page.getByRole('heading', { name: question, exact: true }) });
  const saved = async (question, text) => { await row(question).getByText(text, { exact: true }).waitFor(); };
  const continueRun = async () => { await button('Save and continue', dialog).click(); await ready(); };
  const noReplay = async () => {
    const before = structuredClone(store.writes());
    await close(); await open(); await refresh();
    assert.deepEqual(store.writes(), before, 'close/reopen and explicit refresh must remain GET-only');
  };
  try {
    await run({ page, store, dialog, button, ready, visit, open, refresh, close, answer, row, saved, continueRun, noReplay });
    assert.deepEqual(store.unexpected, [], 'all unexpected network is blocked and fails the scenario');
    assert.deepEqual(errors, [], 'no unhandled browser errors');
    console.log(`PASS ${name} (${store.calls.length} scoped API requests, ${store.paid().length} explicit paid requests)`);
    results.push({ name, passed: true });
  } catch (error) {
    console.error(`FAIL ${name}\n${error.stack}`);
    if (store.unexpected.length) console.error('Network contract failures:', store.unexpected);
    if (errors.length) console.error('Browser errors:', errors);
    console.error('Observed writes:', JSON.stringify(store.writes()));
    results.push({ name, passed: false });
  } finally {
    // Release an intentionally held response even when an assertion failed.
    store.release?.();
    await context.close();
  }
}

try {
  await server.listen(); // strictPort: fail rather than touching/reusing an existing service.
  browser = await chromium.launch({ executablePath: process.argv[3], headless: true });
  console.log(`Actual React app: ${origin}; isolated Vite cache: ${cacheDir}`);

  await scenario('creation opens the same wizard with GET only after exactly one generation', async x => {
    await x.page.goto(`${origin}/projects/p/timelines/t/entries/new`);
    await x.page.getByLabel('Title', { exact: true }).fill('Atlas source');
    await x.page.getByLabel('Content', { exact: true }).fill(finalClaim);
    await x.page.getByRole('form', { name: 'Create timeline entry', exact: true })
      .evaluate(form => { form.requestSubmit(); form.requestSubmit(); });
    await x.page.waitForURL(`${origin}${sourcePath}`);
    await x.ready();
    await x.answer(questions[0]).waitFor();
    assert.equal(x.store.writes().filter(call => call.path === '/api/timelines/t/entries').length, 1);
    assert.equal(x.store.generationCount, 1);
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
    await x.noReplay();
    assert.equal(x.store.generationCount, 1, 'creation receipt must not trigger another model request');
  });

  for (const edit of [false, true]) {
    await scenario(`${edit ? 'edit' : 'detail'} Extract opens and double activation generates once`, async x => {
      await x.visit(edit);
      assert.equal(await x.dialog.count(), 0, 'wizard initially closed without a save receipt');
      await x.button('Extract (model run)').evaluate(element => { element.click(); element.click(); });
      await x.ready();
      await x.answer(questions[0]).waitFor();
      assert.equal(x.store.generationCount, 1);
      assert.deepEqual(x.store.writes().map(call => call.body), [{}]);
      await x.answer(questions[0]).fill('Retained unsaved team');
      await x.noReplay();
      assert.equal(await x.answer(questions[0]).inputValue(), 'Retained unsaved team');
    });
  }

  await scenario('Save and continue persists answers before resume; second round finishes approved candidates', async x => {
    x.store.transition('AwaitingClarification');
    const firstGeneration = x.store.facts.generationId;
    await x.visit(); await x.open();
    await x.answer(questions[0]).fill('Atlas team');
    await x.answer(questions[1]).fill('Capacity units');
    await x.button('Save and continue', x.dialog).evaluate(element => { element.click(); element.click(); });
    await x.ready();
    await x.answer('What is the effective date?').waitFor();
    const secondGeneration = x.store.facts.generationId;
    assert.notEqual(secondGeneration, firstGeneration);
    assert.deepEqual(x.store.writes().map(call => call.path.split('/').at(-1)), ['answer', 'answer', 'resume']);
    assert.deepEqual(x.store.writes().map(call => call.body.expectedGenerationId), Array(3).fill(firstGeneration));
    await x.saved(questions[0], 'Atlas team');
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
    await x.answer('What is the effective date?').fill('2026-10-25');
    await x.continueRun();
    await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).getByText(finalClaim, { exact: true }).first().waitFor();
    assert.equal(x.store.resumeCount, 2);
    assert.deepEqual(x.store.writes().slice(-2).map(call => call.body.expectedGenerationId), [secondGeneration, secondGeneration]);
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isEnabled(), true);
    await x.button('Continue to reconciliation', x.dialog).click();
    await x.dialog.waitFor({ state: 'hidden' });
    assert.equal(await x.page.evaluate(() => document.activeElement?.querySelector('section[aria-label="Fact review"]') !== null), true,
      'handoff focuses the existing reconciliation area');
    assert.equal(x.store.writes().length, 5, 'handoff must not plan or accept');
  });

  await scenario('partial saves, server readiness and reload of immutable persisted answers', async x => {
    x.store.transition('AwaitingClarification');
    await x.visit(); await x.open();
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true);
    await x.answer(questions[0]).fill('   ');
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true, 'whitespace is not an answer');
    assert.equal(await x.button(`Save answer: ${questions[0]}`, x.dialog).isDisabled(), true);
    assert.equal(await x.answer(questions[0]).getAttribute('maxlength'), '4000');
    await x.answer(questions[0]).fill('Atlas team');
    await x.continueRun();
    await x.saved(questions[0], 'Atlas team');
    assert.equal(x.store.writes().length, 1, 'partially filled Save and continue only saves, without resuming');
    assert.equal(x.store.paid().length, 0);
    await x.answer(questions[1]).fill('Capacity units');
    await x.button(`Save answer: ${questions[1]}`, x.dialog).click(); await x.ready();
    await x.saved(questions[1], 'Capacity units');
    assert.equal(x.store.paid().length, 0, 'individual last-answer save must not resume');
    x.store.resumeReady = false; await x.refresh();
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true, 'persisted answers alone do not authorize resume');
    x.store.resumeReady = true;
    await x.page.reload(); await x.open();
    await x.saved(questions[0], 'Atlas team'); await x.saved(questions[1], 'Capacity units');
    assert.equal(await x.dialog.getByRole('textbox').count(), 0, 'saved answers are immutable after reload');
    assert.equal(await x.button('Save and continue', x.dialog).isEnabled(), true);
    assert.equal(x.store.writes().length, 2, 'reload and open must not replay answers');
  });

  for (const mode of ['before', 'after']) {
    await scenario(`uncertain answer ${mode} persistence stops batch, retains drafts and never replays`, async x => {
      x.store.transition('AwaitingClarification');
      x.store.saveFailure = mode;
      await x.visit(); await x.open();
      await x.answer(questions[0]).fill('Uncertain team');
      await x.answer(questions[1]).fill('Do not batch this yet');
      await x.continueRun();
      await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
      assert.equal(x.store.writes().length, 1, 'uncertainty stops the batch before second answer/resume');
      assert.equal(x.store.paid().length, 0);
      assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true);
      if (mode === 'after') {
        await x.saved(questions[0], 'Uncertain team');
        await x.dialog.getByRole('region', { name: 'Retained unsaved clarification drafts', exact: true })
          .getByText('Uncertain team', { exact: true }).waitFor();
      } else assert.equal(await x.answer(questions[0]).inputValue(), 'Uncertain team');
      assert.equal(await x.answer(questions[1]).inputValue(), 'Do not batch this yet');
      await x.noReplay();
      assert.equal(await x.button('Save and continue', x.dialog).isEnabled(), true, 'only explicit refresh clears the conflict');
      assert.equal(await x.page.getByText(/synthetic provider detail/).count(), 0);
    });
  }

  await scenario('confirmed first save survives an uncertain second answer without paid resume', async x => {
    x.store.transition('AwaitingClarification');
    x.store.saveFailureAt = 2; x.store.saveFailure = 'before';
    await x.visit(); await x.open();
    await x.answer(questions[0]).fill('First answer confirmed');
    await x.answer(questions[1]).fill('Second answer retained');
    await x.continueRun();
    await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
    await x.saved(questions[0], 'First answer confirmed');
    assert.equal(await x.answer(questions[0]).count(), 0);
    assert.equal(await x.answer(questions[1]).inputValue(), 'Second answer retained');
    assert.equal(x.store.writes().length, 2); assert.equal(x.store.paid().length, 0);
    await x.noReplay();
  });

  for (const mode of ['before', 'after']) {
    await scenario(`uncertain paid resume ${mode} completion recovers with GET, without replay`, async x => {
      x.store.transition('AwaitingClarification', [questions[0]]);
      x.store.resumeFailure = mode;
      x.store.resumeResults = ['Pending'];
      await x.visit(); await x.open();
      await x.answer(questions[0]).fill('Confirmed team');
      await x.continueRun();
      await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
      await x.saved(questions[0], 'Confirmed team');
      assert.equal(x.store.resumeCount, 1);
      assert.equal(await x.dialog.getByText('Answers saved. No model run was requested.', { exact: true }).count(), 0,
        'a failed paid receipt must not claim that no model run was requested');
      assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
      await x.noReplay();
      assert.equal(x.store.writes().length, 2);
      if (mode === 'after') {
        await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).waitFor();
        assert.equal(await x.button('Continue to reconciliation', x.dialog).isEnabled(), true);
      } else assert.equal(await x.button('Save and continue', x.dialog).isEnabled(), true);
    });
  }

  await scenario('close and reopen during a held paid request never cancels or duplicates it', async x => {
    let enter;
    const entered = new Promise(resolve => { enter = resolve; });
    const wait = new Promise(resolve => { x.store.release = resolve; });
    x.store.delay = { enter, wait };
    x.store.generationResults = ['Pending'];
    await x.visit();
    await x.button('Extract (model run)').click();
    await until(async () => x.store.generationCount === 1, 'generation should reach the held mock');
    await Promise.race([entered, new Promise((_, reject) => setTimeout(() => reject(new Error('held request not entered')), 5000))]);
    await x.close();
    await x.page.getByRole('status').filter({ hasText: 'Extraction request is still processing.' }).waitFor();
    await x.button('Open extraction').click();
    await x.dialog.getByRole('status').filter({ hasText: 'Processing your explicit request.' }).waitFor();
    assert.equal(x.store.generationCount, 1);
    assert.equal(await x.button('Refresh server state', x.dialog).isDisabled(), true);
    await x.close(); x.store.release();
    await until(() => x.page.getByText('Extraction request is still processing.', { exact: false }).count().then(count => count === 0), 'closed request should finish');
    await x.open();
    await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).waitFor();
    assert.equal(x.store.generationCount, 1);
    assert.equal(x.store.writes().length, 1);
  });

  await scenario('persisted extraction shows a handoff instead of duplicate candidates', async x => {
    x.store.transition('Pending');
    x.store.facts.pendingFacts = [{ id: 'persisted-candidate', status: 'Draft', claim: finalClaim }];
    await x.visit(); await x.open();
    const results = x.dialog.getByRole('region', { name: 'Extraction results', exact: true });
    await results.getByText('1 candidates generated. Saved facts are shown in the reconciliation review.', { exact: true }).waitFor();
    assert.equal(await results.locator('li').count(), 0);
    assert.equal(x.store.writes().length, 0);
  });

  for (const lifecycle of ['Pending', 'Empty']) {
    await scenario(`${lifecycle} completion hands off without planning or acceptance`, async x => {
      x.store.transition(lifecycle);
      await x.visit(); await x.open();
      const results = x.dialog.getByRole('region', { name: 'Extraction results', exact: true });
      await results.waitFor();
      if (lifecycle === 'Empty') await results.getByText('No candidates in this completed generation.', { exact: true }).waitFor();
      else await results.getByText(finalClaim, { exact: true }).first().waitFor();
      await x.button('Continue to reconciliation', x.dialog).click();
      await x.dialog.waitFor({ state: 'hidden' });
      assert.equal(await x.button('Reconcile current generation').isEnabled(), true);
      assert.equal(x.store.writes().length, 0, 'no plan or accept without another explicit user action');
      assert.equal(x.store.facts.facts.length, 0);
    });
  }

  await scenario('rejected verification feedback and provider failure require explicit retry', async x => {
    x.store.transition('NeedsCorrection');
    await x.visit(); await x.open();
    await x.dialog.getByRole('region', { name: 'Verification feedback', exact: true }).getByText(/Numeric/).waitFor();
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
    assert.equal(await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).count(), 0);
    x.store.generationFailure = true;
    await x.button('Regenerate (model run)', x.dialog).click(); await x.ready();
    await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
    assert.equal(x.store.facts.lifecycleState, 'Failed');
    assert.equal(x.store.generationCount, 1);
    await x.noReplay();
    assert.equal(x.store.generationCount, 1);
    assert.equal(await x.page.getByText(/synthetic provider detail/).count(), 0);
  });

  await scenario('dirty edit, remote revision and mixed generation evidence fail closed', async x => {
    x.store.transition('AwaitingClarification');
    await x.visit(true); await x.open();
    await x.answer(questions[0]).fill('Keep my draft'); await x.close();
    await x.page.locator('#edit-entry-content').fill('Unsaved local source');
    assert.equal(await x.button('Extract (model run)').isDisabled(), true);
    await x.open();
    await x.dialog.getByRole('status').filter({ hasText: 'Save or discard source changes first.' }).waitFor();
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true);
    await x.close();
    await x.page.locator('#edit-entry-content').fill(finalClaim);
    await x.open(); assert.equal(await x.answer(questions[0]).inputValue(), 'Keep my draft');
    assert.equal(await x.answer(questions[0]).isEnabled(), true);
    await x.close();
    x.store.entry.content = 'Remote revision';
    x.store.facts.source = x.store.source();
    await x.button('Refresh fact state').click();
    await x.page.getByRole('alert').filter({ hasText: 'The saved source changed in another session.' }).waitFor();
    assert.equal(await x.page.locator('#edit-entry-content').inputValue(), finalClaim);
    assert.equal(await x.button('Save entry').isDisabled(), true);
    await x.button('Reload saved source (discard draft)').click();
    assert.equal(await x.page.locator('#edit-entry-content').inputValue(), 'Remote revision');
    await x.open();
    x.store.clarificationGeneration = randomUUID();
    await x.refresh();
    await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true);
    assert.equal(x.store.writes().length, 0);
  });

  await scenario('Extract fresh read fences a revision changed after the page was displayed', async x => {
    await x.visit();
    x.store.entry.title = 'Remote source revision'; x.store.facts.source = x.store.source();
    await x.button('Extract (model run)').click(); await x.ready();
    await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
    assert.equal(x.store.writes().length, 0, 'a stale displayed revision cannot authorize generation from a new one');
  });

  for (const edit of [false, true]) {
    await scenario(`${edit ? 'edit' : 'detail'} correction Edit source is an explicit free handoff`, async x => {
      x.store.transition('NeedsCorrection');
      await x.visit(edit); await x.open();
      if (edit) await x.button('Edit source', x.dialog).click();
      else await x.dialog.getByRole('link', { name: 'Edit source', exact: true }).click();
      await x.dialog.waitFor({ state: 'hidden' });
      await x.page.waitForURL(`${origin}${sourcePath}/edit`);
      await until(() => x.page.locator('#edit-entry-title').isEnabled(), 'source editor should be ready');
      if (edit) assert.equal(await x.page.locator('#edit-entry-title').evaluate(node => document.activeElement === node), true);
      assert.equal(x.store.writes().length, 0);
    });
  }

  await scenario('source fingerprint mismatch and refresh-required evidence block candidate handoff', async x => {
    x.store.transition('Pending');
    x.store.facts.proposals[0].sourceFingerprint = 'f'.repeat(64);
    await x.visit(); await x.open();
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
    assert.equal(await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).count(), 0);
    x.store.facts.proposals[0].sourceFingerprint = x.store.facts.source.fingerprint;
    x.store.facts.refreshRequired = true;
    await x.refresh();
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
    assert.equal(await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).count(), 0);
    assert.equal(x.store.writes().length, 0);
  });

  await scenario('read-only identity can inspect persisted questions but cannot write', async x => {
    x.store.transition('AwaitingClarification');
    x.store.readOnly = true;
    // Rows, like the actual API, must also reflect authorization.
    x.store.current.forEach(row => { row.canAnswer = false; });
    await x.page.goto(`${origin}${sourcePath}`);
    await x.page.getByText('Read-only fact access.', { exact: true }).waitFor();
    assert.equal(await x.button('Extract (model run)').isDisabled(), true);
    await x.open();
    await x.dialog.getByText('Read-only clarification access.', { exact: true }).waitFor();
    assert.equal(await x.dialog.getByRole('textbox').count(), 0);
    assert.equal(await x.button('Save and continue', x.dialog).isDisabled(), true);
    assert.equal(x.store.writes().length, 0);
  });

  await scenario('native modal keyboard focus containment', async x => {
    x.store.transition('Pending');
    await x.visit();
    await x.button('Open extraction').focus(); await x.page.keyboard.press('Enter'); await x.ready();
    assert.equal(await x.dialog.evaluate(node => node.matches(':modal')), true);
    assert.equal(await x.dialog.evaluate(node => node.contains(document.activeElement)), true);
    assert.equal(await x.dialog.evaluate(node => {
      const outside = [...document.querySelectorAll('button')].find(button => button.textContent === 'Open extraction');
      outside.focus();
      return node.contains(document.activeElement);
    }), true, 'native modality must prevent programmatic focus on background controls');
    // Retain strict containment assertions; record both directions before failing.
    const escapes = [];
    for (const key of ['Tab', 'Shift+Tab']) {
      await x.button('Close extraction', x.dialog).focus();
      for (let index = 0; index < 16; index++) {
        await x.page.keyboard.press(key);
        const focus = await x.dialog.evaluate(node => ({ contained: node.contains(document.activeElement),
          tag: document.activeElement?.tagName, id: document.activeElement?.id,
          text: document.activeElement?.textContent?.trim().slice(0, 100), documentFocused: document.hasFocus(),
          modal: node.matches(':modal') }));
        if (!focus.contained) escapes.push({ key, step: index + 1, ...focus });
      }
    }
    assert.deepEqual(escapes, [], 'Tab and Shift+Tab must keep document focus inside the modal; browser-chrome exits are recorded separately from background-control access');
  });

  await scenario('Escape closes and restores focus to each explicit opener', async x => {
    x.store.generationResults = ['Pending'];
    await x.visit();
    await x.button('Open extraction').focus(); await x.page.keyboard.press('Enter'); await x.ready();
    await x.page.keyboard.press('Escape'); await x.dialog.waitFor({ state: 'hidden' });
    assert.equal(await x.button('Open extraction').evaluate(node => document.activeElement === node), true);
    await x.button('Extract (model run)').focus(); await x.page.keyboard.press('Enter'); await x.ready();
    await x.page.keyboard.press('Escape'); await x.dialog.waitFor({ state: 'hidden' });
    assert.equal(await x.button('Extract (model run)').evaluate(node => document.activeElement === node), true,
      'Extract opener must regain focus after Escape');
    assert.equal(x.store.generationCount, 1);
  });

  const factReads = store => store.calls.filter(call => call.method === 'GET' && call.path.endsWith('/facts')).length;
  const holdFactRead = store => {
    let enter; const entered = new Promise(resolve => enter = resolve);
    const wait = new Promise(resolve => store.release = resolve);
    store.factReadDelay = { enter, wait }; return entered;
  };
  const flushNetwork = () => new Promise(resolve => setTimeout(resolve, 100));

  await scenario('slow GET spans multiple 8s boundaries; manual refresh joiners never abort or restart', async x => {
    await x.page.clock.install(); await x.visit();
    const entered = holdFactRead(x.store), before = factReads(x.store);
    await x.button('Refresh fact state').click(); await entered;
    await x.button('Refresh fact state').evaluate(node => { node.click(); node.click(); });
    await x.page.clock.runFor(24001); await flushNetwork();
    assert.equal(factReads(x.store) - before, 1, 'all invalidations coalesce into the pending GET');
    assert.deepEqual(x.store.cancelled, []);
    x.store.release(); await flushNetwork();
    assert.equal(await x.button('Extract (model run)').isEnabled(), true);
  });

  await scenario('dirty editor changes preserve a pending read and navigation legitimately cancels it', async x => {
    await x.visit(true);
    const entered = holdFactRead(x.store), before = factReads(x.store);
    await x.button('Refresh fact state').click(); await entered;
    await x.page.locator('#edit-entry-content').fill('Retain this unsaved draft'); await flushNetwork();
    assert.equal(factReads(x.store) - before, 1); assert.deepEqual(x.store.cancelled, []);
    assert.equal(await x.page.locator('#edit-entry-content').inputValue(), 'Retain this unsaved draft');
    await x.page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate')); }, sourcePath);
    await until(() => x.store.cancelled.length === 1, 'navigation should cancel the obsolete entry GET');
    x.store.release();
  });

  await scenario('slow paid generation causes no timed reads or preflight publications', async x => {
    await x.page.clock.install(); await x.visit();
    let enter; const entered = new Promise(resolve => enter = resolve);
    const wait = new Promise(resolve => x.store.release = resolve);
    x.store.delay = { enter, wait }; x.store.generationResults = ['Pending'];
    const initial = factReads(x.store);
    await x.button('Extract (model run)').click(); await entered; await flushNetwork();
    const before = factReads(x.store);
    assert.equal(before - initial, 1, 'only the wizard preflight GET runs before settlement');
    await x.page.clock.runFor(24001); await flushNetwork();
    assert.equal(factReads(x.store), before); assert.equal(x.store.paid().length, 1);
    assert.deepEqual(x.store.cancelled, []);
    x.store.release(); await x.ready(); await flushNetwork();
    assert.equal(factReads(x.store) - before, 2, 'one final wizard GET and one settled review invalidation');
  });

  await scenario('pre-write review read cannot overwrite a settled wizard generation', async x => {
    x.store.transition('Pending'); x.store.generationResults = ['Pending']; await x.visit();
    const entered = holdFactRead(x.store), oldGeneration = x.store.facts.generationId;
    await x.button('Refresh fact state').click(); await entered;
    await x.button('Extract (model run)').click(); await x.ready(); await flushNetwork();
    assert.notEqual(x.store.facts.generationId, oldGeneration);
    assert.deepEqual(x.store.cancelled, [], 'a pre-write GET is fenced, not aborted');
    x.store.release();
    await until(() => x.page.locator('dialog[aria-label="Original extraction"] section[aria-label="Original extracted candidates"]')
      .getByText(`Generation: ${x.store.facts.generationId}`, { exact: true }).count().then(count => count === 1), 'review must show the post-write generation');
    assert.equal(await x.page.getByText(`Generation: ${oldGeneration}`, { exact: true }).count(), 0);
  });

  for (const lifecycle of ['Loading', 'Retry']) {
    await scenario(`${lifecycle} is GET-only manual recovery with no background polling`, async x => {
      x.store.transition(lifecycle); await x.page.clock.install(); await x.visit(); await x.open(); await flushNetwork();
      const before = x.store.calls.length;
      await x.page.clock.runFor(24001); await flushNetwork();
      assert.equal(x.store.calls.length, before, 'neither review nor wizard polls');
      await x.dialog.getByText(/No automatic refresh/).waitFor();
      x.store.transition('Pending'); await x.refresh();
      await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).waitFor();
      assert.equal(x.store.writes().length, 0);
    });
  }

  for (const action of ['plan', 'accept']) {
    await scenario(`uncertain explicit ${action} recovers using GET without replay`, async x => {
      x.store.allowReview = true; x.store.transition('Pending'); await x.visit();
      if (action === 'accept') {
        await x.button('Reconcile current generation').click();
        await until(() => x.button('Accept fact proposal').isEnabled(), 'plan should settle');
      }
      x.store.reviewFailure = true;
      const before = factReads(x.store);
      await x.button(action === 'plan' ? 'Reconcile current generation' : 'Accept fact proposal').click();
      await until(() => factReads(x.store) > before, 'uncertain review write must GET-recover');
      await until(() => x.page.getByRole('region', { name: 'Fact review', exact: true }).getAttribute('aria-busy')
        .then(value => value === 'false'), 'review recovery should settle');
      assert.equal(x.store.writes().length, action === 'plan' ? 1 : 2);
      if (action === 'accept') assert.equal(await x.page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('aria-disabled'), 'true');
      await x.button('Refresh fact state').click(); await flushNetwork();
      assert.equal(x.store.writes().length, action === 'plan' ? 1 : 2);
    });
  }

  await scenario('known acceptance immediately locks the source even when recovery GET fails', async x => {
    x.store.allowReview = true; x.store.transition('Pending'); await x.visit();
    await x.button('Reconcile current generation').click();
    await until(() => x.button('Accept fact proposal').isEnabled(), 'plan should settle');
    x.store.failReadAfterAccept = true;
    await x.button('Accept fact proposal').click();
    await x.page.getByRole('link', { name: 'New correction entry', exact: true }).waitFor();
    await x.page.getByRole('alert').filter({ hasText: 'Fact provider unavailable.' }).waitFor();
    assert.equal(await x.page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('aria-disabled'), 'true');
    assert.equal(x.store.writes().length, 2);
  });

  for (const edit of [false, true]) {
    await scenario(`late closed wizard GET cannot unlock accepted ${edit ? 'editor' : 'detail'} after failed recovery`, async x => {
      x.store.allowReview = true; x.store.transition('Pending'); await x.visit(edit);
      await x.button('Reconcile current generation').click();
      await until(() => x.button('Accept fact proposal').isEnabled(), 'initial plan should settle');
      const entered = holdFactRead(x.store);
      await x.button('Open extraction').click(); await entered;
      await x.close();
      x.store.failReadAfterAccept = true;
      await x.button('Accept fact proposal').click();
      const review = x.page.getByRole('region', { name: 'Fact review', exact: true });
      await review.getByRole('alert').filter({ hasText: 'Fact provider unavailable.' }).waitFor();
      await until(() => review.getAttribute('aria-busy').then(value => value === 'false'), 'acceptance recovery should settle');
      const locked = () => edit ? x.page.locator('#edit-entry-content').isDisabled()
        : x.page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('aria-disabled').then(value => value === 'true');
      assert.equal(await locked(), true, 'known acceptance locks immediately');
      // A stale wizard publication would trigger another review GET; fail that too.
      x.store.factReadFailure = true;
      const before = factReads(x.store);
      x.store.release(); await flushNetwork(); await flushNetwork();
      assert.equal(await locked(), true, 'pre-accept wizard permissions must never overwrite the accepted-source lock');
      assert.equal(factReads(x.store), before, 'obsolete wizard facts must not invalidate review');
      assert.deepEqual(x.store.cancelled, [], 'closing and sibling writes do not abort the retained transport');
      assert.equal(x.store.writes().length, 2);
    });
  }

  await scenario('closing a legitimate wizard GET still publishes saved source recovery', async x => {
    await x.visit();
    x.store.entry.title = 'Recovered source title'; x.store.facts.source = x.store.source();
    const entered = holdFactRead(x.store);
    await x.button('Open extraction').click(); await entered; await x.close();
    x.store.release();
    await x.page.getByRole('heading', { name: 'Recovered source title', exact: true }).first().waitFor();
    assert.deepEqual(x.store.cancelled, []);
    assert.equal(x.store.writes().length, 0);
  });

  for (const action of ['plan', 'accept']) {
    await scenario(`earlier manual GET never acknowledges a later uncertain ${action}`, async x => {
      x.store.allowReview = true; x.store.transition('Pending'); await x.visit();
      if (action === 'accept') {
        await x.button('Reconcile current generation').click();
        await until(() => x.button('Accept fact proposal').isEnabled(), 'initial plan should settle');
      }
      const entered = holdFactRead(x.store);
      await x.button('Refresh fact state').click(); await entered;
      x.store.reviewFailure = true;
      await x.button(action === 'plan' ? 'Reconcile current generation' : 'Accept fact proposal').click();
      const review = x.page.getByRole('region', { name: 'Fact review', exact: true });
      await review.getByRole('alert').filter({ hasText: 'Fact provider unavailable.' }).waitFor();
      x.store.release();
      await until(() => review.getAttribute('aria-busy').then(value => value === 'false'), 'write and GET recovery should settle');
      assert.equal(await review.getByRole('alert').filter({ hasText: 'Fact provider unavailable.' }).count(), 1,
        'an earlier manual refresh cannot hide a later write failure');
      if (action === 'plan') assert.equal(await x.button('Accept fact proposal').isDisabled(), true, 'no automatic conflict acknowledgment');
      const writes = structuredClone(x.store.writes());
      await x.button('Refresh fact state').click(); await flushNetwork();
      assert.equal(await review.getByRole('alert').count(), 0, 'a new explicit refresh can acknowledge the observed outcome');
      assert.deepEqual(x.store.writes(), writes, 'acknowledgment must not replay the write');
    });
  }

  await scenario('uncertain persisted planning retains actual unsent reconciliation text under its original questions', async x => {
    x.store.allowReview = true; x.store.transition('Pending');
    x.store.reviewQuestions = [{ question: 'Original team question?', answer: null }, { question: 'Original date question?', answer: null }];
    await x.visit(); await x.button('Reconcile current generation').click();
    const preview = x.page.getByRole('region', { name: 'Reconciliation preview', exact: true });
    await preview.getByLabel('Original team question?', { exact: true }).fill('Unsent Atlas team draft');
    await preview.getByLabel('Original date question?', { exact: true }).fill('Unsent 2026-11-02 date draft');
    const original = x.store.facts.proposals[0].proposalId;
    x.store.reviewQuestions = [{ question: 'Different replacement question?', answer: null }];
    x.store.reviewFailure = true;
    await x.button('Reconcile current generation').click();
    await preview.getByLabel('Different replacement question?', { exact: true }).waitFor();
    assert.equal(await x.page.getByText('Unsent Atlas team draft', { exact: true }).count(), 1,
      'the actual unsent answer text must survive proposal-ID recovery');
    assert.equal(await x.page.getByText('Unsent 2026-11-02 date draft', { exact: true }).count(), 1);
    const retained = x.page.getByRole('region', { name: 'Retained reconciliation drafts', exact: true });
    await retained.waitFor();
    await retained.getByText('Unsent Atlas team draft', { exact: true }).waitFor();
    await retained.getByText('Unsent 2026-11-02 date draft', { exact: true }).waitFor();
    await retained.getByText('Original team question?', { exact: true }).waitFor();
    await retained.getByText('Original date question?', { exact: true }).waitFor();
    assert.match(await retained.textContent(), /not evidence/i);
    assert.ok((await retained.textContent()).includes(original), 'retain the original proposal identity');
    assert.equal(await retained.getByRole('textbox').count(), 0, 'retained snapshots are read-only');
    assert.equal(await preview.getByLabel('Different replacement question?', { exact: true }).inputValue(), '', 'never rebind draft by question index');
    assert.equal(await preview.getByLabel('Different replacement question?', { exact: true }).isDisabled(), true, 'uncertainty remains unacknowledged');
    assert.deepEqual(x.store.writes().at(-1).body, { previousProposalId: null, answers: [] }, 'Reconcile did not submit either draft');
    const before = structuredClone(x.store.writes());
    await x.button('Refresh fact state').click(); await flushNetwork();
    await retained.getByText('Unsent Atlas team draft', { exact: true }).waitFor();
    assert.equal(await preview.getByLabel('Different replacement question?', { exact: true }).inputValue(), '');
    assert.deepEqual(x.store.writes(), before);
    // Reuse is a deliberate copy into the new question, never automatic evidence.
    await preview.getByLabel('Different replacement question?', { exact: true }).fill('Unsent Atlas team draft');
    x.store.reviewFailure = false; x.store.reviewQuestions = [];
    const current = x.store.facts.proposals[0].proposalId;
    await x.button('Submit answers for next proposal').click();
    await until(() => x.button('Accept fact proposal').isEnabled(), 'explicit reuse should settle');
    assert.deepEqual(x.store.writes().at(-1).body, { previousProposalId: current,
      answers: [{ questionIndex: 0, answer: 'Unsent Atlas team draft' }] });
    await retained.getByText('Unsent 2026-11-02 date draft', { exact: true }).waitFor();
  });

  const discardLabel = count => `Discard ${count} unsupported candidate${count === 1 ? '' : 's'} and continue`;
  const confirmDiscard = async x => {
    await x.button(discardLabel(x.store.facts.extractionFeedback.unsupportedCount), x.dialog).click();
    await x.dialog.getByRole('region', { name: 'Confirm candidate discard', exact: true }).waitFor();
  };
  await scenario('mixed 18/1 shows exact retained/rejected reasons and escaped citations; cancel is free, confirm writes one CAS', async x => {
    x.store.rejectBatch(); const generationId = x.store.facts.generationId;
    await x.visit(); await x.open();
    const kept = x.dialog.getByRole('region', { name: 'Supported candidates kept pending review', exact: true });
    const unsupported = x.dialog.getByRole('region', { name: 'Unsupported candidates to discard', exact: true });
    await kept.waitFor(); await unsupported.waitFor();
    assert.equal(await kept.locator('li[data-candidate-index]').count(), 17);
    assert.equal(await unsupported.locator('li[data-candidate-index]').count(), 1);
    await x.dialog.getByText('17 candidates kept pending review; 1 unsupported candidate to discard.', { exact: true }).waitFor();
    await unsupported.getByText('Reasons: Numeric', { exact: true }).waitFor();
    await unsupported.getByText('Claimed citation (not verified evidence)', { exact: true }).waitFor();
    await unsupported.getByText('Canonical source/answer evidence', { exact: true }).waitFor();
    await unsupported.getByText('<script>unverified citation</script>', { exact: true }).waitFor();
    assert.equal(await unsupported.locator('img, script').count(), 0);
    assert.equal(await x.page.evaluate(() => window.claimExecuted), undefined);
    await confirmDiscard(x);
    assert.equal(await x.button('Cancel discard', x.dialog).evaluate(node => node === document.activeElement), true, 'confirmation initially focuses the safe cancel choice');
    await x.button('Cancel discard', x.dialog).click();
    assert.equal(await x.button(discardLabel(1), x.dialog).evaluate(node => node === document.activeElement), true, 'cancel restores focus to the discard opener');
    assert.equal(x.store.writes().length, 0);
    assert.equal(await kept.locator('li[data-candidate-index]').count(), 17, 'cancel never hides findings');
    await confirmDiscard(x);
    await x.button('Confirm discard of 1 unsupported candidate', x.dialog).evaluate(node => { node.click(); node.click(); });
    await x.ready();
    const results = x.dialog.getByRole('region', { name: 'Extraction results', exact: true }); await results.waitFor();
    assert.equal(await results.locator('li').count(), 17);
    assert.equal(await results.getByText(/Unsupported capacity/).count(), 0);
    assert.equal(x.store.writes().length, 1); assert.equal(x.store.paid().length, 0);
    assert.deepEqual(x.store.writes()[0].body, { expectedGenerationId: generationId });
    assert.equal(x.store.rejectedHistory.findings.length, 18);
    assert.equal(await x.button('Continue to reconciliation', x.dialog).isEnabled(), true);
    await x.button('Continue to reconciliation', x.dialog).click(); await x.dialog.waitFor({ state: 'hidden' });
    assert.equal(x.store.writes().length, 1, 'manual handoff never plans or accepts');
  });

  for (const guard of ['read-only', 'capability', 'legacy', 'count', 'generation', 'refresh', 'permission']) {
    await scenario(`discard eligibility fails closed: ${guard}`, async x => {
      x.store.rejectBatch();
      if (guard === 'read-only') x.store.readOnly = true;
      if (guard === 'capability') x.store.facts.canDiscardUnsupported = false;
      if (guard === 'legacy') delete x.store.facts.extractionFeedback.findings;
      if (guard === 'count') x.store.facts.extractionFeedback.candidateCount = 19;
      if (guard === 'generation') x.store.facts.extractionFeedback.generationId = randomUUID();
      if (guard === 'refresh') x.store.facts.refreshRequired = true;
      if (guard === 'permission') x.store.facts.canEdit = false;
      await x.page.goto(`${origin}${sourcePath}`); await x.open();
      assert.equal(await x.button(discardLabel(1), x.dialog).count(), 0);
      assert.equal(x.store.writes().length, 0);
      if (guard === 'legacy') await x.dialog.getByRole('region', { name: 'Verification feedback', exact: true }).getByText(/1 of 18/).waitFor();
    });
  }

  await scenario('dirty edit and refresh invalidate confirmation without a write', async x => {
    x.store.rejectBatch(); await x.visit(true); await x.open(); await confirmDiscard(x);
    await x.refresh(); assert.equal(await x.button('Confirm discard of 1 unsupported candidate', x.dialog).count(), 0);
    await confirmDiscard(x); await x.close();
    await x.page.locator('#edit-entry-content').fill('Unsaved edit'); await x.open();
    assert.equal(await x.button(discardLabel(1), x.dialog).count(), 0);
    await x.close(); await x.page.locator('#edit-entry-content').fill(finalClaim); await x.open();
    assert.equal(await x.button('Confirm discard of 1 unsupported candidate', x.dialog).count(), 0);
    assert.equal(x.store.writes().length, 0);
  });

  for (const change of ['source', 'generation', 'permission', 'count']) {
    await scenario(`discard preflight fences changed displayed ${change}`, async x => {
      x.store.rejectBatch(); await x.visit(); await x.open(); await confirmDiscard(x);
      if (change === 'source') { x.store.entry.title = 'Changed remotely'; x.store.facts.source = x.store.source(); }
      if (change === 'generation') x.store.rejectBatch();
      if (change === 'permission') x.store.facts.canEdit = false;
      if (change === 'count') x.store.rejectBatch(16, 2);
      await x.button('Confirm discard of 1 unsupported candidate', x.dialog).click(); await x.ready();
      await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
      assert.equal(x.store.writes().length, 0);
    });
  }

  for (const failure of ['after', 'receipt', '409', 'failed-read']) {
    await scenario(`discard ${failure} uses fresh GET and explicit refresh, never POST replay`, async x => {
      x.store.rejectBatch(); x.store.discardFailure = failure;
      if (failure === 'failed-read') x.store.failReadAfterDiscard = true;
      await x.visit(); await x.open(); await confirmDiscard(x);
      await x.button('Confirm discard of 1 unsupported candidate', x.dialog).click(); await x.ready();
      await x.dialog.getByRole('alert').filter({ hasText: uncertainty }).waitFor();
      assert.equal(x.store.writes().length, 1); assert.equal(x.store.paid().length, 0);
      assert.equal(await x.button('Continue to reconciliation', x.dialog).isDisabled(), true);
      assert.equal(await x.dialog.getByText(/17 candidates kept pending review\. No model/).count(), 0, 'uncertainty is not success');
      if (failure === 'after' || failure === 'receipt') await x.dialog.getByRole('region', { name: 'Extraction results', exact: true }).waitFor();
      await x.noReplay(); assert.equal(x.store.writes().length, 1);
      assert.equal(await x.page.getByText(/synthetic provider detail/).count(), 0);
    });
  }

  await scenario('all unsupported explicitly warns of zero kept and confirms existing Empty outcome', async x => {
    x.store.rejectBatch(0, 2); await x.visit(); await x.open();
    await x.dialog.getByText('0 candidates kept pending review; 2 unsupported candidates to discard.', { exact: true }).waitFor();
    await x.dialog.getByText(/Discarding all unsupported candidates will produce an Empty/).waitFor();
    await confirmDiscard(x); await x.button('Confirm discard of 2 unsupported candidates', x.dialog).click(); await x.ready();
    await x.dialog.getByText('No candidates in this completed generation.', { exact: true }).waitFor();
    assert.equal(x.store.facts.lifecycleState, 'Empty'); assert.equal(x.store.writes().length, 1);
  });

  await scenario('navigation unmount fences a held discard completion without replay', async x => {
    x.store.rejectBatch(); await x.visit(); await x.open(); await confirmDiscard(x);
    let enter; const entered = new Promise(resolve => enter = resolve);
    const wait = new Promise(resolve => x.store.release = resolve); x.store.discardDelay = { enter, wait };
    await x.button('Confirm discard of 1 unsupported candidate', x.dialog).click(); await entered;
    await x.page.evaluate(path => { history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate')); }, `${sourcePath}/edit`);
    await x.page.locator('#edit-entry-content').waitFor(); x.store.release(); await flushNetwork();
    assert.equal(await x.dialog.count(), 0, 'old dialog does not reopen after completion');
    assert.equal(x.store.writes().length, 1); assert.equal(x.store.paid().length, 0);
  });

  const failures = results.filter(result => !result.passed);
  console.log(`SUMMARY ${results.length - failures.length}/${results.length} browser scenarios passed; ${failures.length} failed.`);
  if (failures.length) process.exitCode = 1;
} finally {
  try { await browser?.close(); }
  finally { await server.close(); }
}
