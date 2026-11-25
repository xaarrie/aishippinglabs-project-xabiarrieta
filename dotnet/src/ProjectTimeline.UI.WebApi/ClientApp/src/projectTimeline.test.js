import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { createProjectTimelineResolver } from './projectTimeline.js';

test('legacy management routes alias the workspace while entry deep links preserve all identifiers', () => {
  const app = readFileSync(new URL('./App.jsx', import.meta.url), 'utf8');
  const routeSource = app.slice(app.indexOf('export function resolveRoute'), app.indexOf('const SPA_NAVIGATION_EVENT'));
  const resolveRoute = new Function(`${routeSource.replace('export ', '')}; return resolveRoute;`)();
  for (const suffix of ['', '/timelines', '/timelines/new', '/timelines/legacy/edit']) {
    const route = resolveRoute({ pathname: `/projects/p${suffix}` });
    assert.equal(route.kind, 'project'); assert.equal(route.params.projectId, 'p');
  }
  for (const [suffix, kind, entryId] of [['new', 'entry-create', undefined], ['e', 'entry-detail', 'e'], ['e/edit', 'entry-edit', 'e']]) {
    const route = resolveRoute({ pathname: `/projects/p/timelines/legacy/entries/${suffix}`, search: '?projectId=p' });
    assert.equal(route.kind, kind); assert.equal(route.params.timelineId, 'legacy');
    assert.equal(route.params.entryId, entryId); assert.equal(route.query, '?projectId=p');
  }
});

test('timeline tools have distinct stable keys that change with the timeline', () => {
  const require = createRequire(import.meta.url);
  const React = require('react');
  const { transformSync } = require('esbuild');
  const app = readFileSync(new URL('./App.jsx', import.meta.url), 'utf8');
  const source = app.slice(app.indexOf('function TimelineEntries('), app.indexOf('function Workspace('));
  const code = transformSync(source, { loader: 'jsx' }).code;
  const component = () => null;
  const TimelineEntries = new Function('React', 'useResource', 'useWorkspaceAction', 'PageHeader', 'Link', 'LoadFeedback', 'WorkspaceFeedback', 'TimelineSearch', 'SnapshotMaintenance', `${code}; return TimelineEntries;`)(
    React, () => ({ data: [], loading: false, error: null }), () => ({}), component, component, component, component, component, component);
  const tools = id => {
    const tree = TimelineEntries({ timeline: { id, code: 'T', name: 'Timeline' }, projectId: 'p' });
    return tree.props.children[1].props.children;
  };
  const first = tools('first');
  const again = tools('first');
  const second = tools('second');
  assert.equal(first.length, 2);
  assert.notEqual(first[0].key, first[1].key, 'sibling tools must not share a key');
  for (let i = 0; i < 2; i++) {
    assert.ok(first[i].key, 'each tool must have a key');
    assert.equal(first[i].key, again[i].key, 'key is stable for the same timeline');
    assert.notEqual(first[i].key, second[i].key, 'timeline change remounts each tool');
  }
  assert.equal(first[0].props.timeline.id, 'first');
  assert.equal(first[0].props.projectId, 'p');
  assert.equal(first[1].props.timelineId, 'first');
  assert.deepEqual(first[1].props.entries, []);
});

/** Pair a synthetic resolver response with a log for exact request assertions. */
function fixture(body, status = 200) {
  const calls = [];
  const resolve = createProjectTimelineResolver({
    getToken: () => 'synthetic-token',
    fetch: async (...args) => { calls.push(args); return new Response(JSON.stringify(body), { status }); }
  });
  return { resolve, calls };
}

