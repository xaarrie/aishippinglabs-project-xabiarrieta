// Pair the judges by entry number without fabricating a missing side.
export function pairRows(entries) {
  const rows = new Map();
  for (const entry of entries) {
    if (!rows.has(entry.number)) rows.set(entry.number, { number: entry.number, human: null, llm: null });
    rows.get(entry.number)[entry.judgeType === 'Human' ? 'human' : 'llm'] = entry;
  }
  return [...rows.values()].sort((a, b) => a.number - b.number);
}

// Keep the full row if either judge matches all the metadata filters.
export function filterRows(rows, { category = '', scenarioType = '', number = '' } = {}) {
  return rows.filter(row => (!number || String(row.number) === number.trim()) &&
    [row.human, row.llm].some(entry => entry &&
      (!category || entry.category === category) && (!scenarioType || entry.scenarioType === scenarioType)));
}

// Measure agreement against Human ratings with Bad as positive; never substitute corrections.
export function metrics(rows) {
  let tp = 0, tn = 0, fp = 0, fn = 0;
  for (const { human, llm } of rows) {
    if (!human?.rating || !llm?.rating) continue;
    if (human.rating === 'Bad') {
      if (llm.rating === 'Bad') tp++; else fn++;
    } else {
      if (llm.rating === 'Bad') fp++; else tn++;
    }
  }
  const pairCount = tp + tn + fp + fn;
  const divide = (numerator, denominator) => denominator ? numerator / denominator : null;
  return { pairCount, accuracy: divide(tp + tn, pairCount), precision: divide(tp, tp + fp), recall: divide(tp, tp + fn) };
}

// Typed path components distinguish an object's numeric property from an array index, and escape
// arbitrary keys without delimiter collisions. No Number or judge is part of the shared path.
export function childPath(parent, key, array) {
  return JSON.stringify([...JSON.parse(parent), [array ? 'index' : 'property', key]]);
}

// An array uses numeric keys, whereas an object's numeric-looking keys stay strings.
export function treeChildren(value) {
  if (value === null || typeof value !== 'object') return [];
  return Object.keys(value).map(key => ({ key: Array.isArray(value) ? Number(key) : key, value: value[key] }));
}

// Store open paths independently of rendered cards so expansion survives a rerender.
export class Expansion {
  #open = new Set(['[]']);
  isOpen(path) { return this.#open.has(path); }
  toggle(path) {
    if (this.#open.has(path)) this.#open.delete(path); else this.#open.add(path);
    return this.isOpen(path);
  }
}

// Coalesce edits per annotation and send one request at a time against the current file version.
export class AutosaveQueue {
  #pending = new Map();
  #running = null;
  #reloading = false;
  #timer;
  #version;
  #options;
  error = null;

  // Wrap browser timers to preserve their global receiver and allow deterministic test timers.
  constructor({ file, version, send, onChange = () => {}, delay = 450,
    schedule = (callback, ms) => globalThis.setTimeout(callback, ms),
    cancel = handle => globalThis.clearTimeout(handle) }) {
    this.#version = version;
    this.#options = { file, send, onChange, delay, schedule, cancel };
  }

  get busy() { return this.#pending.size > 0 || this.#running !== null || this.#reloading; }
  get saving() { return this.#running !== null; }
  get reloading() { return this.#reloading; }
  get drafts() { return [...this.#pending.values()].map(edit => ({ ...edit })); }

  // Keep only the latest draft for this judge and restart the debounce when saving is allowed.
  enqueue(edit) {
    this.#pending.set(`${edit.number}:${edit.judgeType}`, { ...edit });
    this.#cancelTimer();
    if (!this.error && !this.#running && !this.#reloading) {
      this.#timer = this.#options.schedule(() => { this.#timer = undefined; void this.flush(); }, this.#options.delay);
    }
    this.#notify();
  }

  flush() {
    this.#cancelTimer();
    if (this.#reloading) return Promise.resolve(false);
    if (this.#running) return this.#running;
    if (this.error) return Promise.resolve(false);
    if (!this.#pending.size) return Promise.resolve(true);
    // drain starts synchronously up to its first await; all later flush calls reuse this promise.
    this.#running = this.#drain().finally(() => { this.#running = null; this.#notify(); });
    this.#notify();
    return this.#running;
  }

  async #drain() {
    try {
      while (this.#pending.size) {
        const [key, sent] = this.#pending.entries().next().value;
        const snapshot = await this.#options.send({ ...sent, file: this.#options.file, version: this.#version });
        this.#version = snapshot.version;
        // Acknowledgment never removes text typed while the request was in flight.
        if (this.#pending.get(key) === sent) this.#pending.delete(key);
        this.#notify();
      }
      return true;
    } catch (error) {
      this.error = error;
      this.#notify();
      return false;
    }
  }

  retry() {
    if (this.#reloading) return Promise.resolve(false);
    this.error = null;
    return this.flush();
  }

  // Adopt an already known version without allowing the timer to send retained drafts.
  reload(version) {
    if (this.#running || this.#reloading) throw new Error('Wait for the active save or reload before reloading.');
    this.#cancelTimer();
    this.#rebase(version);
    this.#notify();
  }

  async reloadLatest(read, install, { discard = false } = {}) {
    // Own the whole GET lifecycle, not just its completion. No POST can start after this point.
    if (this.#running || this.#reloading) return false;
    this.#cancelTimer();
    this.#reloading = true;
    const discarded = discard ? new Map(this.#pending) : new Map();
    this.#notify();
    try {
      const snapshot = await read();
      // Discard only the confirmed revisions, never input received while GET was in flight.
      const retained = new Map([...this.#pending].filter(([key, draft]) => discarded.get(key) !== draft));
      const entries = snapshot.entries.map(entry => {
        const draft = retained.get(`${entry.number}:${entry.judgeType}`);
        return draft ? { ...entry, ...draft } : entry;
      });
      // The app's synchronous installer assigns entries only. Publish version/drafts in the
      // same turn, with no status notification or rendering between these assignments.
      install({ ...snapshot, entries });
      this.#pending = retained;
      this.#rebase(snapshot.version);
      return true;
    } catch (error) {
      // Preserve conflict protection; a failed GET must not unlock retry or restart autosave.
      this.error ||= error;
      throw error;
    } finally {
      this.#reloading = false;
      this.#notify();
    }
  }

  #rebase(version) {
    this.#version = version;
    // Rebase is deliberately paused, not an automatic overwrite of externally edited annotations.
    this.error = this.#pending.size ? Object.assign(new Error('Latest file loaded. Review retained drafts, then Retry to apply them.'), { status: 'review' }) : null;
  }

  #cancelTimer() {
    if (this.#timer !== undefined) this.#options.cancel(this.#timer);
    this.#timer = undefined;
  }

  #notify() {
    this.#options.onChange({ busy: this.busy, saving: this.saving, reloading: this.reloading, error: this.error, drafts: this.drafts });
  }
}
