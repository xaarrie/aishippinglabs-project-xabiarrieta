// Offline contract against the actual App, controlled textarea and existing wizard.
// Uses only existing dependencies; all Vite/cache/build output is fixture-owned OS temp.
import assert from 'node:assert/strict';
import { createHash, randomUUID } from 'node:crypto';
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer, build } from '../node_modules/vite/dist/node/index.js';
import react from '../node_modules/@vitejs/plugin-react/dist/index.js';

assert.ok(process.argv[2] && process.argv[3], 'Supply installed Playwright and Chrome paths');
const { chromium } = await import(pathToFileURL(process.argv[2]).href);
const root = fileURLToPath(new URL('..', import.meta.url));
const fixtureRoot = await mkdtemp(join(tmpdir(), 'entry-document-import-'));
const cacheDir = join(fixtureRoot, 'cache');
const cachePrefix = `/@fs/${cacheDir.replaceAll('\\', '/')}/deps/`;
const origin = 'http://127.0.0.1:5188';
const newPath = '/projects/p/timelines/t/entries/new';
const entryId = '11111111-1111-4111-8111-111111111111';
const savedPath = `/projects/p/timelines/t/entries/${entryId}`;
const server = await createServer({ root, configFile: false, envDir: false, envFile: false,
  plugins: [react()], cacheDir, server: { host: '127.0.0.1', port: 5188, strictPort: true, hmr: false } });
const results = [];
let browser;
const upload = (name, text = name, mimeType = 'text/plain') => ({ name, mimeType, buffer: Buffer.from(text) });
const until = async (check, message) => {
  const deadline = Date.now() + 5000;
  while (Date.now() < deadline) { if (await check()) return; await new Promise(resolve => setTimeout(resolve, 25)); }
  assert.fail(message);
};
/** Pause a mock response until the scenario can observe the pending UI. */
const hold = store => {
  let release;
  const wait = new Promise(resolve => { release = resolve; });
  store.releases.push(release);
  return { wait, release };
};

