from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Event, Lock, Thread
from time import monotonic, sleep, time
import os
import re
import unittest

from streamdock.engine import MIN_BLOCK_SIZE, NORMAL, SEGMENTED
from streamdock.browser import next_link
from streamdock.files import atomic_json, read_json
from streamdock.limits import Settings
from streamdock.manager import DownloadManager, _identity


PAYLOAD = (bytes(range(251)) * 22000)[:5 * MIN_BLOCK_SIZE + 113]
OTHER_PAYLOAD = PAYLOAD[::-1]


class DownloadServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, mode):
        super().__init__(("127.0.0.1", 0), Handler)
        self.mode = mode
        self.etag = '"v1"'
        self.payload = PAYLOAD
        self.mime = None
        self.requests = []
        self.lock = Lock()
        self.release = Event()
        self.started = Event()
        self.simultaneous = 0
        self.max_simultaneous = 0
        self.dropped = False


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_args):
        pass

    def do_GET(self):
        server = self.server
        if server.mode == "redirect" and self.path == "/transfer.bin":
            self.send_response(302)
            self.send_header("Location", "/final.bin")
            self.end_headers()
            return
        match = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", ""))
        limits = tuple(map(int, match.groups())) if match else None
        probe = limits == (0, 0) and "If-Range" not in self.headers
        with server.lock:
            server.requests.append((limits, self.headers.get("If-Range")))
        if server.mode == "failure":
            self.send_error(404)
            return
        data = server.payload
        supports_ranges = server.mode not in {"plain", "empty", "chunked"}
        if server.mode == "empty":
            data = b""
        if limits and supports_ranges and (probe or server.mode != "ignore_after_probe"):
            start, end = limits
            self.send_response(206)
            self.send_header("Content-Range", f"bytes {start}-{end}/{len(data)}")
            self.send_header("ETag", server.etag if server.mode != "weak" else 'W/"v1"')
            data = data[start:end + 1]
        else:
            self.send_response(200)
            if server.mode == "slow_resumable":
                self.send_header("ETag", server.etag)
        self.send_header("Content-Disposition", 'attachment; filename="server.bin"')
        if server.mime:
            self.send_header("Content-Type", server.mime)
        chunked = server.mode == "chunked"
        if chunked:
            self.send_header("Transfer-Encoding", "chunked")
        elif limits and not probe and server.mode == "bad_range_length":
            self.send_header("Content-Length", "invalid")
        else:
            self.send_header("Content-Length", str(len(data)))
        self.end_headers()

        if chunked:
            try:
                for offset in range(0, len(data), 65536):
                    chunk = data[offset:offset + 65536]
                    self.wfile.write(f"{len(chunk):x}\r\n".encode() + chunk + b"\r\n")
                self.wfile.write(b"0\r\n\r\n")
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                pass
            return

        with server.lock:
            if limits and not probe:
                server.simultaneous += 1
                server.max_simultaneous = max(server.simultaneous, server.max_simultaneous)
            drop = server.mode == "drop" and limits and not probe and not server.dropped
            if drop:
                server.dropped = True
        try:
            if drop:
                self.wfile.write(data[:32768])
                return
            if (limits and not probe and server.mode == "slow") or (not limits and server.mode in {"slow_plain", "slow_resumable"}):
                self.wfile.write(data[:32768])
                server.started.set()
                server.release.wait(5)
                self.wfile.write(data[32768:65536])
                sleep(0.03)
                self.wfile.write(data[65536:])
            else:
                self.wfile.write(data)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass
        finally:
            if limits and not probe:
                with server.lock:
                    server.simultaneous -= 1


@contextmanager
def serve(mode):
    server = DownloadServer(mode)
    worker = Thread(target=server.serve_forever, daemon=True)
    worker.start()
    try:
        yield server, f"http://127.0.0.1:{server.server_port}/transfer.bin"
    finally:
        server.release.set()
        server.shutdown()
        server.server_close()
        worker.join()


def wait_until(condition, timeout=10):
    deadline = monotonic() + timeout
    while monotonic() < deadline:
        if result := condition():
            return result
        sleep(0.02)
    raise AssertionError("The transfer did not reach the expected state.")


def get_job(manager, job_id):
    return next(job for job in manager.snapshot() if job.id == job_id)


