# StreamDock architecture and phases

StreamDock is a Windows-first HTTP download manager with an original desktop interface. The engine uses public HTTP semantics for parallel byte ranges and resume.

```mermaid
flowchart LR
    UI[WPF desktop] <-->|Private JSON over standard input and output| Bridge[Desktop bridge]
    Bridge <-->|Transfer actions and status snapshots| Manager[Python queue manager]
    Manager -->|Job metadata| Store[Atomic JSON job records]
    Manager -->|Start transfer| Engine[HTTP engine]
    Engine --> Limits[Host connection and speed limits]
    Limits -->|Probe, stream, or request ranges| Host[HTTP server]
    Engine -->|Write blocks and assemble| Stage[Staging beside destination]
    Stage -->|Publish complete file| File[Download folder]
    Browser[Chrome or Edge extension] --> Native[Native messaging host]
    Native -->|Write pending URL| Inbox[Local inbox]
    Inbox -->|Open confirmation form| UI
```

```mermaid
flowchart TD
    Method{Selected download method} -->|Normal by default| Stream[Fetch or resume one stream]
    Method -->|Segmented or Auto| Probe[GET with a one-byte range]
    Probe --> Ranges{Validated range and selected mode permits segmentation?}
    Ranges -->|Yes| Layout[Validate or create the block layout]
    Layout --> Workers[Workers claim remaining blocks]
    Workers --> Retry[Retry transient errors from the last saved byte]
    Retry --> Merge[Assemble complete blocks in order]
    Ranges -->|No| Stream
    Stream --> Publish[Publish under an available filename]
    Merge --> Publish
    Workers -->|Range rejected or representation changed| Stream
```

```mermaid
stateDiagram-v2
    [*] --> Queued
    Queued --> Downloading
    Queued --> Paused
    Downloading --> Pausing
    Pausing --> Paused
    Downloading --> Completed
    Downloading --> Failed
    Queued --> Canceling
    Downloading --> Canceling
    Paused --> Canceling
    Pausing --> Canceling
    Canceling --> Canceled
    Canceled --> Queued
    Failed --> Queued
    Paused --> Queued
```

| Phase | Backend | Download algorithm | Desktop GUI | Status |
| --- | --- | --- | --- | --- |
| 1. End-to-end transfer | Queue, local history, staged publication | HTTP(S) probe, single stream, length validation | Add link, choose folder, view transfer and progress | Implemented |
| 2. Parallel transfer and resume | Bounded concurrency, restart recovery, persistent part files | Workers draw byte ranges from a shared queue, validate ETag and ranges, and retry from saved offsets | Pause, resume, retry, filter, and open completed files | Implemented |
| 3. Performance tuning | Per-host connections and a shared speed limit | Budget every HTTP connection, pace payload reads, and benchmark worker counts and block sizes | Persistent settings and live host connection counts | Implemented |
| 4. Windows distribution and handoff | Per-user installer and native messaging host | Accept eligible HTTP(S) links from Chrome and Edge | Browser confirmation form, taskbar completion signal, and Start menu entry | Implemented |
| 5. Transfer method selection | Store the selected method per job and preserve older partial transfers | Use one full GET by default and parallel ranges when selected | Method selector and transfer details | Implemented |
| 6. WPF desktop | Keep the bridge and saved transfer records | Report progress per transfer and segment | XAML dashboard, queue filtering and search, live inspector, and rebuilt dialogs | Implemented |

The queue manager owns state transitions and the desktop reads snapshots on its UI thread. Each download stages files under a job-specific directory in its destination folder. The manager records publication before moving a complete file into place so it can recover if interrupted during that step. Existing names are preserved by choosing a numbered filename where needed.

Workers claim blocks on demand so a fast connection can pick up additional blocks after finishing its current one. Each partial block resumes from its recorded file length. The engine reuses saved blocks only after a fresh probe confirms the final URL, file length, strong ETag, and block layout. Normal downloads save their own strong ETag and ask for the remaining range with If-Range. Auto mode chooses parallel transfers for eligible files of at least 8 MiB with multiple available workers. [HTTP Semantics, RFC 9110](https://www.rfc-editor.org/rfc/rfc9110.html#name-range-requests)

Requests reserve a per-host slot for the duration of a response. A redirect releases the old slot before reserving one for the next host. A shared token bucket meters payload reads across every worker and download. Changes to the host limit and speed limit apply during transfers. The download and worker limits apply as the scheduler starts work. Changing the number of workers preserves the block boundaries saved by an earlier attempt.

In one simulated 16 MiB run, the 1 MiB minimum block profile reached 3.3 MiB/s with one worker, 6.1 MiB/s with three, and 9.4 MiB/s with six. A 4 MiB minimum reached 12.0 MiB/s with six workers on the same test. The default uses six workers and a 1 MiB minimum to give smaller transfers more usable segments. The minimum still allows block size to grow with file size. Run `python tools/benchmark.py` to compare the profiles on another machine.

The browser extension sends an explicitly selected link to the native host. The host checks the registered extension identity and writes the URL to a local inbox using an atomic rename. The desktop opens a confirmation form and claims the request before queueing it. The request ID becomes the transfer ID, so an accepted request remains safe to retry. The optional browser prompt uses the same confirmation flow and an expiring request. [Chrome native messaging](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging) · [Edge native messaging](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging)
