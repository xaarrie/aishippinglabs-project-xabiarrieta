import test from 'node:test';
import assert from 'node:assert/strict';
import { appendDocumentMarkdown, createDocumentImportDraft, createDocumentAttachmentSave, MAX_DOCUMENT_BYTES, MAX_ENTRY_CONTENT_LENGTH } from './entryDocumentImport.js';
import { createEntrySaveAction } from './factReview.js';

/** Control receipt settlement explicitly so overlap tests do not depend on timers. */
const deferred = () => {
  let resolve, reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
};
const file = (name = 'source.md', size = 10) => ({ name, size });
const original = (id, name) => ({ id, file: file(name) });
const converted = markdown => ({ markdown, documentType: 'Text' });

test('append preserves every character and separates nonempty sources with a blank line', () => {
  assert.equal(appendDocumentMarkdown('typed  \n', '# imported\n'), 'typed  \n\n\n# imported\n');
  assert.equal(appendDocumentMarkdown('', '# first'), '# first');
  assert.equal(appendDocumentMarkdown('typed', ''), 'typed');
});

test('sequential imports append to the latest typed text and retain stable IDs only on success', async () => {
  const first = deferred(); let ids = 0; const calls = [];
  const draft = createDocumentImportDraft({ convert: async value => { calls.push(value); return calls.length === 1 ? first.promise : converted('second'); }, makeId: () => `id-${++ids}` });
  draft.setContent('initial');
  const a = file(); const pending = draft.importFile(a);
  draft.setContent('latest typed'); first.resolve(converted('first')); await pending;
  await draft.importFile(a);
  assert.equal(draft.getSnapshot().content, 'latest typed\n\nfirst\n\nsecond');
  assert.deepEqual(draft.getSnapshot().originals, [{ id: 'id-1', file: a }, { id: 'id-2', file: a }]);
  assert.equal(calls.length, 2);
});

test('synchronous lock rejects concurrent imports without invoking the converter', async () => {
  const held = deferred(); let calls = 0;
  const draft = createDocumentImportDraft({ convert: () => { calls++; return held.promise; } });
  const first = draft.importFile(file());
  assert.equal(draft.getSnapshot().pending, true);
  assert.equal(await draft.importFile(file('second.md')), false);
  assert.equal(calls, 1); held.resolve(converted('one')); await first;
});

test('oversized, empty, failed, and cancelled picker inputs preserve successful text and originals', async () => {
  let calls = 0;
  const draft = createDocumentImportDraft({ convert: async () => { if (++calls === 1) return converted('accepted'); throw Object.assign(new Error('untrusted server detail'), { status: 415 }); }, makeId: () => 'stable' });
  draft.setContent('typed'); await draft.importFile(file());
  const before = draft.getSnapshot();
  for (const input of [null, file('large.pdf', MAX_DOCUMENT_BYTES + 1), file('empty.txt', 0), file('fake.docx')]) {
    await draft.importFile(input);
    assert.equal(draft.getSnapshot().content, before.content);
    assert.deepEqual(draft.getSnapshot().originals, before.originals);
  }
  assert.equal(calls, 2, 'size checks are fast feedback, invalid contents reach server');
  assert.doesNotMatch(draft.getSnapshot().error, /untrusted/);
});

for (const cancel of ['cancel', 'permission', 'dispose']) {
  test(`${cancel} fences ignored abort completions and never allocates an original ID`, async () => {
    const held = deferred(); let ids = 0, signal;
    const draft = createDocumentImportDraft({ convert: (_, options) => { signal = options.signal; return held.promise; }, makeId: () => { ids++; return 'late'; } });
    draft.setContent('keep'); const pending = draft.importFile(file());
    if (cancel === 'cancel') draft.cancel();
    if (cancel === 'permission') { draft.setEditable(false); draft.setEditable(true); }
    if (cancel === 'dispose') draft.dispose();
    assert.equal(signal.aborted, true);
    assert.equal(await draft.importFile(file('other.md')), false, 'no parallel request even if abort is ignored');
    held.resolve(converted('stale')); await pending;
    assert.equal(draft.getSnapshot().content, 'keep');
    assert.equal(draft.getSnapshot().originals.length, 0); assert.equal(ids, 0);
  });
}

