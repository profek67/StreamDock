import json
import os
import re
import stat
from pathlib import Path
from tempfile import NamedTemporaryFile
from urllib.parse import unquote, urlsplit


def atomic_json(path: Path, data):
    temporary = None
    try:
        with NamedTemporaryFile("w", encoding="utf-8", dir=path.parent, prefix=f"{path.stem}-",
                                suffix=".tmp", delete=False) as handle:
            temporary = Path(handle.name)
            json.dump(data, handle, ensure_ascii=False)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary, path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def read_json(path: Path):
    return json.loads(path.read_text(encoding="utf-8"))


def media_type(value):
    if not isinstance(value, str):
        return ""
    value = value.split(";", 1)[0].strip().lower()
    return value if re.fullmatch(r"[a-z0-9!#$&^_.+-]+/[a-z0-9!#$&^_.+-]+", value) else ""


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


def stage_is_link(stage: Path):
    try:
        info = stage.lstat()
    except FileNotFoundError:
        return False
    mount_point = getattr(stat, "IO_REPARSE_TAG_MOUNT_POINT", None)
    return stat.S_ISLNK(info.st_mode) or (mount_point is not None and getattr(info, "st_reparse_tag", 0) == mount_point)


def remove_stage(stage: Path):
    if stage_is_link(stage) or not stage.is_dir():
        return
    for path in stage.iterdir():
        if (path.name in {"layout.json", "layout.tmp", "stream.json", "stream.tmp", "assembled.part"}
                or re.fullmatch(r"block-\d+\.part|(?:stream|layout)-[a-z0-9_]{8}\.tmp", path.name)):
            path.unlink()
    try:
        stage.rmdir()
    except OSError:
        pass
