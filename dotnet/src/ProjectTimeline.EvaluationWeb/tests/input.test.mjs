import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { inputPresentation, treeRoots } from '../Assets/input.mjs';
import { childPath, treeChildren, Expansion } from '../Assets/state.mjs';

for (const value of [undefined, null, '']) {
  test(`Input ${String(value)} has a blank body`, () => {
    assert.deepEqual(inputPresentation(value), { kind: 'blank' });
  });
}

// Literal input must stay text even when it resembles HTML or serialized JSON.
for (const value of ['plain text', 'line one\nline two', '<script>alert(1)</script>\n<img onerror=alert(2)>',
  '"quoted" \\ Unicode: café 日本語', '   ', 'null', '{"Text":"still plain text"}']) {
  test(`Input string remains literal text: ${JSON.stringify(value)}`, () => {
    assert.deepEqual(inputPresentation(value), { kind: 'text', text: value });
  });
}

for (const value of [0, false, true, 42, -1.25]) {
  test(`Input scalar ${value} is not blank`, () => {
    assert.deepEqual(inputPresentation(value), { kind: 'text', text: String(value) });
  });
}

// Tree presentation must preserve both the shape and identity of the original value.
for (const value of [{}, [], { Text: 'not a wrapper', Rating: 'source context', Explanation: '<img>',
  input: { nested: [false, 0] } }, ['text', { nested: null }]]) {
  test(`Input structured value remains native: ${JSON.stringify(value)}`, () => {
    const original = structuredClone(value);
    const result = inputPresentation(value);
    assert.equal(result.kind, 'tree');
    assert.equal(result.value, value);
    assert.deepEqual(result.value, original);
    assert.deepEqual(treeChildren(result.value), treeChildren(original));
  });
}

test('Input and Response roots and arbitrary nested keys cannot collide', () => {
  const paths = new Set([treeRoots.input, treeRoots.response]);
  assert.equal(paths.size, 2);
  for (const root of Object.values(treeRoots)) {
    for (const key of ['input', 'response', 'context', '0', 'a/b', 'a~b', '["context","input"]', '__proto__', '']) {
      const path = childPath(root, key, false);
      assert.equal(paths.has(path), false);
      paths.add(path);
    }
  }
  assert.notEqual(childPath(treeRoots.input, 0, true), childPath(treeRoots.input, '0', false));
});

test('Generic expansion remains shared within each context, independently of the other', () => {
  const expansion = new Expansion();
  for (const root of Object.values(treeRoots)) expansion.toggle(root);
  const inputItems = childPath(treeRoots.input, 'Items', false);
  const responseItems = childPath(treeRoots.response, 'Items', false);
  expansion.toggle(inputItems);
  assert.equal(expansion.isOpen(childPath(treeRoots.input, 'Items', false)), true);
  assert.equal(expansion.isOpen(responseItems), false);
  expansion.toggle(treeRoots.input);
  assert.equal(expansion.isOpen(treeRoots.input), false);
  assert.equal(expansion.isOpen(treeRoots.response), true);
  assert.equal(expansion.isOpen(inputItems), true);
});

test('App source uses safe text construction and namespaces both generic tree roots', async () => {
  // Structural guard only; actual DOM safety, focus and layout require browser verification.
  const app = await readFile(new URL('../Assets/app.mjs', import.meta.url), 'utf8');
  assert.doesNotMatch(app, /innerHTML|outerHTML|insertAdjacentHTML|document\.write/);
  assert.match(app, /node\.textContent = text/);
  assert.match(app, /element\('span', presentation\.text, 'tree-leaf'\)/);
  assert.match(app, /tree\(presentation\.value, treeRoots\.input, 'Input'\)/);
  assert.match(app, /tree\(entry\.response, treeRoots\.response, 'Response'\)/);
});
