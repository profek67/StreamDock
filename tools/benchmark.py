from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from tempfile import TemporaryDirectory
from threading import Event
from time import perf_counter, sleep
from unittest.mock import patch
import re
import sys


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from streamdock import engine
from streamdock.limits import Settings, TransferLimits


MIB = 1024 * 1024
DATA = bytes(range(256)) * (16 * MIB // 256)


class BenchmarkServer(ThreadingHTTPServer):
    request_queue_size = 32


class BenchmarkHandler(BaseHTTPRequestHandler):
    def log_message(self, *_args):
        pass

    def do_GET(self):
        match = re.fullmatch(r"bytes=(\d+)-(\d+)", self.headers.get("Range", ""))
        start, end = map(int, match.groups()) if match else (0, len(DATA) - 1)
        sleep(0.035)
        self.send_response(206 if match else 200)
        self.send_header("Content-Length", str(end - start + 1))
        self.send_header("ETag", '"benchmark"')
        if match:
            self.send_header("Content-Range", f"bytes {start}-{end}/{len(DATA)}")
        self.end_headers()
        try:
            for offset in range(start, end + 1, 64 * 1024):
                sleep(0.015)
                self.wfile.write(DATA[offset:min(end + 1, offset + 64 * 1024)])
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass


def measure(server, workers, min_block):
    settings = Settings(workers=workers, per_host=workers)

    def silence(*_args):
        pass

    with TemporaryDirectory() as tmp, patch.object(engine, "MIN_BLOCK_SIZE", min_block):
        start = perf_counter()
        output, _ = engine.download(f"http://127.0.0.1:{server.server_port}/benchmark.bin", Path(tmp) / "stage",
                                    workers, Event(), silence, silence, TransferLimits(settings),
                                    method=engine.SEGMENTED)
        elapsed = perf_counter() - start
        if output.read_bytes() != DATA:
            raise RuntimeError("The benchmark output did not match the source bytes.")
    print(f"{workers:>7} {min_block // 1024:>12} {elapsed:>11.2f} {len(DATA) / MIB / elapsed:>10.2f}", flush=True)


def main():
    print("Workers  Block KiB*     Seconds      MiB/s", flush=True)
    with BenchmarkServer(("127.0.0.1", 0), BenchmarkHandler) as server, ThreadPoolExecutor() as pool:
        listening = pool.submit(server.serve_forever)
        try:
            for workers, min_block in ((1, MIB), (3, MIB), (6, 256 * 1024), (6, MIB), (6, 4 * MIB)):
                measure(server, workers, min_block)
        finally:
            server.shutdown()
        listening.result()
    print("* Minimum block size. The layout also scales with file size.")


if __name__ == "__main__":
    main()
