from argparse import ArgumentParser
from pathlib import Path
from subprocess import Popen
import os
import sys


def main():
    parser = ArgumentParser(prog="StreamDock")
    parser.add_argument("--data-dir", type=Path, help="Folder for download history and preferences")
    parser.add_argument("--handoff", action="store_true", help="Open for a pending browser link")
    args = parser.parse_args()
    if os.name != "nt":
        parser.exit(1, "StreamDock's desktop interface runs on Windows.\n")

    project = Path(__file__).resolve().parents[1]
    launcher = project / "StreamDock.exe"
    if not launcher.is_file():
        launcher = project / "dist" / "StreamDock-Portable.exe"
    if not launcher.is_file():
        parser.exit(1, "Build the desktop app with python tools/build_windows.py first.\n")
    command = [str(launcher), "--python", sys.executable]
    if args.data_dir is not None:
        command.extend(("--data-dir", str(args.data_dir.expanduser().resolve())))
    elif not (project / "python-path.txt").is_file():
        # Match the original Python entry point, which uses the per-user history by default.
        from .manager import default_data_path
        command.extend(("--data-dir", str(default_data_path())))
    if args.handoff:
        command.append("--handoff")
    Popen(command)

if __name__ == "__main__":
    main()
