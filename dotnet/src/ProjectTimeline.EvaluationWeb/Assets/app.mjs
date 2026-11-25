import { pairRows, filterRows, metrics, childPath, treeChildren, Expansion, AutosaveQueue } from './state.mjs';
import { inputPresentation, treeRoots } from './input.mjs';

const byId = id => document.getElementById(id);
const ui = Object.fromEntries(['selector-controls', 'directory-path', 'directory-current', 'directory-items',
  'parent-directory', 'selected-file', 'status', 'retry', 'reload', 'discard', 'retained-drafts', 'draft-text',
  'filters', 'category-filter', 'scenario-filter', 'number-filter', 'metrics', 'rows'].map(id => [id, byId(id)]));
let token = '', selected = '', entries = [], queue = null, loading = false, parent = null, notice = null;
const expansion = new Expansion();
// Preserve initially open roots without changing generic expansion state semantics.
for (const path of Object.values(treeRoots)) expansion.toggle(path);
const treeNodes = new Map();

// Treat all content read from the evaluation file as display text, not markup.
function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

// Reads use the local API directly; annotation POSTs carry the current antiforgery token.
async function api(path, body) {
  const response = await fetch(path, {
    method: body ? 'POST' : 'GET', credentials: 'same-origin', cache: 'no-store', redirect: 'error',
    headers: body ? { 'Content-Type': 'application/json', 'X-Evaluation-CSRF': token } : {},
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(20000)
  });
  const result = await response.json();
  if (!response.ok) throw Object.assign(new Error(result.error || `HTTP ${response.status}`), { status: response.status });
  return result;
}

// Derive controls and feedback from the same loading, save, and error state.
function renderStatus() {
  const error = (notice?.error ? notice : null) || queue?.error;
  ui.status.dataset.error = String(Boolean(error));
  ui.status.textContent = loading ? 'Loading local file information…' : error ? error.message : queue?.busy
    ? 'Unsaved annotations — autosaving… File switching is disabled until all edits are saved.'
    : notice?.message || (selected ? `Saved — ${selected}. All annotations are persisted.` : 'Ready. Select an existing JSONL file.');
  ui['selector-controls'].disabled = loading || Boolean(queue?.busy) || !token;
  ui['parent-directory'].disabled = parent === null;
  ui.filters.disabled = !selected || loading;
  ui.reload.disabled = !selected || loading || Boolean(queue?.saving);
  ui.retry.hidden = !queue?.error;
  ui.retry.disabled = loading || Boolean(queue?.saving) || queue?.error?.status === 409;
  ui.discard.hidden = !queue?.busy || !queue?.error;
  ui.discard.disabled = loading || Boolean(queue?.saving);
  ui['retained-drafts'].hidden = !queue?.error;
  ui['draft-text'].textContent = queue?.error ? JSON.stringify(queue.drafts, null, 2) : '';
  for (const control of ui.rows.querySelectorAll('[data-editable]')) control.disabled = loading;
}

function showError(error) {
  notice = { error: true, message: error.message || String(error) };
  renderStatus();
}

// Wait for a clean queue before navigating to a different directory or file.
async function browse(path) {
  if (queue?.busy || loading) return;
  loading = true;
  notice = null;
  renderStatus();
  try {
    const listing = await api('/api/directory?path=' + encodeURIComponent(path));
    parent = listing.parent;
    ui['directory-path'].value = listing.path;
    ui['directory-current'].textContent = 'Directory: /' + listing.path;
    ui['directory-items'].replaceChildren();
    for (const [items, directory] of [[listing.directories, true], [listing.files, false]]) {
      for (const item of items) {
        const button = element('button', (directory ? 'Directory: ' : 'Open: ') + item.name);
        button.type = 'button';
        button.dataset[directory ? 'directory' : 'file'] = item.path;
        button.addEventListener('click', () => directory ? browse(item.path) : loadFile(item.path));
        const li = element('li');
        li.append(button);
        ui['directory-items'].append(li);
      }
    }
    if (!listing.directories.length && !listing.files.length) ui['directory-items'].append(element('li', 'No subdirectories or JSONL files here.'));
  } catch (error) { showError(error); }
  finally { loading = false; renderStatus(); }
}

async function loadFile(path) {
  if (queue?.busy || loading) return;
  loading = true;
  notice = null;
  renderStatus();
  try {
    const snapshot = await api('/api/snapshot?file=' + encodeURIComponent(path));
    selected = path;
    entries = snapshot.entries;
    // Each selected file starts a new queue with the version returned by its snapshot.
    queue = new AutosaveQueue({ file: path, version: snapshot.version,
      send: body => api('/api/annotations', body), onChange: renderStatus });
    ui['selected-file'].textContent = selected;
    populateFilters(true);
    renderRows();
  } catch (error) { showError(error); }
  finally { loading = false; renderStatus(); }
}

