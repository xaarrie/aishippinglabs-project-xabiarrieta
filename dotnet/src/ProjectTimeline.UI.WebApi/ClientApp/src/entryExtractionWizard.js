import { clarificationActions, normalizeClarifications } from './entryClarifications.js';
import { currentCandidateContinuation, currentFactGeneration, factGenerationMatchesSource, factReviewActions, savedFactSource } from './factReview.js';

/** Keep ordinary Tab and Shift+Tab inside the dialog without intercepting browser shortcuts. */
export function handleExtractionWizardTab(event) {
  if (event.key !== 'Tab' || event.ctrlKey || event.altKey || event.metaKey || event.defaultPrevented) return;
  const dialog = event.currentTarget, document = dialog.ownerDocument;
  const controls = [...dialog.querySelectorAll('button, input, select, textarea, a[href], summary, [tabindex], [contenteditable="true"]')]
    .filter(node => node.tabIndex >= 0 && !node.matches(':disabled') && !node.closest('[hidden], [inert]')
      && node.getClientRects().length > 0 && !['hidden', 'collapse'].includes(document.defaultView.getComputedStyle(node).visibility))
    .sort((a, b) => (a.tabIndex || Infinity) - (b.tabIndex || Infinity));
  const first = controls[0], last = controls.at(-1), active = document.activeElement;
  if (!controls.length || !controls.includes(active) || active === (event.shiftKey ? first : last)) {
    event.preventDefault();
    (event.shiftKey ? last ?? dialog : first ?? dialog).focus();
  }
}

const validAnswer = value => typeof value === 'string' && value.trim().length > 0 && value.length <= 4000;
const bound = view => !!(savedFactSource(view.facts, view.entryId) && !view.facts.refreshRequired
  && view.state && !view.state.refreshRequired && view.state.generationId === view.facts.generationId);
/** Expose write actions only when the relevant server views and local permissions agree. */
export function extractionWizardActions(view, canWrite = false) {
  const options = { canWrite, busy: view.busy || view.loading, conflict: view.conflict };
  const facts = factReviewActions(view.facts, options);
  const answers = clarificationActions(view, canWrite && bound(view) && view.facts.canEdit === true
    && view.facts.lifecycleState === 'AwaitingClarification');
  return { ...facts, answer: answers.answer,
    saveAndContinue: !!(bound(view) && !view.busy && !view.loading && !view.conflict
      && canWrite && view.facts.canEdit === true && view.facts.lifecycleState === 'AwaitingClarification'
      && (answers.resume || view.state.current.some(row => answers.answer(row) && validAnswer(view.drafts[row.id])))),
    discardUnsupported: !!(bound(view) && facts.edit && canWrite && !view.busy && !view.loading && !view.conflict
      && view.facts.canDiscardUnsupported === true && currentCandidateContinuation(view.facts)),
    continue: !!(bound(view) && facts.reconcile) };
}

// The confirmation shown to the user is valid only for this exact evidence snapshot.
const continuationKey = facts => JSON.stringify([facts?.source, facts?.generationId, facts?.lifecycleState,
  facts?.canEdit, facts?.canDiscardUnsupported, facts?.refreshRequired, facts?.extractionFeedback]);

/**
 * Coordinate fact and clarification reads, drafts, and explicit writes for one entry.
 * Opening or refreshing only reads. Closing hides the dialog without aborting its
 * work; disposal fences responses when the entry is no longer mounted.
 */
