import tempfile
import unittest
from pathlib import Path
from time import time

from streamdock.desktop_service import dispatch, state
from streamdock.limits import Settings
from streamdock.manager import DownloadManager, Transfer
from test_transfers import PAYLOAD, serve, wait_until


class QueueFeatureTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        base = Path(temporary.name).resolve()
        self.history = base / "history"
        self.folder = base / "files"
        self.manager = DownloadManager(self.history)
        self.addCleanup(self.close)
        self.tomorrow = time() + 86400

    def close(self):
        self.manager.close()
        wait_until(lambda: self.manager.idle)

    def test_batch_previews_and_skips_invalid_and_duplicate_urls(self):
        first = "https://example.com/archive.zip"
        second = "https://example.com/notes.txt"
        self.manager.add(first, self.folder, scheduled_at=self.tomorrow)
        request = {"urls": f"{first}#part\n{second}\nftp://example.com/bad\n{second}",
                   "folder": str(self.folder)}
        preview = dispatch(self.manager, {"action": "preview_batch", **request})
        self.assertEqual([row["status"] for row in preview], ["Duplicate", "Ready", "Invalid", "Duplicate"])
        self.assertEqual(len(self.manager.snapshot()), 1)
        accepted = dispatch(self.manager, {"action": "add_batch", **request, "method": "normal",
                                           "scheduled_at": self.tomorrow})
        self.assertEqual([row["status"] for row in accepted], ["Duplicate", "Queued", "Invalid", "Duplicate"])
        self.assertEqual([job.url for job in self.manager.snapshot()], [first, second])
        self.assertEqual(len(self.manager.snapshot()), 2)

    def test_batch_rechecks_duplicates_after_preview(self):
        request = {"urls": "https://example.com/new.bin", "folder": str(self.folder)}
        self.assertEqual(dispatch(self.manager, {"action": "preview_batch", **request})[0]["status"], "Ready")
        self.manager.add(request["urls"], self.folder, scheduled_at=self.tomorrow)
        result = dispatch(self.manager, {"action": "add_batch", **request, "method": "normal",
                                         "scheduled_at": self.tomorrow})
        self.assertEqual(result[0]["status"], "Duplicate")
        self.assertEqual(len(self.manager.snapshot()), 1)

    def test_batch_normalizes_default_ports_and_empty_paths(self):
        request = {"action": "preview_batch", "folder": str(self.folder),
                   "urls": ("https://EXAMPLE.com:443\nhttps://example.com/\n"
                            "https://example.com/?edition=1\nhttps://example.com/?edition=2\n"
                            "http://example.com:80\nhttp://example.com/")}
        result = dispatch(self.manager, request)
        self.assertEqual([row["status"] for row in result],
                         ["Ready", "Duplicate", "Ready", "Ready", "Ready", "Duplicate"])

    def test_queue_order_survives_updates_and_restart(self):
        first, second = [self.manager.add(f"https://example.com/{i}.bin", self.folder,
                                          scheduled_at=self.tomorrow) for i in range(2)]
        dispatch(self.manager, {"action": "pause", "id": first})
        before = {job.id: job.queue_order for job in self.manager.snapshot()}
        self.close()
        self.manager = DownloadManager(self.history)
        dispatch(self.manager, {"action": "resume", "id": first})
        after = {job.id: job.queue_order for job in self.manager.snapshot()}
        self.assertEqual(before, after)
        self.assertLess(after[first], after[second])

    def test_automatic_folders_use_filename_and_preserve_a_manual_destination(self):
        libraries = {group: str(self.history.parent / group) for group in ("archives", "videos", "documents", "installers")}
        self.manager.configure(Settings(category_folders=libraries))
        choices = (("collection.TAR.GZ", "archives"), ("clip.mp4", "videos"), ("report.pdf", "documents"), ("setup.exe", "installers"))
        scheduled = {"scheduled_at": self.tomorrow, "automatic_folders": True}
        for name, _ in choices:
            self.manager.add("https://example.com/file", self.folder, name, **scheduled)
        self.manager.add("https://example.com/regular.zip", self.folder, scheduled_at=self.tomorrow, automatic_folders=False)
        self.manager.add("https://example.com/unknown", self.folder, **scheduled)
        self.assertEqual([job.folder for job in self.manager.snapshot()],
                         [libraries[group] for _, group in choices] + [str(self.folder), str(self.folder)])
        self.close()
        self.manager = DownloadManager(self.history)
        self.assertEqual(self.manager.settings.category_folders, libraries)

    def test_batch_preview_checks_duplicates_in_the_destination_each_rule_selects(self):
        archive_folder = self.history.parent / "Archives"
        self.manager.configure(Settings(category_folders={"archives": str(archive_folder)}))
        existing = "https://example.com/collection.zip"
        self.manager.add(existing, archive_folder, scheduled_at=self.tomorrow)
        request = {"urls": existing + "\nhttps://example.com/other.zip\nhttps://example.com/file",
                   "folder": str(self.folder), "automatic_folders": True}
        preview = dispatch(self.manager, {"action": "preview_batch", **request})
        self.assertEqual([(row["status"], row["folder"]) for row in preview],
                         [("Duplicate", str(archive_folder)), ("Ready", str(archive_folder)), ("Ready", str(self.folder))])
        result = dispatch(self.manager, {"action": "add_batch", "method": "auto", "scheduled_at": self.tomorrow, **request})
        self.assertEqual([row["status"] for row in result], ["Duplicate", "Queued", "Queued"])
        self.assertEqual([job.folder for job in self.manager.snapshot()],
                         [str(archive_folder), str(archive_folder), str(self.folder)])

    def test_scheduled_transfer_waits_then_starts_after_reopening(self):
        with serve("plain") as (server, url):
            due = time() + 1.3
            self.manager.add(url, self.folder, filename="scheduled.bin", scheduled_at=due)
            self.assertEqual(self.manager.snapshot()[0].scheduled_at, due)
            self.assertEqual(self.manager.snapshot()[0].state, "Queued")
            self.assertEqual(server.requests, [])
            self.close()
            self.manager = DownloadManager(self.history)
            self.assertEqual(self.manager.snapshot()[0].state, "Queued")
            wait_until(lambda: self.manager.snapshot()[0].state == "Completed")
            self.assertGreaterEqual(time(), due)
            self.assertEqual((self.folder / "scheduled.bin").read_bytes(), PAYLOAD)

    def test_bulk_pause_resume_and_priority_are_persisted(self):
        first, second = [self.manager.add(f"https://example.com/{i}.bin", self.folder,
                                          scheduled_at=self.tomorrow) for i in range(2)]
        dispatch(self.manager, {"action": "prioritize", "id": second})
        dispatch(self.manager, {"action": "pause_all"})
        self.assertEqual([job.state for job in self.manager.snapshot()], ["Paused", "Paused"])
        self.close()
        self.manager = DownloadManager(self.history)
        dispatch(self.manager, {"action": "resume_all"})
        jobs = {job.id: job for job in self.manager.snapshot()}
        self.assertGreater(jobs[second].priority, jobs[first].priority)
        self.assertTrue(all(job.state == "Queued" and job.scheduled_at == self.tomorrow for job in jobs.values()))

    def test_move_to_top_starts_the_selected_job_first(self):
        with serve("slow_plain") as (server, url):
            self.close()
            self.manager = DownloadManager(self.history, max_active=1)
            running = self.manager.add(url, self.folder, filename="first.bin")
            self.assertTrue(server.started.wait(3))
            second = self.manager.add(url, self.folder, filename="second.bin")
            third = self.manager.add(url, self.folder, filename="third.bin")
            dispatch(self.manager, {"action": "prioritize", "id": third})
            dispatch(self.manager, {"action": "pause", "id": running})
            server.release.set()
            wait_until(lambda: (self.folder / "third.bin").is_file())
            jobs = {job.id: job for job in self.manager.snapshot()}
            self.assertTrue(jobs[second].completed_at is None or jobs[third].completed_at <= jobs[second].completed_at)

    def test_removing_completed_history_keeps_the_file(self):
        with serve("plain") as (_, url):
            job_id = self.manager.add(url, self.folder, filename="keep.bin")
            wait_until(lambda: self.manager.snapshot()[0].state == "Completed")
            dispatch(self.manager, {"action": "remove_history", "id": job_id})
            self.assertEqual(self.manager.snapshot(), [])
            self.close()
            self.manager = DownloadManager(self.history)
            self.assertEqual(self.manager.snapshot(), [])
            self.assertEqual((self.folder / "keep.bin").read_bytes(), PAYLOAD)

    def test_segmented_fallback_reason_survives_completion(self):
        with serve("weak") as (_, url):
            self.manager.add(url, self.folder, method="segmented")
            wait_until(lambda: self.manager.snapshot()[0].state == "Completed")
            record = state(self.manager)["jobs"][0]
            self.assertEqual(record["method"], "segmented")
            self.assertEqual(record["mode"], "Single stream")
            self.assertIn("byte ranges", record["fallback_reason"])
            self.close()
            self.manager = DownloadManager(self.history)
            self.assertEqual(self.manager.snapshot()[0].fallback_reason, record["fallback_reason"])

    def test_eta_requires_a_known_remainder_and_an_active_transfer(self):
        job = Transfer("id", "https://example.com/file", str(self.folder), "file",
                       state="Downloading", mode="Parallel ranges", total=100, downloaded=20, speed=8)
        self.assertEqual(job.eta_seconds, 10)
        job.mode = "Assembling file"
        self.assertIsNone(job.eta_seconds)
        job.mode = "Single stream"
        job.total = None
        self.assertIsNone(job.eta_seconds)