// On reload, retain a filter only if the refreshed entries still offer that value.
function populateFilters(reset = false) {
  for (const [id, property, title] of [['category-filter', 'category', 'All categories'], ['scenario-filter', 'scenarioType', 'All scenario types']]) {
    const old = reset ? '' : ui[id].value;
    ui[id].replaceChildren(new Option(title, ''));
    for (const value of [...new Set(entries.map(entry => entry[property]))].sort()) {
      if (value !== '') ui[id].append(new Option(value, value));
    }
    ui[id].value = [...ui[id].options].some(option => option.value === old) ? old : '';
  }
  if (reset) ui['number-filter'].value = '';
}

function visibleRows() {
  return filterRows(pairRows(entries), { category: ui['category-filter'].value,
    scenarioType: ui['scenario-filter'].value, number: ui['number-filter'].value });
}

function renderMetrics(rows = visibleRows()) {
  const value = metrics(rows);
  const percent = number => number === null ? 'n/a' : `${(number * 100).toFixed(1)}%`;
  ui.metrics.textContent = `Accuracy: ${percent(value.accuracy)} · Precision (Bad): ${percent(value.precision)} · Recall: ${percent(value.recall)} · Paired ratings: ${value.pairCount} · Rows: ${rows.length}`;
}

function renderRows() {
  treeNodes.clear();
  const rows = visibleRows();
  ui.rows.replaceChildren();
  for (const row of rows) {
    const section = element('section', undefined, 'paired-row');
    section.dataset.number = String(row.number);
    section.append(element('h2', `Number ${row.number}`, 'row-title'));
    const cards = element('div', undefined, 'cards');
    for (const [entry, judge] of [[row.human, 'Human'], [row.llm, 'LLM']]) {
      if (entry) cards.append(card(entry));
      else {
        // Retain the grid cell without inventing a card/annotation for an absent judge.
        const empty = element('div', undefined, 'empty-side');
        empty.setAttribute('aria-label', `No ${judge} entry for Number ${row.number}`);
        cards.append(empty);
      }
    }
    section.append(cards);
    ui.rows.append(section);
  }
  if (!rows.length) ui.rows.append(element('p', 'No rows match the filters.'));
  renderMetrics(rows);
  renderStatus();
}

function card(entry) {
  const article = element('article', undefined, 'card');
  article.dataset.judge = entry.judgeType;
  article.setAttribute('aria-label', `${entry.judgeType} Number ${entry.number}`);
  article.append(element('h3', `${entry.judgeType} — Number ${entry.number}`));
  const metadata = element('dl', undefined, 'metadata');
  for (const [label, value] of [['Question', entry.question], ['Category', entry.category], ['ScenarioType', entry.scenarioType],
    ['JudgeType', entry.judgeType], ['Date (UTC)', entry.date]]) {
    metadata.append(element('dt', label), element('dd', value));
  }
  article.append(metadata);
  const annotations = element('div', undefined, 'annotations');
  const prefix = `${entry.judgeType.toLowerCase()}-${entry.number}`;
  for (const field of ['rating', 'correction']) {
    const label = element('label', field === 'rating' ? 'Rating' : 'Correction');
    label.htmlFor = `${prefix}-${field}`;
    const select = element('select');
    select.id = label.htmlFor;
    select.dataset.field = field;
    select.append(new Option('Not rated', ''), new Option('Good', 'Good'), new Option('Bad', 'Bad'));
    select.value = entry[field] || '';
    const editable = field === 'rating' ? entry.judgeType === 'Human' : entry.judgeType === 'LLM';
    select.disabled = !editable;
    if (editable) {
      select.dataset.editable = 'true';
      select.addEventListener('change', () => { entry[field] = select.value || null; changed(entry); });
    }
    annotations.append(label, select);
  }
  const label = element('label', 'Explanation', 'explanation-label');
  label.htmlFor = `${prefix}-explanation`;
  const text = element('textarea');
  text.id = label.htmlFor;
  text.value = entry.explanation;
  text.dataset.editable = 'true';
  text.addEventListener('input', () => { entry.explanation = text.value; changed(entry); });
  annotations.append(label, text);
  article.append(annotations, element('h4', 'Input (read-only)'));
  const input = element('div', undefined, 'tree input-context');
  input.dataset.context = 'input';
  // Choose blank, literal text, or a structured tree using the original input type.
  const presentation = inputPresentation(entry.input);
  if (presentation.kind === 'tree') input.append(tree(presentation.value, treeRoots.input, 'Input'));
  else if (presentation.kind === 'text') input.append(element('span', presentation.text, 'tree-leaf'));
  article.append(input, element('h4', 'Response (read-only)'));
  const response = element('div', undefined, 'tree');
  response.dataset.context = 'response';
  response.append(tree(entry.response, treeRoots.response, 'Response'));
  article.append(response);
  return article;
}

