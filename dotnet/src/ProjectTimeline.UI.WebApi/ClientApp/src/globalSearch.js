import { normalizeTimelineSearch, createSearchRequestFence } from './timelineSearch.js';

const bytes = value => new TextEncoder().encode(value).length;
const limitMessage = 'Conversation context reached its limit. Reset the conversation to continue; no messages were truncated.';

/**
 * Serialize a question and complete user/assistant pairs without truncation.
 * History text and the serialized request have separate UTF-8 byte limits.
 * @throws {Error} If the question or history does not fit the request contract.
 */
export function conversationPayload(question, history) {
  if (typeof question !== 'string' || !question.trim() || question.length > 300)
    throw new Error('Enter a question of 1–300 characters.');
  if (!Array.isArray(history) || history.length > 20 || history.length % 2 !== 0) throw new Error(limitMessage);
  let contentBytes = 0;
  for (const [index, turn] of history.entries()) {
    if (!turn || Object.keys(turn).length !== 2 || !Object.hasOwn(turn, 'role') || !Object.hasOwn(turn, 'content') ||
        turn.role !== (index % 2 ? 'assistant' : 'user') || typeof turn.content !== 'string' ||
        !turn.content.trim() || turn.content.length > 4000) throw new Error(limitMessage);
    contentBytes += bytes(turn.content);
  }
  if (contentBytes > 32000) throw new Error(limitMessage);
  const body = JSON.stringify({ question: question.trim(), history });
  if (bytes(body) > 262144) throw new Error(limitMessage);
  return body;
}

/**
 * Own a conversation for one resolved timeline. Display turns separately from
 * reusable history: only a verified textual answer becomes assistant context.
 * Dispose on scope change or unmount to prevent stale responses from publishing.
 */
export function createConversationSession({ api, timelineId, onChange = () => {} }) {
  const fence = createSearchRequestFence();
  const initial = () => ({ history: [], turns: [], pending: false, error: '', historyBlocked: false });
  let state = initial();
  const snapshot = () => structuredClone(state);
  const publish = () => onChange(snapshot());
  return {
    snapshot,
    reset() { fence.cancel(); state = initial(); publish(); },
    cancel() { fence.cancel(); state = { ...state, pending: false, error: 'Search canceled. You can retry the question.' }; publish(); },
    dispose() { fence.cancel(); },
    async submit(question) {
      if (state.pending || state.historyBlocked) return false;
      let body;
      try { body = conversationPayload(question, state.history); }
      catch (error) { state = { ...state, error: error.message }; publish(); return false; }
      const controller = fence.begin();
      state = { ...state, pending: true, error: '' }; publish();
      try {
        const raw = await api(`/api/timelines/${encodeURIComponent(timelineId)}/entry-search`,
          { method: 'POST', body, signal: controller.signal });
        if (!fence.isCurrent(controller)) return false;
        const result = normalizeTimelineSearch(raw);
        const completed = { question: question.trim(), result };
        let history = state.history, historyBlocked = false;
        if (result.content) {
          const next = [...history, { role: 'user', content: completed.question }, { role: 'assistant', content: result.content }];
          try { conversationPayload('Next question', next); history = next; }
          catch { historyBlocked = true; }
        }
        // Empty/refused/withheld outcomes remain visible, but are not fabricated assistant turns.
        state = { ...state, turns: [...state.turns, completed], history, historyBlocked,
          pending: false, error: historyBlocked ? limitMessage : '' };
        publish(); return true;
      } catch {
        if (!fence.isCurrent(controller)) return false;
        state = { ...state, pending: false, error: 'A verified answer is unavailable. Retry the question or reset the conversation.' };
        publish(); return false;
      }
    }
  };
}
