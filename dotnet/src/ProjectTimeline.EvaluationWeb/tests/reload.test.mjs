import test from 'node:test';
import assert from 'node:assert/strict';
import { AutosaveQueue } from '../Assets/state.mjs';

const edit = explanation => ({ number: 1, judgeType: 'Human', rating: 'Good', explanation });
const snapshot = (version = 'vExternal') => ({ version, entries: [{ ...edit('on disk'), response: { Text: version } }] });

// Let each test hold a read or write open while exercising the competing action.
function deferred() {
  let resolve, reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
}

// Record each notification together with the installed snapshot to expose ordering bugs.
function harness(send = async () => ({ version: 'vSaved' })) {
  let timer;
  const calls = [], states = [], installs = [];
  let visible = snapshot('v1');
  const queue = new AutosaveQueue({ file: 'synthetic.jsonl', version: 'v1',
    send: body => { calls.push(body); return send(body); },
    schedule: callback => { timer = callback; return 1; }, cancel: () => { timer = undefined; },
    onChange: state => states.push({ ...state, visible }) });
  return { queue, calls, states, installs, tick: () => timer?.(), get visible() { return visible; },
    install: value => { visible = value; installs.push(value); } };
}

for (const discard of [false, true]) {
  test(`held reload quiesces debounce before GET (${discard ? 'confirmed discard' : 'keep drafts'})`, async () => {
    const h = harness(), get = deferred();
    h.queue.enqueue(edit('local draft'));
    const reloading = h.queue.reloadLatest(() => get.promise, h.install, { discard });
    h.tick();
    const flushed = await h.queue.flush();
    const during = { calls: h.calls.length, drafts: h.queue.drafts, installs: h.installs.length };
    get.resolve(snapshot());
    assert.equal(await reloading, true);
    assert.equal(during.calls, 0, 'debounce/flush must not POST while the old GET is held');
    assert.equal(flushed, false);
    assert.equal(during.installs, 0);
    assert.equal(during.drafts[0].explanation, 'local draft');
    assert.equal(h.visible.version, 'vExternal');
    assert.equal(h.visible.entries[0].explanation, discard ? 'on disk' : 'local draft');
    assert.equal(h.queue.busy, !discard);
    assert.equal(h.queue.error?.status ?? null, discard ? null : 'review');
    assert.ok(h.states.every(state => state.busy || state.error || state.visible.version === 'vExternal'),
      'no Saved notification may expose the previous snapshot during reload');
    assert.equal(await h.queue.flush(), discard);
    assert.equal(h.calls.length, 0, 'successful reload must not resume autosave');
    if (!discard) {
      assert.equal(await h.queue.retry(), true);
      assert.equal(h.calls[0].version, 'vExternal');
      assert.equal(h.calls[0].explanation, 'local draft');
    }
  });
}

test('active POST rejects reload and discard before GET or installation', async () => {
  for (const discard of [false, true]) {
    const post = deferred(), h = harness(() => post.promise);
    h.queue.enqueue(edit('sent'));
    const saving = h.queue.flush();
    h.queue.enqueue(edit('newer typed text'));
    let reads = 0;
    const result = await h.queue.reloadLatest(async () => { reads++; return snapshot(); }, h.install, { discard })
      .catch(error => error);
    const beforeAck = { reads, installs: h.installs.length, visible: h.visible, drafts: h.queue.drafts };
    post.resolve({ version: 'vPost' });
    await saving;
    assert.equal(result, false, 'reject reload rather than installing then throwing');
    assert.equal(beforeAck.reads, 0);
    assert.equal(beforeAck.installs, 0);
    assert.equal(beforeAck.visible.version, 'v1');
    assert.equal(beforeAck.drafts[0].explanation, 'newer typed text');
    assert.equal(h.calls[1].explanation, 'newer typed text');
    assert.equal(h.calls[1].version, 'vPost');
  }
});

for (const discard of [false, true]) {
  test(`failed GET keeps entries/version/drafts paused (${discard ? 'discard' : 'keep'})`, async () => {
    const h = harness(), get = deferred(), failure = new Error('snapshot unavailable');
    const before = h.visible;
    h.queue.enqueue(edit('retain exact 日本語'));
    const reloading = h.queue.reloadLatest(() => get.promise, h.install, { discard }).catch(error => error);
    get.reject(failure);
    assert.equal(await reloading, failure);
    h.tick();
    const flushed = await h.queue.flush();
    assert.equal(h.calls.length, 0, 'failed reload must not restart the pending timer');
    assert.equal(flushed, false);
    assert.equal(h.visible, before);
    assert.equal(h.installs.length, 0);
    assert.equal(h.queue.drafts[0].explanation, 'retain exact 日本語');
    assert.ok(h.queue.error);
    assert.equal(await h.queue.retry(), true);
    assert.equal(h.calls[0].version, 'v1', 'failed GET must not advance the save version');
    assert.equal(h.calls[0].explanation, 'retain exact 日本語');
  });
}

