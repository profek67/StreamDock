import React, { useEffect, useId, useRef, useState } from 'react';
import { Check, Clipboard, Files, FolderOpen, Gauge, Link2, Plus, Settings2, ShieldCheck, X } from 'lucide-react';
import { downloadUrl, engine, scheduleValue } from './engine';

const methods = [
  ['normal', 'Normal', 'One connection. Best for everyday downloads.'],
  ['segmented', 'Segmented', 'Use multiple connections when the server supports it.'],
  ['auto', 'Auto', 'Let StreamDock choose based on the file and server.'],
];

export function Modal({ title, description, icon: Icon, close, busy, children, width = '' }) {
  const dialog = useRef(null);
  useEffect(() => {
    const node = dialog.current;
    node.showModal();
    return () => { if (node.open) node.close(); };
  }, []);
  return <dialog ref={dialog} className={`modal ${width}`} aria-labelledby="dialog-title" onCancel={event => {
    event.preventDefault();
    if (!busy) close();
  }}>
    <header className="modal-header">
      <span className="modal-icon"><Icon size={21} /></span>
      <div><h2 id="dialog-title">{title}</h2><p>{description}</p></div>
      <button className="icon-button modal-close" onClick={close} disabled={busy} aria-label="Close dialog" title="Dismiss this window and return to your downloads.">
        <X size={19} />
      </button>
    </header>
    {children}
  </dialog>;
}

function FolderField({ title = 'Save to', value, onChange, disabled, error }) {
  const fieldId = useId();
  const [browsing, setBrowsing] = useState(false);
  async function browse() {
    setBrowsing(true);
    try {
      const path = await engine('choose_folder');
      if (path) onChange(path);
    } catch (problem) {
      error(problem.message);
    } finally { setBrowsing(false); }
  }
  return <div className="field"><label htmlFor={fieldId}>{title}</label>
    <span className="input-action">
      <input id={fieldId} value={value} onChange={event => onChange(event.target.value)} disabled={disabled} placeholder="Choose a folder" />
      <button type="button" className="button secondary" title="Choose a folder on your computer." onClick={browse} disabled={disabled || browsing}><FolderOpen size={16} /> Browse</button>
    </span>
  </div>;
}

