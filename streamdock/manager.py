from dataclasses import asdict, dataclass, replace
from math import isfinite
from pathlib import Path
from threading import Event, RLock, Thread, Timer
from time import monotonic, time, time_ns
from urllib.parse import urlsplit
from uuid import UUID, uuid4
import os
import re

from . import engine
from .files import atomic_json, clean_filename, filename_from_url, read_json, remove_stage, stage_is_link, validate_url
from .folders import folder_for
from .limits import Settings, TransferLimits


BROWSER_TIMEOUT = "The browser handoff timed out. Retry to start it in StreamDock."


@dataclass
class Transfer:
    id: str
    url: str
    folder: str
    filename: str
    name_override: str = ""
    state: str = "Queued"
    downloaded: int = 0
    total: int | None = None
    mode: str = ""
    speed: float = 0
    error: str = ""
    final_path: str = ""
    publish_target: str = ""
    publish_identity: list[int] | None = None
    method: str = engine.NORMAL
    elapsed_seconds: float | None = None
    completed_at: float | None = None
    history_saved_at: float | None = None
    parts: tuple[tuple[int, int], ...] = ()
    scheduled_at: float | None = None
    priority: int = 0
    queue_order: int | None = None
    fallback_reason: str = ""
    browser_expected_size: int | None = None
    browser_expected_mime: str = ""
    browser_expires_at: float | None = None
    response_mime: str = ""
    cleanup_pending: bool = False

    @property
    def stage(self):
        return Path(self.folder) / f".streamdock-{self.id}"

    @property
    def eta_seconds(self):
        if (self.state == "Downloading" and self.mode not in {"Connecting", "Assembling file"}
                and self.total is not None and self.total > self.downloaded and self.speed > 0):
            return (self.total - self.downloaded) / self.speed
        return None


class AlreadyRunning(RuntimeError):
    pass


def default_data_path():
    app_data = os.getenv("LOCALAPPDATA")
    base = Path(app_data) if app_data else Path.home() / ".local" / "share"
    return base / "StreamDock"


def _identity(path):
    try:
        stat = path.stat()
    except FileNotFoundError:
        return None
    return [stat.st_dev, stat.st_ino, stat.st_size, stat.st_mtime_ns]


def _publish(staged, destination):
    if os.name == "nt":
        staged.rename(destination)  # Windows rename fails if the destination exists.
    else:
        os.link(staged, destination)


