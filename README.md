# StreamDock

StreamDock is a Windows desktop download manager for direct HTTP and HTTPS links. It queues downloads, lets you choose single-connection or segmented transfers, and keeps a local transfer history.

## Install on Windows

Run `dist\StreamDock-Setup-0.11.0.exe` on x64 Windows. The installer includes the Python runtime and adds StreamDock to Start and Installed apps. It leaves history, saved parts, and downloads available if you uninstall. The installer is unsigned.

## Run from source

Install Python 3.10 or newer. Double-click `StreamDock.exe` in the project folder to run without installing. It saves history and settings in `.streamdock-data` in the same folder. If the executable has not been built, run `python tools/build_windows.py` first. No third-party Python packages are required.

To launch the same portable setup from PowerShell:

```powershell
python -m streamdock --data-dir .streamdock-data
```

Choose **New download**, paste a link, select a folder, and pick a download method. **Normal** uses one connection and remains the default. **Segmented** requests byte ranges in parallel and assembles them into one file. **Auto** chooses Segmented for eligible files of at least 8 MiB when multiple workers are available. Choose **Start download** to queue it. Select a transfer to pause, resume, retry, or open the file or folder. **Ctrl+N** opens the download form.

Use **Batch links** to paste one URL per line. **Preview links** shows valid, duplicate, and invalid entries before **Queue links** adds the eligible downloads. Duplicate detection compares the URL and destination folder. In either download form, **Schedule for later** sets a local start date and time. Closing the window with active or queued work keeps StreamDock running in the Windows tray. Use the tray menu to reopen or exit StreamDock. Downloads that came due while StreamDock was closed can start when you reopen it.

The **Queue** menu can pause or resume all applicable downloads, move a selected queued transfer to the top, and copy a download link. **Cancel download** clears its partial progress and keeps the record in **Canceled**, where **Restart** starts from the beginning. Removing a record keeps completed files. To check a completed file, select **Queue** → **Verify file** and enter the publisher’s SHA-256 checksum.

The **Time** column shows time remaining for active downloads when file size and speed are available, a start countdown for scheduled downloads, and elapsed time for completed downloads. **Time taken** in the **Completed** view excludes time spent queued or paused. Select a download for the full finish date and time. Older entries show when their history record was saved if duration and finish time were unavailable.

The dashboard shows recent download speed and counts for active, queued, and completed downloads. Filter the list in the sidebar or press **Ctrl+F** to search by file name. Select a transfer to see its progress, estimated time remaining when enough information is available, and current stage. Segmented downloads show each part's measured progress, with arrow buttons to browse more than four parts. The details panel identifies single-connection fallbacks and gives the reason. Progress and view transitions animate when animations are enabled in Windows.

Normal and Segmented downloads can resume saved bytes after a pause or app restart if the server supplies a matching strong ETag and the expected byte range. Normal downloads start fresh when those checks fail. Segmented falls back to one connection when the server cannot provide safe ranges. During parallel assembly, the destination drive needs room for both the saved parts and the complete file. The installed app stores history under `%LOCALAPPDATA%\StreamDock`.

## Settings and browser handoff

**Settings** controls active downloads, connections per segmented download, connections per host, and a shared speed limit in KiB/s. It also shows open connections grouped by host. Windows flashes the taskbar button when a transfer completes and StreamDock is in the background.

Set paths under **Automatic download folders** in Settings to direct archives, videos, documents, and installers to separate folders. During queueing, StreamDock checks the file name you enter or the extension in the URL. An unrecognized extension uses **Save to**. Clear **Use automatic folders** in either download form to set a destination manually.

1. Install StreamDock using the Windows installer. It registers the native messaging host for Chrome and Edge.
2. On the browser's **Manage extensions** page, enable **Developer mode** and choose **Load unpacked**. Select `%LOCALAPPDATA%\Programs\StreamDock\browser`.
3. Right-click a direct link and choose **Download with StreamDock**. Choose the destination in the desktop form and confirm the transfer. The handoff sends the URL only, so links that depend on browser cookies may fail.
4. To opt in to browser prompts, open the StreamDock extension popup and turn on **Offer StreamDock when downloads start**. Choose **Open in StreamDock** from the browser notification for an eligible download and confirm it in the app. If the transfer cannot be handed over, the browser can continue its original download.

## Development

The project phases cover the backend, transfer algorithm, desktop workflow, and Windows distribution. [Architecture and phases](docs/architecture.md)

| Task | Command |
| --- | --- |
| Run integration tests | `python -m unittest discover -s tests -v` |
| Benchmark block and connection settings on a simulated local server | `python tools/benchmark.py` |
| Build the WPF app, portable launcher, and installer | `python tools/build_windows.py` |

The first installer build downloads and verifies the official Windows x64 Python archive, then caches it under `dist`.
