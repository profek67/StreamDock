import base64
import hashlib
import json
import os
from io import BytesIO
from pathlib import Path
from shutil import copyfile, which
from subprocess import run
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from uuid import uuid4
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]
SOURCES = ROOT / "installer"
DESKTOP = ROOT / "desktop"
ICON = DESKTOP / "Assets" / "StreamDock.ico"
# Python Software Foundation release checksums: https://www.python.org/downloads/release/python-3149/
PYTHON_VERSION = "3.14.9"
PYTHON_ARCHIVE = f"python-{PYTHON_VERSION}-embed-amd64.zip"
PYTHON_SHA256 = "3c01d7cfc666f746a6f064f60fb2156ab0ec464d3d738ab796371a46a9bb24a2"
WEBVIEW_VERSION = "1.0.4370.26"
WEBVIEW_SHA256 = "1c0dacac84b70109b3fd42f90c53a0ba942abc3a87590d7a4e0ccd86e4a06cf4"


def get_runtime_archive(dist):
    cache = dist / PYTHON_ARCHIVE
    if cache.is_file():
        data = cache.read_bytes()
        if hashlib.sha256(data).hexdigest() == PYTHON_SHA256:
            return data

    url = f"https://www.python.org/ftp/python/{PYTHON_VERSION}/{PYTHON_ARCHIVE}"
    with urlopen(url, timeout=60) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != PYTHON_SHA256:
        raise ValueError(f"SHA-256 verification failed for {url}")
    pending = dist / f".{PYTHON_ARCHIVE}.{uuid4().hex}.tmp"
    try:
        pending.write_bytes(data)
        os.replace(pending, cache)
    finally:
        pending.unlink(missing_ok=True)
    return data


def add_runtime(archive, data):
    with ZipFile(BytesIO(data)) as runtime:
        for name in runtime.namelist():
            contents = runtime.read(name)
            if name.endswith("._pth"):
                # The download engine lives alongside runtime/. Keep site packages isolated.
                contents = contents.rstrip() + b"\r\n..\r\n"
            archive.writestr(f"runtime/{name}", contents)


def publish_executable(compiled, destination):
    # Let published files inherit permissions from the destination folder.
    pending = destination.with_name(f".{destination.name}.{uuid4().hex}.tmp")
    try:
        copyfile(compiled, pending)
        os.replace(pending, destination)
    finally:
        pending.unlink(missing_ok=True)


def build_frontend(dist):
    ui = ROOT / "ui"
    npm = which("npm.cmd")
    if not npm:
        raise SystemExit("Node.js with npm is required to build the StreamDock interface.")
    if not (ui / "node_modules" / "vite" / "package.json").is_file():
        run([npm, "ci"], cwd=ui, check=True)
    run([npm, "run", "build"], cwd=ui, check=True)

    name = f"microsoft.web.webview2.{WEBVIEW_VERSION}.nupkg"
    cache = dist / name
    package = cache.read_bytes() if cache.is_file() else b""
    if hashlib.sha256(package).hexdigest() != WEBVIEW_SHA256:
        url = f"https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/{WEBVIEW_VERSION}/{name}"
        with urlopen(url, timeout=60) as response:
            package = response.read()
        if hashlib.sha256(package).hexdigest() != WEBVIEW_SHA256:
            raise ValueError("The WebView2 SDK checksum did not match.")
        cache.write_bytes(package)

    sdk = DESKTOP / "webview2"
    files = {name: f"lib/net462/{name}" for name in ("Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.Wpf.dll")}
    files.update({f"{arch}/WebView2Loader.dll": f"runtimes/win-{arch}/native/WebView2Loader.dll" for arch in ("x64", "x86")})
    files.update({name: name for name in ("LICENSE.txt", "NOTICE.txt")})
    with ZipFile(BytesIO(package)) as archive:
        for destination, source in files.items():
            target = sdk / destination
            target.parent.mkdir(parents=True, exist_ok=True)
            content = archive.read(source)
            if not target.is_file() or target.read_bytes() != content:
                target.write_bytes(content)
    return sdk