class DownloadManager:
    def __init__(self, data_path=None, max_active=2, workers=6):
        defaults = Settings(active=max_active, workers=workers)
        location = Path(data_path).expanduser() if data_path is not None else default_data_path()
        self.data_path = location.resolve()
        self.data_path.mkdir(parents=True, exist_ok=True)
        self._lock = RLock()
        self._instance_lock = (self.data_path / "session.lock").open("a+b")
        try:
            self._acquire_instance_lock()
        except OSError as error:
            self._instance_lock.close()
            raise AlreadyRunning("StreamDock is already open for this download history.") from error
        self._jobs: dict[str, Transfer] = {}
        self._active: dict[str, Event] = {}
        self._last_progress: dict[str, float] = {}
        self._wake_timer = None
        self._wake_generation = 0
        self._last_queue_order = 0
        self._closing = False
        self.load_warnings = 0
        self._settings_path = self.data_path / "preferences" / "settings.json"
        try:
            self._settings = Settings(**read_json(self._settings_path))
        except FileNotFoundError:
            self._settings = defaults
        except (OSError, ValueError, TypeError):
            self._settings = defaults
            self.load_warnings += 1
        self._limits = TransferLimits(self._settings)
        self._load()
        self._schedule()

    def _acquire_instance_lock(self):
        self._instance_lock.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(self._instance_lock.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(self._instance_lock, fcntl.LOCK_EX | fcntl.LOCK_NB)

    def _load(self):
        for path in sorted(self.data_path.glob("*.json"), key=lambda item: item.stat().st_ctime_ns):
            try:
                record = read_json(path)
                if "parts" in record:
                    parts = tuple((written, size) for written, size in record["parts"])
                    if any(type(written) is not int or type(size) is not int or size <= 0
                           or not 0 <= written <= size for written, size in parts):
                        raise ValueError("Invalid segment progress.")
                    record["parts"] = parts
                job = Transfer(**{"method": engine.SEGMENTED, **record})
                if job.id != path.stem or UUID(job.id).hex != job.id:
                    raise ValueError("Invalid transfer id.")
                if job.method not in engine.METHODS:
                    raise ValueError("Invalid download method.")
                self._validate_schedule(job.scheduled_at)
                if type(job.priority) is not int or job.priority < 0:
                    raise ValueError("Invalid queue priority.")
                if job.queue_order is None:
                    job.queue_order = path.stat().st_ctime_ns
                if type(job.queue_order) is not int or job.queue_order < 0:
                    raise ValueError("Invalid queue order.")
                self._last_queue_order = max(self._last_queue_order, job.queue_order)
                if job.state == "Completed" and job.completed_at is None:
                    job.history_saved_at = path.stat().st_mtime
                self._jobs[job.id] = job
                if self._was_published(job):
                    self._mark_completed(job, Path(job.publish_target))
                elif job.state != "Canceling" and (job.state in {"Downloading", "Pausing"} or job.publish_target):
                    self._update(job.id, state="Paused", publish_target="", publish_identity=None,
                                 completed_at=None)
            except (OSError, ValueError, TypeError, KeyError):
                self.load_warnings += 1
        # All records must be visible before touching a stage used by another older download.
        for job in tuple(self._jobs.values()):
            try:
                if job.state == "Canceling" or (job.state == "Canceled" and job.cleanup_pending):
                    self._finish_cancellation(job)
                elif job.state == "Completed":
                    self._clean(job)
            except (OSError, ValueError, TypeError):
                self.load_warnings += 1

    def _store(self, job):
        values = asdict(job)
        values["speed"] = 0
        atomic_json(self.data_path / f"{job.id}.json", values)
        self._jobs[job.id] = job

    def _update(self, job_id, **changes):
        job = replace(self._jobs[job_id], **changes)
        self._store(job)
        return job

    @staticmethod
    def _destination(folder):
        if not str(folder).strip():
            raise ValueError("Choose a destination folder.")
        destination = Path(folder).expanduser().resolve()
        if any(re.fullmatch(r"\.streamdock-[\da-f]{32}", part, re.IGNORECASE | re.ASCII)
               for part in destination.parts):
            raise ValueError("Choose a download folder outside StreamDock's temporary folders.")
        return destination

    @staticmethod
    def _validate_schedule(scheduled_at):
        if scheduled_at is not None and (type(scheduled_at) not in {int, float}
                or not 0 <= scheduled_at <= 253402214400 or not isfinite(scheduled_at)):
            raise ValueError("Choose a valid time to start the download.")

    def _apply_folder_rule(self, destination, filename, enabled):
        rule = folder_for(filename, self._settings.category_folders) if enabled else None
        return self._destination(rule) if rule else destination

    def add(self, url, folder, filename="", *, method=engine.NORMAL, request_id=None, scheduled_at=None,
            automatic_folders=False, browser_expectation=None):
        url = validate_url(url)
        if method not in engine.METHODS:
            raise ValueError("Choose a valid download method.")
        self._validate_schedule(scheduled_at)
        if browser_expectation is not None and scheduled_at is not None:
            raise ValueError("Start this browser handoff now. Add the link in StreamDock to schedule it.")
        destination = self._destination(folder)
        name = clean_filename(filename) if filename.strip() else ""
        job_id = UUID(request_id).hex if request_id else None
        with self._lock:
            if self._closing:
                raise RuntimeError("StreamDock is closing.")
            if job_id in self._jobs:
                return job_id
            destination = self._apply_folder_rule(destination, name or filename_from_url(url), automatic_folders)
            destination.mkdir(parents=True, exist_ok=True)
            job_id = self._queue_link(url, destination, method, scheduled_at, name=name, job_id=job_id,
                                      browser_expectation=browser_expectation)
            self._schedule()
            return job_id

    def _queue_link(self, url, destination, method, scheduled_at, *, name="", job_id=None, browser_expectation=None):
        if job_id in self._jobs:
            return job_id
        job_id = job_id or uuid4().hex
        self._last_queue_order = max(time_ns(), self._last_queue_order + 1)
        size, mime, expires = browser_expectation if browser_expectation is not None else (None, "", None)
        job = Transfer(job_id, url, str(destination), name or filename_from_url(url), name,
                       method=method, scheduled_at=scheduled_at, queue_order=self._last_queue_order,
                       browser_expected_size=size, browser_expected_mime=mime, browser_expires_at=expires)
        self._store(job)
        return job_id

    @staticmethod
    def _link_key(url):
        parsed = urlsplit(url)
        host = parsed.hostname
        netloc = f"[{host}]" if ":" in host else host
        port = parsed.port
        if port is not None and port != (443 if parsed.scheme == "https" else 80):
            netloc = f"{netloc}:{port}"
        return parsed._replace(netloc=netloc, path=parsed.path or "/").geturl()

    def _batch_rows(self, urls, destination, automatic_folders):
        known = {(self._link_key(job.url), os.path.normcase(job.folder))
                 for job in self._jobs.values() if job.state != "Canceled"}
        rows = []
        for line in urls.splitlines():
            link = line.strip()
            if not link:
                continue
            try:
                link = validate_url(link)
                folder = self._apply_folder_rule(destination, filename_from_url(link), automatic_folders)
                key = self._link_key(link), os.path.normcase(str(folder))
                status = "Duplicate" if key in known else "Ready"
                known.add(key)
            except ValueError:
                rows.append({"url": link, "status": "Invalid"})
            else:
                rows.append({"url": link, "status": status, "folder": str(folder)})
        return rows

    def preview_batch(self, urls, folder, automatic_folders=False):
        destination = self._destination(folder)
        with self._lock:
            return self._batch_rows(urls, destination, automatic_folders)

    def add_batch(self, urls, folder, method=engine.NORMAL, scheduled_at=None, automatic_folders=False):
        if method not in engine.METHODS:
            raise ValueError("Choose a valid download method.")
        self._validate_schedule(scheduled_at)
        destination = self._destination(folder)
        with self._lock:
            if self._closing:
                raise RuntimeError("StreamDock is closing.")
            rows = self._batch_rows(urls, destination, automatic_folders)
            prepared = set()
            for row in rows:
                if row["status"] != "Ready":
                    continue
                try:
                    routed = Path(row["folder"])
                    if routed not in prepared:
                        routed.mkdir(parents=True, exist_ok=True)
                        prepared.add(routed)
                    row["id"] = self._queue_link(row["url"], routed, method, scheduled_at)
                    row["status"] = "Queued"
                except (OSError, ValueError) as error:
                    row["status"] = "Could not queue"
                    row["error"] = str(error)
            self._schedule()
            return rows

    def snapshot(self):
        with self._lock:
            now = monotonic()
            return [replace(job, speed=job.speed if now - self._last_progress.get(job.id, 0) < 3 else 0)
                    for job in self._jobs.values()]

    @property
    def settings(self):
        with self._lock:
            return self._settings

    def configure(self, settings):
        with self._lock:
            self._settings_path.parent.mkdir(exist_ok=True)
            atomic_json(self._settings_path, asdict(settings))
            self._settings = settings
            self._limits.configure(settings)
            self._schedule()

    def connections(self):
        return self._limits.connections()

    def source_url(self, job_id):
        with self._lock:
            return self._jobs[job_id].url

    def pause(self, job_id):
        with self._lock:
            job = self._jobs[job_id]
            if job.state == "Queued":
                self._update(job_id, state="Paused")
            elif job.state == "Downloading":
                self._update(job_id, state="Pausing", speed=0)
                self._active[job_id].set()

    def resume(self, job_id):
        with self._lock:
            job = self._jobs[job_id]
            if not self._closing and job.state in {"Paused", "Failed", "Canceled"}:
                if job.state == "Canceled":
                    self._discard_stage(job)
                self._return_to_queue(job)
                self._schedule()

    def cancel(self, job_id):
        with self._lock:
            job = self._jobs[job_id]
            if job.state not in {"Queued", "Downloading", "Pausing", "Paused", "Canceling"}:
                return
            if job.state != "Canceling":
                job = self._update(job_id, state="Canceling", speed=0)
            stop = self._active.get(job_id)
            if stop is not None:
                stop.set()
            else:
                self._finish_cancellation(job)
                self._schedule()

    def _finish_cancellation(self, job):
        warning = ""
        try:
            self._discard_stage(job)
        except ValueError as error:
            warning = str(error)
        except OSError:
            warning = "Some temporary download files could not be cleared."
        self._update(job.id, state="Canceled", downloaded=0, total=None, mode="", speed=0, error=warning, parts=(),
                     elapsed_seconds=None, scheduled_at=None, completed_at=None, browser_expires_at=None,
                     publish_target="", publish_identity=None, fallback_reason="", response_mime="",
                     cleanup_pending=bool(warning))

    def _stage_in_use(self, job):
        stage = job.stage
        return any(other.id != job.id and isinstance(other.folder, str) and Path(other.folder).is_relative_to(stage)
                   for other in self._jobs.values())

    def _discard_stage(self, job):
        if self._stage_in_use(job):
            raise ValueError("Saved files were kept because another download uses this temporary folder.")
        remove_stage(job.stage)

    def _return_to_queue(self, job):
        if self._was_published(job):
            self._mark_completed(job, Path(job.publish_target))
            self._clean(job)
        else:
            self._update(job.id, state="Queued", error="", publish_target="", publish_identity=None,
                         completed_at=None, browser_expires_at=None, cleanup_pending=False)

    def pause_all(self):
        with self._lock:
            for job_id in tuple(self._jobs):
                self.pause(job_id)
            self._schedule()

    def resume_all(self):
        with self._lock:
            if self._closing:
                return
            for job in tuple(self._jobs.values()):
                if job.state == "Paused":
                    self._return_to_queue(job)
            self._schedule()

    def prioritize(self, job_id):
        with self._lock:
            if self._jobs[job_id].state != "Queued":
                raise ValueError("Only a queued download can move to the top of the queue.")
            priority = max(job.priority for job in self._jobs.values()) + 1
            self._update(job_id, priority=priority)

    def remove_history(self, job_id):
        with self._lock:
            job = self._jobs[job_id]
            if job.state not in {"Completed", "Failed", "Canceled"}:
                raise ValueError("Only a completed, failed, or canceled download can be removed from history.")
            if job.state == "Canceled":
                try:
                    self._discard_stage(job)
                except ValueError:
                    pass
            (self.data_path / f"{job_id}.json").unlink(missing_ok=True)
            del self._jobs[job_id]
            if job.state != "Canceled":
                self._clean(job)

    def close(self):
        with self._lock:
            self._closing = True
            self._cancel_wake()
            for stop in self._active.values():
                stop.set()
            if not self._active:
                self._instance_lock.close()

    @property
    def idle(self):
        with self._lock:
            return not self._active

    def _schedule(self):
        self._cancel_wake()
        if self._closing:
            return
        now = time()
        next_due = None
        for job in sorted(self._jobs.values(), key=lambda item: (-item.priority, item.queue_order)):
            job_id = job.id
            if len(self._active) >= self._settings.active:
                break
            if job.state != "Queued" or job_id in self._active:
                continue
            if job.scheduled_at is not None and job.scheduled_at > now:
                next_due = job.scheduled_at if next_due is None else min(next_due, job.scheduled_at)
                continue
            try:
                if job.browser_expires_at is not None and now >= job.browser_expires_at:
                    self._update(job_id, state="Failed", error=BROWSER_TIMEOUT, speed=0)
                    continue
                self._update(job_id, state="Downloading", speed=0, mode="Connecting", error="",
                             scheduled_at=None, fallback_reason="", response_mime="")
            except OSError:
                job.state = "Failed"
                job.error = "Could not save the download history."
                continue
            stop = self._active[job_id] = Event()
            Thread(target=self._run, args=(job_id, stop, self._settings.workers),
                   name=f"download-{job_id[:8]}").start()
        if next_due is not None and len(self._active) < self._settings.active:
            self._wake_timer = Timer(min(60, max(0.01, next_due - time())),
                                     self._wake, args=(self._wake_generation,))
            self._wake_timer.daemon = True
            self._wake_timer.start()

    def _cancel_wake(self):
        self._wake_generation += 1
        if self._wake_timer is not None:
            self._wake_timer.cancel()
            self._wake_timer = None

    def _wake(self, generation):
        with self._lock:
            if generation == self._wake_generation:
                self._schedule()

    def _run(self, job_id, stop, workers):
        with self._lock:
            job = self._jobs[job_id]
        started = monotonic()
        previous_elapsed = job.elapsed_seconds or 0.0
        recent_bytes = 0
        last_tick = started
        received_bytes = False

        def report(downloaded, total, mode, parts=()):
            nonlocal recent_bytes, last_tick
            with self._lock:
                current = self._jobs[job_id]
                current.downloaded, current.total, current.mode = downloaded, total, mode
                current.parts = parts
                current.speed = 0
                recent_bytes, last_tick = 0, monotonic()

        def fallback(reason):
            with self._lock:
                self._jobs[job_id].fallback_reason = reason

        def check_offer():
            if not received_bytes and job.browser_expires_at is not None and time() >= job.browser_expires_at:
                raise engine.TransferError(BROWSER_TIMEOUT)

        def received_response(size, mime):
            check_offer()
            if size != job.browser_expected_size or mime != job.browser_expected_mime:
                raise engine.TransferError("The server response did not match the browser download.")
            with self._lock:
                self._update(job_id, total=size, response_mime=mime)

        def add_bytes(count, part_index=None):
            nonlocal recent_bytes, last_tick, received_bytes
            with self._lock:
                check_offer()
                received_bytes = True
                current = self._jobs[job_id]
                current.downloaded += count
                if part_index is not None:
                    written, size = current.parts[part_index]
                    current.parts = (*current.parts[:part_index], (written + count, size),
                                     *current.parts[part_index + 1:])
                recent_bytes += count
                now = monotonic()
                self._last_progress[job_id] = now
                if current.state == "Downloading" and now - last_tick >= 0.3:
                    current.speed = recent_bytes / (now - last_tick)
                    recent_bytes, last_tick = 0, now

        try:
            with self._lock:
                if self._stage_in_use(job):
                    raise engine.TransferError("Another download uses this temporary folder. Choose a different destination.")
            if stage_is_link(job.stage):
                raise engine.TransferError("The staging directory is a link to another location.")
            staged, name = engine.download(job.url, job.stage, workers, stop, report, add_bytes,
                                           self._limits, method=job.method, on_fallback=fallback,
                                           on_response=received_response if job.browser_expected_size is not None else None)
            with self._lock:
                if stop.is_set():
                    raise engine.Paused()
                self._commit(job_id, staged, job.name_override or name or job.filename,
                             previous_elapsed + monotonic() - started)
            self._clean(job)
        except Exception as error:
            with self._lock:
                current = self._jobs[job_id]
                if current.state != "Canceling":
                    state = "Paused" if stop.is_set() or isinstance(error, engine.Paused) else "Failed"
                    message = self._error_message(error) if state == "Failed" else ""
                    try:
                        self._update(job_id, state=state, error=message, speed=0,
                                     elapsed_seconds=previous_elapsed + monotonic() - started)
                    except OSError:
                        current.state, current.speed = "Failed", 0
                        current.error = "Could not save the download history."
        finally:
            with self._lock:
                current = self._jobs.get(job_id)
                if current is not None and current.state == "Canceling":
                    try:
                        self._finish_cancellation(current)
                    except OSError:
                        current.error = "Could not save the canceled state. Reopen StreamDock to finish cancellation."
                self._active.pop(job_id)
                self._last_progress.pop(job_id, None)
                if self._closing and not self._active:
                    self._instance_lock.close()
                self._schedule()

    def _commit(self, job_id, staged, filename, elapsed):
        job = self._jobs[job_id]
        path = Path(filename)
        identity = _identity(staged)
        if identity is None:
            raise engine.TransferError("The completed file is missing from staging.")
        index = 0
        while True:
            name = f"{path.stem} ({index}){path.suffix}" if index else filename
            destination = Path(job.folder) / name
            index += 1
            if os.path.lexists(destination):
                continue
            self._update(job_id, publish_target=str(destination), publish_identity=identity,
                         elapsed_seconds=elapsed, completed_at=time())
            try:
                _publish(staged, destination)
            except FileExistsError:
                continue
            self._mark_completed(self._jobs[job_id], destination)
            return

    def _mark_completed(self, job, destination):
        size = destination.stat().st_size
        self._update(job.id, state="Completed", filename=destination.name, downloaded=size,
                     total=size, speed=0, error="", final_path=str(destination),
                     publish_target="", publish_identity=None, completed_at=job.completed_at or time())

    @staticmethod
    def _was_published(job):
        return bool(job.publish_target and job.publish_identity
                    and job.publish_identity == _identity(Path(job.publish_target)))

    def _clean(self, job):
        with self._lock:
            try:
                self._discard_stage(job)
            except (OSError, ValueError):
                pass

    @staticmethod
    def _error_message(error):
        if isinstance(error, engine.TransferError):
            return str(error)
        if isinstance(error, OSError):
            return error.strerror or "The operating system could not complete the transfer."
        if isinstance(error, (ValueError, UnicodeError)):
            return "The server or download link provided an invalid value."
        return f"The transfer failed ({type(error).__name__})."
