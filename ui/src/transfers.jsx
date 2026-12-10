import React, { useEffect, useRef, useState } from 'react';
import { Activity, Archive, ArrowDown, ArrowDownToLine, Check, CircleAlert, Clock3, ExternalLink, File, FileText, Film, FolderOpen,
  Link2, List, Package, Pause, Play, RotateCcw, X } from 'lucide-react';
import { bytes, displayState, duration, methodLabel, progress, timeLabel } from './engine';

export const views = [
  ['All downloads', List], ['In progress', ArrowDown], ['Scheduled', Clock3],
  ['Paused', Pause], ['Completed', Check], ['Failed', CircleAlert], ['Canceled', X],
];
export const viewHints = {
  'All downloads': 'Find everything you’ve added, from waiting downloads to finished files.',
  'In progress': 'See files downloading now and those waiting for a turn.',
  Scheduled: 'See files set to start at a time you chose.',
  Paused: 'Find downloads you can continue when you’re ready.',
  Completed: 'Open finished files or find their folders.',
  Failed: 'Select a file to see what went wrong or try again.',
  Canceled: 'Find stopped downloads you can restart from the beginning.',
};
export const actionHints = {
  'Open file': 'Open the finished file with its Windows app.',
  Pause: 'Put this download on hold and keep any saved progress.',
  Resume: 'Put this paused download back in the queue.',
  Retry: 'Try downloading this file again after an error.',
  Restart: 'Download this canceled file again from the beginning.',
};
const fileIcons = { archives: Archive, videos: Film, documents: FileText, installers: Package };
const stateIcons = {
  Downloading: ArrowDown, Completed: Check, Paused: Pause, Failed: CircleAlert, Scheduled: Clock3,
  Canceled: X, Queued: Clock3, Pausing: Pause, Canceling: X,
};

export function Status({ job }) {
  const state = displayState(job);
  const Icon = stateIcons[state] ?? Clock3;
  return <span className={`status ${state.toLowerCase()}`}><Icon size={13} />{state}</span>;
}

export function FileIcon({ job }) {
  const Icon = fileIcons[job.category] ?? File;
  return <span className={`file-icon ${job.category ?? 'other'}`}><Icon size={18} /></span>;
}

export function actionFor(job) {
  switch (job.state) {
    case 'Completed': return ['Open file', ExternalLink, 'open_file'];
    case 'Paused': return ['Resume', Play, 'resume'];
    case 'Failed': return ['Retry', RotateCcw, 'resume'];
    case 'Canceled': return ['Restart', RotateCcw, 'resume'];
    case 'Pausing':
    case 'Canceling': return [job.state + '…', Clock3, null];
    default: return ['Pause', Pause, 'pause'];
  }
}

export function ActivityPanel({ jobs, samples, connected, view }) {
  const active = jobs.filter(job => job.state === 'Downloading').length;
  const queued = jobs.filter(job => displayState(job) === 'Queued').length;
  const scheduled = jobs.filter(job => displayState(job) === 'Scheduled').length;
  const current = samples.at(-1);
  const peak = Math.max(1, ...samples);
  const points = samples.map((rate, i) => {
    const x = (i + 32 - samples.length) * 400 / 31;
    return [x, 82 - (rate / peak) * 69];
  });
  const line = points.map(([x,y]) => `${x},${y}`).join(' ');
  const latest = points.at(-1);
  const fill = points.length ? `${points[0][0]},82 ${line} 400,82` : '';
  return <section className="activity" aria-label="Transfer activity">
    <div className="activity-main">
      <div className="activity-title"><Activity size={17} /> Download speed</div>
      <div className="speed-value">{current != null && connected ? bytes(current) : '—'}<span>{current != null && connected ? '/s' : ''}</span></div>
      <span className="activity-note">{current > 0 && connected ? 'Combined transfer speed' : connected ? 'No transfers running' : 'Connecting to the download service'}</span>
    </div>
    <div className="chart" aria-label="Recent download speed" role="img">
      <svg viewBox="0 0 400 88" preserveAspectRatio="none" aria-hidden="true">
        <defs><linearGradient id="signal" x2="0%" y2="100%"><stop stopColor="#66ddc2" stopOpacity=".35" /><stop offset="1" stopColor="#82cfe3" stopOpacity="0" /></linearGradient></defs>
        <path className="chart-grid" d="M0 15H400M0 48H400M0 82H400M80 5V82M160 5V82M240 5V82M320 5V82" />
        {connected && <><polygon fill="url(#signal)" points={fill} /><polyline className="chart-line" points={line} />{current > 0 && latest && <circle className="chart-marker" cx={latest[0]} cy={latest[1]} r="3.5" />}</>}
      </svg>
      <span>Recent activity</span><span>Now</span>
    </div>
    <div className="activity-metrics">
      {[['In progress', 'Active', active], ['In progress', 'Queued', queued], ['Scheduled', 'Scheduled', scheduled]].map(([name, label, value]) =>
        <button type="button" className="metric" title={viewHints[name]} key={label} onClick={() => view(name)}>
          <span>{label}</span><strong>{connected ? value : '—'}</strong>
        </button>)}
    </div>
  </section>;
}