test('canonical resolution delegates existing, sole and empty projects to the same endpoint', async () => {
  for (const timelineId of ['primary', 'adopted', 'provisioned']) {
    const x = fixture({ projectId: 'p/a', timelineId });
    const signal = new AbortController().signal;
    assert.deepEqual(await x.resolve('p/a', { signal }), { status: 'resolved', projectId: 'p/a', timelineId });
    assert.equal(x.calls[0][0], '/api/projects/p%2Fa/timeline/resolve');
    assert.equal(x.calls[0][1].method, 'POST');
    assert.equal(x.calls[0][1].body, '{}');
    assert.equal(x.calls[0][1].signal, signal);
    assert.equal(x.calls[0][1].headers.Authorization, 'Bearer synthetic-token');
  }
});

test('ambiguous candidates remain an explicit choice; only a supplied selection is posted', async () => {
  const candidates = [{ id: 't2', code: 'T2', name: 'Second' }, { id: 't1', code: 'T1', name: 'First' }];
  const x = fixture({ error: 'timeline_selection_required', candidates }, 409);
  assert.deepEqual(await x.resolve('p'), { status: 'selection-required', projectId: 'p', candidates });
  assert.equal(x.calls[0][1].body, '{}', 'never choose the first candidate');
  const selected = fixture({ projectId: 'p', timelineId: 't1' });
  await selected.resolve('p', { timelineId: 't1' });
  assert.deepEqual(JSON.parse(selected.calls[0][1].body), { timelineId: 't1' });
});

test('only recognized status/code pairs produce safe actionable errors', async () => {
  for (const [status, code, message] of [
    [403, 'project_write_required', /write access.*set up/i],
    [403, 'project_access_denied', /access/i],
    [401, 'authentication_required', /sign in/i],
    [400, 'invalid_timeline_selection', /selection.*invalid/i],
    [409, 'timeline_already_resolved', /already.*retry/i],
    [409, 'timeline_resolution_conflict', /changed.*retry/i],
    [502, 'timeline_selection_required', /unavailable/i]
  ]) {
    const x = fixture({ error: code, detail: 'PRIVATE provider detail' }, status);
    await assert.rejects(x.resolve('p'), error => {
      assert.equal(error.status, status);
      assert.match(error.message, message);
      assert.doesNotMatch(error.message, /PRIVATE/);
      return true;
    });
  }
});

test('malformed, duplicate or cross-project responses never become resolved UI context', async () => {
  for (const body of [{}, { projectId: 'other', timelineId: 't' }, { projectId: 'p', timelineId: '' }, { projectId: 'p', timelineId: 1 }]) {
    await assert.rejects(fixture(body).resolve('p'), /invalid.*response/i);
  }
  const valid = { id: 't', code: 'T', name: 'Timeline' };
  for (const candidates of [[], [valid], [valid, valid], [valid, { id: 't2' }], null]) {
    await assert.rejects(fixture({ error: 'timeline_selection_required', candidates }, 409).resolve('p'), /invalid.*response/i);
  }
});

test('pre-cancelled and abort-ignorant late transport responses cannot publish context', async () => {
  let calls = 0, release;
  const resolve = createProjectTimelineResolver({ getToken: () => null, fetch: async () => {
    calls++;
    await new Promise(done => { release = done; });
    return new Response(JSON.stringify({ projectId: 'p', timelineId: 't' }));
  } });
  const cancelled = new AbortController(); cancelled.abort();
  await assert.rejects(resolve('p', { signal: cancelled.signal }), { name: 'AbortError' });
  assert.equal(calls, 0);
  const controller = new AbortController();
  const pending = resolve('p', { signal: controller.signal });
  controller.abort(); release();
  await assert.rejects(pending, { name: 'AbortError' });
});

test('network errors are bounded and unauthenticated requests never forge an authorization header', async () => {
  const calls = [];
  const resolve = createProjectTimelineResolver({ getToken: () => null, fetch: async (...args) => {
    calls.push(args); throw new Error('PRIVATE network diagnostics');
  } });
  await assert.rejects(resolve('p'), /Timeline setup is unavailable/);
  assert.equal(calls[0][1].headers.Authorization, undefined);
});
