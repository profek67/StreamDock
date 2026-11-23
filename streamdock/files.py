import json
import os
import re
from pathlib import Path
from urllib.parse import unquote, urlsplit


def atomic_json(path: Path, data):
    temporary = path.with_suffix(".tmp")
    with temporary.open("w", encoding="utf-8") as handle:
        json.dump(data, handle, ensure_ascii=False)
        handle.flush()
        os.fsync(handle.fileno())
    os.replace(temporary, path)


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def clean_filename(name: str) -> str:
    leaf = re.split(r"[/\\]", name)[-1]
    leaf = re.sub(r'[<>:"|?*\x00-\x1f]', "_", leaf).strip(" .")[:150].rstrip(" .")
    if leaf.split(".", 1)[0].rstrip().upper() in {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        *(f"{prefix}{digit}" for prefix in ("COM", "LPT") for digit in "123456789¹²³"),
    }:
        leaf = f"_{leaf}"
    return leaf or "download"


def filename_from_url(url: str) -> str:
    return clean_filename(unquote(urlsplit(url).path.rsplit("/", 1)[-1]))


def validate_url(url: str) -> str:
    value = url.strip()
    try:
        parsed = urlsplit(value)
        if (parsed.scheme in {"http", "https"} and parsed.hostname and
                parsed.username is None and parsed.password is None and
                not any(char.isspace() or ord(char) < 32 for char in value)):
            parsed.port
            return parsed._replace(fragment="").geturl()
    except ValueError:
        pass
    raise ValueError("Enter a valid HTTP or HTTPS download link.")


def remove_stage(stage: Path):
    if not stage.is_dir() or stage.is_symlink():
        return
    for path in stage.iterdir():
        if (path.name in {"layout.json", "layout.tmp", "assembled.part"}
                or re.fullmatch(r"block-\d+\.part", path.name)):
            path.unlink()
    try:
        stage.rmdir()
    except OSError:
        pass
