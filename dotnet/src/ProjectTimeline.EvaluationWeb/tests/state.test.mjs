import test from 'node:test';
import assert from 'node:assert/strict';
import { pairRows, filterRows, metrics, childPath, treeChildren, Expansion, AutosaveQueue } from '../Assets/state.mjs';

const entry = (number, judgeType, rating, extra = {}) => ({ number, judgeType, rating, category: 'search', scenarioType: 'happy', ...extra });
const edit = (explanation, number = 1) => ({ number, judgeType: 'Human', rating: 'Good', explanation });
const deferred = () => { let resolve; const promise = new Promise(r => { resolve = r; }); return { promise, resolve }; };

// Capture the debounce callback so tests can exercise it without relying on wall-clock delays.
function queue(send) {
  let scheduled;
  const states = [];
  const instance = new AutosaveQueue({ file: 'nested/synthetic.jsonl', version: 'v1', send,
    schedule: fn => { scheduled = fn; return 1; }, cancel: () => { scheduled = undefined; },
    onChange: state => states.push(state) });
  return { instance, states, tick: () => scheduled?.() };
}

test('pairing is Number-sorted, preserves missing sides and does not mutate input', () => {
  const entries = [entry(3, 'LLM', null), entry(1, 'LLM', 'Bad'), entry(1, 'Human', 'Good'), entry(2, 'Human', null)];
  const rows = pairRows(entries);
  assert.deepEqual(rows.map(r => r.number), [1, 2, 3]);
  assert.equal(rows[0].human.rating, 'Good');
  assert.equal(rows[1].llm, null);
  assert.equal(rows[2].human, null);
  assert.equal(entries[0].number, 3);
});

test('category, scenario and exact Number filters keep complete paired rows', () => {
  const rows = pairRows([entry(1, 'Human', 'Bad'), entry(1, 'LLM', 'Good', { category: 'other' }),
    entry(2, 'Human', 'Good', { scenarioType: 'negative' })]);
  assert.equal(filterRows(rows, { category: 'other', scenarioType: 'happy', number: '1' })[0].human.rating, 'Bad');
  assert.equal(filterRows(rows, { scenarioType: 'negative' })[0].number, 2);
  assert.equal(filterRows(rows, { number: '12' }).length, 0);
  assert.equal(filterRows(rows, { number: 'invalid' }).length, 0);
  assert.equal(filterRows(rows, {}).length, 2);
});

test('filtered metrics use paired original Ratings, Bad positive, never Correction', () => {
  const rows = pairRows([entry(1, 'Human', 'Bad'), entry(1, 'LLM', 'Good', { correction: 'Bad' }),
    entry(2, 'Human', 'Good'), entry(2, 'LLM', 'Bad', { correction: 'Good' }),
    entry(3, 'Human', 'Bad'), entry(3, 'LLM', 'Bad'), entry(4, 'Human', null), entry(4, 'LLM', 'Bad')]);
  assert.deepEqual(metrics(rows), { pairCount: 3, accuracy: 1 / 3, precision: 1 / 2, recall: 1 / 2 });
  assert.deepEqual(metrics(filterRows(rows, { number: '1' })), { pairCount: 1, accuracy: 0, precision: null, recall: 0 });
  assert.deepEqual(metrics([]), { pairCount: 0, accuracy: null, precision: null, recall: null });
});

test('trees support objects, arrays, primitive/null/text wrappers and collision-free structural paths', () => {
  assert.deepEqual(treeChildren(null), []);
  assert.deepEqual(treeChildren('<script>'), []);
  assert.deepEqual(treeChildren({ Text: '<img>', Nested: [null, false] }).map(c => c.key), ['Text', 'Nested']);
  const children = treeChildren([null, { Text: 'a' }]);
  assert.equal(children[0].value, null);
  assert.notEqual(childPath('[]', '0', false), childPath('[]', 0, true));
  assert.notEqual(childPath('[]', 'a/b', false), childPath(childPath('[]', 'a', false), 'b', false));
  const path = childPath('[]', '<script>"', false);
  const expansion = new Expansion();
  assert.equal(expansion.isOpen(path), false);
  expansion.toggle(path);
  assert.equal(expansion.isOpen(path), true); // same path is shared by every card, not scoped by Number/judge
  expansion.toggle(path);
  assert.equal(expansion.isOpen(path), false);
});

test('autosave debounces/coalesces complete annotations and uses next returned version', async () => {
  const calls = [];
  const { instance: q, tick } = queue(async body => { calls.push(body); return { version: `v${calls.length + 1}` }; });
  q.enqueue(edit('first'));
  q.enqueue(edit('latest'));
  assert.equal(calls.length, 0);
  assert.equal(q.busy, true); // selector must stay disabled even during debounce
  tick();
  await q.flush();
  assert.equal(calls.length, 1);
  assert.equal(calls[0].explanation, 'latest');
  assert.equal(calls[0].file, 'nested/synthetic.jsonl');
  assert.equal(calls[0].version, 'v1');
  q.enqueue(edit('other row', 2));
  await q.flush();
  assert.equal(calls[1].version, 'v2');
  assert.equal(q.busy, false);
  assert.deepEqual(q.drafts, []);
});

test('edits while a save is in flight are serialized and newer text is never acknowledged away', async () => {
  const first = deferred();
  const calls = [];
  const { instance: q } = queue(async body => { calls.push(body); return calls.length === 1 ? first.promise : { version: 'v3' }; });
  q.enqueue(edit('sent'));
  const saving = q.flush();
  q.enqueue(edit('newer'));
  q.enqueue(edit('second card', 2));
  assert.equal(calls.length, 1);
  assert.equal(q.drafts.find(d => d.number === 1).explanation, 'newer');
  first.resolve({ version: 'v2' });
  await saving;
  assert.equal(calls.length, 3);
  assert.equal(calls[1].version, 'v2');
  assert.equal(calls[1].explanation, 'newer');
  assert.equal(calls[2].version, 'v3');
  assert.equal(q.busy, false);
});

test('save errors retain drafts and block switching; retry is explicit and preserves complete text', async () => {
  let fail = true;
  const calls = [];
  const { instance: q } = queue(async body => { calls.push(body); if (fail) throw new Error('offline'); return { version: 'v2' }; });
  q.enqueue(edit('unsaved'));
  assert.equal(await q.flush(), false);
  assert.equal(q.error.message, 'offline');
  assert.equal(q.busy, true);
  q.enqueue(edit('still editing'));
  assert.equal(await q.flush(), false);
  assert.equal(calls.length, 1);
  fail = false;
  assert.equal(await q.retry(), true);
  assert.equal(calls[1].explanation, 'still editing');
  assert.equal(q.busy, false);
});

test('conflict reload keeps drafts paused until an explicit retry against the new version', async () => {
  const calls = [];
  const { instance: q } = queue(async body => {
    calls.push(body);
    if (calls.length === 1) throw Object.assign(new Error('changed externally'), { status: 409 });
    return { version: 'vNewSaved' };
  });
  q.enqueue(edit('retain exact 日本語'));
  assert.equal(await q.flush(), false);
  assert.equal(q.error.status, 409);
  q.reload('vExternal');
  assert.equal(q.drafts[0].explanation, 'retain exact 日本語');
  assert.equal(q.busy, true);
  assert.equal(await q.flush(), false);
  assert.equal(calls.length, 1);
  assert.equal(await q.retry(), true);
  assert.equal(calls[1].version, 'vExternal');
  assert.equal(calls[1].explanation, 'retain exact 日本語');
});
