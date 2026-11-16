import React, { useEffect, useId, useRef, useState } from 'react';
import { api } from './api.js';
import { createProjectTimelineResolver } from './projectTimeline.js';

const resolveTimeline = createProjectTimelineResolver();
const initial = projectId => ({ projectId, status: 'loading', timeline: null, candidates: [], error: '' });

// T4 reuse: useProjectTimeline(projectId) owns canonical resolution + verified metadata.
// Returns status (loading/selection-required/resolved/error/cancelled), timeline,
// candidates, error, select(id), retry(), cancel(). Scope changes and unmount abort
// both requests and fence late responses. Retry always resolves afresh without a selection.
export function useProjectTimeline(projectId) {
  const [state, setState] = useState(() => initial(projectId));
  const [revision, setRevision] = useState(0);
  const requestedSelection = useRef(null);
  const current = useRef(null);
  const locked = useRef(true);
  useEffect(() => {
    const controller = new AbortController();
    let active = true;
    current.current = controller; locked.current = true;
    // Consume explicit choices once; returning to a previous project resolves afresh.
    const timelineId = requestedSelection.current?.projectId === projectId ? requestedSelection.current.timelineId : undefined;
    requestedSelection.current = null;
    setState(initial(projectId));
    const load = async () => {
      try {
        const result = await resolveTimeline(projectId, {
          timelineId,
          signal: controller.signal
        });
        let timeline = null;
        if (result.status === 'resolved') {
          timeline = await api(`/api/timelines/${encodeURIComponent(result.timelineId)}`, { signal: controller.signal });
          if (timeline?.id !== result.timelineId || timeline?.projectId !== projectId) {
            throw new Error('The timeline does not belong to this project. Retry timeline setup.');
          }
        }
        if (active && !controller.signal.aborted) setState({ ...initial(projectId), ...result, timeline });
      } catch (error) {
        if (active && !controller.signal.aborted) setState({ ...initial(projectId), status: 'error', error: error.message });
      } finally {
        if (active && !controller.signal.aborted) locked.current = false;
      }
    };
    load();
    return () => { active = false; controller.abort(); };
  }, [projectId, revision]);
  const visible = state.projectId === projectId ? state : initial(projectId);
  const begin = timelineId => {
    if (locked.current || visible.status === 'loading') return;
    if (timelineId !== undefined && (visible.status !== 'selection-required'
      || !visible.candidates.some(item => item.id === timelineId))) return;
    locked.current = true;
    setState(initial(projectId));
    requestedSelection.current = { projectId, timelineId };
    setRevision(value => value + 1);
  };
  const cancel = () => {
    current.current?.abort(); locked.current = false;
    setState({ ...initial(projectId), status: 'cancelled' });
  };
  return { ...visible, select: begin, retry: () => begin(), cancel };
}

// Shared setup UI: children(timeline) is rendered only after canonical resolution.
// Mount with key={projectId}; choices are never preselected or retained across projects.
export default function ProjectTimelineSetup({ projectId, children }) {
  const resolution = useProjectTimeline(projectId);
  const [selected, setSelected] = useState('');
  const choiceId = useId(), hintId = useId();
  useEffect(() => setSelected(''), [projectId, resolution.status]);
  if (resolution.status === 'resolved') return children(resolution.timeline);
  return <section aria-label="Project timeline setup" aria-busy={resolution.status === 'loading'}>
    {resolution.status === 'loading' && <><p className="request-feedback" role="status">Resolving project timeline...</p><button className="secondary" type="button" onClick={resolution.cancel}>Cancel timeline setup</button></>}
    {resolution.status === 'selection-required' && <form aria-label="Set up project timeline" onSubmit={event => {
      event.preventDefault(); if (selected) resolution.select(selected);
    }}>
      <p id={hintId} className="muted">This project has multiple legacy timelines. Choose its project timeline once. Other timelines and their saved data will be retained.</p>
      <label htmlFor={choiceId}>Project timeline<select id={choiceId} required value={selected} aria-describedby={hintId} onChange={event => setSelected(event.target.value)}>
        <option value="">Select a timeline</option>
        {resolution.candidates.map(item => <option key={item.id} value={item.id}>{item.code}: {item.name}</option>)}
      </select></label>
      <div className="action-bar"><button className="primary" type="submit" disabled={!selected}>Use selected timeline</button><button className="secondary" type="button" onClick={resolution.cancel}>Cancel timeline setup</button></div>
    </form>}
    {resolution.status === 'error' && <p className="request-feedback request-error" role="alert">{resolution.error}</p>}
    {resolution.status === 'cancelled' && <p className="request-feedback" role="status">Timeline setup canceled. Any completed setup is retained; retry to check the current timeline.</p>}
    {['error', 'cancelled'].includes(resolution.status) && <button className="secondary" type="button" onClick={resolution.retry}>Retry timeline setup</button>}
  </section>;
}
