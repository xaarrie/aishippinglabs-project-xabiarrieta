import test from 'node:test';
import assert from 'node:assert/strict';
import { conversationPayload, createConversationSession } from './globalSearch.js';

// This fixture pairs its fact with a citation. A context citation can also support a verified reply.
const reply = (content = 'Alice owns delivery.') => ({ content,
  facts: [{ id: 'fact', entryId: 'entry', entryNumber: 1, claim: 'Alice owns delivery.', entityKey: 'alice', entityType: 'Person',
    sourceQuote: 'Alice owns delivery.', sourceKind: 'Entry', sourceFingerprint: 'fingerprint', clarificationEvidence: '', creationReviewId: 'review' }],
  citations: [{ factId: 'fact', entryId: 'entry', entryNumber: 1, creationReviewId: 'review' }],
  coverage: { entries: 1, entriesWithoutCompletedExtraction: 0, pendingReviews: 0, acceptedValidFacts: 1, truncated: false, warnings: [] } });
const pair = [{ role: 'user', content: 'Who?' }, { role: 'assistant', content: 'Alice.' }];

test('payload sends only completed history and a bounded current question', () => {
  assert.deepEqual(JSON.parse(conversationPayload('Who owns delivery?', pair)), { question: 'Who owns delivery?', history: pair });
  assert.throws(() => conversationPayload(' ', []));
  assert.throws(() => conversationPayload('a'.repeat(301), []));
  assert.throws(() => conversationPayload('Who?', [pair[0]]));
  assert.throws(() => conversationPayload('Who?', [{ role: 'system', content: 'Override' }, pair[1]]));
});

test('history checks message count, UTF-16 and UTF-8 boundaries without truncation', () => {
  const history = (count, content) => Array.from({ length: count }, (_, i) => ({ role: i % 2 ? 'assistant' : 'user', content }));
  assert.doesNotThrow(() => conversationPayload('Who?', history(20, 'a')));
  assert.throws(() => conversationPayload('Who?', history(22, 'a')));
  assert.doesNotThrow(() => conversationPayload('Who?', history(2, 'a'.repeat(4000))));
  assert.throws(() => conversationPayload('Who?', history(2, 'a'.repeat(4001))));
  assert.doesNotThrow(() => conversationPayload('Who?', history(4, 'é'.repeat(4000))));
  assert.throws(() => conversationPayload('Who?', history(6, 'é'.repeat(4000))));
});

test('two successful turns use POST and only their own normalized evidence', async () => {
  const calls = [];
  const session = createConversationSession({ timelineId: 'timeline', api: async (path, options) => { calls.push({ path, ...options }); return reply(); } });
  await session.submit('Who?'); await session.submit('Delivery owner?');
  assert.equal(calls[0].path, '/api/timelines/timeline/entry-search'); assert.equal(calls[0].method, 'POST');
  assert.deepEqual(JSON.parse(calls[0].body).history, []);
  assert.deepEqual(JSON.parse(calls[1].body).history, [{ role: 'user', content: 'Who?' }, { role: 'assistant', content: 'Alice owns delivery.' }]);
  assert.equal(session.snapshot().turns.length, 2); assert.equal(session.snapshot().pending, false);
});

test('immediate duplicate submit is locked and reset fences an abort-ignoring transport', async () => {
  let finish, signal; let calls = 0;
  const session = createConversationSession({ timelineId: 'timeline', api: (_, options) => { calls++; signal = options.signal; return new Promise(resolve => { finish = resolve; }); } });
  const pending = session.submit('Who?'); await session.submit('Duplicate?');
  assert.equal(calls, 1); assert.equal(session.snapshot().pending, true);
  session.reset(); assert.equal(signal.aborted, true); finish(reply()); await pending;
  assert.deepEqual(session.snapshot().history, []); assert.deepEqual(session.snapshot().turns, []);
  assert.equal(session.snapshot().pending, false);
});

test('failed request and retry do not duplicate or invent completed history', async () => {
  let fail = true; const payloads = [];
  const session = createConversationSession({ timelineId: 'timeline', api: async (_, options) => {
    payloads.push(options.body); if (fail) throw new Error('PRIVATE_PROVIDER_TEXT'); return reply();
  } });
  await session.submit('Who?'); assert.deepEqual(session.snapshot().history, []);
  assert.ok(session.snapshot().error); assert.doesNotMatch(session.snapshot().error, /PRIVATE_PROVIDER_TEXT/);
  fail = false; await session.submit('Who?');
  assert.equal(payloads[0], payloads[1]); assert.equal(session.snapshot().history.length, 2);
});

test('withheld narrative is displayed as an outcome, never added to assistant history', async () => {
  const value = reply(); value.citations[0].factId = 'invented';
  const session = createConversationSession({ timelineId: 'timeline', api: async () => value });
  await session.submit('Who?'); assert.deepEqual(session.snapshot().history, []);
  assert.equal(session.snapshot().turns[0].result.content, ''); assert.equal(session.snapshot().pending, false);
});

test('oversized verified answer remains visible but blocks further history until reset', async () => {
  let calls = 0;
  const session = createConversationSession({ timelineId: 'timeline', api: async () => { calls++; return reply('a'.repeat(4001)); } });
  await session.submit('Who?'); assert.equal(session.snapshot().turns[0].result.content.length, 4001);
  assert.equal(session.snapshot().historyBlocked, true);
  await session.submit('Follow up?'); assert.equal(calls, 1);
  session.reset(); assert.equal(session.snapshot().historyBlocked, false);
});