def main():
    framework = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
    compiler = framework / "csc.exe"
    wpf = [
        framework / "WPF" / name
        for name in ("WindowsBase.dll", "PresentationCore.dll", "PresentationFramework.dll")
    ]
    if not compiler.is_file() or not all(library.is_file() for library in wpf):
        raise SystemExit("The Windows .NET Framework 4 WPF toolchain is required to build StreamDock.")
    wpf_references = ["/r:System.Xaml.dll", *(f"/r:{library}" for library in wpf)]

    manifest = json.loads((ROOT / "browser/manifest.json").read_text(encoding="utf-8"))
    public_key = base64.b64decode(manifest["key"], validate=True)
    extension_id = hashlib.sha256(public_key).hexdigest()[:32].translate(
        str.maketrans("0123456789abcdef", "abcdefghijklmnop")
    )
    version = manifest["version"]
    dist = ROOT / "dist"
    dist.mkdir(exist_ok=True)
    runtime_data = get_runtime_archive(dist)
    sdk = build_frontend(dist)
    with TemporaryDirectory(dir=dist) as work:
        build = Path(work)
        identity = build / "BrowserIdentity.cs"
        identity.write_text(
            "internal static class BrowserIdentity {\n"
            f'    internal const string Origin = "chrome-extension://{extension_id}/";\n'
            f'    internal const string Version = "{version}";\n'
            "}\n",
            encoding="utf-8",
        )
        app = [str(compiler), "/nologo", "/optimize+", "/target:winexe", "/main:Program",
               "/r:System.Web.Extensions.dll", "/r:Microsoft.CSharp.dll", *wpf_references,
               f"/r:{sdk / 'Microsoft.Web.WebView2.Core.dll'}", f"/r:{sdk / 'Microsoft.Web.WebView2.Wpf.dll'}",
               f"/win32icon:{ICON}", f"/resource:{ICON},StreamDock.Icon"]
        views = [f"/resource:{view},StreamDock.Views.{view.name}" for view in sorted((DESKTOP / "Views").glob("*.xaml"))]
        desktop_sources = list(map(str, sorted(DESKTOP.glob("*.cs"))))
        python_runtime = str(SOURCES / "PythonRuntime.cs")
        run([*app, f"/out:{build / 'StreamDock.exe'}", *views, *desktop_sources], check=True)
        run([str(compiler), "/nologo", "/optimize+", "/target:exe", "/main:BrowserHost",
             f"/out:{build / 'StreamDockBrowserHost.exe'}", "/r:System.Web.Extensions.dll",
             str(identity), str(SOURCES / "Launchers.cs")], check=True)

        payload = build / "payload.zip"
        with ZipFile(payload, "w", compression=ZIP_DEFLATED) as archive:
            files = [ROOT / "README.md", ROOT / "docs/architecture.md", *sorted((ROOT / "streamdock").glob("*.py"))]
            files.extend(file for file in sorted(sdk.rglob("*")) if file.is_file())
            files.extend(file for file in sorted((ROOT / "ui/dist").rglob("*")) if file.is_file())
            files.extend(file for file in sorted((ROOT / "browser").iterdir())
                         if file.is_file() and file.suffix in {".js", ".json", ".html", ".css", ".png"})
            for file in files:
                archive.write(file, file.relative_to(ROOT).as_posix())
            for filename in ("StreamDock.exe", "StreamDockBrowserHost.exe"):
                archive.write(build / filename, filename)
            add_runtime(archive, runtime_data)
            # Embed the exact list in the uninstaller so unrelated files in the install folder survive.
            template = (SOURCES / "Uninstall.ps1").read_text(encoding="utf-8")
            paths = ",\n        ".join("'" + name.replace("'", "''") + "'" for name in archive.namelist())
            archive.writestr("Uninstall.ps1", template.replace("'@PAYLOAD_FILES@'", paths))

        output = dist / f"StreamDock-Setup-{version}.exe"
        compiled = build / output.name
        run([str(compiler), "/nologo", "/optimize+", "/target:winexe", f"/out:{compiled}",
             "/r:System.Web.Extensions.dll", "/r:System.IO.Compression.dll", *wpf_references,
             "/r:Microsoft.CSharp.dll", f"/win32icon:{ICON}", f"/resource:{payload},StreamDockPayload",
             str(identity), str(SOURCES / "Setup.cs"), python_runtime], check=True)
        publish_executable(compiled, output)
        portable = build / "StreamDock-Portable.exe"
        run([*app, "/define:PORTABLE", f"/out:{portable}", *views, *desktop_sources, python_runtime], check=True)
        project_launcher = ROOT / "StreamDock.exe"
        publish_executable(portable, project_launcher)
        publish_executable(portable, dist / portable.name)
    print(project_launcher)
    print(dist / portable.name)
    print(output)


if __name__ == "__main__":
    main()
