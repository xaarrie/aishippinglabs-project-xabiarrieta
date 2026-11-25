// A context component cannot collide with the generic tree's property/index components.
// Keep both roots namespaced, while sharing each path across Numbers and judges.
export const treeRoots = Object.freeze({
  input: JSON.stringify([['context', 'input']]),
  response: JSON.stringify([['context', 'response']])
});

// Preserve strings as literal input and keep arrays and objects available for tree traversal.
export function inputPresentation(value) {
  if (value === undefined || value === null || value === '') return { kind: 'blank' };
  if (typeof value === 'object') return { kind: 'tree', value };
  return { kind: 'text', text: typeof value === 'string' ? value : String(value) };
}
