# ResDock desktop implementation plan

The starting point is v0.5.0. Pairing and copying between two physical PCs have worked in user testing. The first milestone protects the desktop from the two failures already seen during development, lost desktop clicks and a stuck file drag.

## Design commitments

- Keep Explorer running. Preserve the user's original taskbar, desktop icon visibility and work areas. Leave Windows configuration alone. Every optional surface has an off switch and a keyboard exit.
- Keep the default overlay sparse. Start with This PC, Recycle Bin, paired computers and shortcuts the user adds. Offer the actual Desktop folder as an optional view.
- Keep direct, mutually authenticated LAN connections. No SMB, cloud account or intermediate server. Pair once for account-accessible local drives. Keep discovery separate from trust and check trust on every operation.
- Share interaction rules across desktop, dock, Files, search and paired PCs. Show the device and destination before a drop. Default to copy between machines. A failed copy must never remove its source.
- Use the existing Windows 11, WPF and per-user Setup.exe stack. Keep one installer and use separate process roles where failures need containment.

## 0.6 — Recovery and process isolation

1. Capture a baseline for idle CPU, memory, startup, folder loading and drag responsiveness. Add diagnostics for UI stalls, process exits and recovery. Exclude file contents, credentials and private paths from default logs.
2. Define shared locations, file commands and job IDs. Add process roles in Program.cs before the main single-instance check. Keep the dock and settings in the main process. Start with a local-only Files test window while building the network bridge.
3. Move LanService.cs, FileHost.cs and transfer workers to one per-user background process. Use versioned, current-user-only local named pipes for navigation, transfer commands, progress and settings. Keep network keys and pairing state with that process. Use explicit timeouts, cancellation and bounded retries.
4. Replace process-local drag references with validated item descriptors. Keep native local file drops working. Route desktop, Nearby and Files drops through a single copy request. Keep FileDragGuard.cs as a fallback. Switch normal Files windows to the separate process once local and remote operations pass. Then isolate the desktop surface in DesktopOverlay.cs. Keep TaskbarGuard.cs recovery independent and tie desktop restoration to the actual overlay owner.
5. Add a recovery shortcut, safe startup after repeated failures and a way to restart just Files or the desktop. On full exit stop sharing, checkpoint or cancel work and restore Windows. Never restart a component the user disabled.

**Exit test** — Stall Files during a drag and crash each component independently. The dock must remain usable during a Files stall. Closing Files must leave transfers running. Change Glass repeatedly, cancel settings, click through to other apps, restart Explorer and exit with Windows icons initially both shown and hidden. Verify restoration and no orphaned service.

## 0.7 — Desktop, previews and folder portals

- Extend ThisPcIcon and desktop.json with per-monitor positions, grid snapping, free placement, rubber-band selection, keyboard navigation, rename, arrange, stack by type or date and reversible shortcut removal. Preserve layouts when a monitor disappears.
- Add folder portals that display live folder contents in a resizable desktop region. Support local and paired folders, pinned favourites, offline indicators and drag in or out. Begin with manual refresh plus local change notifications, then add bounded remote refresh while visible.
- Implement Space for Quick Look, arrows to step through selections and Escape to close. Start with images, text and file metadata. Add audio, video and PDF where supported. Bound remote reads, clean temporary data and never run previewed files.
- Add spring-loaded folders and dock groups. Hover while dragging to enter, show a destination highlight, retreat on pointer exit and unwind on Escape. Respect hover settings and allow adjustable delay.
- Unify typography, menus, icon sizing, selection feedback, focus rings, light/dark/glass surfaces and reduced motion. Keep text legible at maximum transparency.

**Exit test** — Move a portal between mixed-DPI monitors, unplug one, reconnect a peer and cancel a nested hover drag. Verify layout, focus and original files. Preview a large remote item without freezing input.

## 0.8 — Files as a two-pane workspace

- Extract location, selection, history, sorting and cancellation from FileView.xaml.cs into independent pane models. Represent locations by stable device identity and path. Discard late responses after navigation.
- Add tabs, reopen closed tab, detachable tabs, saved sessions, split view, independent back/forward histories, breadcrumbs, editable address bar, bookmarks and recent locations. Support local/local, local/paired and paired/paired panes.
- Add list, details, icon and column views, virtualised large folders, per-folder preferences, thumbnail caching, expandable folder tree, inspector and sortable metadata columns. Add tags, colour labels, batch rename with preview and folder comparison.
- Add keyboard equivalents for new tab, close tab, switch pane, copy, move, rename and preview. Show the proposed operation on drag. Reuse the same commands in context menus and the command palette.
- Introduce a reversible operation history. Prefer Recycle Bin where supported, expose permanent deletion clearly and offer undo only when restoration is possible. For a cross-device move, verify the destination and unchanged source before deleting anything. Defer enabling that command until 0.9 verification passes.

**Exit test** — Browse 100,000 entries, rapidly switch tabs during slow remote listings, drag between panes, restart Files and restore the session with one device offline. Check that actions always target the selected pane and device.

## 0.9 — Transfer centre

