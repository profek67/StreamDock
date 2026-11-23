import base64
import hashlib
import json
import os
from pathlib import Path
from shutil import copyfile
from subprocess import run
from tempfile import TemporaryDirectory
from uuid import uuid4
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parents[1]
SOURCES = ROOT / "installer"
DESKTOP = ROOT / "desktop"
ICON = DESKTOP / "Assets" / "StreamDock.ico"


def publish_executable(compiled, destination):
    # Let published files inherit permissions from the destination folder.
    pending = destination.with_name(f".{destination.name}.{uuid4().hex}.tmp")
    try:
        copyfile(compiled, pending)
        os.replace(pending, destination)
    finally:
        pending.unlink(missing_ok=True)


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
            files = [ROOT / "README.md", ROOT / "docs/architecture.md", *sorted((ROOT / "streamdock").glob("*.py")),
                     ROOT / "browser/manifest.json", ROOT / "browser/background.js"]
            for file in files:
                archive.write(file, file.relative_to(ROOT).as_posix())
            for filename in ("StreamDock.exe", "StreamDockBrowserHost.exe"):
                archive.write(build / filename, filename)
            archive.write(SOURCES / "Uninstall.ps1", "Uninstall.ps1")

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