test('imports expose full content above the 20,000-character save limit, then allow manual correction', async () => {
  const draft = createDocumentImportDraft({ convert: async () => converted('x'.repeat(MAX_ENTRY_CONTENT_LENGTH)) });
  draft.setContent('typed'); await draft.importFile(file());
  assert.equal(draft.getSnapshot().content.length, MAX_ENTRY_CONTENT_LENGTH + 7);
  draft.setContent('corrected'); assert.equal(draft.getSnapshot().content, 'corrected');
});

test('exactly 4 MiB reaches authoritative validation regardless of picker extension hints', async () => {
  const input = file('source.custom', MAX_DOCUMENT_BYTES); let received;
  const draft = createDocumentImportDraft({ convert: async value => { received = value; return converted('accepted'); } });
  await draft.importFile(input); assert.equal(received, input); assert.equal(draft.getSnapshot().originals.length, 1);
});

test('failed conversion retains text typed during transport; corrupt receipts never allocate an original', async () => {
  const held = deferred(); let ids = 0;
  const draft = createDocumentImportDraft({ convert: () => held.promise, makeId: () => { ids++; return 'id'; } });
  draft.setContent('before'); const pending = draft.importFile(file()); draft.setContent('typed while converting');
  held.reject(new Error('transport')); await pending;
  assert.equal(draft.getSnapshot().content, 'typed while converting');
  for (const receipt of [null, {}, { markdown: 'text', documentType: 'Executable' }, converted('')]) {
    const invalid = createDocumentImportDraft({ convert: async () => receipt, makeId: () => { ids++; return 'bad'; } });
    invalid.setContent('unchanged'); await invalid.importFile(file());
    assert.equal(invalid.getSnapshot().content, 'unchanged'); assert.equal(invalid.getSnapshot().originals.length, 0);
    assert.ok(invalid.getSnapshot().error);
  }
  assert.equal(ids, 0);
});

test('creation and originals are sequential and generation only starts after all confirmed PUTs', async () => {
  const calls = [], held = deferred(); const originals = [original('a', 'first'), original('b', 'second')];
  const session = createDocumentAttachmentSave({ create: async values => { calls.push(['create', values]); return { id: 'entry' }; }, attach: async (entryId, doc) => { calls.push(['attach', entryId, doc.id]); if (doc.id === 'a') await held.promise; }, getOriginals: () => originals });
  const action = createEntrySaveAction({ generate: async id => { calls.push(['generate', id]); } });
  const pending = action.run(options => session.run({ title: 'Title', content: 'body' }, options));
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(session.getSnapshot().entry.id, 'entry', 'remember actual creation before first PUT completes');
  assert.deepEqual(calls.map(c => c[0]), ['create', 'attach']);
  held.resolve(); await pending;
  assert.deepEqual(calls.map(c => c[0]), ['create', 'attach', 'attach', 'generate']);
  assert.deepEqual(session.getSnapshot().confirmedIds, ['a', 'b']);
});

for (const failure of ['before', 'after']) {
  test(`uncertain PUT ${failure} persistence retries the same ID, without recreating or replaying confirmed originals`, async () => {
    const calls = []; let fail = true, creates = 0, generations = 0;
    const originals = [original('a', 'first'), original('b', 'second'), original('c', 'third')];
    const session = createDocumentAttachmentSave({ create: async () => { creates++; return { id: 'saved' }; }, attach: async (id, doc) => { calls.push([id, doc.id, doc.file]); if (doc.id === 'b' && fail) { fail = false; throw new Error(`uncertain ${failure}`); } }, getOriginals: () => originals });
    const action = createEntrySaveAction({ generate: async () => { generations++; } });
    await assert.rejects(action.run(options => session.run({}, options)), /Entry saved/);
    assert.equal(generations, 0); assert.deepEqual(session.getSnapshot().confirmedIds, ['a']);
    await action.run(options => session.run({ content: 'must not recreate' }, options));
    assert.equal(creates, 1); assert.equal(generations, 1);
    assert.deepEqual(calls.map(call => call[1]), ['a', 'b', 'b', 'c']);
    assert.equal(calls[1][2], calls[2][2]);
    await assert.rejects(session.run({}), /already saved/i);
  });
}

