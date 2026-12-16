# ResDock development status

The stable release is v0.5.0. The prerelease is **2.0.0-preview.4**. Physical acceptance checks remain open. ROADMAP.md describes the intended features and acceptance checks.

## Preview 4

Double middle-click toggles local zoom. Each corner of the dock display has an independent action in Motion and gestures. Files shows drive usage and can measure folders on demand. For paired drive bars and folder sizes, update both PCs. Live fullscreen RDP and physical multi-PC checks remain open.

## 0.6 recovery

Separate desktop, Files and transfer processes, named pipes, settings propagation, startup fallback, service lifetime, logging and restart controls are implemented. The component test exercises a transfer across a Files process crash using two loopback identities. The supervisor test exercises independent restarts and Explorer icon restoration. These passed with the existing pin, drop, behaviour, Files, LAN and smoke tests. Outstanding checks include a real OLE stall, Explorer restart, real two-machine testing of the new process boundary and a longer soak.

## 0.7 desktop

Implemented bounded image and text Quick Look with metadata fallback, folder hover while dragging in Files with configurable delay, resizable local and paired desktop portals, per-display layouts, shortcut selection, grid snapping, stacks, keyboard shortcut picker and undo removal. Release build and seven suites passed. Checks include local file notifications, paired preview bytes, unpair cleanup, saved portal placement and shortcut preservation. The nested hover test enters two folders and checks that cancellation restores the original path and filter. Dock group tests cover delayed opening, disabled hover, cancellation and adding a pin inside the popup. Portal views list up to 500 entries. Secondary layouts use Windows display names. Computer icons stay on the primary screen. Hands-on mixed-DPI, physical cross-monitor drags and nested folder hover cancellation need verification. Quick Look now renders the first page of a PDF using Windows.Data.Pdf. The 1500 × 750 fixture passed. Local audio and video use the Windows media codecs and need interactive playback testing.

## 0.8 Files

Implemented tabs, split and merge, workspace save and restore, bookmarks, history and breadcrumbs, local thumbnail caching, tree and column navigation, metadata sorting, labels, filtering, inspection, comparison, local Recycle Bin actions and rename history. Release build and seven suites passed, including 100,000 generated rows, changed-file undo refusal and offline location handling. Comparison covers the visible level using metadata. Ctrl+K searches the same actions as the context and Workspace menus. Tests reject a stale command after the selection changes. A disconnected remote pane clears its listing, retains its device identity and rejects drops.

The separate large-folder test created 100,000 real long-named files. Bounded messages carried 100,000 unique entries across authenticated loopback TLS and the worker pipe in 1,427 ms. The Files process showed the full count on the intended peer after 1,941 ms. These timings exclude fixture creation and cleanup. This exercises both pipes on a single Windows PC. F6 uses verified transfers. A cross-process test delivers four delayed remote responses in reverse order and verifies the active local tab. It then restarts Files, restores the saved workspace without the peer and checks for an unavailable location notice. Test large remote folders and the complete mouse and keyboard workflow between physical PCs.

## 0.9 transfers

One transfer centre owns the queue, encrypted per-user job records, priority, bandwidth limit, pause, resume, retry and cleanup. It handles relays, numbered duplicates, skip, merge, replacement with backup and verified moves. Four parallel workers process large files in 8 MiB chunks. Loopback tests check interrupted transfers, chunk reuse after restart, altered sources, cancellation, backup, refusal of a bad move proof, loss of trust mid-copy and recovery after a simulated I/O exception. Move cleanup uses a folder-only operation. Tests confirmed it preserves a replacement file and refuses cleanup when the destination folder disappears. A worker termination test kills the sender after the first journalled chunk without a clean pause. The new worker immediately resumes, reuses verified bytes and produces a matching SHA-256. A three-identity test checks that another paired computer using the same token cannot reclaim or discard that upload. The simulated I/O exception was injected after a completed chunk. This does not cover an actual full volume. The legacy fixture compiles the tagged v0.5.0 network and file code. All four combinations of initiating version and direction passed SHA-256 comparison. Real Wi-Fi interruption, recovery on a full destination and hardware performance comparisons are pending.

## 1.0 stability

Monitor selection, screen-constrained placement, high contrast, motion settings, migration backup, safe startup, appearance and position resets, and local diagnostic export are implemented. Migration and diagnostics tests passed. Isolated Inno Setup tests use separate installation identity, directory and shortcut destinations. Clean install of v0.5, preview upgrade, shortcut targets and binary hashes, component startup, rollback and uninstall passed. The preview is unsigned. The real user installation was left alone. Mixed DPI, touch, assistive technology, virtual desktops, full-screen programs and a two-PC working-day soak remain release gates.

## 1.1 search

