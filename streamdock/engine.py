from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import contextmanager
from dataclasses import asdict, dataclass
from http.client import HTTPException
from pathlib import Path
from queue import Empty, SimpleQueue
from threading import Event
from urllib.error import HTTPError, URLError
from urllib.parse import urljoin
from urllib.request import HTTPRedirectHandler, Request, build_opener
import os
import re

from .files import atomic_json, clean_filename, media_type, read_json, remove_stage, validate_url
from .limits import Stopped as Paused


BUFFER_SIZE = 128 * 1024
MIN_BLOCK_SIZE = 1024 * 1024
NORMAL = "normal"
SEGMENTED = "segmented"
AUTO = "auto"
METHODS = frozenset({NORMAL, SEGMENTED, AUTO})
AUTO_SEGMENT_MIN_SIZE = 8 * 1024 * 1024
RANGE_REJECTED = {400, 405, 412, 416, 501}
TIMEOUT = 8
RETRYABLE_CODES = {408, 425, 429, 500, 502, 503, 504}
NETWORK_ERRORS = (URLError, TimeoutError, ConnectionError, HTTPException)


class TransferError(Exception):
    pass


class RangeUnavailable(Exception):
    pass


class ShortResponse(TransferError):
    pass


RETRYABLE_ERRORS = (*NETWORK_ERRORS, ShortResponse)


