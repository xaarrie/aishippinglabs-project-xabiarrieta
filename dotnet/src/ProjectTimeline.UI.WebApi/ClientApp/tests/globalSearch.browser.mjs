// Real React with strict offline API mocks; never starts the backend or reads its configuration.
import assert from 'node:assert/strict';
import { readFileSync, rmSync } from 'node:fs';
import { randomUUID } from 'node:crypto';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { createServer } from '../node_modules/vite/dist/node/index.js';
import react from '../node_modules/@vitejs/plugin-react/dist/index.js';
const { chromium } = await import(pathToFileURL(process.argv[2]).href);
const root = fileURLToPath(new URL('..', import.meta.url));
const origin = 'http://127.0.0.1:5190';
const cacheDir = join(tmpdir(), `conversation-${randomUUID()}`);
const server = await createServer({ root, configFile: false, envDir: false, envFile: false, plugins: [react()],
  cacheDir, server: { host: '127.0.0.1', port: 5190, strictPort: true, hmr: false } });
const evidence = JSON.parse(readFileSync(new URL('./timelineFactResearch.fixtures.json', import.meta.url), 'utf8')).mixed;
let browser;
try {
  await server.listen();
  browser = await chromium.launch({ executablePath: process.argv[3], headless: true });
  const context = await browser.newContext({ serviceWorkers: 'block' });
  await context.addInitScript(() => localStorage.setItem('projectTimelineToken', 'offline-conversation'));
  const calls = [], unexpected = [], errors = [];
  // One-shot controls let a scenario fail or delay the next search without changing its evidence.
  let fail = false, hold = false, release;
  const projects = ['p', 'q'].map(id => ({ id, code: id.toUpperCase(), name: `Project ${id}` }));
  await context.route('**/*', async route => {
    const request = route.request(), url = new URL(request.url()), path = url.pathname;
    if (url.origin !== origin) { unexpected.push(url.origin); return route.abort(); }
    if (!path.startsWith('/api/')) {
      if (request.method() === 'GET' && (path === '/search' || /^\/(src\/|node_modules\/|@vite\/|@react-refresh|@id\/|@fs\/|favicon.ico)/.test(path))) return route.continue();
      unexpected.push(path); return route.abort();
    }
    assert.equal(request.headers().authorization, 'Bearer offline-conversation');
    const respond = (body, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });
    if (path === '/api/me' && request.method() === 'GET') return respond({ id: 'viewer', email: 'offline@example.test', roleCode: 'User' });
    if (path === '/api/projects' && request.method() === 'GET') return respond(projects);
    const resolution = path.match(/^\/api\/projects\/([pq])\/timeline\/resolve$/);
    if (resolution && request.method() === 'POST') { assert.deepEqual(request.postDataJSON(), {}); return respond({ projectId: resolution[1], timelineId: `t-${resolution[1]}` }); }
    const timeline = path.match(/^\/api\/timelines\/t-([pq])$/);
    if (timeline && request.method() === 'GET') return respond({ id: `t-${timeline[1]}`, projectId: timeline[1], name: `Timeline ${timeline[1]}` });
    if (/^\/api\/timelines\/t-[pq]\/entry-search$/.test(path) && request.method() === 'POST') {
      calls.push({ path, body: request.postDataJSON() });
      if (hold) { hold = false; await new Promise(resolve => { release = resolve; }); }
      if (fail) { fail = false; return respond({ code: 'InvalidResearchAnswer', error: 'PRIVATE_SENTINEL' }, 502); }
      try { return await respond(evidence); } catch { return; } // Aborted old-scope response may no longer have a route.
    }
    unexpected.push(`${request.method()} ${path}`); return route.abort();
  });
  const page = await context.newPage(); page.setDefaultTimeout(5000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto(origin + '/search');
  await page.getByRole('heading', { name: 'Project conversation', exact: true }).waitFor();
  assert.equal(calls.length, 0);
  await page.getByLabel('Project', { exact: true }).selectOption('p');
  const question = page.getByLabel('Question', { exact: true });
  await question.fill('Which team?'); await page.getByRole('button', { name: 'Ask question', exact: true }).click();
  await page.getByRole('heading', { name: 'Question 1', exact: true }).waitFor();
  assert.deepEqual(calls[0].body.history, []);
  await question.fill('When?'); await question.press('Tab'); await page.keyboard.press('Enter');
  await page.getByRole('heading', { name: 'Question 2', exact: true }).waitFor();
  assert.deepEqual(calls[1].body.history, [{ role: 'user', content: 'Which team?' }, { role: 'assistant', content: evidence.content }]);
  const turns = page.getByRole('list', { name: 'Conversation turns' }).locator('li.card');
  const first = turns.nth(0), second = turns.nth(1);
  const scroll = page.getByRole('region', { name: 'Conversation history', exact: true });
  // A new long answer should start at its question, not at trailing evidence notices.
  const initial = await scroll.evaluate(el => {
    const turn = el.querySelector('li.card:last-child');
    const bounds = el.getBoundingClientRect(), answer = turn.querySelector('[role="tabpanel"] .entry-content').getBoundingClientRect();
    return { top: turn.getBoundingClientRect().top - bounds.top, height: el.clientHeight, answerTop: answer.top - bounds.top };
  });
  assert.ok(initial.top >= 0 && initial.top < initial.height / 2, 'Latest question must be readable on arrival');
  assert.ok(initial.answerTop < initial.height, 'Latest answer must begin within the reading area');
  assert.ok(await page.getByRole('button', { name: 'Reset conversation', exact: true }).isVisible());
  assert.equal(await first.getByRole('tab', { name: 'Summary', exact: true }).getAttribute('aria-selected'), 'true');
  await first.getByRole('tab', { name: 'Summary', exact: true }).focus();
  await page.keyboard.press('ArrowRight');
  assert.equal(await first.getByRole('tab', { name: 'Execution details', exact: true }).getAttribute('aria-selected'), 'true');
  assert.ok(await first.getByRole('region', { name: 'Facts cited in answer' }).isVisible());
  assert.equal(await second.getByRole('tab', { name: 'Summary', exact: true }).getAttribute('aria-selected'), 'true');
  assert.equal(await page.getByRole('region', { name: 'Cited source context' }).count(), 0);
  assert.equal(await page.locator('a[href*="/entries/"]').count(), 0);
  for (const context of evidence.sourceContexts ?? []) assert.ok(!(await page.locator('body').textContent()).includes(context.text));
  for (const viewport of [{ width: 1280, height: 800, minimum: 300 }, { width: 390, height: 640, minimum: 180 }]) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    const latestVisible = await scroll.evaluate(el => {
      const turn = el.querySelector('li.card:last-child');
      el.scrollTop = turn.offsetTop;
      const bounds = el.getBoundingClientRect();
      return { questionTop: turn.getBoundingClientRect().top,
        answerTop: turn.querySelector('[role="tabpanel"] .entry-content').getBoundingClientRect().top, bottom: bounds.bottom };
    });
    assert.ok(latestVisible.questionTop < latestVisible.bottom && latestVisible.answerTop < latestVisible.bottom, 'Latest question and answer begin within the reading area');
    const screenshot = join(tmpdir(), `conversation-${viewport.width}-${randomUUID()}.png`);
    await page.screenshot({ path: screenshot }); console.log(`Screenshot: ${screenshot}`);
    const before = await question.boundingBox();
    const ask = await page.getByRole('button', { name: 'Ask question', exact: true }).boundingBox();
    assert.equal(ask.y, before.y, 'Ask button shares the composer input row');
    const metrics = await scroll.evaluate(el => { el.scrollTop = 0; return { height: el.clientHeight, total: el.scrollHeight }; });
    assert.ok(metrics.height >= viewport.minimum && metrics.total > metrics.height, `Transcript must have useful independent scrolling space: ${JSON.stringify({ viewport, metrics })}`);
    await scroll.evaluate(el => { el.scrollTop = el.scrollHeight; });
    const after = await question.boundingBox();
    assert.equal(after.y, before.y);
    assert.ok(after.y >= 0 && after.y + after.height <= viewport.height, 'Composer stays visible');
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
  }
  await page.setViewportSize({ width: 1280, height: 800 });
  fail = true; await question.fill('Retry this?'); await page.getByRole('button', { name: 'Ask question', exact: true }).click();
  await page.getByRole('button', { name: 'Retry question', exact: true }).waitFor();
  assert.ok(!(await page.locator('body').innerText()).includes('PRIVATE_SENTINEL'));
  await page.getByRole('button', { name: 'Retry question', exact: true }).click();
  await page.getByRole('heading', { name: 'Question 3', exact: true }).waitFor();
  assert.deepEqual(calls[2].body, calls[3].body);
  await page.getByRole('button', { name: 'Reset conversation', exact: true }).click();
  assert.equal(await page.getByRole('list', { name: 'Conversation turns' }).locator('li.card').count(), 0);
  hold = true;
  await question.fill('Old scope?');
  const requested = page.waitForRequest(request => request.url().endsWith('/t-p/entry-search') && request.method() === 'POST');
  await page.getByRole('button', { name: 'Ask question', exact: true }).click(); await requested;
  await page.getByText('Searching current accepted facts...', { exact: true }).waitFor();
  await page.getByLabel('Project', { exact: true }).selectOption('q');
  await page.getByText('Timeline: Timeline q.', { exact: false }).waitFor();
  release?.();
  await question.fill('New scope?'); await page.getByRole('button', { name: 'Ask question', exact: true }).click();
  await page.getByRole('heading', { name: 'Question 1', exact: true }).waitFor();
  assert.equal(calls.at(-1).path, '/api/timelines/t-q/entry-search'); assert.deepEqual(calls.at(-1).body.history, []);
  assert.ok(!(await page.getByRole('list', { name: 'Conversation turns' }).innerText()).includes('Old scope?'));
  await page.setViewportSize({ width: 390, height: 844 });
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
  assert.deepEqual(unexpected, []); assert.deepEqual(errors, []);
  console.log('PASS: project selection, two turns, keyboard submit, evidence links, safe retry, reset, stale scope isolation and narrow viewport.');
  await context.close();
} finally { await browser?.close(); await server.close(); rmSync(cacheDir, { recursive: true, force: true }); }