function Bar({ value, label }) {
  return <span className="bar" role="progressbar" aria-label={label} aria-valuenow={Math.floor(value)}
    aria-valuemin="0" aria-valuemax="100"><span style={{ width: `${value}%` }} /></span>;
}

function fileSummary(job) {
  const state = displayState(job);
  if (state === 'Completed') return job.folder || 'Ready to open';
  if (state === 'Failed') return job.error || 'The download stopped. Try again when ready.';
  if (state === 'Canceled') return 'Start again to save this file.';
  if (state === 'Paused') return 'On hold until you choose Resume.';
  if (state === 'Scheduled') return 'Starts ' + new Date(job.scheduled_at * 1000).toLocaleString();
  if (state === 'Queued') return 'Waiting for a download slot.';
  const eta = timeLabel(job);
  return [bytes(job.downloaded) + (job.total != null ? ' of ' + bytes(job.total) : ' received'),
    eta !== '—' ? eta + ' left' : null].filter(Boolean).join(' · ');
}

export function FileList({ jobs, select, run, busy }) {
  return <ul className="file-list">{jobs.map(job => {
    const [label, Icon, action] = actionFor(job);
    return <li className="file-card" key={job.id}>
      <FileIcon job={job}/>
      <div className="file-copy">
        <button className="file-name" title={'See details and more actions for ' + job.filename} onClick={() => select(job.id)}>{job.filename}</button>
        <div className="file-sub"><Status job={job}/><span title={fileSummary(job)}>{fileSummary(job)}</span></div>
        {job.state === 'Downloading' && job.total > 0 && <Bar value={progress(job)} label={job.filename + ' progress'}/>}
      </div>
      <div className="file-actions"><button className="file-command" disabled={busy || !action}
        title={actionHints[label] || 'Wait for this change to finish.'} onClick={() => run(action, job.id)}><Icon size={15}/>{label}</button>
        <button className="more-file" aria-label={'More options for ' + job.filename} title="See file details, location, and more actions." onClick={() => select(job.id)}>•••</button>
      </div>
    </li>;
  })}</ul>;
}