def finished(manager, job_id):
    def terminal():
        job = get_job(manager, job_id)
        return job if job.state in {"Completed", "Failed"} else None
    return wait_until(terminal)


class TransferTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        base = Path(temporary.name)
        self.history = base / "history"
        self.folder = base / "downloads"
        self.manager = DownloadManager(self.history, max_active=1, workers=3)

    def tearDown(self):
        self.manager.close()
        wait_until(lambda: self.manager.idle)

    def assertFile(self, job_id, data=PAYLOAD):
        job = finished(self.manager, job_id)
        self.assertEqual(job.state, "Completed", job.error)
        self.assertEqual(Path(job.final_path).read_bytes(), data)
        self.assertEqual(job.downloaded, len(data))
        wait_until(lambda: self.manager.idle)
        self.assertFalse(job.stage.exists())
        return job

    def pause_partial(self, server, job_id):
        self.assertTrue(server.started.wait(5))
        wait_until(lambda: server.max_simultaneous >= 2)
        wait_until(lambda: get_job(self.manager, job_id).downloaded > 0)
        self.manager.pause(job_id)
        server.release.set()
        wait_until(lambda: self.manager.idle)
        job = get_job(self.manager, job_id)
        self.assertEqual(job.state, "Paused")
        self.assertTrue(0 < job.downloaded < len(server.payload))
        self.assertTrue(list(job.stage.glob("block-*.part")))
        self.assertGreater(len(job.parts), 1)
        self.assertEqual(sum(written for written, _ in job.parts), job.downloaded)
        self.assertEqual(sum(size for _, size in job.parts), len(server.payload))
        self.assertTrue(any(0 < written < size for written, size in job.parts))

    def test_parallel_pause_and_resume_after_restart(self):
        with serve("slow") as (server, url):
            server.payload = PAYLOAD * 2
            job_id = self.manager.add(url, self.folder, method=SEGMENTED)
            self.pause_partial(server, job_id)
            elapsed_before_restart = get_job(self.manager, job_id).elapsed_seconds
            parts_before_restart = get_job(self.manager, job_id).parts
            self.assertGreater(elapsed_before_restart, 0)
            offsets = {
                int(part.stem.split("-")[1]) * MIN_BLOCK_SIZE + part.stat().st_size
                for part in get_job(self.manager, job_id).stage.glob("block-*.part")
                if 0 < part.stat().st_size < MIN_BLOCK_SIZE
            }
            self.assertTrue(offsets)
            self.manager.close()
            record_path = self.history / f"{job_id}.json"
            legacy = read_json(record_path)
            del legacy["method"]
            atomic_json(record_path, legacy)
            self.manager = DownloadManager(self.history, max_active=1, workers=3)
            self.assertEqual(get_job(self.manager, job_id).method, SEGMENTED)
            self.assertEqual(get_job(self.manager, job_id).elapsed_seconds, elapsed_before_restart)
            self.assertEqual(get_job(self.manager, job_id).parts, parts_before_restart)
            server.mode = "normal"
            before = len(server.requests)
            self.manager.configure(Settings(active=1, workers=1, per_host=2))
            self.manager.resume(job_id)
            completed = self.assertFile(job_id, server.payload)
            self.assertGreater(completed.elapsed_seconds, elapsed_before_restart)
            self.assertEqual(len(completed.parts), len(parts_before_restart))
            self.assertTrue(all(written == size for written, size in completed.parts))
            requests = server.requests[before:]
            self.assertEqual(requests[0], ((0, 0), None))
            actual_offsets = {limits[0] for limits, tag in requests if limits and tag == '"v1"'}
            self.assertTrue(offsets <= actual_offsets)

    def test_changed_etag_discards_saved_blocks(self):
        with serve("slow") as (server, url):
            job_id = self.manager.add(url, self.folder, method=SEGMENTED)
            self.pause_partial(server, job_id)
            server.mode, server.etag, server.payload = "normal", '"v2"', OTHER_PAYLOAD
            self.manager.resume(job_id)
            self.assertFile(job_id, OTHER_PAYLOAD)

    def test_retry_starts_at_the_byte_after_short_response(self):
        with serve("drop") as (server, url):
            job_id = self.manager.add(url, self.folder, method=SEGMENTED)
            self.assertFile(job_id)
            offsets = [limits[0] for limits, tag in server.requests if limits and tag]
            self.assertTrue(any(offset % MIN_BLOCK_SIZE == 32768 for offset in offsets))

    def test_single_stream_fallbacks_keep_exact_file_contents(self):
        for mode in ("plain", "weak", "ignore_after_probe", "empty", "chunked"):
            with self.subTest(mode=mode), serve(mode) as (server, url):
                job_id = self.manager.add(url, self.folder, method=SEGMENTED)
                job = self.assertFile(job_id, b"" if mode == "empty" else PAYLOAD)
                self.assertEqual(job.mode, "Single stream")
                self.assertEqual(job.parts, ())
                self.assertIn((None, None), server.requests)

    def test_default_download_uses_one_get_even_when_ranges_are_supported(self):
        with serve("normal") as (server, url):
            before = time()
            job_id = self.manager.add(url, self.folder)
            job = self.assertFile(job_id)
            self.assertEqual(job.method, NORMAL)
            self.assertEqual(job.mode, "Single stream")
            self.assertEqual(job.parts, ())
            self.assertEqual(server.requests, [(None, None)])
            self.assertGreater(job.elapsed_seconds, 0)
            self.assertLessEqual(before, job.completed_at)
            self.assertLessEqual(job.completed_at, time())
        self.manager.close()
        self.manager = DownloadManager(self.history)
        restored = get_job(self.manager, job_id)
        self.assertEqual(restored.elapsed_seconds, job.elapsed_seconds)
        self.assertEqual(restored.completed_at, job.completed_at)

    def test_older_history_shows_when_the_record_was_saved(self):
        with serve("plain") as (_server, url):
            job_id = self.manager.add(url, self.folder)
            self.assertFile(job_id)
        self.manager.close()
        record_path = self.history / f"{job_id}.json"
        record = read_json(record_path)
        for field in ("elapsed_seconds", "completed_at", "history_saved_at"):
            record.pop(field)
        atomic_json(record_path, record)
        saved = 1735689600
        os.utime(record_path, (saved, saved))
        self.manager = DownloadManager(self.history)
        job = get_job(self.manager, job_id)
        self.assertIsNone(job.elapsed_seconds)
        self.assertIsNone(job.completed_at)
        self.assertEqual(job.history_saved_at, saved)

    def test_normal_resume_starts_a_new_full_request(self):
        with serve("slow_plain") as (server, url):
            job_id = self.manager.add(url, self.folder)
            self.assertTrue(server.started.wait(5))
            wait_until(lambda: get_job(self.manager, job_id).downloaded > 0)
            self.manager.pause(job_id)
            server.release.set()
            wait_until(lambda: self.manager.idle)
            self.assertEqual(get_job(self.manager, job_id).state, "Paused")
            server.mode = "normal"
            self.manager.resume(job_id)
            self.assertFile(job_id)
            self.assertEqual(server.requests, [(None, None), (None, None)])

    def test_normal_resumes_from_verified_bytes_after_reopening(self):
        with serve("slow_resumable") as (server, url):
            job_id = self.manager.add(url, self.folder)
            self.assertTrue(server.started.wait(5))
            wait_until(lambda: get_job(self.manager, job_id).downloaded > 0)
            self.manager.pause(job_id)
            server.release.set()
            wait_until(lambda: self.manager.idle)
            saved = get_job(self.manager, job_id).downloaded
            self.assertGreater(saved, 0)
            self.assertLess(saved, len(PAYLOAD))
            self.manager.close()
            self.manager = DownloadManager(self.history)
            server.mode = "normal"
            self.manager.resume(job_id)
            job = self.assertFile(job_id)
            self.assertEqual(job.mode, "Single stream")
            self.assertEqual(job.parts, ())
            self.assertEqual(server.requests, [(None, None), ((saved, len(PAYLOAD) - 1), '"v1"')])

    def test_normal_resume_rejects_a_changed_representation(self):
        with serve("slow_resumable") as (server, url):
            job_id = self.manager.add(url, self.folder)
            self.assertTrue(server.started.wait(5))
            wait_until(lambda: get_job(self.manager, job_id).downloaded > 0)
            self.manager.pause(job_id)
            server.release.set()
            wait_until(lambda: self.manager.idle)
            saved = get_job(self.manager, job_id).downloaded
            server.mode, server.etag, server.payload = "normal", '"v2"', OTHER_PAYLOAD
            self.manager.resume(job_id)
            self.assertFile(job_id, OTHER_PAYLOAD)
            self.assertEqual(server.requests, [(None, None), ((saved, len(PAYLOAD) - 1), '"v1"'), (None, None)])

    def test_normal_resume_restarts_when_partial_response_has_an_invalid_length(self):
        with serve("slow_resumable") as (server, url):
            job_id = self.manager.add(url, self.folder)
            self.assertTrue(server.started.wait(5))
            wait_until(lambda: get_job(self.manager, job_id).downloaded > 0)
            self.manager.pause(job_id)
            server.release.set()
            wait_until(lambda: self.manager.idle)
            offset = get_job(self.manager, job_id).downloaded
            server.mode = "bad_range_length"
            self.manager.resume(job_id)
            self.assertFile(job_id)
            self.assertEqual(server.requests, [(None, None), ((offset, len(PAYLOAD) - 1), '"v1"'), (None, None)])

    def test_normal_metadata_does_not_follow_a_preexisting_temp_link(self):
        outside = self.history.parent / "unrelated.txt"
        outside.write_bytes(b"original")
        target = self.history.parent / "stream.json"
        try:
            os.link(outside, target.with_suffix(".tmp"))
        except (OSError, NotImplementedError) as error:
            self.skipTest(f"Hard links are unavailable: {error}")
        atomic_json(target, {"type": "download"})
        self.assertEqual(outside.read_bytes(), b"original")
        self.assertEqual(read_json(target), {"type": "download"})

    def test_browser_handoff_rejects_a_login_page_before_publication(self):
        with serve("normal") as (server, url):
            server.mime = "text/html"
            expected = (len(PAYLOAD), "application/zip", time() + 10)
            job = self.manager.add(url, self.folder, "supposed.zip", browser_expectation=expected)
            result = finished(self.manager, job)
            self.assertEqual(result.state, "Failed")
            self.assertIn("browser", result.error.lower())
            self.assertFalse((self.folder / "supposed.zip").exists())

    def test_browser_handoff_records_verified_response_metadata(self):
        with serve("normal") as (server, url):
            server.mime = "application/zip; example=1"
            expected = (len(PAYLOAD), "application/zip", time() + 10)
            job = self.manager.add(url, self.folder, "verified.zip", browser_expectation=expected)
            result = self.assertFile(job)
            self.assertEqual(result.response_mime, "application/zip")
            persisted = read_json(self.history / f"{job}.json")
            self.assertEqual(persisted["total"], len(PAYLOAD))
            self.assertEqual(persisted["response_mime"], "application/zip")

    def test_expired_browser_handoff_does_not_start_when_a_slot_opens(self):
        self.manager.configure(Settings(active=1))
        with serve("slow_plain") as (server, url):
            active = self.manager.add(url, self.folder, "first.bin")
            self.assertTrue(server.started.wait(5))
            deadline = time() + 0.3
            queued = self.manager.add(url, self.folder, "late.bin",
                                      browser_expectation=(len(PAYLOAD), "application/zip", deadline))
            wait_until(lambda: time() >= deadline)
            self.manager.pause(active)
            server.release.set()
            result = finished(self.manager, queued)
            self.assertEqual(result.state, "Failed")
            self.assertIn("timed out", result.error)
            self.assertEqual(server.requests, [(None, None)])

    def test_auto_selects_normal_for_small_files_and_segments_large_eligible_files(self):
        with serve("normal") as (server, url):
            small = self.manager.add(url, self.folder, "small.bin", method="auto")
            self.assertEqual(self.assertFile(small).mode, "Single stream")
            self.assertEqual(server.requests, [((0, 0), None), (None, None)])
            server.requests.clear()
            server.payload = PAYLOAD + OTHER_PAYLOAD
            large = self.manager.add(url, self.folder, "large.bin", method="auto")
            self.assertEqual(self.assertFile(large, server.payload).mode, "Assembling file")
            self.assertGreater(server.max_simultaneous, 0)
            self.assertTrue(all(byte_range is not None for byte_range, _etag in server.requests))

    def test_existing_files_are_kept_and_errors_can_be_retried(self):
        with serve("failure") as (server, url):
            self.folder.mkdir()
            existing = self.folder / "save.bin"
            existing.write_bytes(b"existing")
            job_id = self.manager.add(url, self.folder, "save.bin")
            job = finished(self.manager, job_id)
            self.assertEqual(job.state, "Failed")
            self.assertIn("404", job.error)
            server.mode = "plain"
            self.manager.resume(job_id)
            job = self.assertFile(job_id)
            self.assertEqual(Path(job.final_path).name, "save (1).bin")
            self.assertEqual(existing.read_bytes(), b"existing")

    def test_queue_limits_and_queued_pause(self):
        with serve("slow") as (server, url):
            first = self.manager.add(url, self.folder, method=SEGMENTED)
            second = self.manager.add(url, self.folder, method=SEGMENTED)
            self.assertEqual(get_job(self.manager, second).state, "Queued")
            self.manager.pause(second)
            self.assertEqual(get_job(self.manager, second).state, "Paused")
            self.assertTrue(server.started.wait(5))
            server.release.set()
            self.assertFile(first)
            self.manager.resume(second)
            self.assertFile(second)

    def test_recovers_when_interrupted_after_publishing(self):
        with serve("plain") as (_server, url):
            job_id = self.manager.add(url, self.folder)
            job = self.assertFile(job_id)
        self.manager.close()
        record = self.history / f"{job_id}.json"
        data = read_json(record)
        data.update(state="Downloading", final_path="", publish_target=job.final_path,
                    publish_identity=_identity(Path(job.final_path)))
        atomic_json(record, data)
        self.manager = DownloadManager(self.history, max_active=1, workers=3)
        recovered = self.assertFile(job_id)
        self.assertEqual(recovered.final_path, job.final_path)
        self.assertEqual(recovered.completed_at, job.completed_at)
        self.assertEqual(recovered.elapsed_seconds, job.elapsed_seconds)
        self.assertEqual(len(list(self.folder.iterdir())), 1)

    def test_history_disallows_concurrent_instances(self):
        with self.assertRaisesRegex(RuntimeError, "already open"):
            DownloadManager(self.history)

    def test_per_host_limit_across_downloads_and_redirects(self):
        self.manager.configure(Settings(active=2, workers=3, per_host=1))
        with serve("slow") as (server, url), serve("redirect") as (other, second_url):
            first = self.manager.add(url, self.folder, method=SEGMENTED)
            self.assertTrue(server.started.wait(5))
            second = self.manager.add(second_url, self.folder, method=SEGMENTED)
            self.assertEqual(self.manager.connections(), {"127.0.0.1": 1})
            self.assertEqual(get_job(self.manager, second).state, "Downloading")
            self.assertEqual(get_job(self.manager, second).downloaded, 0)
            sleep(0.15)
            with other.lock:
                self.assertEqual(other.requests, [])
            server.release.set()
            self.assertFile(first)
            job = self.assertFile(second)
            self.assertEqual(job.mode, "Assembling file")

    def test_speed_limit_is_shared_and_persists(self):
        self.manager.configure(Settings(active=2, workers=2, per_host=4, speed_kib=256))
        with serve("plain") as (server, url):
            server.payload = PAYLOAD[:256 * 1024]
            start = monotonic()
            jobs = [self.manager.add(url, self.folder) for _ in range(2)]
            for job in jobs:
                self.assertFile(job, server.payload)
            self.assertGreaterEqual(monotonic() - start, 1.85)
        self.manager.close()
        self.manager = DownloadManager(self.history)
        self.assertEqual(self.manager.settings, Settings(active=2, workers=2, per_host=4, speed_kib=256))

    def test_browser_handoff_waits_for_confirmation_and_deduplicates(self):
        with serve("plain") as (_server, url):
            inbox = self.history / "inbox"
            inbox.mkdir()
            record = inbox / "4d655a29a2174fd49cf4bfda23a7103b.json"
            atomic_json(record, {"url": url})
            request = next_link(self.history, set())
            self.assertEqual(request.url, url)
            self.assertEqual(self.manager.snapshot(), [])
            first = self.manager.add(request.url, self.folder, request_id=request.id)
            second = self.manager.add(request.url, self.folder, request_id=request.id)
            self.assertEqual(first, second)
            self.assertIsNone(next_link(self.history, {first}))
            self.assertFalse(record.exists())
            self.assertFile(first)