export function DownloadDialog({ kind, initial, browserOffer, folder, hasRules, close, queued }) {
  const batch = kind === 'batch';
  const [address, setAddress] = useState(initial);
  const [filename, setFilename] = useState('');
  const [destination, setDestination] = useState(folder);
  const [automatic, setAutomatic] = useState(hasRules);
  const [method, setMethod] = useState('normal');
  const [later, setLater] = useState(false);
  const [start, setStart] = useState('');
  const [preview, setPreview] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const input = useRef(null);
  useEffect(() => { input.current?.focus(); }, []);

  const ready = preview?.filter(item => item.status === 'Ready').length ?? 0;
  const payload = { folder: destination.trim(), method, automatic_folders: automatic };
  function change(setValue, value) {
    setValue(value);
    setPreview(null);
    setError('');
  }

  async function paste() {
    try {
      const link = await engine('clipboard_link');
      if (link) change(setAddress, link);
      else setError('Copy an HTTP or HTTPS download link first.');
    } catch (problem) { setError(problem.message); }
    input.current?.focus();
  }

  async function previewLinks() {
    setBusy(true);
    setError('');
    try {
      if (!address.trim()) throw new Error('Paste one or more links to preview.');
      setPreview(await engine('preview_batch', { ...payload, urls: address }));
    } catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  }

  async function save(event) {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      const scheduled_at = scheduleValue(start, later);
      if (!batch) {
        const url = downloadUrl(address);
        if (!url) throw new Error('Enter a direct HTTP or HTTPS download link.');
        const id = await engine('add', {
          ...payload, url, filename: filename.trim(), scheduled_at,
          request_id: browserOffer?.url === url ? browserOffer.id : undefined,
        });
        queued(id, destination, scheduled_at ? 'Download scheduled.' : 'Download added to the queue.');
        return;
      }
      if (!ready) throw new Error('Preview the current links before adding them to the queue.');
      const results = await engine('add_batch', { ...payload, urls: address, scheduled_at });
      const added = results.filter(item => item.status === 'Queued');
      const failed = results.filter(item => item.status === 'Could not queue');
      if (!added.length || failed.length) {
        setPreview(results);
        setError(added.length
          ? `${added.length} queued. ${failed.length} could not be queued. Review the results below.`
          : 'No links were queued. Review the results below.');
        return;
      }
      queued(added[0].id, destination, `${added.length} ${added.length === 1 ? 'download' : 'downloads'} ${scheduled_at ? 'scheduled' : 'queued'}.`);
    } catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  }

  return <Modal title={batch ? 'Add multiple links' : browserOffer ? 'Download from browser' : 'New download'}
    description={batch ? 'Paste one file link per line, then choose Preview links.' : 'Paste a link to a file and choose where to save it.'}
    icon={batch ? Files : Link2} close={close} busy={busy}>
    <form onSubmit={save}>
      <div className="modal-body">
        {batch ? <label className="field">Download links
          <textarea ref={input} value={address} rows={4} placeholder={'Paste one direct link per line'} required
            onChange={event => change(setAddress, event.target.value)} disabled={busy} />
        </label> : <>
          <div className="field"><label htmlFor="download-url">Download link</label>
            <span className="input-action">
              <input id="download-url" ref={input} inputMode="url" placeholder="https://example.com/file.zip" value={address} required
                onChange={event => change(setAddress, event.target.value)} disabled={busy} />
              <button type="button" className="button secondary" title="Insert the file link from your Windows clipboard." onClick={paste} disabled={busy}><Clipboard size={16} /> Paste</button>
            </span>
          </div>

        </>}
        <FolderField value={destination} onChange={value => change(setDestination, value)} disabled={busy} error={setError} />
        {hasRules && <label className="check"><input type="checkbox" checked={automatic} disabled={busy}
          onChange={event => change(setAutomatic, event.target.checked)} /> Use automatic folders</label>}
        <details className="download-options">
          <summary title="Change the name, download method, or start time.">More options</summary>
          <div className="options-body">
            {!batch && <label className="field">File name <span className="optional">Optional</span>
            <input value={filename} onChange={event => setFilename(event.target.value)} placeholder="Use the name from the link" disabled={busy} />
          </label>}
            <fieldset className="methods" disabled={busy}>
              <legend>Download method</legend>
              <div className="method-choices">{methods.map(([value, title, hint]) =>
                <label key={value} title={hint}><input type="radio" name="method" checked={method === value} onChange={() => setMethod(value)} /><span>{title}</span></label>)}</div>
              <p className="form-hint">{methods.find(choice => choice[0] === method)[2]}</p>
            </fieldset>
            {!browserOffer?.automatic && <label className="check"><input type="checkbox" checked={later}
              onChange={event => setLater(event.target.checked)} disabled={busy} /> Schedule for later</label>}
            {later && <label className="field">Start date and time
              <input type="datetime-local" value={start} onChange={event => setStart(event.target.value)} required disabled={busy} />
            </label>}
          </div>
        </details>
        {error && <p className="form-error" role="alert">{error}</p>}
        {preview && <section className="batch-preview" aria-label="Link preview">
          <strong>{ready} ready to queue</strong>
          <ul>{preview.map((item, index) => <li key={index}>
            <span className={'preview-state ' + (item.status === 'Ready' ? 'good' : '')}>{item.status}</span>
            <span className="truncate" title={item.error || item.url}>{item.url}</span>
          </li>)}</ul>
        </section>}
      </div>
      <footer className="modal-footer">
        {batch && <button className="button secondary footer-start" type="button" title="Check which links are ready, repeated, or invalid." onClick={previewLinks} disabled={busy || !address.trim()}>Preview links</button>}
        <button type="button" className="button secondary" title="Go back without saving these changes." onClick={close} disabled={busy}>Cancel</button>
        <button className="button primary" title={later ? "Save these downloads for the chosen time." : "Add the ready files to your download list."} disabled={busy || (batch ? !ready : !address.trim())}><Plus size={17} />
          {busy ? 'Working…' : later ? 'Schedule' : batch ? 'Queue links' : 'Start download'}
        </button>
      </footer>
    </form>
  </Modal>;
}

const preferenceFields = [
  ['active', 'Files downloading at once', 1, 8],
  ['workers', 'Connections per segmented download', 1, 16],
  ['per_host', 'Connections to one website', 1, 32],
  ['speed_kib', 'Speed limit (KiB/s)', 0, 1048576],
];

