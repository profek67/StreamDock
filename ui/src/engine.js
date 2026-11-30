const channel = window.chrome?.webview;
const pending = new Map();
let nextId = 0;

channel?.addEventListener('message', ({ data }) => {
  const request = pending.get(data.requestId);
  if (!request) return;
  pending.delete(data.requestId);
  clearTimeout(request.timeout);
  if (data.ok) request.resolve(data.value);
  else request.reject(Object.assign(new Error(data.error), { code: data.code }));
});

export function engine(action, payload = {}) {
  if (!channel) return Promise.reject(new Error('Open StreamDock.exe to connect to the download engine.'));
  const requestId = ++nextId;
  return new Promise((resolve, reject) => {
    const timeout = setTimeout(() => {
      pending.delete(requestId);
      reject(new Error(action === 'snapshot' ? 'The download engine is taking longer to respond.' :
        'The action has not finished. Check the queue before trying again.'));
    }, action === 'verify_file' ? 1800000 : action === 'choose_folder' ? 900000 : 30000);
    pending.set(requestId, { resolve, reject, timeout });
    try {
      channel.postMessage({ ...payload, action, requestId });
    } catch (error) {
      clearTimeout(timeout);
      pending.delete(requestId);
      reject(error);
    }
  });
}

export function displayState(job) {
  return job.state === 'Queued' && job.scheduled_at ? 'Scheduled' : job.state;
}

export const working = (job) => ['Downloading', 'Queued', 'Pausing', 'Canceling'].includes(job.state);
export const canCancel = (job) => ['Downloading', 'Queued', 'Pausing', 'Paused'].includes(job.state);
export const canRemove = (job) => ['Completed', 'Failed', 'Canceled'].includes(job.state);

export function statusMatches(job, status) {
  return status === 'All downloads' || (status === 'In progress'
    ? working(job) && displayState(job) !== 'Scheduled' : displayState(job) === status);
}

export function selectJobs(jobs, status, type, query, sort) {
  const term = query.trim().toLowerCase();
  const matches = jobs.filter(job => statusMatches(job, status) && (type === 'all' || (job.category ?? 'other') === type)
    && [job.filename, job.source_host].some(text => (text ?? '').toLowerCase().includes(term)));
  const newest = (a, b) => b.queue_order - a.queue_order;
  const rank = (job) => {
    if (['Downloading', 'Pausing', 'Canceling'].includes(job.state)) return 0;
    if (job.state === 'Queued') return job.scheduled_at ? 2 : 1;
    return 3;
  };
  return matches.sort((a, b) => {
    if (sort === 'newest') return newest(a, b);
    if (sort === 'name') return a.filename.localeCompare(b.filename, undefined, { numeric: true, sensitivity: 'base' }) || newest(a, b);
    if (sort === 'size') return (b.total ?? -1) - (a.total ?? -1) || newest(a, b);
    const difference = rank(a) - rank(b);
    if (difference) return difference;
    if (rank(a) === 1) return b.priority - a.priority || a.queue_order - b.queue_order;
    if (rank(a) === 2) return a.scheduled_at - b.scheduled_at;
    return newest(a, b);
  });
}

export function bytes(amount) {
  if (amount == null) return '—';
  const units = ['B', 'KiB', 'MiB', 'GiB', 'TiB'];
  let index = 0;
  while (amount >= 1024 && index < units.length - 1) {
    amount /= 1024;
    index += 1;
  }
  return `${amount.toLocaleString(undefined, { maximumFractionDigits: index ? 1 : 0 })} ${units[index]}`;
}

export function progress(job) {
  return job.state === 'Completed' ? 100 : job.total > 0 ? Math.min(100, (job.downloaded / job.total) * 100) : 0;
}

export function duration(seconds) {
  if (seconds == null) return '—';
  const whole = Math.max(0, Math.ceil(seconds));
  if (whole >= 3600) return `${Math.floor(whole / 3600)}h ${Math.floor((whole % 3600) / 60)}m`;
  if (whole >= 60) return `${Math.floor(whole / 60)}m ${whole % 60}s`;
  return `${whole}s`;
}

export function timeLabel(job) {
  if (job.state === 'Completed') return duration(job.elapsed_seconds);
  if (job.scheduled_at && job.state === 'Queued') return 'In ' + duration(job.scheduled_at - Date.now() / 1000);
  if (job.state !== 'Downloading') return '—';
  return duration(job.eta_seconds ?? (job.speed > 0 && job.total ? (job.total - job.downloaded) / job.speed : null));
}

export function methodLabel(job) {
  if (job.method === 'auto') return job.mode === 'Single stream' ? 'Normal (Auto)' : job.mode && job.mode !== 'Connecting' ? 'Segmented (Auto)' : 'Auto';
  if (job.method === 'segmented') return job.mode === 'Single stream' ? 'Single connection' : 'Segmented';
  return 'Normal';
}

export function downloadUrl(raw) {
  const text = raw?.trim();
  if (!text || /\s/.test(text)) return '';
  try {
    return ['https:', 'http:'].includes(new URL(text).protocol) ? text : '';
  } catch {
    return '';
  }
}

export function scheduleValue(value, enabled) {
  if (!enabled) return null;
  const start = new Date(value);
  const wall = date => new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
  if (!Number.isFinite(start.getTime()) || start.getTime() <= Date.now())
    throw new Error('Choose a start time in the future.');
  const alternate = new Date(start.getTime() + 3600000);
  if (wall(start) !== value || wall(alternate) === value)
    throw new Error('Choose a time outside the daylight-saving clock change.');
  return start.getTime() / 1000;
}
