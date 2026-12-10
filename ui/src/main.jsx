import React, { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Activity, ArrowDownToLine, ArrowRight, CircleAlert, CircleHelp, Files, Link2, ListFilter, MoreHorizontal,
  Search, Settings, X } from 'lucide-react';
import '@fontsource-variable/manrope';
import streamDockIcon from '../../browser/icon128.png';
import './style.css';
import './library.css';
import { canCancel, canRemove, displayState, downloadUrl, engine, selectJobs, statusMatches } from './engine';
import { DownloadDialog, Modal, SettingsDialog, VerifyDialog } from './dialogs';
import { ActivityPanel, EmptyQueue, TransferDetails, FileList, viewHints, useEngineSnapshot, views } from './transfers';

const filters = [['all', 'All file types'], ['archives', 'Archives'], ['videos', 'Videos'],
  ['documents', 'Documents'], ['installers', 'Installers'], ['other', 'Other']];
const sorts = [['queue', 'Queue order'], ['newest', 'Newest first'], ['name', 'Name A–Z'], ['size', 'Largest first']];

function QueueMenu({ jobs, disabled, run }) {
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
  const items = [
    ['Pause all', jobs.some(item => ['Queued', 'Downloading'].includes(item.state)), () => run('pause_all'), 'Pause all waiting and running downloads.'],
    ['Resume all', jobs.some(item => item.state === 'Paused') && !jobs.some(item => item.state === 'Pausing'), () => run('resume_all'), 'Put all paused files back in the queue.'],
  ];
  return <div className="queue-menu" ref={control}>
    <button type="button" className="button secondary queue-trigger" title="Pause or resume downloads together." aria-label="Queue actions" aria-expanded={open}
      disabled={disabled} onClick={() => setOpen(value => !value)}><MoreHorizontal size={19} /><span>Manage all</span></button>
    {open && !disabled && <div className="dropdown" ref={menu} aria-label="Queue actions">
      {items.map(([label, enabled, action, hint]) => <button type="button" key={label} title={hint} disabled={!enabled}
        onClick={() => { setOpen(false); action(); }}>{label}</button>)}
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
      <button className="button secondary" title="Go back and keep this entry as it is." onClick={close} disabled={busy}>{cancel ? 'Keep download' : 'Keep record'}</button>
      <button className="button danger" title={cancel ? "Stop this download and discard its partial data." : "Clear this entry from history and keep the finished file."} disabled={busy} onClick={async () => {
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
  const [linkText, setLinkText] = useState('');
  const [filtersOpen, setFiltersOpen] = useState(false);
  const linkField = useRef(null);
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
      if (details && selected && event.key.toLowerCase() !== 'i') return;
      const key = event.key.toLowerCase();
      if (key === 'f') { event.preventDefault(); search.current?.focus(); search.current?.select(); }
      if (key === 'n' && connected) { event.preventDefault(); openDownload(); }
      if (key === 'i' && (selected || visible.length)) {
        event.preventDefault();
        if (!selected) setSelection(visible[0].id);
        setDetails(value => !selected || !value);
      }
    }
    function pasteLinks(event) {
      if (!connected || modal || (details && selected) || event.defaultPrevented ||
          event.target.closest?.('input, textarea, [contenteditable="true"]')) return;
      const lines = (event.clipboardData?.getData('text/plain') || '').trim().split(/\r?\n/).filter(line => line.trim());
      if (!lines.some(downloadUrl)) return;
      event.preventDefault();
      openDownload(lines.length > 1 ? 'batch' : 'download', lines.join('\n'));
    }
    window.addEventListener('paste', pasteLinks);
    window.addEventListener('keydown', shortcuts);
    return () => {
      window.removeEventListener('keydown', shortcuts);
      window.removeEventListener('paste', pasteLinks);
    };
  }, [connected, modal, details, selected, visible]);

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
    setLinkText('');
    setFolder(folder.trim());
    changeView('All downloads');
    setSelection(id);
    setDetails(false);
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
    return !modal && !(details && selected) && connected && event.dataTransfer.types.some(type => ['text/uri-list', 'text/plain'].includes(type));
  }

  function drop(event) {
    if (modal || (details && selected)) return;
    event.preventDefault();
    dragDepth.current = 0;
    setDragging(false);
    if (!connected) return;
    const candidate = event.dataTransfer.getData('text/uri-list') || event.dataTransfer.getData('text/plain');
    const links = candidate.split(/\r?\n/).map(line => line.trim()).filter(line => line && !line.startsWith('#'));
    if (!links.some(downloadUrl)) { setNotice({ text: 'Drop a direct HTTP or HTTPS download link.', error: true }); return; }
    openDownload(links.length > 1 ? 'batch' : 'download', links.join('\n'));
  }

  return <div className="library-app" onDragEnter={event => {
    if (!acceptsDrag(event)) return;
    event.preventDefault();
    dragDepth.current += 1;
    setDragging(true);
  }} onDragOver={event => {
    if (modal || (details && selected)) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = acceptsDrag(event) ? 'copy' : 'none';
  }} onDragLeave={() => {
    dragDepth.current = Math.max(0, dragDepth.current - 1);
    if (!dragDepth.current) setDragging(false);
  }} onDrop={drop}>
    <header className="masthead"><div className="mast-inner">
      <div className="wordmark"><img src={streamDockIcon} alt="" />StreamDock</div>
      <div className="mast-tools">
        <button title="See live download speed and files waiting to start." onClick={() => setModal({ type: 'activity' })}><Activity size={17}/>Activity</button>
        <button title="Choose download folders and speed limits." disabled={!connected} onClick={() => setModal({ type: 'settings' })}><Settings size={17}/>Settings</button>
        <button title="Read the download guide and learn how files are saved." onClick={() => setModal({ type: 'help' })}><CircleHelp size={17}/>Help</button>
      </div>
    </div></header>
    <main className="library-page">
      <section className="composer" aria-labelledby="composer-title">
        <div className="composer-main"><h1 id="composer-title">Download a file</h1>
          <p>Paste a file link, then choose where to save it.</p>
          <form className="link-entry" onSubmit={event => { event.preventDefault(); openDownload('download', linkText.trim()); }}>
            <Link2 size={20}/><input ref={linkField} aria-label="File link" type="url" required placeholder="Paste your download link here" value={linkText}
              onChange={event => setLinkText(event.target.value)} onPaste={event => {
                const text = event.clipboardData.getData('text/plain').trim();
                if (connected && text.split(/\r?\n/).length > 1) { event.preventDefault(); openDownload('batch', text); }
              }}/>
            <button className="review-button" title="Review this link and choose a save folder before starting." disabled={!connected}>Review link <ArrowRight size={16}/></button>
          </form>
          <button className="batch-link" title="Paste several links and review them together." disabled={!connected} onClick={() => openDownload('batch')}><Files size={15}/>Add multiple links</button>
        </div>
        <div className="paper-stack" aria-hidden="true"><div/><div/><div><ArrowDownToLine size={52} strokeWidth={1.6}/><i/><i/></div></div>
      </section>
      {offline && <div className="connection-error" role="status"><CircleAlert size={17}/>{offline}<button className="text-button" title="Try connecting again." onClick={refresh}>Reconnect</button></div>}
      <section className="library" aria-label="Download library">
        <header className="library-heading"><h2>My downloads</h2>
          {jobs.length > 0 && <QueueMenu jobs={jobs} run={run} disabled={!connected || busy}/>}
        </header>
        <div className="library-tools">
          <nav className="view-tabs" aria-label="Download views">
            {[['All downloads','All files'],['In progress','In progress'],['Completed','Finished']].map(([name,label]) =>
              <button key={name} title={viewHints[name]} aria-pressed={status === name} onClick={() => changeView(name)}>{label}
                {snapshot && <small>{jobs.filter(job => statusMatches(job,name)).length}</small>}</button>)}
          </nav>
          <div className="find-tools"><label className="find-file"><Search size={16}/><input ref={search} type="search" placeholder="Find a file" aria-label="Find a file by name or website" value={query} onChange={event => setQuery(event.target.value)}/></label>
            <button className="filter-toggle" title="Filter by status or file type, or change the file order." aria-expanded={filtersOpen} onClick={() => setFiltersOpen(!filtersOpen)}><ListFilter size={16}/>Filters</button>
          </div>
        </div>
        {filtersOpen && <div className="filter-shelf">
          <label>Status<select value={status} onChange={event => setStatus(event.target.value)}>{views.map(([name]) => <option key={name}>{name}</option>)}</select></label>
          <label>File type<select value={type} onChange={event => setType(event.target.value)}>{filters.map(([key,name]) => <option key={key} value={key}>{name}</option>)}</select></label>
          <label>Order<select value={sort} onChange={event => setSort(event.target.value)}>{sorts.map(([key,name]) => <option key={key} value={key}>{name}</option>)}</select></label>
        </div>}
        {!filtersOpen && (type !== 'all' || !['All downloads','In progress','Completed'].includes(status)) && <button className="filter-summary" title="Change the current filters." onClick={() => setFiltersOpen(true)}>{status} / {filters.find(([key]) => key === type)?.[1]}</button>}
        {visible.length ? <FileList jobs={visible} select={select} run={run} busy={busy || !connected}/>
          : <EmptyQueue loaded={!!snapshot} connected={connected} error={offline} total={jobs.length} refined={refined} status={status}
              reset={clearFilters} open={() => { linkField.current?.focus(); linkField.current?.scrollIntoView({block:'center'}); }} changeView={changeView} reconnect={refresh}/>}
        {snapshot?.load_warnings > 0 && <p className="load-warning">{snapshot.load_warnings} saved records could not be restored</p>}
      </section>
    </main>
    {selected && details && !modal && <Modal title="File details" description={selected.filename} icon={Files} close={() => setDetails(false)}>
      <TransferDetails job={selected} run={run} busy={busy || !connected}/>
      <div className="file-options">
        <button title="Copy the original web address." disabled={!connected || busy} onClick={() => run('copy_link', selected.id)}>Copy link</button>
        {displayState(selected) === 'Queued' && <button title="Start this file before other waiting files." disabled={!connected || busy} onClick={() => run('prioritize', selected.id)}>Download next</button>}
        {selected.state === 'Completed' && selected.final_path && <button title="Compare this file with its publisher’s fingerprint." disabled={!connected || busy} onClick={() => setModal({ type: 'verify', job: selected })}>Verify file</button>}
        {canCancel(selected) && <button title="Review before stopping this file and clearing its partial data." disabled={!connected || busy} onClick={() => setModal({type:'cancel', job:selected})}>Cancel download</button>}
        {canRemove(selected) && <button title="Remove this entry and keep the finished file on disk." disabled={!connected || busy} onClick={() => setModal({type:'remove', job:selected})}>Remove from history</button>}
      </div>
    </Modal>}
    {modal?.type === 'activity' && <Modal title="Download activity" description="See how your downloads are using your connection." icon={Activity} close={close}>
      <ActivityPanel jobs={jobs} samples={samples} connected={connected} view={name => {changeView(name);close();}}/>
    </Modal>}
    {dragging && <div className="drop-overlay"><div><Link2 size={30} /><strong>Drop to review download</strong><span>You can choose a destination before it starts.</span></div></div>}
    {notice && <div className={`toast ${notice.error ? 'toast-error' : ''}`} role={notice.error ? 'alert' : 'status'}>
      {notice.error && <CircleAlert size={18} />}<span>{notice.text}</span>
      <button className="icon-button" title="Hide this message." aria-label="Dismiss message" onClick={() => setNotice(null)}><X size={16} /></button></div>}
    {['download', 'batch'].includes(modal?.type) && <DownloadDialog key={modal.browser?.id ?? modal.type} kind={modal.type} initial={modal.initial}
      browserOffer={modal.browser} folder={folder} close={close} queued={queued}
      hasRules={Object.keys(snapshot?.settings?.category_folders ?? {}).length > 0} />}
    {modal?.type === 'help' && <Modal title="Download help" description="From a web link to a file on your computer." icon={CircleHelp} close={close}>
      <div className="modal-body help-body">
        <h3>Save your first file</h3>
        <ol><li>Copy the link to a file on a website.</li><li>Paste the link into <b>Download a file</b>. Choose <b>Review link</b> and check the <b>Save to</b> folder.</li><li>Choose <b>Start download</b>. Once it appears in <b>Finished</b>, choose <b>Open file</b> to launch it with Windows.</li></ol>
        <h3>Manage a download</h3><p>Choose a file name or its three-dot button for its progress, folder, and more actions. Pause holds its place. Resume tries to reuse the saved bytes if the website supports it. Cancel clears partial data. Removing a history entry keeps the finished file.</p>
        <h3>How StreamDock uses Windows</h3><p>A local download service asks the website for the file using your internet connection. Windows writes it to disk. Segmented downloads fetch several pieces at once and need space for the pieces and the finished file.</p>
        <p>Closing the window with work in the queue keeps the app in the notification area near the clock. Use its tray menu to reopen or exit. A scheduled download needs StreamDock running and your PC awake.</p>
        <h3>Folders and speed</h3><p>Settings lets you save file types to different folders, limit simultaneous downloads, and share a speed limit across StreamDock downloads. These limits apply only to this app.</p>
      </div><footer className="modal-footer"><button className="button primary" title="Close help and return to your downloads." onClick={close}>Got it</button></footer>
    </Modal>}
    {modal?.type === 'settings' && <SettingsDialog original={snapshot.settings} connections={snapshot.connections}
      close={close} saved={() => { setNotice({ text: 'Settings saved.' }); close(); refresh(); }} />}
    {modal?.type === 'verify' && <VerifyDialog job={modal.job} close={close} />}
    {['cancel', 'remove'].includes(modal?.type) && <ConfirmDialog type={modal.type} job={modal.job} close={close} confirm={run} />}
  </div>;
}

createRoot(document.getElementById('root')).render(<App />);
