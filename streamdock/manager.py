from dataclasses import asdict, dataclass, replace
from pathlib import Path
from threading import Event, RLock, Thread
from time import monotonic, time
from uuid import UUID, uuid4
import os

from . import engine
from .files import atomic_json, clean_filename, filename_from_url, read_json, remove_stage, validate_url
from .limits import Settings, TransferLimits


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

    @property
    def stage(self):
        return Path(self.folder) / f".streamdock-{self.id}"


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
                if job.state == "Completed" and job.completed_at is None:
                    job.history_saved_at = path.stat().st_mtime
                self._jobs[job.id] = job
                if self._was_published(job):
                    self._mark_completed(job, Path(job.publish_target))
                elif job.state in {"Downloading", "Pausing"} or job.publish_target:
                    self._update(job.id, state="Paused", publish_target="", publish_identity=None,
                                 completed_at=None)
                if self._jobs[job.id].state == "Completed":
                    self._clean(job)
            except (OSError, ValueError, TypeError, KeyError):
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

    def add(self, url, folder, filename="", *, method=engine.NORMAL, request_id=None):
        url = validate_url(url)
        if method not in engine.METHODS:
            raise ValueError("Choose a valid download method.")
        if not str(folder).strip():
            raise ValueError("Choose a destination folder.")
        destination = Path(folder).expanduser().resolve()
        destination.mkdir(parents=True, exist_ok=True)
        name = clean_filename(filename) if filename.strip() else ""
        job_id = UUID(request_id).hex if request_id else uuid4().hex
        with self._lock:
            if self._closing:
                raise RuntimeError("StreamDock is closing.")
            if job_id in self._jobs:
                return job_id
            job = Transfer(job_id, url, str(destination), name or filename_from_url(url), name, method=method)
            self._store(job)
            self._schedule()
            return job.id

    def snapshot(self):
        with self._lock:
            return [replace(job) for job in self._jobs.values()]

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
            if not self._closing and job.state in {"Paused", "Failed"}:
                if self._was_published(job):
                    self._mark_completed(job, Path(job.publish_target))
                    self._clean(job)
                    return
                self._update(job_id, state="Queued", error="", publish_target="", publish_identity=None,
                             completed_at=None)
                self._schedule()

    def close(self):
        with self._lock:
            self._closing = True
            for stop in self._active.values():
                stop.set()
            if not self._active:
                self._instance_lock.close()

    @property
    def idle(self):
        with self._lock:
            return not self._active

    def _schedule(self):
        if self._closing:
            return
        for job_id, job in self._jobs.items():
            if len(self._active) >= self._settings.active:
                break
            if job.state != "Queued" or job_id in self._active:
                continue
            try:
                self._update(job_id, state="Downloading", speed=0, mode="Connecting", error="")
            except OSError:
                job.state = "Failed"
                job.error = "Could not save the download history."
                continue
            stop = self._active[job_id] = Event()
            Thread(target=self._run, args=(job_id, stop, self._settings.workers),
                   name=f"download-{job_id[:8]}").start()

    def _run(self, job_id, stop, workers):
        with self._lock:
            job = self._jobs[job_id]
        started = monotonic()
        previous_elapsed = job.elapsed_seconds or 0.0
        recent_bytes = 0
        last_tick = started

        def report(downloaded, total, mode, parts=()):
            nonlocal recent_bytes, last_tick
            with self._lock:
                current = self._jobs[job_id]
                current.downloaded, current.total, current.mode = downloaded, total, mode
                current.parts = parts
                current.speed = 0
                recent_bytes, last_tick = 0, monotonic()

        def add_bytes(count, part_index=None):
            nonlocal recent_bytes, last_tick
            with self._lock:
                current = self._jobs[job_id]
                current.downloaded += count
                if part_index is not None:
                    written, size = current.parts[part_index]
                    current.parts = (*current.parts[:part_index], (written + count, size),
                                     *current.parts[part_index + 1:])
                recent_bytes += count
                now = monotonic()
                if current.state == "Downloading" and now - last_tick >= 0.3:
                    current.speed = recent_bytes / (now - last_tick)
                    recent_bytes, last_tick = 0, now

        try:
            if job.stage.is_symlink():
                raise engine.TransferError("The staging directory is a symbolic link.")
            staged, name = engine.download(job.url, job.stage, workers, stop, report, add_bytes,
                                           self._limits, method=job.method)
            with self._lock:
                if stop.is_set():
                    raise engine.Paused()
                self._commit(job_id, staged, job.name_override or name or job.filename,
                             previous_elapsed + monotonic() - started)
            self._clean(job)
        except Exception as error:
            with self._lock:
                state = "Paused" if stop.is_set() or isinstance(error, engine.Paused) else "Failed"
                message = self._error_message(error) if state == "Failed" else ""
                try:
                    self._update(job_id, state=state, error=message, speed=0,
                                 elapsed_seconds=previous_elapsed + monotonic() - started)
                except OSError:
                    current = self._jobs[job_id]
                    current.state, current.speed = "Failed", 0
                    current.error = "Could not save the download history."
        finally:
            with self._lock:
                self._active.pop(job_id)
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

    @staticmethod
    def _clean(job):
        try:
            remove_stage(job.stage)
        except OSError:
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