export function TransferDetails({ job, run, busy }) {
  const [label, Icon, action] = actionFor(job);
  const percent = progress(job);
  const complete = job.completed_at ?? job.history_saved_at;
  const parts = job.parts || [];
  const props = [
    ['Method', methodLabel(job)],
    ['Source', job.source_host],
    ['Speed', job.speed > 0 ? bytes(job.speed) + '/s' : null],
    ['Time remaining', job.state === 'Downloading' && timeLabel(job) !== '—' ? timeLabel(job) : null],
    ['Scheduled for', job.scheduled_at ? new Date(job.scheduled_at * 1000).toLocaleString() : null],
    [job.completed_at ? 'Finished' : 'History saved', complete ? new Date(complete * 1000).toLocaleString() : null],
    ['Time taken', job.elapsed_seconds != null ? duration(job.elapsed_seconds) : null],
    ['Destination', job.folder],
  ];
  return <div className="file-inspector">
    <div className="details-inner">
      <Status job={job} />
      <div className="details-progress"><div><span>{bytes(job.downloaded)}{job.total != null && ' of ' + bytes(job.total)}</span>
        <strong>{job.total != null || job.state === 'Completed' ? Math.floor(percent) + '%' : 'Size unknown'}</strong></div>
        {job.total != null || job.state === 'Completed' ? <Bar value={percent} label="Transfer progress" /> : <span className="bar unknown" />}</div>
      {job.error && <p className="form-error">{job.error}</p>}
      {job.fallback_reason && <p className="detail-note">{job.fallback_reason}</p>}
      {job.state === 'Downloading' && job.mode && <p className="detail-note"><Activity size={15} /> {job.mode}</p>}
      <dl className="file-facts">{props.filter(([, value]) => value).map(([title, value]) =>
        <div key={title}><dt>{title}</dt><dd title={value}>{value}</dd></div>)}</dl>
      {parts.length > 0 && <details className="parts"><summary>{parts.filter(([n, size]) => n >= size).length} of {parts.length} parts complete</summary>
        {parts.map(([n, size], i) => <div key={i}><span>Part {i + 1}</span><Bar value={size ? n / size * 100 : 0} label={`Part ${i + 1}`} /></div>)}</details>}
    </div>
    <footer><button className="button primary" title={actionHints[label] ?? "Wait for the current action to finish."} onClick={() => run(action, job.id)} disabled={!action || busy}><Icon size={16} />{label}</button>
      <button className="button secondary" title="Show this download’s folder in File Explorer." onClick={() => run('open_folder', job.id)} disabled={!job.folder || busy}><FolderOpen size={16} />Folder</button></footer>
  </div>;
}

export function EmptyQueue({ loaded, connected, error, total, refined, status, reset, open, changeView, reconnect }) {
  if (!loaded && !error) return <div className="skeleton" aria-label="Loading downloads">{[0, 1, 2].map(row => <span key={row} />)}</div>;
  const noJobs = !total && !refined && status === 'All downloads';
  const title = !connected ? 'Download service unavailable' : refined ? 'No matching downloads'
    : noJobs ? 'Your downloads will appear here' : status === 'In progress' ? 'No downloads in progress' : `No ${status.toLowerCase()} downloads`;
  const body = !connected ? error : refined ? 'Try a different search or clear your filters.'
    : noJobs ? 'Paste a file link above to get started.' : 'View all downloads to browse the rest of your queue.';
  return <div className="empty-queue">
    <div className="empty-icon"><ArrowDownToLine size={30} strokeWidth={1.7} /></div>
    <h3>{title}</h3><p>{body}</p>
    {!connected ? <button className="button secondary" title="Try connecting to the local download service again." onClick={reconnect}>Reconnect</button>
      : <button className={`button ${noJobs ? 'primary' : 'secondary'}`} title={refined ? "Remove the search and file type filters." : noJobs ? "Choose a link and a folder for your first download." : viewHints["All downloads"]} onClick={!connected ? reconnect : refined ? reset : noJobs ? open : () => changeView('All downloads')}>
        {noJobs && <Link2 size={16} />}{refined ? 'Clear filters' : noJobs ? 'Enter a link' : 'All downloads'}
      </button>}
  </div>;
}

export function useEngineSnapshot(request, enabled) {
  const [snapshot, setSnapshot] = useState(null);
  const [error, setError] = useState('');
  const [samples, setSamples] = useState([]);
  const lastSample = useRef(0);
  const inFlight = useRef(null);
  async function refresh() {
    if (!inFlight.current) {
      inFlight.current = request('snapshot').then(next => {
        setSnapshot(next);
        setError('');
        const now = Date.now();
        if (now - lastSample.current >= 700) {
          lastSample.current = now;
          const rate = next.jobs.reduce((sum, job) => sum + (job.state === 'Downloading' ? job.speed : 0), 0);
          setSamples(history => [...history.slice(-31), rate]);
        }
        return next;
      }).catch(problem => {
        setError(problem.message);
        return null;
      }).finally(() => { inFlight.current = null; });
    }
    return inFlight.current;
  }
  useEffect(() => {
    if (!enabled) return;
    refresh();
    const id = setInterval(refresh, 850);
    window.addEventListener('focus', refresh);
    return () => { clearInterval(id); window.removeEventListener('focus', refresh); };
  }, [enabled]);
  return [snapshot, error, samples, refresh];
}
