# ResDock 2.0 preview acceptance checks

This is a test plan. The results recorded so far are in [PROGRESS.md](PROGRESS.md). Use disposable test accounts and a private network. Pairing grants the other computer access to every local drive the account can use. Use generated files and harmless clipboard text. Keep all tests away from personal folders and production data.

## Setup and recovery

1. Record the Windows build, display scaling, primary screen, native icon visibility, taskbar, work areas and ResDock version on each PC. Start with the overlay, sharing and clipboard off. Check the default desktop. Exit and compare Windows state.
2. Upgrade a v0.5 installation containing test pins, group names, desktop shortcuts and a trusted test peer. Check the existing identity, preferences and shortcuts. Check that new sharing permissions start off.
3. Enable the overlay and alternate between Glass and other themes. Change transparency repeatedly, cancel changes and then save a different value. Try desktop selection, clicks on other applications, the taskbar and Files each time.
4. Interrupt Files during a real drag. Check that the dock remains usable, Ctrl+Alt+Shift+R recovers the views and active copies continue. Restart Explorer in the disposable session and exit ResDock. Repeat with native icons initially hidden. Check for lingering helpers or listeners.
5. Confirm that safe mode starts with sharing, shell suppression and the overlay disabled. Close without saving. Reopen normally and check the previous preferences.

## Displays and interaction

- Move shortcuts, a folder portal and the dock between displays with different scaling. Disconnect and reconnect one. Verify placement, labels, hover timing, focus and click targets. Cancel a nested spring-loaded drag with Escape. Check source and destination contents.
- Use keyboard, Narrator, touch, high contrast and reduced motion. Test app switching, group names, transfer controls, widgets, PDF, local audio and video. Check an unsupported codec and a large paired file.
- Save a two-display layout with a paired folder open. Disconnect that display, close one app and put the peer to sleep. Restore. Check that windows remain reachable and no remote path opens as a local folder. Exercise Task View, a full-screen game, sleep and wake.
- Browse a large remote folder. Switch tabs during loading. Test drag, clipboard, rename, comparison and move between panes on different devices. Verify each operation targets the displayed PC.

## Three-device exercise

1. Use three independent test identities. Give two the same display name in an isolated lab. Compare codes and record each short ID. Keep separate destination markers. Check labels and the selected identity on the desktop, in search, in Files and on the transfer shelf.
2. Copy a generated multi-gigabyte file and a mixed folder tree directly and through the third PC. Compare SHA-256 hashes, throughput, peak memory and completion time with v0.5 on the same network. Interrupt Wi-Fi, stop the job owner and change a source in separate trials. Reopen Transfers. Check reuse of verified bytes and refusal of changed input.
3. Use a small disposable test volume or quota for a full-destination trial. The system drive must retain free space. Confirm no premature final name, free space on the test volume, resume and compare hashes. Test Cancel and check removal of that job's partial file only.
4. Revoke trust during a copy and during a live query. Confirm the source remains intact, results clear and further requests fail. Pair afresh. Automatic clipboard and handoff should still be off.
5. Check an explicit handoff and clipboard message, expiry after two minutes, manual copy and automatic sharing on a single pair. Verify the third machine receives nothing. Pause sharing. Check for echoes, stale messages and unintended background sync.
6. Preview a one-way sync, verify no writes, apply and compare. Establish a two-way baseline. Disconnect, edit the same file on both sides and reconnect in both orders. The conflict must leave both versions intact. Delete one unchanged test file, preview and verify no deletion propagation. Select Restore missing and apply, then compare hashes. Check backups after replacement.

## Collecting resource measurements

After opening the candidate on each test PC, run **.\Measure-ResDock.ps1** from PowerShell in the source folder. It writes a unique CSV under the Windows temporary directory. Default duration is eight hours at one-minute intervals. The sampler exits early when all ResDock processes stop. Keep the output for each machine separate and record the times of sleep, resume, display changes, transfers and Explorer restarts. If the app exits, check the gap and start another recording after recovery.

The CSV records UTC time, process role and ID, monitor count, elapsed seconds, CPU as a percentage of one core, working set, private memory, handles and threads. A blank CPU field marks the first observation of a process. The recorder does not log file paths, clipboard data or command lines. Compare intervals with the same workload and check the per-role health logs for stalls. A single short trace cannot establish stability.

## Soak and release decision

Record startup time, process CPU, handles and working set at idle and hourly through a full working day on at least two physical machines. Cycle sleep, docking, Explorer restarts, transfers and widget visibility. Check both hidden and visible widget costs. Import an appearance profile from another machine and try malformed input. Record any persistent growth, lost input, unexpected shell changes or content mismatch with reproduction steps. Resolve these before promoting the preview. Verify installer metadata, hash, signature status, rollback and uninstall on the exact release candidate.