function changed(entry) {
  notice = null;
  const annotation = { number: entry.number, judgeType: entry.judgeType, explanation: entry.explanation };
  if (entry.judgeType === 'Human') annotation.rating = entry.rating;
  else annotation.correction = entry.correction;
  // Each queued edit carries the complete writable annotation for this judge.
  queue.enqueue(annotation);
  // Do not reconstruct cards on acknowledgments or input: focus, selection and unsaved text stay put.
  renderMetrics();
}

function tree(value, path, label) {
  const node = element('div', undefined, 'tree-node');
  if (value === null || typeof value !== 'object') {
    node.append(element('span', `${label}: ${JSON.stringify(value)}`, 'tree-leaf'));
    return node;
  }
  const button = element('button');
  button.type = 'button';
  button.dataset.path = path;
  const children = element('div', undefined, 'tree-children');
  let built = false;
  const apply = () => {
    const open = expansion.isOpen(path);
    button.setAttribute('aria-expanded', String(open));
    button.textContent = `${open ? '−' : '+'} ${label}: ${Array.isArray(value) ? `Array(${value.length})` : `Object(${Object.keys(value).length})`}`;
    children.hidden = !open;
    // Build descendants only on first expansion to avoid rendering hidden trees eagerly.
    if (open && !built) {
      built = true;
      for (const child of treeChildren(value)) children.append(tree(child.value, childPath(path, child.key, Array.isArray(value)), String(child.key)));
      if (!children.childElementCount) children.append(element('span', Array.isArray(value) ? '[]' : '{}'));
    }
  };
  if (!treeNodes.has(path)) treeNodes.set(path, new Set());
  treeNodes.get(path).add(apply);
  button.addEventListener('click', () => {
    expansion.toggle(path);
    // Apply the shared expansion state to every mounted copy of the same structural path.
    for (const update of treeNodes.get(path)) update();
  });
  node.append(button, children);
  apply();
  return node;
}

async function reloadLatest(discard = false) {
  if (!selected || loading || queue?.saving) return;
  if (discard && !window.confirm('Discard all retained unsaved annotations and load the file from disk?')) return;
  const editor = document.activeElement?.matches('[data-editable]') ? document.activeElement : null;
  loading = true;
  notice = null;
  renderStatus();
  try {
    // Let the queue reconcile drafts and publish the new version before rebuilding cards.
    const reloaded = await queue.reloadLatest(
      () => api('/api/snapshot?file=' + encodeURIComponent(selected)),
      snapshot => { entries = snapshot.entries; }, { discard });
    if (!reloaded) return;
    populateFilters();
    renderRows();
  } catch (error) { showError(error); }
  finally {
    loading = false;
    renderStatus();
    // Replacing cards after GET must not steal an editor's caret. Respect deliberate focus
    // changes made during loading; save acknowledgments never replace cards at all.
    if (editor && (document.activeElement === document.body || document.activeElement === editor)) {
      const replacement = byId(editor.id);
      replacement?.focus({ preventScroll: true });
      if (replacement?.tagName === 'TEXTAREA') {
        replacement.setSelectionRange(editor.selectionStart, editor.selectionEnd, editor.selectionDirection);
      }
    }
  }
}

byId('browse-form').addEventListener('submit', event => { event.preventDefault(); void browse(ui['directory-path'].value); });
ui['parent-directory'].addEventListener('click', () => { if (parent !== null) void browse(parent); });
for (const id of ['category-filter', 'scenario-filter', 'number-filter']) ui[id].addEventListener('input', renderRows);
ui.reload.addEventListener('click', () => { void reloadLatest(); });
ui.discard.addEventListener('click', () => { void reloadLatest(true); });
// Retry with a fresh session token; a version conflict must be resolved by reloading first.
ui.retry.addEventListener('click', async () => {
  if (loading || queue?.saving || queue?.error?.status === 409) return;
  loading = true;
  renderStatus();
  try {
    token = (await api('/api/session')).token;
    notice = null;
    await queue.retry();
  } catch (error) { showError(error); }
  finally { loading = false; renderStatus(); }
});
window.addEventListener('beforeunload', event => {
  if (queue?.busy) { event.preventDefault(); event.returnValue = ''; }
});

async function start() {
  renderStatus();
  try { token = (await api('/api/session')).token; await browse(''); }
  catch (error) { showError(error); }
}
void start();
