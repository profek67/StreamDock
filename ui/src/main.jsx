import React, { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { ChevronDown, CircleAlert, Files, FolderOpen, Link2, ListFilter, MoreHorizontal, PanelRight,
  Plus, Search, Settings, X } from 'lucide-react';
import '@fontsource-variable/manrope';
import streamDockIcon from '../../browser/icon128.png';
import './style.css';
import { canCancel, canRemove, displayState, downloadUrl, engine, selectJobs, statusMatches } from './engine';
import { DownloadDialog, Modal, SettingsDialog, VerifyDialog } from './dialogs';
import { ActivityPanel, EmptyQueue, TransferDetails, TransferTable, actionFor, useEngineSnapshot, views } from './transfers';

const filters = [['all', 'All file types'], ['archives', 'Archives'], ['videos', 'Videos'],
  ['documents', 'Documents'], ['installers', 'Installers'], ['other', 'Other']];
const sorts = [['queue', 'Queue order'], ['newest', 'Newest first'], ['name', 'Name A–Z'], ['size', 'Largest first']];

function QueueMenu({ jobs, job, disabled, run, dialog }) {
  const [open, setOpen] = useState(false);
  const control = useRef(null);
  const menu = useRef(null);
  useEffect(() => {
    if (!open) return;
    function outside(event) { if (!control.current?.contains(event.target)) setOpen(false); }
    function escape(event) { if (event.key === 'Escape') { setOpen(false); control.current?.querySelector('button')?.focus(); } }
    document.addEventListener('pointerdown', outside);
    document.addEventListener('keydown', escape);
    menu.current?.querySelector('button:not(:disabled)')?.focus();
    return () => { document.removeEventListener('pointerdown', outside); document.removeEventListener('keydown', escape); };
  }, [open]);
  const action = job ? actionFor(job) : null;
  const items = [
    ['Pause all', jobs.some(item => ['Queued', 'Downloading'].includes(item.state)), () => run('pause_all')],
    ['Resume all', jobs.some(item => item.state === 'Paused') && !jobs.some(item => item.state === 'Pausing'), () => run('resume_all')],
    [action?.[0] ?? 'Transfer action', !!action?.[2], () => run(action[2], job.id)],
    ['Open folder', !!job?.folder, () => run('open_folder', job.id)],
    ['Move to top of queue', !!job && displayState(job) === 'Queued', () => run('prioritize', job.id)],
    ['Copy download link', !!job, () => run('copy_link', job.id)],
    ['Verify file…', job?.state === 'Completed' && !!job.final_path, () => dialog('verify', job)],
    ['Cancel download…', !!job && canCancel(job), () => dialog('cancel', job)],
    ['Remove from history…', !!job && canRemove(job), () => dialog('remove', job)],
  ];
  return <div className="queue-menu" ref={control}>
    <button type="button" className="button secondary queue-trigger" aria-label="Queue actions" aria-expanded={open}
      disabled={disabled} onClick={() => setOpen(value => !value)}><MoreHorizontal size={19} /><span>Queue actions</span></button>
    {open && !disabled && <div className="dropdown" ref={menu} aria-label="Queue actions">
      {items.map(([label, enabled, action], index) => <button type="button" key={label} disabled={!enabled}
        className={index === 2 ? 'menu-divider' : ''} onClick={() => { setOpen(false); action(); }}>{label}</button>)}
    </div>}
  </div>;
}

function ConfirmDialog({ type, job, close, confirm }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const cancel = type === 'cancel';
  return <Modal title={cancel ? 'Cancel download?' : 'Remove from history?'} description={job.filename} icon={CircleAlert} close={close} busy={busy}>
    <div className="modal-body"><p className="form-hint">{cancel ? 'Partial download data will be cleared. You can restart the download from the Canceled view.'
      : 'This removes the queue record. Any completed file stays on disk.'}</p>
      {error && <p className="form-error" role="alert">{error}</p>}</div>
    <footer className="modal-footer">
      <button className="button secondary" onClick={close} disabled={busy}>{cancel ? 'Keep download' : 'Keep record'}</button>
      <button className="button danger" disabled={busy} onClick={async () => {
        setBusy(true);
        setError('');
        try {
          if (await confirm(cancel ? 'cancel' : 'remove_history', job.id)) close();
          else setError('The action could not finish. Check the download’s status and try again.');
        }
        finally { setBusy(false); }
      }}>{busy ? 'Working…' : cancel ? 'Cancel download' : 'Remove record'}</button>
    </footer>
  </Modal>;
}

function App() {
  const [snapshot, offline, samples, refresh] = useEngineSnapshot(engine, true);
  const [status, setStatus] = useState('All downloads');
  const [type, setType] = useState('all');
  const [sort, setSort] = useState('queue');
  const [query, setQuery] = useState('');
  const [selection, setSelection] = useState(null);
  const [details, setDetails] = useState(false);
  const [folder, setFolder] = useState('');
  const [modal, setModal] = useState(null);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState(null);
  const [dragging, setDragging] = useState(false);
  const search = useRef(null);
  const dragDepth = useRef(0);
  const dismissed = useRef(null);
  const jobs = snapshot?.jobs ?? [];
  const connected = !!snapshot && !offline;
  const visible = selectJobs(jobs, status, type, query, sort);
  const selected = visible.find(job => job.id === selection);
  const refined = !!query.trim() || type !== 'all';

  useEffect(() => {
    engine('default_folder').then(path => setFolder(current => current || path)).catch(() => {});
  }, []);

  useEffect(() => {
    const link = snapshot?.inbox;
    if (!link) dismissed.current = null;
    else if (connected && !modal && link.id !== dismissed.current) setModal({ type: 'download', initial: link.url, browser: link });
  }, [snapshot?.inbox?.id, modal, connected]);

  useEffect(() => {
    if (!notice || notice.error) return;
    const timer = setTimeout(() => setNotice(null), 3600);
    return () => clearTimeout(timer);
  }, [notice]);

  useEffect(() => {
    function shortcuts(event) {
      if (event.defaultPrevented || modal || !(event.ctrlKey || event.metaKey)) return;
      const key = event.key.toLowerCase();
      if (key === 'f') { event.preventDefault(); search.current?.focus(); search.current?.select(); }
      if (key === 'n' && connected) { event.preventDefault(); openDownload(); }
      if (key === 'i' && (selected || visible.length)) {
        event.preventDefault();
        if (!selected) setSelection(visible[0].id);
        setDetails(value => !selected || !value);
      }
    }
    window.addEventListener('keydown', shortcuts);
    return () => window.removeEventListener('keydown', shortcuts);
  }, [connected, modal, selected, visible]);

  function openDownload(kind = 'download', text = '') {
    if (!connected || modal) return;
    setModal({ type: kind, initial: text });
  }

  function clearFilters() {
    setQuery('');
    setType('all');
  }

  function changeView(name) {
    setStatus(name);
    clearFilters();
  }

  function select(id) {
    setSelection(id);
    setDetails(true);
  }

  function close() {
    const link = modal?.browser;
    if (link) {
      dismissed.current = link.id;
      engine('dismiss', { id: link.id }).then(refresh).catch(problem => setNotice({ text: problem.message, error: true }));
    }
    setModal(null);
  }

  function queued(id, folder, message) {
    setFolder(folder.trim());
    changeView('All downloads');
    setSelection(id);
    setDetails(true);
    setNotice({ text: message });
    close();
    refresh();
  }

  async function run(action, id) {
    if (busy || !action) return false;
    setBusy(true);
    try {
      await engine(action, { id });
      if (action === 'copy_link') setNotice({ text: 'Download link copied.' });
      if (action === 'remove_history') setNotice({ text: 'Download removed from history.' });
      if (action === 'cancel') setNotice({ text: 'Download canceled.' });
      await refresh();
      return true;
    } catch (problem) {
      setNotice({ text: problem.message, error: true });
      return false;
    } finally { setBusy(false); }
  }

  function acceptsDrag(event) {
    return !modal && connected && event.dataTransfer.types.some(type => ['text/uri-list', 'text/plain'].includes(type));
  }

  function drop(event) {
    if (modal) return;
    event.preventDefault();
    dragDepth.current = 0;
    setDragging(false);
    if (!connected) return;
    const candidate = event.dataTransfer.getData('text/uri-list') || event.dataTransfer.getData('text/plain');
    const links = candidate.split(/\r?\n/).map(line => line.trim()).filter(line => line && !line.startsWith('#'));
    if (!links.some(downloadUrl)) { setNotice({ text: 'Drop a direct HTTP or HTTPS download link.', error: true }); return; }
    openDownload(links.length > 1 ? 'batch' : 'download', links.join('\n'));
  }

  return <div className="application" onDragEnter={event => {
    if (!acceptsDrag(event)) return;
    event.preventDefault();
    dragDepth.current += 1;
    setDragging(true);
  }} onDragOver={event => {
    if (modal) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = acceptsDrag(event) ? 'copy' : 'none';
  }} onDragLeave={() => {
    dragDepth.current = Math.max(0, dragDepth.current - 1);
    if (!dragDepth.current) setDragging(false);
  }} onDrop={drop}>
    <aside className="sidebar">
      <div className="brand"><img className="brand-mark" src={streamDockIcon} alt="" width="36" height="36" /><strong>StreamDock</strong></div>
      <nav aria-label="Download views">{views.map(([name, Icon]) =>
        <button type="button" key={name} title={name} aria-current={name === status ? 'page' : undefined} onClick={() => changeView(name)}>
          <Icon size={18} /><span>{name}</span><small>{snapshot ? jobs.filter(job => statusMatches(job, name)).length : '—'}</small>
        </button>)}</nav>
      <div className="sidebar-bottom">
        <button type="button" className="settings-button" disabled={!connected} title="Settings" onClick={() => setModal({ type: 'settings' })}>
          <Settings size={18} /><span>Settings</span></button>
        <div className={`engine-state ${connected ? 'online' : offline ? 'offline' : ''}`} role="status">
          <span />{connected ? 'Engine connected' : offline ? 'Engine offline' : 'Connecting'} </div>
      </div>
    </aside>
    <main className="workspace">
      <header className="workspace-header">
        <div><h1>{status === 'All downloads' ? 'Downloads' : status}</h1>
          <p>{status === 'Scheduled' ? 'Downloads queued for a future start.' : status === 'Completed' ? 'Find and open your finished files.' : 'Manage your queue and download history.'}</p></div>
        <div className="workspace-actions">
          <button className="button secondary" disabled={!connected} onClick={() => openDownload('batch')}><Files size={17} /><span>Batch links</span></button>
          <button className="button primary" title="New download (Ctrl+N)" disabled={!connected} onClick={() => openDownload()}><Plus size={20} /><span>New download</span></button>
        </div>
      </header>
      <ActivityPanel jobs={jobs} samples={samples} connected={connected} view={changeView} />
      {offline && snapshot && <div className="connection-error" role="status"><CircleAlert size={17} /><span>{offline}</span>
        <button className="text-button" onClick={refresh}>Reconnect</button></div>}
      <section className="queue" aria-label="Download queue">
        <div className="queue-head">
          <h2>{refined ? 'Search results' : status === 'All downloads' ? 'Transfer queue' : status}</h2>
          <span>{snapshot ? `${visible.length} ${visible.length === 1 ? 'download' : 'downloads'}` : 'Loading…'}</span>
        </div>
        <div className="toolbar">
          <div className="search-field"><Search size={17} />
            <input ref={search} type="search" aria-label="Search by file or source" placeholder="Search by file or source" value={query} onChange={event => setQuery(event.target.value)} />
            {!query && <kbd>Ctrl F</kbd>}{query && <button className="icon-button" type="button" title="Clear search" aria-label="Clear search"
              onClick={() => { setQuery(''); search.current?.focus(); }}><X size={14} /></button>}
          </div>
          <label className="select-field"><ListFilter size={16} /><span className="sr-only">File type</span>
            <select value={type} onChange={event => setType(event.target.value)}>{filters.map(([key, name]) => <option key={key} value={key}>{name}</option>)}</select><ChevronDown size={15} /></label>
          <label className="select-field sort-field"><span className="sr-only">Sort downloads</span>
            <select value={sort} onChange={event => setSort(event.target.value)}>{sorts.map(([key, name]) => <option key={key} value={key}>{name}</option>)}</select><ChevronDown size={15} /></label>
          <QueueMenu jobs={jobs} job={selected} run={run} dialog={(type, job) => setModal({ type, job })} disabled={!connected || busy} />
          <button className="button secondary detail-toggle" title="Transfer details (Ctrl+I)" aria-label="Toggle transfer details"
            aria-pressed={!!selected && details} disabled={!visible.length} onClick={() => {
              if (!selected) setSelection(visible[0]?.id);
              setDetails(value => !selected || !value);
            }}><PanelRight size={18} /></button>
        </div>
        <div className="queue-content">
          {visible.length ? <TransferTable jobs={visible} selected={selection} select={select} run={run} busy={busy || !connected} history={status === 'Completed'} />
            : <EmptyQueue loaded={!!snapshot} connected={connected} error={offline} total={jobs.length} refined={refined} status={status}
              reset={clearFilters} open={() => openDownload()} changeView={changeView} reconnect={refresh} />}
          {selected && details && <TransferDetails job={selected} close={() => setDetails(false)} run={run} busy={busy || !connected} />}
        </div>
        <footer className="queue-footer"><span>{snapshot ? `${visible.length} of ${jobs.length} downloads` : 'Connecting to StreamDock'}</span>
          {snapshot?.load_warnings > 0 && <span className="load-warning">{snapshot.load_warnings} saved records could not be restored</span>}
          <span className="drop-note"><Link2 size={15} /> Drop a link anywhere</span></footer>
      </section>
    </main>
    {dragging && <div className="drop-overlay"><div><Link2 size={30} /><strong>Drop to review download</strong><span>You can choose a destination before it starts.</span></div></div>}
    {notice && <div className={`toast ${notice.error ? 'toast-error' : ''}`} role={notice.error ? 'alert' : 'status'}>
      {notice.error && <CircleAlert size={18} />}<span>{notice.text}</span>
      <button className="icon-button" aria-label="Dismiss message" onClick={() => setNotice(null)}><X size={16} /></button></div>}
    {['download', 'batch'].includes(modal?.type) && <DownloadDialog key={modal.browser?.id ?? modal.type} kind={modal.type} initial={modal.initial}
      browserOffer={modal.browser} folder={folder} close={close} queued={queued}
      hasRules={Object.keys(snapshot?.settings?.category_folders ?? {}).length > 0} />}
    {modal?.type === 'settings' && <SettingsDialog original={snapshot.settings} connections={snapshot.connections}
      close={close} saved={() => { setNotice({ text: 'Settings saved.' }); close(); refresh(); }} />}
    {modal?.type === 'verify' && <VerifyDialog job={modal.job} close={close} />}
    {['cancel', 'remove'].includes(modal?.type) && <ConfirmDialog type={modal.type} job={modal.job} close={close} confirm={run} />}
  </div>;
}

createRoot(document.getElementById('root')).render(<App />);
