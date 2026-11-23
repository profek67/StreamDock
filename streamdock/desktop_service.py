"""Private JSON-lines bridge for the Windows desktop frontend."""

from argparse import ArgumentParser
from dataclasses import asdict
from pathlib import Path
from time import sleep
from uuid import UUID
import json
import sys

from .browser import BrowserLink, next_link
from .limits import Settings
from .manager import AlreadyRunning, DownloadManager


def state(manager):
    jobs = manager.snapshot()
    link = next_link(manager.data_path, {job.id for job in jobs})
    return {
        "jobs": [{**{key: value for key, value in asdict(job).items()
                      if key not in {"url", "name_override", "publish_target", "publish_identity"}},
                  "eta_seconds": job.eta_seconds}
                 for job in jobs],
        "settings": asdict(manager.settings),
        "connections": manager.connections(),
        "load_warnings": manager.load_warnings,
        "inbox": {"id": link.id, "url": link.url} if link else None,
    }


def dispatch(manager, request):
    action = request["action"]
    if action == "snapshot":
        return state(manager)
    if action == "add":
        return manager.add(request["url"], request["folder"], request["filename"],
                           method=request["method"], request_id=request.get("request_id"),
                           scheduled_at=request.get("scheduled_at"))
    if action == "preview_batch":
        return manager.preview_batch(request["urls"], request["folder"])
    if action == "add_batch":
        return manager.add_batch(request["urls"], request["folder"], request["method"], request.get("scheduled_at"))
    if action == "pause":
        manager.pause(request["id"])
    elif action == "resume":
        manager.resume(request["id"])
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
