import test from 'node:test';
import assert from 'node:assert/strict';
import { AutosaveQueue } from '../Assets/state.mjs';

const edit = explanation => ({ number: 1, judgeType: 'LLM', correction: 'Bad', explanation });

// Simulate browser receiver checks and run callbacks only when the test advances the timer.
async function withBrowserTimers(run, { boundSchedule = false } = {}) {
  const originalSchedule = globalThis.setTimeout, originalCancel = globalThis.clearTimeout;
  const pending = new Map(), scheduled = [], cancelled = [];
  let nextId = 0;
  function schedule(callback, delay) {
    if (this !== globalThis) throw new TypeError('Illegal invocation: setTimeout requires the global receiver');
    const id = ++nextId;
    scheduled.push({ id, delay, receiver: this });
    pending.set(id, callback);
    return id;
  }
  function cancel(id) {
    if (this !== globalThis) throw new TypeError('Illegal invocation: clearTimeout requires the global receiver');
    cancelled.push({ id, receiver: this });
    pending.delete(id);
  }
  // Binding only schedule in the second case isolates the default clearTimeout regression.
  globalThis.setTimeout = boundSchedule ? schedule.bind(globalThis) : schedule;
  globalThis.clearTimeout = cancel;
  try {
    await run({ pending, scheduled, cancelled, tick() {
      for (const [id, callback] of [...pending]) {
        pending.delete(id);
        callback();
      }
    } });
  } finally {
    globalThis.setTimeout = originalSchedule;
    globalThis.clearTimeout = originalCancel;
  }
}

test('default browser timers preserve global receivers and automatically save the coalesced draft', async () => {
  await withBrowserTimers(async timers => {
    const calls = [];
    // No scheduler/canceller injection: exercise the same defaults used by app.mjs.
    const queue = new AutosaveQueue({ file: 'synthetic.jsonl', version: 'v1',
      send: async body => { calls.push(body); return { version: 'v2' }; } });
    queue.enqueue(edit('first'));
    queue.enqueue(edit('latest'));
    assert.equal(timers.pending.size, 1);
    assert.deepEqual(timers.scheduled.map(timer => timer.delay), [450, 450]);
    assert.deepEqual(timers.cancelled.map(timer => timer.id), [1]);
    assert.ok(timers.scheduled.every(timer => timer.receiver === globalThis));
    assert.ok(timers.cancelled.every(timer => timer.receiver === globalThis));
    assert.equal(calls.length, 0);
    timers.tick();
    assert.equal(calls.length, 1, 'the default debounce callback itself must start autosave');
    assert.equal(calls[0].explanation, 'latest');
    assert.equal(calls[0].correction, 'Bad');
    assert.equal(calls[0].version, 'v1');
    assert.equal(await queue.flush(), true);
    assert.equal(queue.busy, false);
    assert.deepEqual(queue.drafts, []);
    assert.equal(timers.pending.size, 0);
  });
});

test('default clearTimeout uses the global receiver and cancels debounce without a surprise write', async () => {
  await withBrowserTimers(async timers => {
    const calls = [];
    const queue = new AutosaveQueue({ file: 'synthetic.jsonl', version: 'v1',
      send: async body => { calls.push(body); return { version: 'v2' }; } });
    queue.enqueue(edit('retained'));
    queue.reload('vExternal');
    assert.deepEqual(timers.cancelled.map(timer => timer.id), [1]);
    assert.equal(timers.cancelled[0].receiver, globalThis);
    assert.equal(timers.pending.size, 0);
    timers.tick();
    assert.equal(calls.length, 0);
    assert.equal(await queue.flush(), false);
    assert.equal(queue.drafts[0].explanation, 'retained');
    assert.equal(queue.error.status, 'review');
  }, { boundSchedule: true });
});