test('clean reload blocks switching before read starts and publishes Saved only after installation', async () => {
  const h = harness(), get = deferred();
  let busyAtRead;
  const reloading = h.queue.reloadLatest(() => { busyAtRead = h.queue.busy; return get.promise; }, h.install);
  assert.equal(busyAtRead, true);
  assert.equal(h.queue.reloading, true);
  assert.equal(h.visible.version, 'v1');
  get.resolve(snapshot());
  assert.equal(await reloading, true);
  assert.equal(h.queue.reloading, false);
  assert.equal(h.queue.busy, false);
  assert.equal(h.queue.error, null);
  assert.equal(h.states.at(-1).visible.version, 'vExternal');
  assert.ok(h.states.every(state => state.busy || state.visible.version === 'vExternal'));
  h.queue.enqueue(edit('after clean reload'));
  await h.queue.flush();
  assert.equal(h.calls[0].version, 'vExternal');
});

test('failed clean reload reports an error, not Saved', async () => {
  const h = harness();
  await assert.rejects(h.queue.reloadLatest(async () => { throw new Error('offline'); }, h.install), /offline/);
  assert.equal(h.queue.error?.message, 'offline');
  assert.equal(h.installs.length, 0);
  assert.ok(h.states.at(-1).error);
});

test('repeated reload is rejected; flush/retry cannot write during held GET', async () => {
  const h = harness(), get = deferred();
  let reads = 0;
  h.queue.enqueue(edit('draft'));
  const read = () => { reads++; return get.promise; };
  const first = h.queue.reloadLatest(read, h.install);
  const second = h.queue.reloadLatest(read, h.install, { discard: true });
  const retry = await h.queue.retry();
  const during = { reads, calls: h.calls.length, busy: h.queue.busy };
  get.resolve(snapshot());
  const results = await Promise.all([first, second]);
  assert.deepEqual(results, [true, false]);
  assert.equal(retry, false);
  assert.equal(during.reads, 1);
  assert.equal(during.calls, 0);
  assert.equal(during.busy, true, 'file switching must remain blocked');
  assert.equal(h.installs.length, 1);
  assert.equal(h.visible.entries[0].explanation, 'draft');
});

for (const discard of [false, true]) {
  test(`newer input during GET is retained and overlaid (${discard ? 'discard only original drafts' : 'keep'})`, async () => {
    const h = harness(), get = deferred();
    h.queue.enqueue(edit('before reload'));
    const reloading = h.queue.reloadLatest(() => get.promise, h.install, { discard });
    h.queue.enqueue(edit('newer typed text'));
    h.tick();
    const duringCalls = h.calls.length;
    get.resolve(snapshot());
    await reloading;
    assert.equal(duringCalls, 0);
    assert.equal(h.visible.entries[0].explanation, 'newer typed text');
    assert.equal(h.visible.entries[0].response.Text, 'vExternal');
    assert.equal(h.queue.drafts[0].explanation, 'newer typed text');
    assert.equal(h.queue.error.status, 'review');
    assert.equal(await h.queue.retry(), true);
    assert.equal(h.calls[0].version, 'vExternal');
    assert.equal(h.calls[0].explanation, 'newer typed text');
  });
}

test('conflict reload retains orphan drafts and requires explicit retry against installed version', async () => {
  const conflict = Object.assign(new Error('changed externally'), { status: 409 });
  let fail = true;
  const h = harness(async () => { if (fail) throw conflict; return { version: 'vSaved' }; });
  h.queue.enqueue(edit('retained conflict text'));
  assert.equal(await h.queue.flush(), false);
  await assert.rejects(h.queue.reloadLatest(async () => { throw new Error('GET failed'); }, h.install));
  assert.equal(h.queue.error, conflict, 'failed reload must not unlock conflict retry');
  await h.queue.reloadLatest(async () => ({ version: 'vNew', entries: [] }), h.install);
  assert.deepEqual(h.visible, { version: 'vNew', entries: [] });
  assert.equal(h.queue.drafts[0].explanation, 'retained conflict text');
  assert.equal(h.queue.error.status, 'review');
  assert.equal(await h.queue.flush(), false);
  assert.equal(h.calls.length, 1);
  fail = false;
  assert.equal(await h.queue.retry(), true);
  assert.equal(h.calls[1].version, 'vNew');
  assert.equal(h.calls[1].explanation, 'retained conflict text');
});
