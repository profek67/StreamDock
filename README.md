# StreamDock

StreamDock is a Windows desktop download manager for direct HTTP and HTTPS links. It queues downloads, lets you choose single-connection or segmented transfers, and keeps a local transfer history.

## Install on Windows

Run `dist\StreamDock-Setup-0.9.0.exe`. StreamDock uses Windows Presentation Foundation (WPF) for the desktop interface and Python 3.10 or newer for transfers. The installer installs StreamDock for your Windows account and adds it to Start and Installed apps. It leaves history, saved parts, and downloads available if you uninstall. The installer is unsigned.

## Run from source

Install Python 3.10 or newer. Double-click `StreamDock.exe` in the project folder to run without installing. It saves history and settings in `.streamdock-data` in the same folder. If the executable has not been built, run `python tools/build_windows.py` first. No third-party Python packages are required.

To launch the same portable setup from PowerShell:

```powershell
python -m streamdock --data-dir .streamdock-data
```

Choose **New download**, paste a link, select a folder, and pick a download method. **Normal** is selected by default and downloads the whole file over one connection. **Segmented** requests multiple byte ranges in parallel and assembles them into one file. Choose **Start download** to queue it. Select a transfer to pause, resume, retry, or open the file or folder. **Ctrl+N** opens the download form.

Use **Batch links** to paste one URL per line. **Preview links** shows valid, duplicate, and invalid entries before **Queue links** adds the eligible downloads. Duplicate detection compares the URL and destination folder. In either download form, **Schedule for later** sets a local start date and time. Closing the window with active or queued work keeps StreamDock running in the Windows tray. Use the tray menu to reopen or exit StreamDock. Downloads that came due while StreamDock was closed can start when you reopen it.

The **Queue** menu can pause or resume all applicable downloads, move a selected queued transfer to the top, and remove completed or failed records. Removing a record keeps completed files. To check a completed file, select **Queue** → **Verify file** and enter the publisher’s SHA-256 checksum.

**Time taken** shows the total time StreamDock spent working on a completed download, excluding the time it sat queued or paused. The **Completed** view shows the local finish time. Select a download for the full date and time. Older entries show when their history record was saved if duration and finish time were unavailable.

The dashboard shows recent download speed and counts for active, queued, and completed downloads. Filter the list in the sidebar or press **Ctrl+F** to search by file name. Select a transfer to see its progress, estimated time remaining when enough information is available, and current stage. Segmented downloads show each part's measured progress, with arrow buttons to browse more than four parts. The details panel identifies single-connection fallbacks and gives the reason.

Segmented transfers require byte-range support and a strong ETag. StreamDock reuses saved parts after a pause or app restart when the server still returns the same ETag and size. If the server cannot provide safe ranges, StreamDock switches to one connection. Single-connection transfers restart from the beginning after an interruption. During parallel assembly, the destination drive needs room for both the saved parts and the complete file. The installed app stores history under `%LOCALAPPDATA%\StreamDock`.

## Settings and browser handoff

**Settings** controls active downloads, connections per segmented download, connections per host, and a shared speed limit in KiB/s. It also shows open connections grouped by host. Windows flashes the taskbar button when a transfer completes and StreamDock is in the background.

1. Install StreamDock using the Windows installer. It registers the native messaging host for Chrome and Edge.
2. On the browser's **Manage extensions** page, enable **Developer mode** and choose **Load unpacked**. Select `%LOCALAPPDATA%\Programs\StreamDock\browser`.
3. Right-click a direct link and choose **Download with StreamDock**. Choose the destination in the desktop form and confirm the transfer. The handoff sends the URL only, so links that depend on browser cookies may fail.

## Development

The project phases cover the backend, transfer algorithm, desktop workflow, and Windows distribution. [Architecture and phases](docs/architecture.md)

| Task | Command |
| --- | --- |
| Run integration tests | `python -m unittest discover -s tests -v` |
| Benchmark block and connection settings on a simulated local server | `python tools/benchmark.py` |
| Build the WPF app, portable launcher, and installer | `python tools/build_windows.py` |