export function SettingsDialog({ original, connections, close, saved }) {
  const [settings, setSettings] = useState(original);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [section, setSection] = useState('folders');
  async function save(event) {
    event.preventDefault();
    setBusy(true);
    setError('');
    try {
      const values = Object.fromEntries(preferenceFields.map(([key]) => {
        if (settings[key] === '' || !Number.isSafeInteger(Number(settings[key])))
          throw new Error('Enter a whole number for each transfer limit.');
        return [key, Number(settings[key])];
      }));
      await engine('settings', { settings: { ...values, category_folders: settings.category_folders ?? {} } });
      saved();
    } catch (problem) { setError(problem.message); }
    finally { setBusy(false); }
  }
  return <Modal title="Settings" description="Manage transfer limits and where files are saved." icon={Settings2} close={close} busy={busy}>
    <form onSubmit={save}>
      <div className="modal-body">
        <div className="segment" aria-label="Settings sections">
          <button type="button" title="Choose how many downloads can run and how fast they can go." aria-pressed={section === 'limits'} onClick={() => setSection('limits')}><Gauge size={16} /> Limits</button>
          <button type="button" title="Choose a save folder for each kind of file." aria-pressed={section === 'folders'} onClick={() => setSection('folders')}><FolderOpen size={16} /> Automatic folders</button>
        </div>
        {section === 'limits' ? <>
          <div className="settings-grid">{preferenceFields.map(([key, title, min, max]) =>
            <label className="field" key={key}>{title}<input type="number" min={min} max={max} value={settings[key]}
              onChange={event => setSettings(current => ({ ...current, [key]: event.target.value }))} disabled={busy} required /></label>)}</div>
          <p className="form-hint">Each connection requests data from a website. Lower the speed limit to leave bandwidth for other apps. Enter 0 for unlimited speed.</p>
          <section className="connections"><strong>Open connections</strong>
            {Object.keys(connections).length ? <dl>{Object.entries(connections).map(([host, count]) =>
              <div key={host}><dt>{host}</dt><dd>{count}</dd></div>)}</dl> : <p>No open connections.</p>}
          </section>
        </> : <>
          <p className="form-hint">Choose where to save each kind of file. Leave a folder blank to use the location you pick when starting a download.</p>
          {['archives', 'videos', 'documents', 'installers'].map(category =>
            <FolderField key={category} title={category[0].toUpperCase() + category.slice(1)} disabled={busy} error={setError}
              value={settings.category_folders?.[category] ?? ''} onChange={value =>
                setSettings(current => ({ ...current, category_folders: { ...current.category_folders, [category]: value } }))} />)}
        </>}
        {error && <p role="alert" className="form-error">{error}</p>}
      </div>
      <footer className="modal-footer">
        <button type="button" className="button secondary" title="Go back without saving these changes." onClick={close} disabled={busy}>Cancel</button>
        <button className="button primary" title="Apply your download limits and folder choices." disabled={busy}><Check size={17} /> {busy ? 'Saving…' : 'Save settings'}</button>
      </footer>
    </form>
  </Modal>;
}

export function VerifyDialog({ job, close }) {
  const [checksum, setChecksum] = useState('');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  async function verify(event) {
    event.preventDefault();
    setBusy(true);
    setResult(null);
    try {
      const match = await engine('verify_file', { id: job.id, checksum });
      setResult({ good: match, text: match ? 'The file matches the publisher’s checksum.' : 'The checksum differs. Verify the source before opening the file.' });
    } catch (error) { setResult({ good: false, text: error.message }); }
    finally { setBusy(false); }
  }
  return <Modal title="Verify file" description={job.filename} icon={ShieldCheck} close={close} busy={busy}>
    <form onSubmit={verify}>
      <div className="modal-body">
        <label className="field">Expected SHA-256 checksum
          <input autoFocus value={checksum} onChange={event => { setChecksum(event.target.value); setResult(null); }}
            placeholder="Paste the publisher’s 64-character checksum" spellCheck="false" disabled={busy} required />
        </label>
        {result && <p role="status" className={result.good ? 'form-success' : 'form-error'}>{result.text}</p>}
      </div>
      <footer className="modal-footer">
        <button type="button" className="button secondary" title="Return to the download list." onClick={close} disabled={busy}>Close</button>
        <button className="button primary" title="Read the saved file and compare its fingerprint with the one you entered." disabled={busy || !/^[a-f0-9]{64}$/i.test(checksum.trim())}><ShieldCheck size={17} />
          {busy ? 'Checking…' : 'Check SHA-256'}
        </button>
      </footer>
    </form>
  </Modal>;
}
