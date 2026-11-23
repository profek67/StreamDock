import json
import os
from pathlib import Path
import struct
import subprocess
import tempfile
import time
import unittest


ROOT = Path(__file__).resolve().parents[1]
CSC = Path(os.environ.get("WINDIR", "")) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
ORIGIN = "chrome-extension://test/"
REQUEST = "1529806b91e441ae9492fbbfc3738d18"
LINK = "https://example.com/archive.zip"


@unittest.skipUnless(CSC.is_file(), "Requires the Windows .NET Framework compiler")
class BrowserPromptHost(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(cls.temp.cleanup)
        cls.bin = Path(cls.temp.name)
        identity = cls.bin / "Identity.cs"
        identity.write_text(f'internal class BrowserIdentity {{public const string Origin="{ORIGIN}";}}')
        cls.host = cls.bin / "Host.exe"
        subprocess.run([CSC, "/nologo", "/r:System.Web.Extensions.dll", f"/out:{cls.host}",
                        identity, ROOT / "installer/Launchers.cs"], check=True)
        stub = cls.bin / "Desktop.cs"
        stub.write_text("internal class Desktop {public static void Main() {}}")
        subprocess.run([CSC, "/nologo", f"/out:{cls.bin / 'StreamDock.exe'}", stub], check=True)

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.appdata = Path(folder.name)
        self.data = self.appdata / "StreamDock"
        self.inbox = self.data / "inbox"
        self.inbox.mkdir(parents=True)
        self.ticket = self.inbox / f"{REQUEST}.json"

    def begin(self, watch=False):
        process = subprocess.Popen(
            [self.host, ORIGIN], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            env={**os.environ, "LOCALAPPDATA": str(self.appdata)},
        )
        self.addCleanup(process.__exit__, None, None, None)
        self.addCleanup(process.kill)
        message = json.dumps({"downloadUrl": LINK, "requestId": REQUEST, "watchOnly": watch,
                              "expectedBytes": 8, "expectedMime": "application/zip"}).encode()
        process.stdin.write(struct.pack("<I", len(message)) + message)
        process.stdin.flush()
        return process

    def reply(self, process):
        data, _ = process.communicate(timeout=7)
        self.assertEqual(len(data) - 4, struct.unpack("<I", data[:4])[0])
        return json.loads(data[4:])

    def write_job(self, state, url=LINK, **overrides):
        output = self.appdata / "archive.zip"
        output.write_bytes(b"received")
        job = {"id": REQUEST, "url": url, "state": state, "folder": str(self.appdata),
               "response_mime": "application/zip", "total": 8, "final_path": str(output), **overrides}
        (self.data / f"{REQUEST}.json").write_text(json.dumps(job))

    def test_native_host_waits_for_desktop_and_bytes(self):
        process = self.begin()
        deadline = time.monotonic() + 3
        while not self.ticket.exists() and time.monotonic() < deadline and process.poll() is None:
            time.sleep(0.02)
        self.assertTrue(self.ticket.exists(), "the selected request must reach the desktop inbox")
        ticket = json.loads(self.ticket.read_text())
        self.assertEqual(ticket["url"], LINK)
        self.assertEqual((ticket.get("expectedBytes"), ticket.get("expectedMime")), (8, "application/zip"))
        self.write_job("Downloading")
        self.ticket.unlink()
        stage = self.appdata / f".streamdock-{REQUEST}"
        stage.mkdir()
        block = stage / "block-0.part"
        block.touch()
        with self.assertRaises(subprocess.TimeoutExpired):
            process.wait(timeout=0.65)
        block.write_bytes(b"received")
        reply = self.reply(process)
        self.assertIs(reply.get("transferred"), True)
        self.assertEqual(reply.get("requestId"), REQUEST)

    def test_recovery_checks_the_existing_job_and_never_relaunches(self):
        for state, url, transferred in [("Completed", LINK, True), ("Failed", LINK, False),
                                        ("Completed", LINK + "?edited", False)]:
            with self.subTest(state=state, url=url):
                self.write_job(state, url)
                self.assertEqual(self.reply(self.begin(watch=True)).get("transferred", False), transferred)
                self.assertEqual(list(self.inbox.iterdir()), [])

    def test_dismissing_the_desktop_request_releases_the_browser(self):
        self.ticket.write_text(json.dumps({"url": LINK}))
        process = self.begin(watch=True)
        self.ticket.unlink()
        self.assertFalse(self.reply(process).get("transferred"))

    def test_unverified_completed_responses_never_replace_the_browser_download(self):
        for changes in [{"response_mime": "text/html"}, {"total": 30}, {"response_mime": ""},
                        {"total": None}, {"final_path": str(self.appdata / "missing.zip")}]:
            with self.subTest(changes=changes):
                self.write_job("Completed", **changes)
                self.assertFalse(self.reply(self.begin(watch=True)).get("transferred"))