/** Run a document-import case with isolated context, draft data, and attachment receipts. */
async function scenario(name, run) {
  const store = { calls: [], unexpected: [], releases: [], originals: new Map(), readOnly: false,
    convertDelay: null, attachDelay: null, createDelay: null, putFailure: null, createFailure: null,
    generationFailure: false, entry: null, generation: false };
  const context = await browser.newContext({ serviceWorkers: 'block' });
  await context.addInitScript(() => localStorage.setItem('projectTimelineToken', 'offline-fixture-token'));
  const page = await context.newPage(); page.setDefaultTimeout(5000); page.setDefaultNavigationTimeout(15000);
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  const source = () => ({ entryId, timelineId: 't', ...store.entry, fingerprint: createHash('sha256').update(JSON.stringify(store.entry)).digest('hex') });
  const facts = () => ({ source: source(), lifecycleState: store.generation ? 'Empty' : 'NotGenerated',
    generationId: store.generation ? 'generation' : null, canEdit: true, canGenerate: !store.generation,
    canRegenerate: store.generation, facts: [], processing: [], truncated: false, refreshRequired: false,
    coverage: { currentExtractionState: store.generation ? 'Completed' : 'NotGenerated', entriesWithoutCompletedExtraction: store.generation ? 0 : 1 },
    proposals: store.generation ? [{ proposalId: 'generation', state: 'Generated', ready: false,
      sourceFingerprint: source().fingerprint, additions: [], invalidations: [], questions: [], warnings: [] }] : [] });
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname, method = request.method();
    const reject = reason => { store.unexpected.push(reason); return route.abort('blockedbyclient'); };
    if (url.origin !== origin) return reject(`Unexpected origin: ${url.origin}${path}`);
    if (!path.startsWith('/api/')) {
      const document = request.isNavigationRequest() && /^\/projects\/p\/timelines\/[tu]\/entries\/(new|[0-9a-f-]+)$/.test(path);
      const cached = path.startsWith(cachePrefix) && /^[\w.-]+\.js$/.test(path.slice(cachePrefix.length));
      const module = method === 'GET' && (cached || /^\/(src\/|node_modules\/|@vite\/|@react-refresh$|@id\/)/.test(path) || path === '/favicon.ico');
      return document || module ? route.continue() : reject(`Unexpected local resource: ${method} ${path}`);
    }
    const call = { method, path }; store.calls.push(call);
    const respond = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) });
    try {
      if (method === 'GET' && path === '/api/me') return respond({ id: 'user', email: 'offline@example.test', roleCode: store.readOnly ? 'User' : 'Admin' });
      if (method === 'GET' && path === '/api/projects/p') return respond({ id: 'p', code: 'P', name: 'Fixture', ownerId: 'owner' });
      if (method === 'GET' && path === '/api/projects/p/participants') return respond([]);
      if (method === 'GET' && /^\/api\/timelines\/[tu]$/.test(path)) return respond({ id: path.at(-1), projectId: 'p', code: 'T', name: 'Fixture timeline' });
      if (method === 'POST' && /\/document-imports$/.test(path) || method === 'PUT' && /\/documents\//.test(path)) {
        assert.equal(store.readOnly, false);
        assert.match(request.headers()['content-type'], /^multipart\/form-data; boundary=/);
        const body = request.postDataBuffer().toString('utf8');
        const parts = [...body.matchAll(/Content-Disposition: form-data; name="([^"]+)"; filename="([^"]+)"/gi)];
        assert.equal(parts.length, 1); assert.equal(parts[0][1], 'file');
        call.name = parts[0][2]; call.bytes = body.slice(body.indexOf('\r\n\r\n') + 4, body.lastIndexOf('\r\n--'));
        if (method === 'POST') {
          if (store.convertDelay) { const held = store.convertDelay; store.convertDelay = null; await held.wait; }
          if (call.name.startsWith('bad')) return respond({ error: 'unsafe server text must not render' }, 415);
          const documentType = call.name.endsWith('.docx') ? 'Docx' : call.name.endsWith('.pdf') ? 'Pdf' : 'Text';
          return respond({ markdown: call.bytes, documentType, fileName: call.name, contentType: 'text/plain', length: Buffer.byteLength(call.bytes) });
        }
        assert.ok(store.entry, 'originals require an explicitly created entry');
        const id = path.split('/').at(-1); call.id = id;
        assert.match(id, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
        const failure = store.putFailure?.name === call.name ? store.putFailure : null;
        if (failure) store.putFailure = null;
        if (failure?.mode === 'before') return respond({ error: 'not stored' }, failure.status || 500);
        if (store.originals.has(id)) assert.deepEqual(store.originals.get(id), { name: call.name, bytes: call.bytes });
        else store.originals.set(id, { name: call.name, bytes: call.bytes });
        if (store.attachDelay) { const held = store.attachDelay; store.attachDelay = null; await held.wait; }
        if (failure?.mode === 'after') return respond({ error: 'uncertain receipt' }, 500);
        if (failure?.mode === 'receipt') return respond({ id: 'unconfirmed', fileName: call.name });
        return respond({ id, fileName: call.name });
      }
      if (method === 'POST' && path === '/api/timelines/t/entries') {
        call.body = request.postDataJSON();
        if (store.createFailure === 400) { store.createFailure = null; return respond({ error: 'rejected' }, 400); }
        store.entry = { ...call.body, id: entryId, timelineId: 't', entryNumber: 1, author: { displayName: 'Fixture' }, artifacts: [] };
        if (store.createDelay) { const held = store.createDelay; store.createDelay = null; await held.wait; }
        if (store.createFailure) return respond({ error: 'unknown result' }, 500);
        return respond(store.entry);
      }
      const prefix = `/api/entries/${entryId}`;
      if (method === 'POST' && path === `${prefix}/fact-generation`) {
        assert.equal(store.originals.size, store.calls.filter(call => call.path.endsWith('/document-imports') && !call.name.startsWith('bad')).length);
        call.body = request.postDataJSON(); assert.deepEqual(call.body, {});
        store.generation = true;
        return store.generationFailure ? respond({ error: 'provider' }, 502) : respond(facts());
      }
      if (method === 'GET' && path === prefix) return respond(store.entry);
      if (method === 'GET' && path === `${prefix}/facts`) return respond(facts());
      if (method === 'GET' && path === `${prefix}/fact-clarifications`) return respond({ entryId, generationId: store.generation ? 'generation' : null, lifecycleState: store.generation ? 'Empty' : 'NotGenerated', current: [], history: [], canAnswer: false, canResume: false });
      return reject(`Unexpected API: ${method} ${path}`);
    } catch (error) { store.unexpected.push(error.message); return respond({ error: 'Fixture contract violation' }, 500); }
  });
  const textarea = page.getByLabel('Content', { exact: true });
  const picker = page.getByLabel('Import document', { exact: true });
  const button = name => page.getByRole('button', { name, exact: true });
  const imports = () => store.calls.filter(call => call.path.endsWith('/document-imports'));
  const writes = () => store.calls.filter(call => call.method !== 'GET');
  const visit = async () => { await page.goto(`${origin}${newPath}`); await textarea.waitFor(); await picker.waitFor(); await page.getByLabel('Title', { exact: true }).fill('Keep title'); };
  const choose = async (name, text = name) => { await picker.setInputFiles(upload(name, text)); await until(() => picker.isEnabled(), 'import should settle'); };
  const submit = async () => page.getByRole('form', { name: 'Create timeline entry', exact: true }).evaluate(form => { form.requestSubmit(); form.requestSubmit(); });
  try {
    await run({ page, store, textarea, picker, button, visit, choose, submit, imports, writes });
    assert.deepEqual(store.unexpected, []); assert.deepEqual(errors, []);
    console.log(`PASS ${name}`); results.push(true);
  } catch (error) { console.error(`FAIL ${name}: ${error.stack}`); if (store.unexpected.length) console.error(store.unexpected); results.push(false); }
  finally { store.releases.forEach(release => release()); await context.close(); }
}

