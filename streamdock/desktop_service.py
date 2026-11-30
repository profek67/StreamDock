"""Private JSON-lines bridge for the Windows desktop frontend."""

from argparse import ArgumentParser
from dataclasses import asdict
from pathlib import Path
from time import sleep
from urllib.parse import urlsplit
from uuid import UUID
import json
import sys

from .browser import BrowserLink, claim_link, next_link
from .files import validate_url
from .folders import category_for
from .limits import Settings
from .manager import AlreadyRunning, DownloadManager


def source_host(url):
    try:
        return urlsplit(url).hostname if isinstance(url, str) else None
    except ValueError:
        return None


def state(manager):
    jobs = manager.snapshot()
    link = next_link(manager.data_path, {job.id for job in jobs})
    inbox = {"id": link.id, "url": link.url} if link else None
    if link and link.expectation is not None:
        inbox["automatic"] = True
    return {
        "jobs": [{**{key: value for key, value in asdict(job).items()
                      if key not in {"url", "name_override", "publish_target", "publish_identity",
                                     "browser_expected_size", "browser_expected_mime", "browser_expires_at", "response_mime", "cleanup_pending"}},
                  "eta_seconds": job.eta_seconds,
                  "source_host": source_host(job.url),
                  "category": category_for(job.filename or "")}
                 for job in jobs],
        "settings": asdict(manager.settings),
        "connections": manager.connections(),
        "load_warnings": manager.load_warnings,
        "inbox": inbox,
    }


def dispatch(manager, request):
    action = request["action"]
    if action == "snapshot":
        return state(manager)
    if action == "add":
        return add_download(manager, request)
    if action == "preview_batch":
        return manager.preview_batch(request["urls"], request["folder"], request.get("automatic_folders", False))
    if action == "add_batch":
        return manager.add_batch(request["urls"], request["folder"], request["method"], request.get("scheduled_at"),
                                 request.get("automatic_folders", False))
    if action == "source_url":
        return manager.source_url(request["id"])
    if action == "pause":
        manager.pause(request["id"])
    elif action == "resume":
        manager.resume(request["id"])
    elif action == "cancel":
        manager.cancel(request["id"])
    elif action == "pause_all":
        manager.pause_all()
    elif action == "resume_all":
        manager.resume_all()
    elif action == "prioritize":
        manager.prioritize(request["id"])
    elif action == "remove_history":
        manager.remove_history(request["id"])
    elif action == "settings":
        manager.configure(Settings(**request["settings"]))
    elif action == "dismiss":
        request_id = UUID(request["id"]).hex
        BrowserLink(manager.data_path / "inbox" / f"{request_id}.json", "").dismiss()
    else:
        raise ValueError("Unknown desktop action.")
    return None


def add_download(manager, request):
    options = dict(method=request["method"], scheduled_at=request.get("scheduled_at"),
                   automatic_folders=request.get("automatic_folders", False))
    url, folder, name = request["url"], request["folder"], request["filename"]
    if not request.get("request_id"):
        return manager.add(url, folder, name, **options)
    request_id = UUID(request["request_id"]).hex
    existing = next((job for job in manager.snapshot() if job.id == request_id), None)
    if existing:
        if existing.url != validate_url(url):
            raise ValueError("The download link does not match the browser offer.")
        return request_id
    with claim_link(manager.data_path, request_id, url) as link:
        return manager.add(url, folder, name, request_id=request_id, browser_expectation=link.expectation, **options)


def reply(*, value=None, error=None, code=None):
    print(json.dumps({"ok": error is None, "value": value, "error": error, "code": code}), flush=True)


def main():
    parser = ArgumentParser()
    parser.add_argument("--data-dir", type=Path)
    args = parser.parse_args()

    try:
        manager = DownloadManager(data_path=args.data_dir)
    except AlreadyRunning as error:
        reply(error=str(error), code="already_running")
        return
    except (OSError, RuntimeError) as error:
        reply(error=str(error))
        return

    try:
        reply()
        for line in sys.stdin:
            try:
                request = json.loads(line)
                if request.get("action") == "close":
                    manager.close()
                    while not manager.idle:
                        sleep(0.05)
                    reply()
                    break
                reply(value=dispatch(manager, request))
            except (OSError, RuntimeError, ValueError, TypeError, KeyError, AttributeError) as error:
                reply(error=str(error))
    finally:
        manager.close()


if __name__ == "__main__":
    main()