- Give every operation a durable job ID and a manifest. Show one queue from the dock, Files and desktop with per-job and overall progress, throughput, remaining time, source, destination, history and actionable errors.
- Retain parallel large-file copying. Share a bounded worker budget between jobs, tune against measured disk and network speeds, and add pause, resume, cancel, retry, priorities and bandwidth limits.
- Persist completed chunk ranges and hashes beside protected job state. Write to unique partial files. Revalidate peer identity, source version and destination before resuming. Verify contents before final rename. Never silently overwrite a changed file.
- Provide keep both, skip, replace and folder merge with apply-to-all. Make replace recoverable where supported. Support interrupted folder jobs, disk-full recovery and explicit partial-file cleanup. Route paired-to-paired copies through the initiating PC with bounded memory and visible routing.
- Negotiate protocol capabilities. Preserve basic copy with v0.5 peers, disable unsupported actions with an explanation and stop active access when unpaired.

**Exit test** — Copy a large file and a mixed folder tree on two PCs. Disconnect Wi-Fi, restart the job owner, change the source, exhaust destination space and unpair mid-transfer in separate runs. Compare hashes, verify resumed bytes, confirm no premature final files and test conflicting destination names. Compare speed with v0.5.

## 1.0 — Stable desktop release

- Finish multi-monitor dock placement, display reconnect, scaling, touch and keyboard navigation, screen reader labels, high contrast, reduced motion, sleep/wake, full-screen apps and Windows virtual desktop compatibility.
- Version settings and back up before migration. Upgrade from v0.5 without losing pins, groups, layouts, pairing identities or preferences. Provide safe mode, reset per feature, local diagnostics export and clear recovery instructions.
- Exercise clean install, upgrade, rollback and uninstall. Verify per-user shortcuts, installer hash, version and signing status. Publish compatibility notes, screenshots and known limitations with each release.

**Exit test** — Complete a working-day soak on two machines with repeated sleep, docking, transfers and Explorer restarts. Require no reproducible blocked input, data corruption, unexpected permanent Windows changes or unexplained idle resource growth.

## 1.1 — Universal search and live queries

- Build a configurable hotkey launcher for apps, windows, settings, actions, recent items, files, folders, calculator and path entry. Rank exact matches first and show device, path and available actions.
- Start with local providers and cancellable results. Add an opt-in metadata index, incremental updates and BeOS-style saved queries that update as files change. Expose searches as smart folders, desktop portals or dock stacks. Support name, type, size, date, tag and device filters.
- Run paired searches on each trusted device and merge results progressively. Keep indexes local to their owner. Remove stale remote results on disconnect or unpair. Make content indexing a separate opt-in.

**Exit test** — Search while a peer sleeps, rename a matching file and revoke a pairing while results arrive. Check that local results stay responsive and stale entries disappear.

## 1.2 — Window overview and workspaces

- Add live window thumbnails grouped by app, dock hover previews, window switching and a keyboard-accessible overview with search. Handle protected windows with an icon fallback.
- Add configurable snapping zones, tiling, edge gestures, move-to-monitor actions and saved named workspaces containing apps, window positions, Files tabs and paired locations. Restore only on request and keep windows on available displays.
- Integrate with supported Windows desktop controls. Use ResDock layout presets for functions Windows does not expose. Add per-workspace dock groups, focus profiles and optional hot corners.

**Exit test** — Restore a two-monitor workspace on one screen with a missing app and an offline peer. Confirm that all restored windows are reachable and fullscreen games retain focus.

## 1.3 — Widgets, themes and personalisation

- Turn existing resource meters into optional detailed CPU, RAM, disk, GPU, network and per-app views. Add clock, calendar, storage, transfer, device status and folder widgets. Let users pin them to the desktop or dock.
- Share theme tokens across all surfaces. Include custom colours, glass opacity, spacing, icon packs, dock magnification, animation speed, layouts and exportable profiles. Exclude secrets and machine identities from exports.
- Start with built-in widgets and data-only themes. Pause hidden widgets, cap refresh rates and provide a single reset to the stock appearance.

**Exit test** — Import a profile on another PC, test malformed themes, verify keyboard access and compare idle costs with all widgets hidden and visible.

## 2.0 — A desktop across paired PCs

- Bring device status, storage, remote favourites, live folders, search, previews and transfer history into one device view. Preserve visible machine names in every action.
- Add an optional shared clipboard and a shelf for collecting items across windows and sending them to another device. Start with explicit send, then offer per-device automatic clipboard sharing with pause, size limits and expiry.
- Add opt-in folder synchronisation with a dry run, conflict history, deletion recovery and offline reconciliation. Start with one-way copies, then enable two-way sync after conflict tests pass. Add workspace handoff for supported files and folders.
- Keep clipboard, sync and handoff independently switchable. Existing file pairing alone must not start automatic replication.

**Exit test** — Use three PCs, including two with identical display names. Edit the same file offline on both sides, reconnect in different orders and revoke a peer. Verify no silent data loss, loops, stale trust or mistaken destinations.

## Delivery sequence

Ship each numbered milestone as independently usable increments. The first pull of work is a baseline test harness, a separate Files process and a cross-process drag test. Follow with the transfer owner and desktop recovery before adding new desktop surfaces. Begin the durable job schema with that owner so 0.9 can extend it. Build shared location and command models before portals, then reuse them for panes, search and workspaces.

For each increment run the existing pin, drop, behaviour, Files and LAN tests plus new targeted regressions. Keep real desktop recovery tests separate from isolated fixtures. Record manual hardware checks separately from automated results. Package and publish only when requested.