try {
  await server.listen(); browser = await chromium.launch({ executablePath: process.argv[3], headless: true });
  await scenario('sequential same-name imports append latest typed text without rendering active markup or saving', async x => {
    await x.visit(); assert.equal(await x.picker.getAttribute('multiple'), null);
    await x.page.getByText(/4 MiB/).first().waitFor();
    await x.textarea.fill('Initial'); const held = hold(x.store); x.store.convertDelay = held;
    await x.picker.setInputFiles(upload('source.md', '# Imported <img src=x onerror="window.importExecuted=true">'));
    await until(() => x.imports().length === 1, 'one conversion should start');
    assert.equal(await x.button('Create entry').isDisabled(), true);
    await x.textarea.fill('Latest typed'); held.release();
    await until(() => x.picker.isEnabled(), 'import should finish');
    await x.choose('source.md', 'Second');
    assert.equal(await x.textarea.inputValue(), 'Latest typed\n\n# Imported <img src=x onerror="window.importExecuted=true">\n\nSecond');
    assert.equal(await x.page.getByLabel('Title', { exact: true }).inputValue(), 'Keep title');
    assert.equal(await x.picker.inputValue(), ''); assert.equal(x.writes().length, 2);
    assert.equal(await x.page.evaluate(() => Boolean(window.importExecuted)), false);
    assert.equal(await x.page.getByRole('list', { name: 'Imported originals' }).getByRole('listitem').count(), 2);
  });
  await scenario('synchronous duplicate picker events cannot create parallel conversion requests', async x => {
    await x.visit(); await x.textarea.fill('Typed'); const held = hold(x.store); x.store.convertDelay = held;
    await x.picker.evaluate(input => {
      const transfer = new DataTransfer(); transfer.items.add(new File(['one'], 'one.txt', { type: 'text/plain' }));
      input.files = transfer.files; input.dispatchEvent(new Event('change', { bubbles: true }));
      input.files = transfer.files; input.dispatchEvent(new Event('change', { bubbles: true }));
      input.form.requestSubmit(); // Even a same-turn programmatic submit must not save during conversion.
    });
    await until(() => x.imports().length === 1, 'one import should reach server');
    held.release(); await until(() => x.picker.isEnabled(), 'import settles');
    assert.equal(x.imports().length, 1); assert.equal(await x.textarea.inputValue(), 'Typed\n\none');
    assert.equal(x.writes().length, 1, 'conversion cannot create or generate even on same-turn submit');
  });
  await scenario('server rejection and client oversize preserve typed text and successful originals', async x => {
    await x.visit(); await x.textarea.fill('Typed'); await x.choose('good.txt', 'Good');
    await x.choose('bad.docx', 'binary fake'); await x.page.getByRole('alert').filter({ hasText: /document/i }).waitFor();
    assert.equal(await x.textarea.inputValue(), 'Typed\n\nGood');
    await x.picker.setInputFiles({ name: 'large.pdf', mimeType: 'application/pdf', buffer: Buffer.alloc(4194305, 65) });
    await x.page.getByRole('alert').filter({ hasText: /4 MiB/ }).waitFor();
    assert.equal(x.imports().length, 2); assert.equal(await x.textarea.inputValue(), 'Typed\n\nGood');
    assert.equal(await x.page.getByRole('list', { name: 'Imported originals' }).getByRole('listitem').count(), 1);
    assert.equal(await x.page.getByText(/unsafe server text/).count(), 0);
  });
  await scenario('cancelled conversion cannot late append or retain an original', async x => {
    await x.visit(); await x.textarea.fill('Keep'); const held = hold(x.store); x.store.convertDelay = held;
    await x.picker.setInputFiles(upload('late.md', 'Late')); await until(() => x.imports().length === 1, 'held import');
    await x.button('Cancel import').click(); held.release(); await until(() => x.picker.isEnabled(), 'cancellation settles');
    assert.equal(await x.textarea.inputValue(), 'Keep');
    assert.equal(await x.page.getByRole('list', { name: 'Imported originals' }).count(), 0);
    await x.choose('fresh.md', 'Fresh'); assert.equal(await x.textarea.inputValue(), 'Keep\n\nFresh');
  });
  await scenario('route changes fence held conversion and do not leak into another draft', async x => {
    await x.visit(); const held = hold(x.store); x.store.convertDelay = held;
    await x.picker.setInputFiles(upload('late.md', 'Late')); await until(() => x.imports().length === 1, 'held import');
    await x.page.evaluate(() => { history.pushState(null, '', '/projects/p/timelines/u/entries/new'); dispatchEvent(new PopStateEvent('popstate')); });
    await x.textarea.waitFor(); held.release(); await until(() => x.picker.isEnabled(), 'new draft ready');
    assert.equal(await x.textarea.inputValue(), ''); assert.equal(await x.page.getByRole('list', { name: 'Imported originals' }).count(), 0);
  });
  await scenario('full imports above 20k remain editable but cannot save until corrected', async x => {
    await x.visit(); await x.textarea.fill('Typed'); await x.choose('long.txt', 'x'.repeat(20000));
    assert.equal((await x.textarea.inputValue()).length, 20007); assert.equal(await x.textarea.getAttribute('maxlength'), null);
    await x.page.getByRole('alert').filter({ hasText: /20,000/ }).waitFor(); assert.equal(await x.button('Create entry').isDisabled(), true);
    await x.submit(); assert.equal(x.writes().length, 1);
    await x.textarea.fill('x'.repeat(20000)); assert.equal(await x.button('Create entry').isEnabled(), true, 'exact limit is accepted');
    await x.textarea.fill('Shortened'); assert.equal(await x.button('Create entry').isEnabled(), true);
  });
  for (const mode of ['before', 'after', 'receipt']) {
    await scenario(`original PUT ${mode} failure recovers sequentially with stable UUIDs before generation`, async x => {
      await x.visit(); await x.textarea.fill('Typed');
      for (const name of ['one.docx', 'two.pdf', 'three.md']) await x.choose(name, name);
      x.store.putFailure = { name: 'two.pdf', mode }; await x.submit();
      await x.page.getByText(/Entry saved.*documents.*pending/i).first().waitFor();
      assert.equal(await x.textarea.isDisabled(), true); assert.equal(await x.picker.isDisabled(), true);
      assert.equal(await x.page.getByRole('link', { name: 'Open saved entry', exact: true }).getAttribute('href'), savedPath);
      assert.equal(x.writes().filter(call => call.path.endsWith('/fact-generation')).length, 0);
      assert.equal(x.writes().filter(call => call.path.endsWith('/entries')).length, 1);
      assert.deepEqual(x.writes().find(call => call.path.endsWith('/entries')).body,
        { title: 'Keep title', content: 'Typed\n\none.docx\n\ntwo.pdf\n\nthree.md', status: 'Draft' });
      const retained = x.page.getByRole('list', { name: 'Imported originals' });
      assert.match(await retained.getByRole('listitem').nth(0).textContent(), /Original saved/);
      assert.match(await retained.getByRole('listitem').nth(1).textContent(), /pending/);
      const failedId = x.writes().find(call => call.method === 'PUT' && call.name === 'two.pdf').id;
      await x.button('Retry saving documents').click(); await x.page.waitForURL(`${origin}${savedPath}`);
      const puts = x.writes().filter(call => call.method === 'PUT');
      assert.deepEqual(puts.map(call => call.name), ['one.docx', 'two.pdf', 'two.pdf', 'three.md']);
      assert.equal(puts[2].id, failedId); assert.equal(x.store.originals.size, 3);
      assert.equal(x.writes().filter(call => call.path.endsWith('/entries')).length, 1);
      assert.equal(x.writes().at(-1).path.endsWith('/fact-generation'), true);
      await x.page.getByRole('dialog', { name: 'Entry extraction', exact: true }).waitFor();
      assert.equal(x.writes().filter(call => call.path.endsWith('/fact-generation')).length, 1);
    });
  }
  await scenario('saved entry locks editor during first attachment and unmount never resumes the queue', async x => {
    await x.visit(); await x.choose('one.md'); await x.choose('two.md');
    const held = hold(x.store); x.store.attachDelay = held; await x.submit();
    await until(() => x.writes().some(call => call.method === 'PUT'), 'first original starts');
    assert.equal(await x.textarea.isDisabled(), true);
    await x.page.evaluate(() => { history.pushState(null, '', '/projects/p/timelines/u/entries/new'); dispatchEvent(new PopStateEvent('popstate')); });
    await x.textarea.waitFor(); held.release(); await new Promise(resolve => setTimeout(resolve, 150));
    assert.equal(x.writes().filter(call => call.method === 'PUT').length, 1);
    assert.equal(x.writes().filter(call => call.path.endsWith('/fact-generation')).length, 0);
  });
  await scenario('unmount during delayed creation never attaches originals, generates, or navigates on a late receipt', async x => {
    await x.visit(); await x.choose('one.md'); const held = hold(x.store); x.store.createDelay = held;
    await x.submit(); await until(() => x.store.entry !== null, 'creation reaches server');
    await x.page.evaluate(() => { history.pushState(null, '', '/projects/p/timelines/u/entries/new'); dispatchEvent(new PopStateEvent('popstate')); });
    await x.textarea.waitFor(); held.release(); await new Promise(resolve => setTimeout(resolve, 150));
    assert.equal(x.writes().filter(call => call.path.endsWith('/entries')).length, 1);
    assert.equal(x.writes().filter(call => call.method === 'PUT' || call.path.endsWith('/fact-generation')).length, 0);
    assert.equal(new URL(x.page.url()).pathname, '/projects/p/timelines/u/entries/new');
    assert.equal(await x.textarea.inputValue(), '');
  });
  await scenario('uncertain create cannot be retried as a duplicate entry', async x => {
    await x.visit(); await x.textarea.fill('Keep draft'); x.store.createFailure = 500; await x.submit();
    await x.page.getByRole('alert').filter({ hasText: /creation.*uncertain/i }).first().waitFor();
    assert.equal(await x.button('Create entry').isDisabled(), true); await x.submit();
    assert.equal(x.writes().filter(call => call.path.endsWith('/entries')).length, 1);
    assert.equal(await x.textarea.inputValue(), 'Keep draft');
  });
  await scenario('definitive create rejection retains draft and originals for explicit retry', async x => {
    await x.visit(); await x.textarea.fill('Typed'); await x.choose('one.md'); x.store.createFailure = 400; await x.submit();
    await x.page.getByRole('alert').first().waitFor(); await until(() => x.button('Create entry').isEnabled(), 'explicit retry enabled');
    assert.equal(await x.textarea.inputValue(), 'Typed\n\none.md'); assert.equal(await x.picker.isEnabled(), true);
    await x.submit(); await x.page.waitForURL(`${origin}${savedPath}`);
    assert.equal(x.writes().filter(call => call.method === 'PUT').length, 1);
  });
  await scenario('without imports generation failure preserves existing saved-entry recovery and wizard', async x => {
    await x.visit(); await x.textarea.fill('Plain typed source'); x.store.generationFailure = true; await x.submit();
    await x.page.waitForURL(`${origin}${savedPath}`); await x.page.getByRole('dialog', { name: 'Entry extraction', exact: true }).waitFor();
    assert.deepEqual(x.writes().map(call => call.method), ['POST', 'POST']);
    await x.page.getByRole('alert').filter({ hasText: /Entry saved/ }).first().waitFor();
  });
  await scenario('read-only New Entry has no upload or creation controls', async x => {
    x.store.readOnly = true; await x.page.goto(`${origin}${newPath}`);
    await x.page.getByText(/Read-only access/).waitFor(); assert.equal(await x.picker.count(), 0);
    assert.equal(await x.button('Create entry').count(), 0); assert.equal(x.writes().length, 0);
  });
  await build({ root, configFile: false, envDir: false, envFile: false, plugins: [react()],
    cacheDir: join(fixtureRoot, 'build-cache'), build: { outDir: join(fixtureRoot, 'build'), emptyOutDir: false }, logLevel: 'warn' });
  console.log('PASS isolated Vite production build (fixture-owned OS temp output)');
  console.log(`SUMMARY ${results.filter(Boolean).length}/${results.length} browser scenarios passed`);
  if (results.some(result => !result)) process.exitCode = 1;
} finally {
  try { await browser?.close(); } finally { await server.close(); await rm(fixtureRoot, { recursive: true, force: true }); }
}
