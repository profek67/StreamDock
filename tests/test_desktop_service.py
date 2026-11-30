import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from time import time
import unittest

from streamdock.files import atomic_json
from streamdock.desktop_service import dispatch
from streamdock.manager import DownloadManager


class DesktopServiceTests(unittest.TestCase):
    def test_settings_browser_handoff_and_graceful_close(self):
        with TemporaryDirectory() as data_folder:
            data = Path(data_folder)
            request_id = "d16d668f9860464b94ccc1209e86cfe6"
            inbox = data / "inbox"
            inbox.mkdir()
            link = "https://example.com/\N{GREEK SMALL LETTER DELTA}.bin"
            atomic_json(inbox / f"{request_id}.json", {"url": link})
            args = [sys.executable, "-B", "-X", "utf8", "-m", "streamdock.desktop_service",
                    "--data-dir", str(data)]
            settings = {"active": 2, "workers": 5, "per_host": 4, "speed_kib": 1000}
            requests = [
                {"action": "settings", "settings": settings},
                {"action": "snapshot"},
                {"action": "dismiss", "id": request_id},
                {"action": "snapshot"},
                {"action": "add", "url": "file:///invalid", "folder": str(data),
                 "filename": "", "method": "normal"},
                {"action": "close"},
            ]
            messages = self.exchange(args, requests)
            self.assertTrue(messages[0]["ok"])
            before, after = messages[2]["value"], messages[4]["value"]
            self.assertEqual(before["settings"], {**settings, "category_folders": {}})
            self.assertEqual(before["inbox"], {"id": request_id, "url": link})
            self.assertIsNone(after["inbox"])
            self.assertEqual(after["jobs"], [])
            self.assertFalse(messages[5]["ok"])
            self.assertIn("HTTP", messages[5]["error"])
            self.assertTrue(messages[6]["ok"])
            reopened = self.exchange(args, [{"action": "snapshot"}, {"action": "close"}])
            self.assertEqual(reopened[1]["value"]["settings"], {**settings, "category_folders": {}})

    def test_expired_browser_offer_cannot_queue_a_download(self):
        with TemporaryDirectory() as folder:
            manager = DownloadManager(Path(folder) / "history")
            try:
                request_id = "d16d668f9860464b94ccc1209e86cfe6"
                ticket = manager.data_path / "inbox" / f"{request_id}.json"
                ticket.parent.mkdir()
                url = "https://example.com/archive.zip"
                atomic_json(ticket, {"url": url, "expires_at": time() - 1})
                self.assertIsNone(dispatch(manager, {"action": "snapshot"})["inbox"])
                self.assertFalse(ticket.exists())
                with self.assertRaisesRegex(ValueError, "expired"):
                    dispatch(manager, {"action": "add", "request_id": request_id, "url": url,
                                       "folder": folder, "filename": "", "method": "normal", "scheduled_at": time() + 1000})
                self.assertEqual(manager.snapshot(), [])
            finally:
                manager.close()

    def test_snapshot_exposes_file_type_and_host_without_the_source_url(self):
        with TemporaryDirectory() as folder:
            manager = DownloadManager(Path(folder) / "history")
            try:
                url = "https://files.example.com/build.ZIP?token=private"
                manager.add(url, folder, method="normal", scheduled_at=time() + 1000)
                [job] = dispatch(manager, {"action": "snapshot"})["jobs"]
                self.assertEqual(job["category"], "archives")
                self.assertEqual(job["source_host"], "files.example.com")
                self.assertNotIn("url", job)
                self.assertNotIn("token=private", json.dumps(job))
            finally:
                manager.close()

    def test_interrupted_browser_claim_is_recovered_once(self):
        with TemporaryDirectory() as folder:
            manager = DownloadManager(Path(folder) / "history")
            try:
                request_id = "d16d668f9860464b94ccc1209e86cfe6"
                claim = manager.data_path / "inbox" / f"{request_id}.accepting"
                claim.parent.mkdir()
                url = "https://example.com/archive.zip"
                atomic_json(claim, {"url": url})
                self.assertEqual(dispatch(manager, {"action": "snapshot"})["inbox"], {"id": request_id, "url": url})
                request = {"action": "add", "request_id": request_id, "url": url, "folder": folder,
                           "filename": "", "method": "normal", "scheduled_at": time() + 1000}
                self.assertEqual(dispatch(manager, request), request_id)
                self.assertEqual(dispatch(manager, request), request_id)
                self.assertEqual(len(manager.snapshot()), 1)
                self.assertEqual(list(claim.parent.iterdir()), [])
            finally:
                manager.close()

    def exchange(self, args, requests):
        process = subprocess.run(args, input="".join(json.dumps(request) + "\n" for request in requests),
                                 capture_output=True, encoding="utf-8", timeout=10, check=True)
        messages = [json.loads(line) for line in process.stdout.splitlines()]
        self.assertEqual(len(messages), len(requests) + 1, process.stderr)
        return messages
