import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createConversationSession, conversationPayload } from '../src/globalSearch.js';

const fixture = JSON.parse(readFileSync(new URL('./timelineFactResearch.fixtures.json', import.meta.url), 'utf8')).mixed;

// Manually settle the old request while its successor is pending, despite abort.
for (const action of ['reset', 'cancel'])
  for (const reject of [false, true])
    test(`${action}: stale settlement during successor (${reject})`, async () => {
      const pending = [];
      const s = createConversationSession({
        timelineId: 't',
        api: (_, o) => new Promise((ok, bad) => pending.push({ ok, bad, signal: o.signal }))
      });
      const old = s.submit('Old?');
      s[action]();
      const next = s.submit('New?');
      assert.equal(pending[0].signal.aborted, true);
      assert.equal(await s.submit('Duplicate?'), false);

      const before = JSON.stringify(s.snapshot());
      if (reject) pending[0].bad(Error('PRIVATE'));
      else pending[0].ok(fixture);
      assert.equal(await old, false);
      assert.equal(JSON.stringify(s.snapshot()), before);

      pending[1].ok(fixture);
      assert.equal(await next, true);
      assert.deepEqual(s.snapshot().history, [
        { role: 'user', content: 'New?' },
        { role: 'assistant', content: fixture.content }
      ]);
    });

// Replacing one ASCII character with é adds one UTF-8 byte without adding a UTF-16 code unit.
test('32000 accepted, 32001 rejected without modifying history', () => {
  const h = Array.from({ length: 8 }, (_, i) => ({ role: i % 2 ? 'assistant' : 'user', content: 'a'.repeat(4000) }));
  assert.deepEqual(JSON.parse(conversationPayload('Question?', h)).history, h);
  h[0].content = 'é' + 'a'.repeat(3999);
  const before = JSON.stringify(h);
  assert.throws(() => conversationPayload('Question?', h), {
    message: 'Conversation context reached its limit. Reset the conversation to continue; no messages were truncated.'
  });
  assert.equal(JSON.stringify(h), before);
});
