from dataclasses import dataclass
from pathlib import Path
from uuid import UUID

from .files import read_json, validate_url


@dataclass(frozen=True)
class BrowserLink:
    path: Path
    url: str

    @property
    def id(self):
        return self.path.stem

    def dismiss(self):
        self.path.unlink(missing_ok=True)


def next_link(data_path, accepted):
    for path in sorted((data_path / "inbox").glob("*.json")):
        try:
            if UUID(path.stem).hex != path.stem:
                continue
            if path.stem in accepted:
                path.unlink(missing_ok=True)
                continue
            url = validate_url(read_json(path)["url"])
            return BrowserLink(path, url)
        except (OSError, KeyError, TypeError, AttributeError, ValueError):
            continue
    return None