The launcher provides local apps, windows, actions, recent locations, calculator, paths and filtered searches. Device searches run on the selected peer. Saved query portals refresh while visible. The opt-in metadata cache refreshes changed directories on demand. Changes to the folder tree, watcher overflow or a full snapshot trigger a fresh walk. Paired queries refresh while visible. Local text indexing is separately opt-in, bounded and memory-only. Tests cover filters, opt-in text results, a rename through the filesystem watcher and authenticated remote queries. A live launcher backed by a separate transfer process picked up a rename and removed a stale result after revocation on loopback. Validate sleeping peers, live rename and revocation during an active query on physical machines.

## 1.2 windows

DWM thumbnails, keyboard overview, window filtering, native Task View, dock previews, custom snapping zones, tiling, monitor movement and optional gestures are implemented. Named layouts include visible windows, the saved Files workspace and dock groups. Focus dims other apps until cleared. Layouts match running apps and skip unavailable windows. Tests cover thumbnail filtering, placement on negative display coordinates and named group restoration. A physical two-monitor to one-monitor restore with an offline peer is pending.

## 1.3 personalisation

The widget board combines resource, storage, time, calendar and device information. Folder portals and transfer controls complement it. Hidden boards stop polling. Appearance profiles support accent, glass, zoom, motion, spacing and local PNG overrides. The board now displays physical disk read and write rates. Import tests round-trip an appearance profile and reject malformed, incomplete, oversized and out-of-scope JSON. In an isolated widget process, three 9.6-second samples recorded three polls visible, zero hidden and three visible again. CPU use was 7.48%, 0.16% and 2.60% of a single core respectively. Working set was 129, 124 and 131 MiB. These are short local observations including WPF startup effects. Cross-PC imports, keyboard-only access and sustained idle measurements need validation.

## 2.0 paired desktop

Nearby devices combines status, disk space, bookmarks, search, previews, portal pinning, a transfer shelf and history access. Text clipboard and handoff require separate permission on both PCs. Sync is initiated manually. Its preview compares content and saves a protected baseline on Apply. Conflicts preserve both files. A missing item can be restored from its surviving copy. There is no automatic deletion. Sync scans visible entries and skips backup files.

Three loopback identities exercised duplicate device names, relayed copy, pairing revocation, expired and duplicate clipboard messages, automatic inbox events, pause, folder handoff, two-way edits, simultaneous offline changes, queued destination changes and deletion recovery. The clipboard tests never write to the actual Windows clipboard. Three separate Windows PCs are required to complete the physical exit test.

## Repeating the local checks

Build Release with .NET 10 on Windows 11 x64. Close the normal dock for the supervisor and smoke tests. Run the resulting executable once per argument, waiting for exit code zero. The supervisor test briefly hides and restores native desktop icons. Use an interactive desktop.

- --pin-test, --drop-test and --behavior-test
- --files-test, --lan-test and --component-test
- --supervisor-test and --smoke
- --large-folder-test creates and removes 100,000 temporary files. Allow time for cleanup.
- --widget-test measures two visible intervals and one hidden interval.
- --workspace-test exercises zoom, edge scrolling, window movement and recovery using disposable windows.
- Test-Legacy.ps1 from the repository root with the v0.5.0 tag available

Component and supervisor tests now use isolated Files history and desktop layout storage. A before-and-after hash check verifies that these tests leave the user's Files library unchanged.

Measure-ResDock.ps1 recorded process CPU, working set, private bytes, handles, threads and display count in a brief local trial. This machine reported a single 3840 × 2160 screen. No working-day or multi-monitor result is inferred from this check.

The Preview 3 local run passed on 14 December 2026, including the checks above, exit, desktop restoration, Start, work area, recovery, tray, packaged apps and LAN discovery. Both live preview probes matched 12 of 12 frames. CheckDock.ps1 passed under PowerShell 7 in STA mode. Run it with the dock closed and no other visible windows from the same PowerShell host, since it tests grouping and minimizing a single remaining window. See [the hardware checklist](VALIDATION.md) before promoting this preview to stable.

## Local hardware trial build

The self-contained x64 executable in bin\validation\2.0.0-preview.1 was copied from the verified installer payload. Its SHA-256 is F6B76A284AE74DF6166E785C7B0C4D4BAB29786BAB88629246CC3BAD6FCC8336. The isolated installer fixture had SHA-256 B826D778B41B2EC346D63FED74CD7D98A20ED2A0FA115309290326B8C7408617. Both are unsigned. The fixture has redirected shortcuts and an isolated app ID and is only for installer tests. The installed single-file executable passed the component and Files suites before rollback and uninstall. These hashes identify the earlier test fixture. For the published installer, use the SHA-256 in the GitHub prerelease notes.
