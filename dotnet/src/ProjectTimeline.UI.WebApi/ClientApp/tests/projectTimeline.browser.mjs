// Real React/Vite contract; strict offline APIs, no backend, installs or built assets.
// node tests/projectTimeline.browser.mjs <existing-playwright-index.mjs> <chrome.exe>
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer } from '../node_modules/vite/dist/node/index.js';
import react from '../node_modules/@vitejs/plugin-react/dist/index.js';

assert.ok(process.argv[2] && process.argv[3], 'Supply existing Playwright and Chrome paths');
const { chromium } = await import(pathToFileURL(process.argv[2]).href);
const root = fileURLToPath(new URL('..', import.meta.url));
const origin = 'http://127.0.0.1:5189';
const cacheDir = join(tmpdir(), `project-timeline-${randomUUID()}`);
const cachePrefix = `/@fs/${cacheDir.replaceAll('\\', '/')}/deps/`;
const server = await createServer({ root, configFile: false, envDir: false, envFile: false,
  plugins: [react()], cacheDir, server: { host: '127.0.0.1', port: 5189, strictPort: true, hmr: false } });
const research = JSON.parse(readFileSync(new URL('./timelineFactResearch.fixtures.json', import.meta.url), 'utf8')).mixed;
let browser;
const results = [];
const until = async (check, message) => {
  const deadline = Date.now() + 5000;
  while (Date.now() < deadline) {
    if (await check()) return;
    await new Promise(resolve => setTimeout(resolve, 25));
  }
  assert.fail(message);
};
// Exercise the route observer without a full page navigation or a sidebar click.
const move = (page, path) => page.evaluate(path => {
  history.pushState(null, '', path); dispatchEvent(new PopStateEvent('popstate'));
}, path);

/** Supply fresh canonical, alternate, and cross-project timeline metadata for each case. */
function createStore() {
  const projects = {
    p: { id: 'p', code: 'P', name: 'Primary project', ownerId: 'owner', ownerDisplayName: 'Owner', primaryTimelineId: 'primary' },
    q: { id: 'q', code: 'Q', name: 'Other project', ownerId: 'owner', ownerDisplayName: 'Owner', primaryTimelineId: 'other' }
  };
  const timelines = {
    primary: { id: 'primary', projectId: 'p', code: 'MAIN', name: 'Canonical timeline' },
    secondary: { id: 'secondary', projectId: 'p', code: 'OLD', name: 'Secondary timeline' },
    other: { id: 'other', projectId: 'q', code: 'OTHER', name: 'Other timeline' }
  };
  return { projects, timelines, candidates: ['primary', 'secondary'], calls: [], unexpected: [], aborted: [],
    mode: 'primary', resolved: false, readOnly: false, hold: null, release: null, failure: null };
}

