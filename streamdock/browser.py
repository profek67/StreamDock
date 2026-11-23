from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from time import time
from uuid import UUID

from .files import media_type, read_json, validate_url


@dataclass(frozen=True)
class BrowserLink:
    path: Path
    url: str
    expectation: tuple[int, str, float] | None = None

    @property
    def id(self):
        return self.path.stem

    def dismiss(self):
        self.path.unlink(missing_ok=True)


class ExpiredBrowserLink(ValueError):
    pass


def _read_link(path):
    record = read_json(path)
    expires = record.get("expires_at")
    if expires is not None and (type(expires) not in {int, float} or not time() < expires):
        raise ExpiredBrowserLink("This browser offer has expired.")
    expectation = None
    if expires is not None:
        size = record.get("expectedBytes")
        mime = media_type(record.get("expectedMime"))
        if type(size) is not int or size <= 0 or not mime:
            raise ValueError("The browser could not identify this download.")
        expectation = (size, mime, expires)
    return BrowserLink(path, validate_url(record["url"]), expectation)


@contextmanager
def claim_link(data_path, request_id, url):
    pending = data_path / "inbox" / f"{UUID(request_id).hex}.json"
    claim = pending.with_suffix(".accepting")
    try:
        pending.rename(claim)
    except FileNotFoundError as error:
        raise ExpiredBrowserLink("This browser offer expired or was dismissed.") from error
    keep = True
    try:
        link = _read_link(claim)
        if link.url != validate_url(url):
            raise ValueError("The download link does not match the browser offer.")
        yield link
        keep = False
    except ExpiredBrowserLink:
        keep = False
        raise
    finally:
        if keep:
            claim.rename(pending)
        else:
            # A successful queue operation is already durable even if cleanup needs a retry.
            try:
                claim.unlink(missing_ok=True)
            except OSError:
                pass


def _recover_claims(inbox, accepted):
    for claim in inbox.glob("*.accepting"):
        try:
            if UUID(claim.stem).hex != claim.stem:
                continue
            pending = claim.with_suffix(".json")
            if claim.stem in accepted or pending.exists():
                claim.unlink(missing_ok=True)
            else:
                _read_link(claim)
                claim.rename(pending)
        except ExpiredBrowserLink:
            try:
                claim.unlink(missing_ok=True)
            except OSError:
                pass
        except (OSError, KeyError, TypeError, AttributeError, ValueError):
            continue


def next_link(data_path, accepted):
    inbox = data_path / "inbox"
    _recover_claims(inbox, accepted)
    for path in sorted(inbox.glob("*.json")):
        try:
            if UUID(path.stem).hex != path.stem:
                continue
            if path.stem in accepted:
                path.unlink(missing_ok=True)
                continue
            return _read_link(path)
        except ExpiredBrowserLink:
            try:
                path.unlink(missing_ok=True)
            except OSError:
                pass
        except (OSError, KeyError, TypeError, AttributeError, ValueError):
            continue
    return None
