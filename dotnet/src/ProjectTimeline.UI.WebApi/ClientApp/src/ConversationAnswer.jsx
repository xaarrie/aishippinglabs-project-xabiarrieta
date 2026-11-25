import React, { useId, useRef, useState } from 'react';
import TimelineSearchResults from './TimelineSearchResults.jsx';
import './conversationAnswer.css';

/**
 * Split the normalized search result into a summary and execution details.
 * Both panels stay mounted; arrow keys and Home/End move focus with selection.
 */
export default function ConversationAnswer({ result }) {
  const [tab, setTab] = useState(0);
  const id = useId();
  const buttons = useRef([]);
  const labels = ['Summary', 'Execution details'];
  const navigate = event => {
    const next = event.key === 'Home' ? 0 : event.key === 'End' ? 1
      : ['ArrowLeft', 'ArrowRight'].includes(event.key) ? 1 - tab : null;
    if (next === null) return;
    event.preventDefault(); setTab(next); buttons.current[next]?.focus();
  };
  return <div className="conversation-answer">
    <div role="tablist" aria-label="Agent response" className="answer-tabs" onKeyDown={navigate}>
      {labels.map((label, index) => <button key={label} type="button" role="tab" className="secondary"
        ref={element => { buttons.current[index] = element; }} id={`${id}-tab-${index}`}
        aria-selected={tab === index} aria-controls={`${id}-panel-${index}`} tabIndex={tab === index ? 0 : -1}
        onClick={() => setTab(index)}>{label}</button>)}
    </div>
    <section role="tabpanel" id={`${id}-panel-0`} aria-labelledby={`${id}-tab-0`} hidden={tab !== 0} tabIndex={0}>
      <p className="request-feedback">{result.outcomeMessage}</p>
      {result.content ? <p className="entry-content">{result.content}</p>
        : <p role="status">{result.emptyMessage || 'No verified answer. Rephrase your question.'}</p>}
      {result.warnings.length > 0 && <ul>{result.warnings.map((warning, index) => <li key={index}>{warning}</li>)}</ul>}
    </section>
    <section role="tabpanel" id={`${id}-panel-1`} aria-labelledby={`${id}-tab-1`} hidden={tab !== 1} tabIndex={0}>
      <TimelineSearchResults result={{ ...result, content: null }} />
    </section>
  </div>;
}
