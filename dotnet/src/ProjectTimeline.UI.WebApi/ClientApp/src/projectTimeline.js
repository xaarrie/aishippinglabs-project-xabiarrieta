/**
 * Create a resolver that returns either a canonical timeline ID or an explicit
 * selection requirement with validated candidates. Pass a timeline ID only after
 * the user makes a selection.
 *
 * This call reads the expected 409 candidate payload directly because the shared
 * API wrapper does not expose raw error bodies. Other errors use bounded messages.
 */
export function createProjectTimelineResolver({ fetch: request = globalThis.fetch,
  getToken = () => globalThis.localStorage?.getItem('projectTimelineToken') } = {}) {
  return async (projectId, { timelineId, signal } = {}) => {
    signal?.throwIfAborted();
    const token = getToken();
    let response, body;
    try {
      response = await request(`/api/projects/${encodeURIComponent(projectId)}/timeline/resolve`, {
        method: 'POST', signal,
        headers: { 'content-type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) },
        body: JSON.stringify(timelineId === undefined ? {} : { timelineId })
      });
      body = await response.json().catch(() => null);
    } catch {
      signal?.throwIfAborted();
      throw new Error('Timeline setup is unavailable. Please retry.');
    }
    signal?.throwIfAborted(); // Fence even transports that ignore cancellation.
    const text = value => typeof value === 'string' && value.trim().length > 0;
    const invalid = () => new Error('Invalid timeline setup response. Please retry.');
    if (response.ok) {
      if (body?.projectId !== projectId || !text(body?.timelineId)) throw invalid();
      return { status: 'resolved', projectId, timelineId: body.timelineId };
    }
    if (response.status === 409 && body?.error === 'timeline_selection_required') {
      const candidates = body.candidates;
      if (!Array.isArray(candidates) || candidates.length < 2
        || candidates.some(item => !item || !['id', 'code', 'name'].every(key => text(item[key])))
        || new Set(candidates.map(item => item.id)).size !== candidates.length) throw invalid();
      return { status: 'selection-required', projectId,
        candidates: candidates.map(({ id, code, name }) => ({ id, code, name })) };
    }
    const messages = {
      '401:authentication_required': 'Sign in again to open this project timeline.',
      '403:project_access_denied': 'You do not have access to this project timeline.',
      '403:project_write_required': 'Project write access is required to set up the timeline. Ask a project contributor or administrator to complete setup.',
      '400:invalid_timeline_selection': 'The timeline selection is invalid. Retry setup to refresh the available choices.',
      '409:timeline_already_resolved': 'A project timeline is already selected. Retry to open the current timeline.',
      '409:timeline_resolution_conflict': 'The project timeline changed during setup. Retry to resolve it again.'
    };
    const message = messages[`${response.status}:${body?.error}`];
    const error = new Error(message || 'Timeline setup is unavailable. Please retry.');
    error.status = response.status;
    if (message) error.code = body.error;
    throw error;
  };
}
