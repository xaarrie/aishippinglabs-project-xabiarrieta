import React, { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { api } from './api.js';
import ProjectTimelineSetup from './ProjectTimelineSetup.jsx';
import TimelineSearchResults from './TimelineSearchResults.jsx';
import { sourceEntryHref } from './timelineSearch.js';
import { createConversationSession } from './globalSearch.js';

function Conversation({ projectId, timeline }) {
  const [session] = useState(() => createConversationSession({ api, timelineId: timeline.id, onChange: next => setState(next) }));
  const [state, setState] = useState(() => session.snapshot());
  const [question, setQuestion] = useState('');
  const lastQuestion = useRef(''), input = useRef(null);
  const questionId = useId(), hintId = useId();
  useLayoutEffect(() => () => session.dispose(), [session]);
  const submit = async value => {
    lastQuestion.current = value;
    if (await session.submit(value)) setQuestion('');
  };
  const reset = () => { session.reset(); setQuestion(''); lastQuestion.current = ''; input.current?.focus(); };
  return <section aria-label="Project conversation">
    <p className="muted">Timeline: {timeline.name}. Each question searches fresh accepted evidence. History stays in this screen only.</p>
    <div className="action-bar"><button className="secondary" type="button" onClick={reset}>Reset conversation</button>
      {state.pending && <button className="secondary" type="button" onClick={() => session.cancel()}>Cancel search</button>}</div>
    {!state.turns.length && <p className="muted">Ask about this project, then follow up using the completed conversation. The timeline sidebar search remains available separately.</p>}
    <ol aria-label="Conversation turns" className="conversation-turns">
      {state.turns.map((turn, index) => <li key={index} className="card">
        <h3>Question {index + 1}</h3><p className="entry-content">{turn.question}</p>
        <TimelineSearchResults result={turn.result} />
        {turn.result.citedFacts.length > 0 && <ul aria-label="Cited source entries">{turn.result.citedFacts.map(fact =>
          <li key={fact.id}><a href={sourceEntryHref(projectId, timeline.id, fact.entryId)}>Entry {fact.entryNumber}: {fact.claim}</a></li>)}</ul>}
        {turn.result.citedSourceContexts.length > 0 && <section aria-label="Cited source context">
          <h4>Source context — not fact proof</h4>
          {turn.result.citedSourceContexts.map(context => <article key={context.evidenceId}>
            <a href={sourceEntryHref(projectId, timeline.id, context.entryId)}>Entry {context.entryNumber}</a>
            <p className="entry-content">{context.text}</p>
            {context.truncated && <p className="muted">Source context is truncated.</p>}
          </article>)}
        </section>}
        {!turn.result.content && <p className="muted">No verified answer was added to conversation context. Rephrase your question.</p>}
      </li>)}
    </ol>
    {state.pending && <p role="status" className="request-feedback">Searching current accepted facts...</p>}
    {state.error && <p role="alert" className="request-feedback request-error">{state.error}</p>}
    {state.error && !state.historyBlocked && !state.pending && lastQuestion.current &&
      <button className="secondary" type="button" onClick={() => submit(lastQuestion.current)}>Retry question</button>}
    <form aria-label="Ask project question" onSubmit={event => { event.preventDefault(); void submit(question); }} aria-busy={state.pending}>
      <label htmlFor={questionId}>Question</label>
      <textarea ref={input} id={questionId} value={question} maxLength={300} rows={3}
        required disabled={state.pending || state.historyBlocked} aria-describedby={hintId} onChange={event => setQuestion(event.target.value)} />
      <p id={hintId} className="muted">{question.length}/300 characters · {state.history.length / 2} completed context turns. Use Reset if context reaches its limit.</p>
      <button className="primary" type="submit" disabled={state.pending || state.historyBlocked || !question.trim()}>Ask question</button>
    </form>
  </section>;
}

export default function GlobalSearch() {
  const [projects, setProjects] = useState([]), [projectId, setProjectId] = useState('');
  const [status, setStatus] = useState('loading'), [revision, setRevision] = useState(0);
  const selectId = useId();
  useEffect(() => {
    const controller = new AbortController(); let active = true;
    setStatus('loading');
    api('/api/projects', { signal: controller.signal }).then(value => {
      if (!active || controller.signal.aborted) return;
      if (!Array.isArray(value) || value.some(p => !p || typeof p.id !== 'string' || typeof p.name !== 'string')) throw new Error('Invalid projects');
      setProjects(value); setStatus('ready');
    }).catch(() => { if (active && !controller.signal.aborted) setStatus('error'); });
    return () => { active = false; controller.abort(); };
  }, [revision]);
  return <section className="card global-search" aria-labelledby="global-search-title">
    <h1 id="global-search-title">Project conversation</h1>
    <p>Choose a project and ask text questions about its accepted facts. Changing project clears and cancels the conversation.</p>
    {status === 'loading' && <p role="status">Loading projects...</p>}
    {status === 'error' && <><p role="alert">Projects could not be loaded.</p><button className="secondary" type="button" onClick={() => setRevision(v => v + 1)}>Retry projects</button></>}
    {status === 'ready' && <>
      <label htmlFor={selectId}>Project</label>
      <select id={selectId} value={projectId} onChange={event => setProjectId(event.target.value)}>
        <option value="">Select a project</option>{projects.map(project => <option key={project.id} value={project.id}>{project.code ? `${project.code}: ` : ''}{project.name}</option>)}
      </select>
      {!projects.length && <p role="status">No accessible projects are available.</p>}
      {projectId && <ProjectTimelineSetup key={projectId} projectId={projectId}>{timeline =>
        <Conversation key={`${projectId}:${timeline.id}`} projectId={projectId} timeline={timeline} />}</ProjectTimelineSetup>}
    </>}
  </section>;
}
