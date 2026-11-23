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

from .files import atomic_json, clean_filename, read_json, remove_stage, validate_url
from .limits import Stopped as Paused


BUFFER_SIZE = 128 * 1024
MIN_BLOCK_SIZE = 1024 * 1024
NORMAL = "normal"
SEGMENTED = "segmented"
METHODS = frozenset({NORMAL, SEGMENTED})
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
            etag = response.headers.get("ETag", "")
            if not match or not re.fullmatch(r'"[\x21\x23-\x7e\x80-\xff]*"', etag):
                return None, None
            size = int(match[1])
            if size < 1:
                return None, None
            blocks = workers * 8
            block_size = max(MIN_BLOCK_SIZE, (size + blocks - 1) // blocks)
            return Layout(response.url, size, etag, block_size), _response_filename(response)
    except HTTPError as error:
        if error.code in {400, 405, 416, 501}:
            error.close()
            return None, None
        raise


def _is_identity(response):
    return response.headers.get("Content-Encoding", "identity").strip().lower() == "identity"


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


def _single_stream(url, output_path, stop, report, add_bytes, limits):
    _check_stop(stop)
    with _request(limits, url, (stop,)) as response:
        if response.status != 200 or not _is_identity(response):
            raise TransferError("The server did not send a complete, unencoded file.")
        size = _content_length(response)
        if response.headers.get("Transfer-Encoding"):
            size = None
        report(0, size, "Single stream")
        with output_path.open("wb") as output:
            _copy_response(response, output, size, add_bytes, limits, stop)
            output.flush()
            os.fsync(output.fileno())
        return _response_filename(response)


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
            expected_range = f"bytes {first}-{end}/{layout.size}"
            if (response.status != 206 or response.url != layout.url or not _is_identity(response)
                    or response.headers.get("Content-Range", "").lower() != expected_range
                    or response.headers.get("ETag") != layout.etag
                    or _content_length(response) not in {None, size - offset}):
                raise RangeUnavailable()
            with path.open("ab") as output:
                try:
                    _copy_response(response, output, size - offset, add_bytes, limits, stop, abort)
                finally:
                    output.flush()
                    os.fsync(output.fileno())
    except HTTPError as error:
        if error.code in {400, 405, 412, 416, 501}:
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
             method=NORMAL, on_fallback=None):
    """Download inside the staging directory and return the file and suggested name."""
    stage.mkdir(exist_ok=True)
    output = stage / "assembled.part"
    if method == SEGMENTED:
        layout, name = _retry(lambda: _probe(url, workers, limits, stop), stop)
        if layout:
            try:
                _segmented(stage, output, layout, workers, stop, report, add_bytes, limits)
            except RangeUnavailable:
                _check_stop(stop)
                reason = "The server stopped honoring byte ranges or changed the file."
            else:
                return output, name
        else:
            reason = "The server did not offer usable byte ranges and a strong file identifier."
        if on_fallback is not None:
            on_fallback(reason)

    remove_stage(stage)
    stage.mkdir(exist_ok=True)
    report(0, None, "Single stream")
    name = _retry(lambda: _single_stream(url, output, stop, report, add_bytes, limits), stop)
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