test('attachment writer rejects concurrent runs and stops on abort before generation or next original', async () => {
  const held = deferred(), controller = new AbortController(); const calls = [];
  const session = createDocumentAttachmentSave({ create: async () => ({ id: 'saved' }), attach: async (_, doc) => { calls.push(doc.id); await held.promise; }, getOriginals: () => [original('a'), original('b')] });
  const pending = session.run({}, { signal: controller.signal });
  await new Promise(resolve => setImmediate(resolve));
  await assert.rejects(session.run({}), /already in progress/i);
  controller.abort(); held.resolve(); await assert.rejects(pending, /cancel/i);
  assert.deepEqual(calls, ['a']); assert.equal(session.getSnapshot().entry.id, 'saved');
  assert.deepEqual(session.getSnapshot().confirmedIds, [], 'aborted response is uncertain and needs same-ID retry');
});

test('late create receipt is remembered but an aborted save never attaches or generates', async () => {
  const held = deferred(), controller = new AbortController(); let attaches = 0, generates = 0;
  const session = createDocumentAttachmentSave({ create: () => held.promise, attach: async () => attaches++, getOriginals: () => [original('a')] });
  const action = createEntrySaveAction({ generate: async () => generates++ });
  const pending = action.run(options => session.run({}, options), { signal: controller.signal });
  controller.abort(); held.resolve({ id: 'actual' }); await assert.rejects(pending, /cancel/i);
  assert.equal(session.getSnapshot().entry.id, 'actual'); assert.equal(attaches, 0); assert.equal(generates, 0);
});

test('attachment conflicts retain saved identity and retry exactly the conflicting UUID', async () => {
  const calls = []; let conflict = true;
  const session = createDocumentAttachmentSave({ create: async () => ({ id: 'saved' }),
    attach: async (_, doc) => { calls.push(doc.id); if (conflict) throw Object.assign(new Error('private detail'), { status: 409 }); }, getOriginals: () => [original('stable')] });
  await assert.rejects(session.run({}), /identifier conflicts/);
  assert.equal(session.getSnapshot().entry.id, 'saved'); assert.deepEqual(session.getSnapshot().confirmedIds, []);
  assert.doesNotMatch(session.getSnapshot().error, /private detail/);
  conflict = false; await session.run({}); assert.deepEqual(calls, ['stable', 'stable']);
});

test('ambiguous creation never fabricates success or permits an unsafe retry', async () => {
  let creates = 0;
  const session = createDocumentAttachmentSave({ create: async () => { creates++; throw new Error('transport lost'); }, attach: async () => assert.fail('no attachments'), getOriginals: () => [] });
  await assert.rejects(session.run({}), /uncertain/i);
  assert.equal(session.getSnapshot().entry, null); assert.equal(session.getSnapshot().creationUncertain, true);
  await assert.rejects(session.run({}), /uncertain/i); assert.equal(creates, 1);
});

test('definitive creation rejection retains draft and permits explicit retry; no originals keeps existing generation behavior', async () => {
  let first = true, generations = 0;
  const session = createDocumentAttachmentSave({ create: async () => { if (first) { first = false; throw Object.assign(new Error('rejected'), { status: 400 }); } return { id: 'saved' }; }, attach: async () => assert.fail('no originals'), getOriginals: () => [] });
  await assert.rejects(session.run({})); assert.equal(session.getSnapshot().creationUncertain, false);
  const receipt = await createEntrySaveAction({ generate: async () => { generations++; throw new Error('provider'); } }).run(options => session.run({}, options));
  assert.equal(receipt.entry.id, 'saved'); assert.match(receipt.generationError, /Entry saved/); assert.equal(generations, 1);
});
