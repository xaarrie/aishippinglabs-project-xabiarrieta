// Keep the in-memory bearer token in sync with the value used to restore a session.
let token = localStorage.getItem("projectTimelineToken");

/** Remove the bearer token from memory and local storage. */
export function clearToken() {
  token = null;
  localStorage.removeItem("projectTimelineToken");
}

/** Store the bearer token for subsequent requests and page reloads. */
export function setToken(value) {
  token = value;
  localStorage.setItem("projectTimelineToken", value);
}

/** Fetch an authenticated attachment and hand its blob to the browser download UI. */
export async function download(path, fileName) {
  const response = await fetch(path, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!response.ok) throw new Error(`Download failed (${response.status})`);
  const link = document.createElement("a");
  link.href = URL.createObjectURL(await response.blob());
  link.download = fileName;
  link.click();
  URL.revokeObjectURL(link.href);
}

/**
 * Send an API request using the session token. Callers serialize JSON bodies;
 * for FormData, the browser supplies the multipart boundary.
 * @returns {Promise<*>} The parsed response body, or null for HTTP 204.
 * @throws {Error} On HTTP failure, with a status and allowlisted problem details when available.
 */
export async function api(path, options = {}) {
  const headers = {
    ...(options.body instanceof FormData ? {} : { "content-type": "application/json" }),
    ...(token ? { Authorization: `Bearer ${token}` } : {}),
    ...(options.headers || {})
  };
  const response = await fetch(path, { ...options, headers });
  if (!response.ok) {
    const body = await response.json().catch(() => ({}));
    // Never copy arbitrary error/provider text into UI messages or retain raw
    // response objects. Known entry-review codes have server-owned diagnostics.
    const code = body?.code;
    const knownFailure = response.status === 502 && ['entry_review_failed', 'entry_review_audit_failed'].includes(code);
    const changed = response.status === 409 && code === 'entry_review_source_changed';
    const researchMessages = {
      '400:InvalidQuestion': 'Enter a searchable question of 1–300 characters.',
      '409:EvidenceChanged': 'Fact evidence changed. Refresh the timeline and search again.',
      '409:StorageUnavailable': 'Fact search storage is unavailable. Retry later; contact an administrator if this continues.',
      '504:ResearchDeadlineExceeded': 'Fact research timed out. Try a narrower question or retry later.',
      '499:RequestCanceled': 'Fact research was canceled. Submit the search again when ready.',
      '502:InvalidResearchAnswer': 'A verified fact answer is unavailable. Retry later or try a narrower question.'
    };
    // Match both status and code; no provider/body text becomes a trusted UI message.
    const researchMessage = typeof code === 'string' ? researchMessages[`${response.status}:${code}`] : undefined;
    const error = new Error(researchMessage
      ? `${researchMessage} (HTTP ${response.status} · ${code})`
      : `Request failed (${response.status})`);
    error.status = response.status;
    if (researchMessage) error.problem = { code };
    if (knownFailure || changed) {
      const problem = { code };
      const stages = ['initialization', 'agent_invocation', 'result_validation', 'audit_initialization', 'audit_invocation', 'audit_result_validation', 'unknown'];
      const categories = ['initialization_failed', 'invalid_result', 'provider_authentication', 'provider_rate_limited', 'provider_timeout', 'provider_unavailable', 'provider_http_error', 'provider_transport', 'agent_canceled', 'unknown'];
      if (knownFailure) {
        if (stages.includes(body.stage)) problem.stage = body.stage;
        if (categories.includes(body.category)) problem.category = body.category;
        if (typeof body.traceId === 'string' && /^[A-Za-z0-9][A-Za-z0-9:._-]{0,127}$/.test(body.traceId)) problem.traceId = body.traceId;
      }
      error.problem = problem;
      // Reconstruct safe details rather than trusting arbitrary title/detail/error
      // strings, even when a response claims a recognized failure code.
      error.message = changed ? 'The source changed. Review the current source before auditing again.'
        : `${code === 'entry_review_failed' ? 'Entry review' : 'Entry audit'} could not be completed.${problem.stage ? ` Stage: ${problem.stage}.` : ''}${problem.category ? ` Category: ${problem.category}.` : ''}${problem.traceId ? ` Diagnostic reference: ${problem.traceId}.` : ''} Contact an administrator if this continues.`;
    }
    throw error;
  }
  return response.status === 204 ? null : response.json();
}