/** Allow local app resources and serve project-setup API traffic from the case's store. */
async function network(context, store) {
  await context.addInitScript(() => localStorage.setItem('projectTimelineToken', 'offline-synthetic-token'));
  context.on('requestfailed', request => store.aborted.push(new URL(request.url()).pathname));
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname, method = request.method();
    const reject = reason => { store.unexpected.push(reason); return route.abort('blockedbyclient'); };
    if (url.origin !== origin) return reject(`Unexpected origin: ${method} ${url.origin}${path}`);
    if (!path.startsWith('/api/')) {
      const document = request.isNavigationRequest() && /^\/projects(?:\/[\w/-]+)?$/.test(path);
      const cached = path.startsWith(cachePrefix) && /^[\w.-]+\.js$/.test(path.slice(cachePrefix.length));
      const module = method === 'GET' && (cached || /^\/(src\/|node_modules\/|@vite\/|@react-refresh$|@id\/)/.test(path) || path === '/favicon.ico');
      return document || module ? route.continue() : reject(`Unexpected resource: ${method} ${path}`);
    }
    const call = { method, path, body: request.postData() ? request.postDataJSON() : null };
    store.calls.push(call);
    const respond = (value, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(value) });
    try {
      assert.equal(request.headers().authorization, 'Bearer offline-synthetic-token');
      if (path === store.hold) {
        store.hold = null;
        await new Promise(resolve => { store.release = resolve; });
      }
      if (method === 'GET' && path === '/api/me') return respond({ id: 'viewer', email: 'offline@example.test', roleCode: store.readOnly ? 'User' : 'Admin' });
      if (method === 'GET' && path === '/api/projects') return respond(Object.values(store.projects));
      if (method === 'GET' && path === '/api/admin/users') return respond([{ id: 'owner', email: 'owner@example.test', displayName: 'Owner', isActive: true }]);
      const project = path.match(/^\/api\/projects\/([pq])$/);
      if (project && method === 'GET') return respond(store.projects[project[1]]);
      if (project && method === 'PUT') {
        assert.equal(project[1], 'p');
        assert.equal(call.body.PrimaryTimelineId, store.projects.p.primaryTimelineId);
        Object.assign(store.projects.p, { name: call.body.name });
        return respond(store.projects.p);
      }
      if (method === 'GET' && /^\/api\/projects\/[pq]\/(participants|collaborator-users)$/.test(path)) return respond([]);
      // Legacy read remains mocked so RED reveals rendering, not a network fixture gap.
      if (method === 'GET' && path === '/api/projects/p/timelines') return respond(store.candidates.map(id => store.timelines[id]));
      const resolution = path.match(/^\/api\/projects\/([pq])\/timeline\/resolve$/);
      if (resolution && method === 'POST') {
        assert.deepEqual(Object.keys(call.body), call.body.timelineId ? ['timelineId'] : []);
        if (resolution[1] === 'q') return respond({ projectId: 'q', timelineId: 'other' });
        if (store.failure) return respond({ error: store.failure.code, detail: 'PRIVATE diagnostic' }, store.failure.status);
        if (store.mode === 'forbidden') return respond({ error: 'project_write_required' }, 403);
        if (store.mode === 'ambiguous' && !store.resolved) {
          if (!call.body.timelineId) return respond({ error: 'timeline_selection_required', candidates: store.candidates.map(id => store.timelines[id]) }, 409);
          assert.ok(store.candidates.includes(call.body.timelineId));
          store.projects.p.primaryTimelineId = call.body.timelineId;
          store.resolved = true;
        } else assert.deepEqual(call.body, {});
        return respond({ projectId: 'p', timelineId: store.projects.p.primaryTimelineId || 'primary' });
      }
      const timeline = path.match(/^\/api\/timelines\/(primary|secondary|other)$/);
      if (timeline && method === 'GET') return respond(store.timelines[timeline[1]]);
      const entries = path.match(/^\/api\/timelines\/(primary|secondary|other)\/entries$/);
      if (entries && method === 'GET') return respond([{ id: `entry-${entries[1]}`, timelineId: entries[1], entryNumber: 1,
        title: `${entries[1]} entry`, preview: `${entries[1]} source preview`, status: 'Draft', author: { displayName: 'Owner' }, artifacts: [] }]);
      if (method === 'GET' && /^\/api\/timelines\/(primary|secondary|other)\/snapshots$/.test(path)) return respond([{ id: 'snapshot', snapshotNumber: 1, summaryContent: 'Existing snapshot summary' }]);
      if (method === 'GET' && path === '/api/timelines/primary/entry-search') {
        assert.equal(url.searchParams.get('text'), 'Which team?'); return respond(research);
      }
      if (method === 'GET' && /^\/api\/entries\/entry-secondary(?:\/facts)?$/.test(path)) {
        const source = { entryId: 'entry-secondary', timelineId: 'secondary', title: 'Legacy source', content: 'Legacy source content', status: 'Draft', fingerprint: 'a'.repeat(64) };
        if (path.endsWith('/facts')) return respond({ source, lifecycleState: 'NotGenerated', generationId: null, canEdit: true, canGenerate: true, facts: [], proposals: [], processing: [], coverage: { currentExtractionState: 'NotGenerated', entriesWithoutCompletedExtraction: 1 } });
        assert.equal(url.searchParams.get('projectId'), 'p'); assert.equal(url.searchParams.get('timelineId'), 'secondary');
        return respond({ ...source, id: source.entryId, entryNumber: 1, author: { displayName: 'Owner' }, artifacts: [] });
      }
      return reject(`Unexpected API: ${method} ${path}`);
    } catch (error) {
      store.unexpected.push(`${method} ${path}: ${error.message}`);
      return respond({ error: 'Mock contract violation' }, 500);
    }
  });
}

