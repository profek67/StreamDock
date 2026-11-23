import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest

from streamdock.files import atomic_json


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
            self.assertEqual(before["settings"], settings)
            self.assertEqual(before["inbox"], {"id": request_id, "url": link})
            self.assertIsNone(after["inbox"])
            self.assertEqual(after["jobs"], [])
            self.assertFalse(messages[5]["ok"])
            self.assertIn("HTTP", messages[5]["error"])
            self.assertTrue(messages[6]["ok"])
            reopened = self.exchange(args, [{"action": "snapshot"}, {"action": "close"}])
            self.assertEqual(reopened[1]["value"]["settings"], settings)

    def exchange(self, args, requests):
        process = subprocess.run(args, input="".join(json.dumps(request) + "\n" for request in requests),
                                 capture_output=True, encoding="utf-8", timeout=10, check=True)
        messages = [json.loads(line) for line in process.stdout.splitlines()]
        self.assertEqual(len(messages), len(requests) + 1, process.stderr)
        return messages