export function createExtractionWizardSession(clients, { entryId, onChange = () => {}, onFacts = () => {}, onActiveChange = () => {} }) {
  let view = { entryId, facts: null, state: null, drafts: {}, open: false, busy: false, loading: false,
    conflict: false, error: '', message: '', discardConfirmation: null };
  const lifetime = new AbortController(), options = { signal: lifetime.signal };
  let canWrite = false, externallyWriting = false, permissionVersion = 0, disposed = false, reading = null, readVersion = 0;
  let explicitRefresh = false, unpublishedFacts = false, parentEvidence = null;
  const update = patch => { if (!disposed) { view = { ...view, ...patch }; onChange(view); } };
  const validateFacts = value => {
    if (!savedFactSource(value, entryId) || typeof value.lifecycleState !== 'string'
      || !['canEdit', 'canGenerate', 'canRegenerate', 'refreshRequired'].every(key => typeof value[key] === 'boolean')) throw new Error('Invalid fact evidence');
    return value;
  };
  const publishFacts = () => {
    if (disposed || view.busy || !unpublishedFacts) return;
    unpublishedFacts = false; onFacts(view.facts);
  };
  const applyFacts = value => {
    validateFacts(value); update({ facts: value }); unpublishedFacts = true; publishFacts();
  };
  const read = async () => {
    const version = ++readVersion, permission = permissionVersion;
    // Sibling reconciliation/acceptance changes the same source permissions.
    // Fence both values and failures across that epoch, without aborting transport.
    const current = () => !disposed && version === readVersion && permission === permissionVersion && !externallyWriting;
    try {
      const [facts, response] = await Promise.all([clients.facts.read(entryId, options), clients.clarifications.read(entryId, options)]);
      if (!current()) return false;
      const state = normalizeClarifications(response, entryId);
      validateFacts(facts);
      if (!state) throw new Error('Invalid clarification evidence');
      applyFacts(facts); update({ state });
      if (!bound(view)) throw new Error('Source or generation evidence changed.');
      return true;
    } catch (error) { if (current()) throw error; return false; }
  };
  const fail = () => update({ conflict: true, message: '', error: 'The request failed or its outcome is uncertain. Drafts retained. Refresh server state and inspect before explicitly retrying. No write will be replayed.' });
  const refresh = async (explicit = false) => {
    if (disposed || view.busy) return;
    update({ discardConfirmation: null });
    explicitRefresh ||= explicit;
    if (reading) return reading;
    update({ loading: true });
    reading = (async () => {
      try { if (await read() && explicitRefresh) update({ conflict: false, error: '', message: '' }); }
      catch { fail(); }
      finally { reading = null; explicitRefresh = false; update({ loading: false }); }
    })();
    return reading;
  };
  const transact = async (operation, expectedFacts = view.facts) => {
    if (disposed || view.busy || view.loading || view.conflict || !canWrite) return;
    const permission = permissionVersion;
    const transaction = { fingerprint: savedFactSource(expectedFacts, entryId)?.fingerprint, generationId: expectedFacts?.generationId };
    transaction.confirm = () => {
      if (disposed || !canWrite || permission !== permissionVersion
        || savedFactSource(view.facts, entryId)?.fingerprint !== transaction.fingerprint || view.facts?.refreshRequired) throw new Error('Source or permission changed');
    };
    update({ busy: true, error: '', message: '', discardConfirmation: null }); onActiveChange(true);
    try { await operation(transaction); }
    catch { fail(); }
    finally {
      // Reconcile even uncertain outcomes by reading, never by replaying writes.
      if (!disposed) {
        try { const recovered = await read(); transaction.settled?.(recovered); } catch { fail(); }
        update({ busy: false }); publishFacts(); onActiveChange(false);
      }
    }
  };
  const saveAnswer = async (id, confirm, generationId) => {
    confirm();
    const row = view.state?.current.find(item => item.id === id), answer = view.drafts[id];
    // Ignore the transaction's own busy bit, but retain all source/readiness fences.
    if (!extractionWizardActions({ ...view, busy: false }, canWrite).answer(row) || !validAnswer(answer)) throw new Error('Answer is not writable');
    const response = normalizeClarifications(await clients.clarifications.answer(entryId, id, generationId, answer, options), entryId);
    confirm();
    if (!response || response.refreshRequired || response.generationId !== generationId
      || response.current.find(item => item.id === id)?.answer !== answer) throw new Error('Unconfirmed save');
    const drafts = { ...view.drafts }; delete drafts[id];
    update({ state: response, drafts, message: 'Answers saved. No model run was requested.' });
  };
  const receiveGeneration = (value, { confirm, generationId, fingerprint }) => {
    confirm(); validateFacts(value);
    if (!value.generationId || value.generationId === generationId || value.source.fingerprint !== fingerprint
      || value.refreshRequired) throw new Error('Unconfirmed generation');
    applyFacts(value); update({ message: 'Extraction response received. Inspect saved results; nothing has been accepted.' });
  };
  return {
    snapshot: () => view,
    permissions(value, externalWrite = false, observedFacts) {
      const evidence = observedFacts ? continuationKey(observedFacts) : null;
      if (canWrite !== (value === true) || externallyWriting !== externalWrite
        || (evidence !== null && parentEvidence !== null && evidence !== parentEvidence)) {
        permissionVersion++;
        // Called during React render: invalidate synchronously without emitting a state update.
        view = { ...view, discardConfirmation: null };
      }
      if (evidence !== null) parentEvidence = evidence;
      canWrite = value === true; externallyWriting = externalWrite;
    },
    draft(id, answer) { if (!view.busy) update({ drafts: { ...view.drafts, [id]: answer } }); },
    async open() { update({ open: true }); await refresh(); },
    close() { update({ open: false, discardConfirmation: null }); },
    refresh,
    requestDiscard() {
      if (disposed || !view.open || !extractionWizardActions(view, canWrite).discardUnsupported) return;
      const summary = currentCandidateContinuation(view.facts);
      update({ discardConfirmation: Object.freeze({ generationId: view.facts.generationId,
        unsupportedCount: summary.unsupported.length, keptCount: summary.kept.length,
        key: continuationKey(view.facts), permission: permissionVersion }) });
    },
    cancelDiscard() { update({ discardConfirmation: null }); },
    async discardUnsupported() {
      const confirmation = view.discardConfirmation;
      if (!confirmation || disposed || !view.open || confirmation.permission !== permissionVersion
        || confirmation.key !== continuationKey(view.facts) || !extractionWizardActions(view, canWrite).discardUnsupported) return;
      // Consume the displayed immutable confirmation before any await, sharing the ordinary write mutex.
      await transact(async transaction => {
        await read(); transaction.confirm();
        if (confirmation.key !== continuationKey(view.facts)
          || !extractionWizardActions({ ...view, busy: false }, canWrite).discardUnsupported) throw new Error('Feedback changed');
        const receipt = await clients.facts.discardUnsupported(entryId, confirmation.generationId, options);
        transaction.confirm(); validateFacts(receipt);
        const matchesRetained = value => {
          const additions = currentFactGeneration(value)?.additions;
          return value?.source?.fingerprint === transaction.fingerprint
            && value.lifecycleState === (confirmation.keptCount ? 'Pending' : 'Empty')
            && factGenerationMatchesSource(value) && Array.isArray(additions) && additions.length === confirmation.keptCount;
        };
        if (!receipt.generationId || receipt.generationId === confirmation.generationId || !matchesRetained(receipt)) throw new Error('Unconfirmed continuation');
        // Never publish a receipt over a later generation. The final GET is authoritative.
        transaction.settled = recovered => {
          transaction.confirm();
          if (recovered && view.facts.generationId === receipt.generationId && matchesRetained(view.facts)) {
            update({ message: confirmation.keptCount
              ? `${confirmation.keptCount} candidates kept pending review. No model run or acceptance was requested.`
              : '0 candidates kept. Empty generation saved; no facts activated.' });
          } else if (recovered) update({ message: 'Server state refreshed. Inspect the current generation; this discard outcome was not confirmed.' });
        };
      });
    },
    async start(kind, expectedFacts = view.facts) {
      update({ open: true });
      // Lock before the first GET, including double clicks before React renders.
      if (!['generate', 'regenerate'].includes(kind) || disposed || view.busy || view.loading || view.conflict || !canWrite) return;
      await transact(async transaction => {
        await read();
        if (transaction.fingerprint === undefined) {
          transaction.fingerprint = view.facts.source.fingerprint;
          transaction.generationId = view.facts.generationId;
        }
        transaction.confirm();
        if (view.facts.generationId !== transaction.generationId) throw new Error('Generation changed');
        const actions = extractionWizardActions({ ...view, busy: false }, canWrite);
        if (!actions[kind]) return;
        // A fresh read can reveal a different saved revision: never act on that silently.
        const value = kind === 'generate' ? await clients.facts.generate(entryId, options)
          : await clients.facts.regenerate(entryId, transaction.generationId, options);
        receiveGeneration(value, transaction);
      }, expectedFacts);
    },
    async save(id) {
      if (!extractionWizardActions(view, canWrite).answer(view.state?.current.find(row => row.id === id))) return;
      await transact(({ confirm, generationId }) => saveAnswer(id, confirm, generationId));
    },
    async saveAndContinue() {
      if (!extractionWizardActions(view, canWrite).saveAndContinue) return;
      await transact(async transaction => {
        const pending = view.state.current.filter(row => row.answer === null && validAnswer(view.drafts[row.id]));
        for (const row of pending) await saveAnswer(row.id, transaction.confirm, transaction.generationId);
        await read(); transaction.confirm();
        if (view.facts.generationId !== transaction.generationId || !bound(view)) throw new Error('Generation changed');
        const actions = clarificationActions({ ...view, busy: false }, canWrite && view.facts.canEdit === true);
        if (!actions.resume || view.facts.lifecycleState !== 'AwaitingClarification') return;
        update({ message: 'Extraction requested. Waiting for the server; nothing has been accepted.' });
        receiveGeneration(await clients.clarifications.resume(entryId, transaction.generationId, options), transaction);
      });
    },
    dispose() { disposed = true; readVersion++; lifetime.abort(); onActiveChange(false); }
  };
}