class NoRedirects(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


@dataclass(frozen=True)
class Layout:
    url: str
    size: int
    etag: str
    block_size: int
    mime: str = ""


@dataclass(frozen=True)
class StreamLayout:
    url: str
    size: int
    etag: str
    name: str | None


@contextmanager
def _request(limits, url, events, headers=None):
    opener = build_opener(NoRedirects())
    for _ in range(10):
        request = Request(url, headers={
            "Accept-Encoding": "identity",
            "User-Agent": "StreamDock/0.3",
            **(headers or {}),
        })
        with limits.connection(url, events):
            try:
                response = opener.open(request, timeout=TIMEOUT)
            except HTTPError as error:
                location = error.headers.get("Location")
                error.close()
                if error.code not in {301, 302, 303, 307, 308} or not location:
                    raise
                try:
                    url = validate_url(urljoin(url, location))
                except ValueError as invalid:
                    raise TransferError("The server redirected to an unsupported URL.") from invalid
            else:
                with response:
                    yield response
                return
    raise TransferError("The download link redirected too many times.")


def _check_stop(*events):
    if any(event is not None and event.is_set() for event in events):
        raise Paused()


def _retry(operation, stop, abort=None):
    for attempt in range(3):
        _check_stop(stop, abort)
        try:
            return operation()
        except HTTPError as error:
            error.close()
            if error.code not in RETRYABLE_CODES or attempt == 2:
                raise TransferError(f"The server returned HTTP {error.code}.") from error
        except RETRYABLE_ERRORS as error:
            if attempt == 2:
                if isinstance(error, ShortResponse):
                    raise
                raise TransferError("The connection failed after three attempts.") from error
        stop.wait(0.5 * 2**attempt)


def _probe(url, workers, limits, stop):
    try:
        with _request(limits, url, (stop,), {"Range": "bytes=0-0"}) as response:
            if response.status != 206 or not _is_identity(response):
                return None, None
            match = re.fullmatch(r"bytes 0-0/(\d+)", response.headers.get("Content-Range", ""), re.I)
            etag = _strong_etag(response)
            if not match or etag is None:
                return None, None
            size = int(match[1])
            if size < 1:
                return None, None
            blocks = workers * 8
            block_size = max(MIN_BLOCK_SIZE, (size + blocks - 1) // blocks)
            return Layout(response.url, size, etag, block_size, media_type(response.headers.get("Content-Type"))), _response_filename(response)
    except HTTPError as error:
        if error.code in {400, 405, 416, 501}:
            error.close()
            return None, None
        raise


def _is_identity(response):
    return response.headers.get("Content-Encoding", "identity").strip().lower() == "identity"


def _strong_etag(response):
    value = response.headers.get("ETag", "")
    return value if re.fullmatch(r'"[\x21\x23-\x7e\x80-\xff]*"', value) else None


def _response_filename(response):
    name = response.headers.get_filename()
    return clean_filename(name) if name else None


def _content_length(response):
    value = response.headers.get("Content-Length")
    if value is None:
        return None
    if not re.fullmatch(r"[0-9]+", value.strip()):
        raise TransferError("The server sent an invalid Content-Length.")
    return int(value)


def _copy_response(response, output, expected, add_bytes, limits, *events):
    received = 0
    while expected is None or received < expected:
        _check_stop(*events)
        limit = BUFFER_SIZE if expected is None else min(BUFFER_SIZE, expected - received)
        allowance, rate = limits.allowance(limit, events)
        data = b""
        try:
            data = response.read1(allowance)
        finally:
            limits.refund(allowance - len(data), rate)
        if not data:
            if expected is not None:
                raise ShortResponse("The server closed the response before sending the full file.")
            break
        if expected == received + len(data) and (response.chunked or response.length is None):
            if response.read1(1):
                raise RangeUnavailable()
        output.write(data)
        received += len(data)
        add_bytes(len(data))


def _write_response(response, output, size, add_bytes, limits, *events):
    try:
        _copy_response(response, output, size, add_bytes, limits, *events)
    finally:
        output.flush()
        os.fsync(output.fileno())


def _range_matches(response, layout, first, end):
    if (response.status != 206 or response.url != layout.url or not _is_identity(response)
            or response.headers.get("Content-Range", "").lower() != f"bytes {first}-{end}/{layout.size}"
            or response.headers.get("ETag") != layout.etag):
        return False
    try:
        return _content_length(response) in {None, end - first + 1}
    except TransferError:
        return False


def _saved_stream(metadata, output):
    try:
        layout = StreamLayout(**read_json(metadata))
        offset = output.stat().st_size
        if (type(layout.size) is int and 0 < offset < layout.size
                and isinstance(layout.url, str) and isinstance(layout.etag, str)
                and re.fullmatch(r'"[\x21\x23-\x7e\x80-\xff]*"', layout.etag)
                and (layout.name is None or isinstance(layout.name, str))):
            return layout, offset
    except (FileNotFoundError, TypeError, ValueError):
        pass
    return None, 0


def _full_stream(response, output_path, metadata, report, add_bytes, limits, stop, on_response):
    if response.status != 200 or not _is_identity(response):
        raise TransferError("The server did not send a complete, unencoded file.")
    size = _content_length(response) if not response.headers.get("Transfer-Encoding") else None
    if on_response is not None:
        on_response(size, media_type(response.headers.get("Content-Type")))
    etag = _strong_etag(response)
    name = _response_filename(response)
    had_partial = output_path.exists()
    with output_path.open("wb") as output:
        # Truncate before replacing the validator so a crash cannot attach it to old bytes.
        if size and etag:
            if had_partial:
                os.fsync(output.fileno())
            atomic_json(metadata, asdict(StreamLayout(response.url, size, etag, name)))
        else:
            metadata.unlink(missing_ok=True)
        report(0, size, "Single stream")
        _write_response(response, output, size, add_bytes, limits, stop)
    return name


def _single_stream(url, output_path, stop, report, add_bytes, limits, on_response):
    _check_stop(stop)
    if output_path.is_symlink():
        raise TransferError("The staged download file is a symbolic link.")
    metadata = output_path.with_name("stream.json")
    layout, offset = _saved_stream(metadata, output_path)
    if layout:
        end = layout.size - 1
        headers = {"Range": f"bytes={offset}-{end}", "If-Range": layout.etag}
        try:
            with _request(limits, url, (stop,), headers) as response:
                if _range_matches(response, layout, offset, end):
                    if on_response is not None:
                        on_response(layout.size, media_type(response.headers.get("Content-Type")))
                    report(offset, layout.size, "Single stream")
                    with output_path.open("ab") as output:
                        _write_response(response, output, layout.size - offset, add_bytes, limits, stop)
                    return _response_filename(response) or (clean_filename(layout.name) if layout.name else None)
                if response.status == 200:
                    return _full_stream(response, output_path, metadata, report, add_bytes, limits, stop, on_response)
        except RangeUnavailable:
            _check_stop(stop)
        except HTTPError as error:
            if error.code not in RANGE_REJECTED:
                raise
            error.close()
    with _request(limits, url, (stop,)) as response:
        return _full_stream(response, output_path, metadata, report, add_bytes, limits, stop, on_response)


def _block_size(path, size):
    try:
        length = path.stat().st_size
    except FileNotFoundError:
        return 0
    if length > size:
        path.unlink()
        return 0
    return length


def _fetch_block(url, layout, block, stop, abort, add_bytes, limits):
    path, start, end = block
    size = end - start + 1
    offset = _block_size(path, size)
    if offset == size:
        return
    first = start + offset
    headers = {"Range": f"bytes={first}-{end}", "If-Range": layout.etag}
    try:
        with _request(limits, url, (stop, abort), headers) as response:
            if not _range_matches(response, layout, first, end):
                raise RangeUnavailable()
            with path.open("ab") as output:
                _write_response(response, output, size - offset, add_bytes, limits, stop, abort)
    except HTTPError as error:
        if error.code in RANGE_REJECTED:
            error.close()
            raise RangeUnavailable() from error
        raise


def _download_blocks(url, layout, blocks, parts, workers, stop, add_bytes, limits):
    pending = SimpleQueue()
    for index, (written, size) in enumerate(parts):
        if written < size:
            pending.put(index)
    abort = Event()

    def work():
        while not abort.is_set():
            _check_stop(stop)
            try:
                index = pending.get_nowait()
            except Empty:
                return
            _retry(lambda: _fetch_block(url, layout, blocks[index], stop, abort,
                                        lambda count: add_bytes(count, index), limits), stop, abort)

    with ThreadPoolExecutor(max_workers=min(workers, len(blocks))) as pool:
        futures = [pool.submit(work) for _ in range(min(workers, len(blocks)))]
        try:
            for future in as_completed(futures):
                future.result()
        finally:
            abort.set()


def _assemble(blocks, output_path, stop):
    with output_path.open("wb") as output:
        for path, start, end in blocks:
            with path.open("rb") as part:
                if os.fstat(part.fileno()).st_size != end - start + 1:
                    raise TransferError("A saved block has an unexpected length.")
                while data := part.read(BUFFER_SIZE):
                    _check_stop(stop)
                    output.write(data)
        output.flush()
        os.fsync(output.fileno())


def download(url: str, stage: Path, workers: int, stop: Event, report, add_bytes, limits, *,
             method=NORMAL, on_fallback=None, on_response=None):
    """Download inside the staging directory and return the file and suggested name."""
    stage.mkdir(exist_ok=True)
    output = stage / "assembled.part"
    if method in {AUTO, SEGMENTED}:
        layout, name = _retry(lambda: _probe(url, workers, limits, stop), stop)
        if layout and (method == SEGMENTED or (layout.size >= AUTO_SEGMENT_MIN_SIZE and workers > 1)):
            try:
                if on_response is not None:
                    on_response(layout.size, layout.mime)
                _segmented(stage, output, layout, workers, stop, report, add_bytes, limits)
            except RangeUnavailable:
                _check_stop(stop)
                reason = "The server stopped honoring byte ranges or changed the file."
            else:
                return output, name
        elif not layout:
            reason = "The server did not offer usable byte ranges and a strong file identifier."
        elif workers == 1:
            reason = "Auto used one connection because only one worker is configured."
        else:
            reason = "Auto used one connection because the file is smaller than 8 MiB."
        if on_fallback is not None:
            on_fallback(reason)

    if (stage / "layout.json").is_file():
        remove_stage(stage)
        stage.mkdir(exist_ok=True)
        report(0, None, "Connecting")
    name = _retry(lambda: _single_stream(url, output, stop, report, add_bytes, limits, on_response), stop)
    return output, name


def _segmented(stage, output, layout, workers, stop, report, add_bytes, limits):
    layout_path = stage / "layout.json"
    try:
        existing = Layout(**read_json(layout_path))
    except (FileNotFoundError, TypeError, ValueError):
        existing = None
    if (existing and type(existing.block_size) is int and existing.block_size >= MIN_BLOCK_SIZE
            and layout.size <= existing.block_size * 128
            and (existing.url, existing.size, existing.etag) == (layout.url, layout.size, layout.etag)):
        layout = existing
    else:
        remove_stage(stage)
        stage.mkdir(exist_ok=True)
        atomic_json(layout_path, asdict(layout))

    blocks = [
        (stage / f"block-{index}.part", start, min(layout.size, start + layout.block_size) - 1)
        for index, start in enumerate(range(0, layout.size, layout.block_size))
    ]
    parts = tuple((_block_size(path, end - start + 1), end - start + 1) for path, start, end in blocks)
    saved = sum(written for written, _ in parts)
    mode = "Parallel ranges" if min(workers, len(blocks)) > 1 else "Resumable stream"
    report(saved, layout.size, mode, parts)
    _download_blocks(layout.url, layout, blocks, parts, workers, stop, add_bytes, limits)
    _check_stop(stop)
    report(layout.size, layout.size, "Assembling file", tuple((size, size) for _, size in parts))
    _assemble(blocks, output, stop)