async function scenario(name, run) {
  const store = createStore(), context = await browser.newContext({ serviceWorkers: 'block' });
  const page = await context.newPage(), errors = [];
  page.setDefaultTimeout(5000); page.setDefaultNavigationTimeout(15000);
  page.on('pageerror', error => errors.push(error.message));
  await network(context, store);
  const visit = path => page.goto(`${origin}${path || '/projects/p'}`);
  const ready = () => page.getByRole('heading', { name: 'Timeline entries', exact: true }).waitFor();
  const resolutionCalls = () => store.calls.filter(call => call.path.endsWith('/timeline/resolve'));
  try {
    await run({ page, store, visit, ready, resolutionCalls });
    assert.deepEqual(store.unexpected, [], 'strict network contract');
    assert.deepEqual(errors, [], 'no unhandled React errors');
    console.log(`PASS ${name} (${store.calls.length} API requests)`); results.push(true);
  } catch (error) {
    console.error(`FAIL ${name}\n${error.stack}`);
    if (store.unexpected.length) console.error(store.unexpected);
    if (errors.length) console.error(errors);
    results.push(false);
  } finally { store.release?.(); await context.close(); }
}

try {
  await server.listen();
  browser = await chromium.launch({ executablePath: process.argv[3], headless: true });
  console.log(`Actual React app: ${origin}; isolated cache: ${cacheDir}`);

  await scenario('explicit primary renders exactly once, without secondary entries or management', async x => {
    await x.visit(); await x.ready();
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 1);
    await x.page.getByText('primary source preview', { exact: true }).waitFor();
    assert.equal(await x.page.getByText('secondary source preview', { exact: true }).count(), 0);
    assert.equal(x.resolutionCalls().length, 1);
    assert.equal(x.store.calls.some(call => call.path === '/api/timelines/secondary/entries'), false);
    for (const label of ['Create timeline', 'Edit timeline', 'Consult timelines']) assert.equal(await x.page.getByRole('link', { name: label, exact: true }).count(), 0);
    await x.page.getByText('Existing snapshot summary', { exact: true }).waitFor();
  });

  for (const mode of ['sole', 'empty']) await scenario(`${mode} project resolves automatically without legacy CRUD`, async x => {
    x.store.mode = mode; x.store.projects.p.primaryTimelineId = null;
    x.store.candidates = mode === 'sole' ? ['primary'] : [];
    await x.visit(); await x.ready();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}]);
    assert.equal(x.store.calls.some(call => call.path === '/api/projects/p/timelines'), false);
  });

  await scenario('ambiguous legacy setup requires a deliberate one-time choice', async x => {
    x.store.mode = 'ambiguous'; x.store.projects.p.primaryTimelineId = null;
    await x.visit();
    const choice = x.page.getByRole('combobox', { name: 'Project timeline', exact: true });
    await choice.waitFor(); assert.equal(await choice.inputValue(), '');
    assert.equal(await x.page.getByRole('button', { name: 'Use selected timeline', exact: true }).isDisabled(), true);
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 0);
    await choice.selectOption('secondary');
    await x.page.getByRole('button', { name: 'Use selected timeline', exact: true }).evaluate(node => { node.click(); node.click(); });
    await x.ready(); await x.page.getByText('secondary source preview', { exact: true }).waitFor();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}, { timelineId: 'secondary' }]);
    assert.equal(await choice.count(), 0);
    await x.page.reload(); await x.ready();
    assert.deepEqual(x.resolutionCalls().at(-1).body, {});
  });

  await scenario('403 setup gives permission guidance without a selection or write affordance', async x => {
    x.store.mode = 'forbidden'; x.store.readOnly = true; x.store.projects.p.primaryTimelineId = null;
    await x.visit();
    await x.page.getByRole('alert').filter({ hasText: 'write access' }).waitFor();
    assert.equal(await x.page.getByRole('combobox', { name: 'Project timeline', exact: true }).count(), 0);
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 0);
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}]);
  });

  await scenario('readers open an established primary without requiring setup permissions', async x => {
    x.store.readOnly = true; await x.visit(); await x.ready();
    await x.page.getByText('primary source preview', { exact: true }).waitFor();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}]);
  });

  await scenario('canceling ambiguous setup never selects a candidate; retry starts empty', async x => {
    x.store.mode = 'ambiguous'; x.store.projects.p.primaryTimelineId = null; await x.visit();
    const choice = x.page.getByRole('combobox', { name: 'Project timeline', exact: true });
    await choice.selectOption('secondary');
    await x.page.getByRole('button', { name: 'Cancel timeline setup', exact: true }).click();
    await x.page.getByRole('status').filter({ hasText: 'Timeline setup canceled' }).waitFor();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}]);
    await x.page.getByRole('button', { name: 'Retry timeline setup', exact: true }).click();
    await choice.waitFor(); assert.equal(await choice.inputValue(), '');
    assert.equal(await x.page.getByRole('button', { name: 'Use selected timeline', exact: true }).isDisabled(), true);
  });

  await scenario('canceling a pending resolver fences its response until explicit retry', async x => {
    const path = '/api/projects/p/timeline/resolve'; x.store.hold = path; await x.visit();
    await until(() => !!x.store.release, 'pending resolver reached mock');
    await x.page.getByRole('button', { name: 'Cancel timeline setup', exact: true }).click();
    await until(() => x.store.aborted.includes(path), 'cancel should abort resolver transport');
    x.store.release();
    await x.page.getByRole('status').filter({ hasText: 'Timeline setup canceled' }).waitFor();
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 0);
    await x.page.getByRole('button', { name: 'Retry timeline setup', exact: true }).click(); await x.ready();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}, {}]);
  });

  await scenario('cross-project timeline metadata fails closed before entries or tools mount', async x => {
    x.store.timelines.primary.projectId = 'q'; await x.visit();
    await x.page.getByRole('alert').filter({ hasText: 'does not belong to this project' }).waitFor();
    assert.equal(x.store.calls.some(call => call.path === '/api/timelines/primary/entries'), false);
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 0);
  });

  for (const code of ['timeline_already_resolved', 'timeline_resolution_conflict']) await scenario(`${code} recovers only on explicit retry`, async x => {
    x.store.failure = { status: 409, code }; await x.visit();
    await x.page.getByRole('alert').filter({ hasText: /retry/i }).waitFor();
    assert.equal(x.resolutionCalls().length, 1);
    x.store.failure = null;
    await x.page.getByRole('button', { name: 'Retry timeline setup', exact: true }).click(); await x.ready();
    assert.deepEqual(x.resolutionCalls().map(call => call.body), [{}, {}]);
    assert.equal(await x.page.getByText('PRIVATE diagnostic', { exact: false }).count(), 0);
  });

  for (const held of ['/api/projects/p/timeline/resolve', '/api/timelines/primary']) await scenario(`project change cancels and fences stale ${held}`, async x => {
    x.store.hold = held; await x.visit();
    await until(() => !!x.store.release, 'held request reached mock');
    await move(x.page, '/projects/q'); await x.ready();
    await x.page.getByText('other source preview', { exact: true }).waitFor();
    await until(() => x.store.aborted.includes(held), 'obsolete request should be aborted');
    x.store.release();
    // A later project render must not be overwritten by the released old operation.
    await move(x.page, '/projects');
    await x.page.getByRole('heading', { name: 'Projects', exact: true }).waitFor();
    await move(x.page, '/projects/q'); await x.ready();
    assert.equal(await x.page.getByText('primary source preview', { exact: true }).count(), 0);
    assert.equal(await x.page.getByRole('heading', { name: 'Timeline entries', exact: true }).count(), 1);
  });

  await scenario('project edits preserve the saved primary without exposing a primary selector', async x => {
    await x.visit('/projects/p/edit');
    await x.page.getByRole('textbox', { name: 'Project name', exact: true }).fill('Renamed project');
    assert.equal(await x.page.getByRole('combobox', { name: 'Primary timeline', exact: true }).count(), 0);
    await until(() => x.page.getByRole('combobox', { name: 'Project owner', exact: true }).inputValue().then(value => value === 'owner'), 'async owner preselection retained');
    await x.page.getByRole('button', { name: 'Save project', exact: true }).click(); await x.ready();
    const writes = x.store.calls.filter(call => call.method === 'PUT');
    assert.equal(writes.length, 1); assert.equal(writes[0].body.PrimaryTimelineId, 'primary');
    assert.equal(writes[0].body.OwnerId, 'owner');
  });

  for (const suffix of ['timelines', 'timelines/new', 'timelines/secondary/edit']) await scenario(`legacy ${suffix} is a non-creating workspace alias`, async x => {
    await x.visit(`/projects/p/${suffix}`); await x.ready();
    assert.equal(x.resolutionCalls().length, 1);
    assert.equal(x.store.calls.some(call => call.method !== 'GET' && !call.path.endsWith('/timeline/resolve')), false);
    assert.equal(await x.page.getByRole('textbox', { name: 'Timeline code', exact: true }).count(), 0);
  });

  await scenario('sidebar search stays explicit and existing snapshots and entry links retain IDs', async x => {
    await x.visit(); await x.ready();
    assert.equal(x.store.calls.some(call => call.path.endsWith('/entry-search')), false);
    await x.page.getByRole('searchbox', { name: 'Question', exact: true }).fill('Which team?');
    await x.page.getByRole('button', { name: 'Search facts', exact: true }).click();
    const panel = x.page.locator('.timeline-search');
    await panel.getByRole('tab', { name: 'Summary', exact: true }).waitFor();
    assert.equal(await panel.getByRole('tab', { name: 'Summary', exact: true }).getAttribute('aria-selected'), 'true');
    await panel.getByRole('tab', { name: 'Summary', exact: true }).focus(); await x.page.keyboard.press('ArrowRight');
    await panel.getByRole('heading', { name: 'Facts cited in answer', exact: true }).waitFor();
    assert.equal(await panel.locator('a[href*="/entries/"]').count(), 0);
    for (const size of [{ width: 1440, height: 900 }, { width: 390, height: 640 }]) {
      await x.page.setViewportSize(size);
      const input = panel.getByRole('searchbox', { name: 'Question', exact: true });
      await input.scrollIntoViewIfNeeded();
      const before = await input.boundingBox();
      const region = panel.getByRole('region', { name: 'Search response', exact: true });
      const scrollable = await region.evaluate(el => { el.scrollTop = el.scrollHeight; return el.scrollHeight > el.clientHeight; });
      assert.ok(scrollable, 'Execution details scroll independently');
      assert.equal((await input.boundingBox()).y, before.y);
      assert.ok(await x.page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    }
    assert.equal(x.store.calls.filter(call => call.path.endsWith('/entry-search')).length, 1);
    await x.page.getByText('Existing snapshot summary', { exact: true }).waitFor();
    assert.equal(await x.page.getByRole('link', { name: 'Read full entry', exact: true }).getAttribute('href'), '/projects/p/timelines/primary/entries/entry-primary?projectId=p');
    assert.equal(await x.page.getByRole('button', { name: 'Create snapshot', exact: true }).isDisabled(), true);
    await x.page.getByRole('checkbox', { name: 'Entry 1: primary entry', exact: true }).check();
    assert.equal(await x.page.getByRole('button', { name: 'Create snapshot', exact: true }).isEnabled(), true);
  });

  await scenario('authorized secondary entry deep link is not redirected to the canonical timeline', async x => {
    await x.visit('/projects/p/timelines/secondary/entries/entry-secondary?projectId=p');
    await x.page.getByRole('heading', { name: 'Legacy source', exact: true }).first().waitFor();
    assert.equal(new URL(x.page.url()).pathname, '/projects/p/timelines/secondary/entries/entry-secondary');
    assert.equal(x.resolutionCalls().length, 0);
    assert.equal(await x.page.getByRole('link', { name: 'Edit source', exact: true }).getAttribute('href'), '/projects/p/timelines/secondary/entries/entry-secondary/edit');
  });
} finally { await browser?.close(); await server.close(); }
console.log(`${results.filter(Boolean).length}/${results.length} browser scenarios passed`);
if (results.some(result => !result)) process.exitCode = 1;
