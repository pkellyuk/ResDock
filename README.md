# ResDock for Windows 11

**ResDock 2.0.0-preview.4** · [Progress and validation](PROGRESS.md) · [Roadmap](ROADMAP.md)

[Download the preview installer](https://github.com/pkellyuk/ResDock/releases/download/v2.0.0-preview.4/Setup.exe) for multi-PC testing. The preview is unsigned and uses the same installation and settings as the stable version. See the [test checklist](VALIDATION.md) before pairing.

Download [stable Setup.exe](https://github.com/pkellyuk/ResDock/releases/latest/download/Setup.exe) for Windows 11 x64. Exit any running copy of ResDock before installing. Setup includes the .NET runtime, installs for the current user and adds desktop and Start menu shortcuts. If a ResDock desktop shortcut already exists on first install, look for **ResDock (Installed)**. Remove the app through Windows Settings → Apps → Installed apps.

![ResDock showing pinned apps and system indicators along the bottom of a Windows 11 desktop](Assets/ResDock-desktop.png)

## Run from source

Double-click **Run-ResDock.cmd** or open **bin\Release\net10.0-windows\ResDock.exe**. Use **⋮ → Exit ResDock** to quit. The launcher builds the Release executable if absent. Rebuild after source edits. Requires a 64-bit Windows 11 desktop with Explorer and the .NET 10 Desktop Runtime. Building requires the .NET 10 SDK. No third-party packages.

Explorer still owns the shell, tray and taskbar. ResDock sits above the selected display’s taskbar and overlays application content. It changes no shell, startup, auto-hide, registry or taskbar settings. Pin edits are saved in %LOCALAPPDATA%\ResDock\pins.txt. Remove that file with ResDock closed to restore the initial Explorer and Edge pins where installed.

## Dock settings

Open **⋮ → Dock settings** and click a section heading to open or close it. ResDock remembers which sections you left open. **Expand all** and **Collapse all** change the layout without changing your options. **Save** applies your settings and **Cancel** discards changes.

## Desktop and nearby files

Both options start off. Use **⋮ → Dock settings** and save changes. The desktop and sharing service can run independently.

**Show This PC and Recycle Bin on the ResDock desktop** adds two movable icons to the primary screen. Click **This PC** to browse local drives. Choose **Desktop** in the browser for your Desktop and Public Desktop files.

**This PC** shows used space and free capacity for each drive. A red bar means at least 90% is used. Turn on **Folder sizes** in a Files pane to total nested files in the background. Each pane starts with scanning off. Press F5 to recalculate. A ≥ marks a partial total when links, cloud placeholders or inaccessible items were skipped. Paired PCs need the updated version for drive bars and folder totals.

Files remembers each folder's window position, size and display when you move or resize it, navigate away or close it. A missing display falls back to the primary work area. Tabs, split panes and temporary drag navigation keep the current window in place. Paired PCs have separate folder positions.

Single-click a drive, folder or file to open it in any Files view, pinned folder or desktop shortcut stack. Use Ctrl-click to select without opening, Shift-click for a range, or drag a selection box. Right-click for actions.

Click **Recycle Bin** to review deleted files and folders in ResDock Files. Details view shows the original location and date deleted. Select one or more items and choose **Restore selected** to return them to their original locations. Right-click the desktop icon and choose **Empty Recycle Bin…** to permanently remove all recycled items on this PC after confirmation. The bin rejects drops.

A helper temporarily hides the native Explorer icon view. It restores only a view it actually hid when ResDock exits or the owner process dies. Explorer keeps running. No Explorer, registry, SMB or firewall settings are changed. If the Windows icons were already hidden, they stay hidden. Killing both the helper and ResDock can prevent restoration.

In Files and desktop folder portals, drag from empty space or a side margin to draw a box around files and folders. Hold Ctrl to add another box, Ctrl-click to toggle individual items, or Shift-click to select a range. Drag any selected item to copy the group. Click empty space to clear the selection.

Right-click the ResDock desktop to add file and folder shortcuts, create a folder, paste a shortcut or arrange icons. You can also drag local items onto empty desktop space. Shortcut positions and labels are stored in %LOCALAPPDATA%\ResDock\desktop.json. Removing a ResDock shortcut leaves its target intact. Right-click an item in the file browser for more actions. **Create shortcut here** writes a Windows .lnk file to the current local folder. Ctrl+F filters the current folder.

Each paired PC appears on the ResDock desktop with its device name when both options are enabled. Click it for its drives, or drop files onto it to copy to its inbox. Dragging a desktop shortcut onto a folder or paired computer copies the target. Right-click a computer to send files or manage pairing.

**Enable nearby file sharing on my LAN** advertises the PC name and certificate fingerprint over UDP. ResDock uses direct TCP connections with mutually authenticated TLS on port 47836. It uses IPv4 on private-address Ethernet and Wi-Fi subnets, which can include virtual adapters. Use only on trusted networks. Discovery requires broadcasts and inbound connections to be permitted on both PCs.

1. Enable sharing on both PCs. Open **⋮ → Nearby devices** on each.
2. Select the other PC on each screen and choose **Pair selected PC**. Compare all five groups of characters before accepting on both PCs.
3. Pairing grants persistent read, write and delete access to files on all local fixed and removable drives accessible to the running Windows account. There are no per-transfer approvals. Use **Unpair** to revoke access on this PC. Disable sharing or exit to stop the service. Pairings survive restarts.
4. Select a paired PC and drop files in Nearby devices to send them to its user profile’s Downloads\ResDock folder. You can also choose files and press **Send**. Open **Browse drives** to choose an exact location.
5. In **⋮ → Browse files**, use **New window** (Ctrl+N) for side-by-side browsing. Drag files or folders between ResDock windows, drop them onto a paired PC button, or use Ctrl+C and Ctrl+V. Single-click a remote file to download it. Use F5 to refresh, F2 to rename and Delete to request removal. Local deletion uses the Recycle Bin where supported. Remote deletion is permanent and asks for confirmation.

Transfers copy the original. Large files use up to four workers, each handling an 8 MiB chunk. A completed file takes its final name only after all chunks arrive. Duplicate filenames get a numbered suffix. Choose a new destination for conflicting folder names. Cancellation can leave completed files in a partially copied folder. Links, cloud reparse points, mapped network drives and UNC paths are excluded. The browser hides hidden and system entries, but copying a whole folder includes hidden files. Remote selections work inside ResDock, not as Windows Explorer virtual files.

The per-user identity and pairing list are stored under %LOCALAPPDATA%\ResDock. The identity uses Windows user data protection. Test with `--lan-test` (isolated loopback identities) and `--files-test` (temporary browser fixtures). The separate `--discovery-test` advertises a temporary ID on the LAN for about nine seconds. The `--desktop-restore-test` briefly suppresses the native icon view and verifies restoration.

## 16K zoomable desktop prototype

Open **⋮ → Dock settings**, tick **16K zoomable desktop (prototype)** and save. This also enables the ResDock desktop. The primary display becomes a view into a 15,360 × 8,640 layout. Your Windows resolution stays the same.

- Scroll down over empty desktop space to zoom out. The dock menu and the desktop right-click menu both offer **16K workspace** when the setting is enabled. Use these if a window covers the desktop.
- Scroll toward the pointer to zoom in. Drag a preview to move the window, or drag the background to pan. Hover near an edge to scroll. The window picker in the toolbar brings overlapping previews to the front.
- **Fit** (F) shows the entire layout. **Home** returns to the starting area. **Esc** cancels the preview without changing any real windows.
- Adjust **Edge pan speed** in **Dock settings** from off to 300%. The default is 130%. Choose 100% for the original speed.
- Right-click once in the overview to glide to 100% at the pointer. The motion setting controls the glide duration. Set it to zero for instant transitions.
- In **Dock settings**, select **Keep grid lines on the primary desktop** to see the same grid behind the icons at 100%. It follows the work area and leaves the normal desktop menu available.
- Move the mouse to position the dashed work area. Press **Enter** or zoom to 100% to work there. The frame stays in its last position over the canvas when you reach the toolbar, where you can also choose **Work here**. Double-click a window to center on it and activate it.

Windows whose centers fall outside the frame are minimized. When you reopen the overview, ResDock temporarily restores those windows behind it so Windows can stream live previews. Esc minimizes them again. The overview uses a nearly opaque window to help covered browsers keep rendering. Source size changes are tracked for visible previews. Apps that pause rendering when covered or block previews may still appear frozen or blank. Return to their area to bring them back. You can also restore one directly with Alt+Tab. Right-click the primary desktop and choose **Reset 16K workspace** to bring back all windows minimized by ResDock and clear their virtual positions.

The layout lasts for the current desktop session. Disabling the option, changing displays or exiting normally restores windows minimized by the prototype. Windows already minimized when you started, always-on-top windows, dialogs without minimize controls and other displays stay separate. Some apps restrict live previews or window placement.

## Working with paired computers

**Nearby devices** shows free space and an identity for the selected computer. Identical device names get an identity suffix. Use **Search PC** for names and filters, **Favourites** for remote bookmarks and **Discover** to return to pairing. Double-click a result to browse a folder or preview a file. With the desktop enabled you can pin live folders.

Right-click items in Files to add them to the transfer shelf. Choose a destination PC, review the sources, then use **Send shelf**. The shelf lasts until you close Nearby devices. Copies between two other PCs pass through this PC.

- Clipboard and handoff start off for every device. Enable a feature on both computers to use it. **Send text** puts up to 3,000 characters in a two-minute inbox. Choose **Copy received text** to use it. Automatic sharing can transmit sensitive text and replace your clipboard. Untick automatic sharing to pause it. ResDock skips clipboard formats marked private and does not queue clipboard data for offline PCs.
- File and folder handoff shares a location for two minutes. The receiving user chooses **Open handoff** to browse a folder or preview a file. Handoff never launches a received program.
- **Folder synchronisation** runs on request. Choose two folders, optionally enable two-way sync, then preview changes. Preview reads visible files on both sides to compare content. **Apply and save** queues eligible copies and records this pair. The next preview uses the last successful comparison to detect offline edits. Both sides changing the same file creates a conflict. Keep both versions until you resolve it manually. Deletions never propagate. Select a missing item and use **Restore missing** to add recovery to the preview. A replacement keeps a sibling .bak file. Inspect backups before removing them.

## Desktop, Files and search

- Right-click the desktop for shortcuts, folder portals, stacks and widgets. To pin a local item inside a dock group, hold it over the centre of the group and drop it in the popup. Dropping directly on the strip inserts between icons. Group hover and spring-loaded folders must both be enabled for delayed opening. Drag a selection to move it together. Portals show up to 500 items. Space previews a selection in Files. Arrows step through items and Escape closes. Text is limited to 128 KiB. Images and first-page PDFs are limited to 8 MiB of input. Supported local music and video require pressing Play.
- Ctrl+K searches commands for the current selection, folder and workspace. Ctrl+T opens a tab, Ctrl+W closes it and Ctrl+Shift+T reopens it. F3 switches split view, Tab switches panes, Ctrl+L edits the path and Ctrl+D bookmarks a location. Use Ctrl+F5 to copy or F6 to move to the other pane. Moves require verification support. The Workspace menu saves tabs and pane locations. If a saved computer is unavailable, use Retry after reconnecting to restore just the missing tabs.
- A drag shows the target PC and folder in the status area. A disconnected pane keeps its device identity and refuses drops. The transfer centre offers pause, resume, priority, limits and cancellation. Right-click empty space and choose **Paste with options** for conflict handling. The default keeps both copies. Older receivers support basic copying with fewer recovery features. A failed verified move can leave copies on both devices. Inspect the history before retrying.
- Ctrl+Alt+Space opens search by default. Try **type:pdf size:>2M**, **pc:CYLON notes** or **pc:\* date:today**. Results cover up to 30,000 entries in standard personal folders per device. Pin a single-device query as a live desktop portal. Metadata caching and local text indexing are separate options. File changes refresh the affected directories. Visible paired queries refresh every 15 seconds. **content:budget** searches the in-memory index of small text files, limited to 64 KiB each and 8 MiB of source text in total.
- In **Settings → Motion and gestures → Hot corners**, assign each corner of the dock display independently. All four start off. Hold the pointer in a corner for about half a second to zoom out one step, fit the entire workspace, open Task Manager, toggle the ResDock window overview or send Win+Tab for Task View. Zoom actions fall back to window overview if the 16K workspace is disabled. Leave and return to the corner to toggle back. In fullscreen Remote Desktop, use the local overview or zoom options because Windows shortcuts can be forwarded to the remote PC.
- Double-click the middle mouse button anywhere to toggle local 16K workspace zoom (or window overview when workspace zoom is off), including over a fullscreen Remote Desktop session. Double-click again to return or choose a preview to switch apps. The active app receives the first click. Disable this shortcut in Settings → Motion and gestures.
- Use Window overview to filter, tile and activate windows. Right-click a preview to snap, save a custom zone or move to another monitor. Layouts capture visible windows, current dock groups and the last saved Files workspace. Restore positions for running apps, apply groups or focus the dock on those apps separately. Clear dock focus to restore normal brightness.
- Settings include display selection, icon spacing, zoom, motion and appearance profiles. Custom icon PNGs live in %LOCALAPPDATA%\ResDock\icons. Use the executable stem for the filename, for example notepad.png.

## Recovery in the development build

The dock starts separate processes for the desktop, Files and transfers as needed. The transfer process owns nearby devices, LAN connections and the progress window. Closing or restarting Files leaves copies running. Closing the transfer centre hides it. Exiting ResDock shuts down the workers. Reopen Transfers to resume a checkpointed job after a restart. The receiver validates saved chunks before reuse. A restart can reclaim a partial upload immediately using the original pairing and job identity. Keep the original devices paired and use Cancel to discard a partial file while the receiver is reachable. Local job and sync records use Windows user data protection. The first migration backs up existing settings, pins and identity under %LOCALAPPDATA%\ResDock\backups\before-v1. Keep that folder private.

Use **⋮ → Restart Files** or **Restart desktop** to recover one surface. **Ctrl+Alt+Shift+R** restarts the enabled desktop and the running Files process together when the shortcut is available. This closes all Files windows and opens This PC in a fresh process. The dock attempts one automatic restart per component per minute. After repeated failures, save settings to retry the desktop and sharing, or choose Browse files to reopen Files.

Launch the executable with `--safe` while ResDock is closed to start with default settings and desktop, sharing, taskbar hiding and pin sync disabled. Two incomplete starts within two minutes also trigger safe mode on the next start. Saved preferences remain intact unless you save settings. Small rotating logs under %LOCALAPPDATA%\ResDock record process timings, stalls and restarts without filenames or credentials.

Run `--component-test` for a cross-process loopback transfer and recovery test. With the regular dock closed, `--supervisor-test` briefly shows the overlay, checks independent child restarts and verifies that Explorer icon visibility is restored. Logs are in the Windows temporary folder.

## Dock settings

Use **⋮ → Dock settings…** or run the launcher again to open settings even if another window covers the dock. Choose Save to persist options in %LOCALAPPDATA%\ResDock\settings.json. Cancel rolls back live previews. Defaults followed by Save restores the original appearance and behavior without changing pins.

| Setting | Behavior |
| --- | --- |
| Open groups on hover | On by default. Pause over a group to preview it. Move away from the icon and popup to close it, or click the group icon to keep it open. |
| Sync Windows taskbar pins | On by default. Save to apply. Turn off to remove the Windows layer while keeping manual pins and running apps. |
| Theme | Blue (original), Dark, Light or Glass. The dock previews each selection immediately. With Blue selected, enable **Use Windows accent color with Blue** to tint the surface, Start symbol, badge and selection using the current Windows accent. This is off by default and updates on the next sampling cycle. Glass has a live background transparency slider shared by the dock and ResDock Files windows (0–95%, default 22%). Icons and labels retain their opacity. No backdrop capture or live blur. |
| Start height reduction | Subtract 0–68 device-independent pixels from the usual height while Start or Search is open. Defaults to 20, with a minimum resulting height of 40. Choose zero to disable shrinking. |
| Dodge windows | Off by default. Checks the usual dock rectangle against visible window frames, including maximized windows. It ignores ResDock, desktop surfaces, taskbars, minimized and DWM-cloaked windows, and some non-activating overlays. It reserves no space. Brief overlaps and transitions are filtered. |
| Stay on top | On by default and independent of dodge. Turning it off permits other windows to cover the dock. Revealing a dodged dock temporarily brings it forward. |
| Position | Work area places the dock above the Windows taskbar by default. Physical screen edge can overlap the native taskbar. Select a monitor in settings. The primary display is the fallback. |
| Bottom gap | 0–32 device-independent pixels, initially 12. Choose physical screen edge and zero for a flush bottom. |
| Dock height | 52–108 device-independent pixels, initially 76. Scales the whole surface including icons, meters, clock and hit targets. Narrow displays may limit the scale. |
| Hide the Windows taskbar | Off by default. On Save, temporarily suppresses Explorer taskbars on all displays while the dock runs, including while dodged. The recovery helper temporarily reclaims an identifiable bottom taskbar reservation for maximized windows. |

To reveal the dock over an obstruction, pause at the bottom center of the display or immediately above the native taskbar for about a quarter second, then move onto the dock. The same gesture works while dragging a file. Menus, drop feedback and pointer interaction hold the dock open. While editing settings, dodge pauses for preview.

### Native taskbar recovery

The opt-in helper runs as a second ResDock process. It detects Explorer taskbar windows repeatedly and records which visible windows it hides. It restores those windows when the setting is disabled or the dock process exits. Left-clicking the chevron opens the native overflow while suppression stays active. Only the explicit notification area focus command (also available by right-clicking the chevron) temporarily reveals the taskbar for about 5.5 seconds and keeps it available while the native overflow is open. During this brief reveal the taskbar can overlay maximized content.

The helper checks each monitor after hiding its bar. When the work area ends exactly at the top of a bottom taskbar, it expands only that edge, preserving the left, right and top reservations. It skips ambiguous layouts such as an additional strip above the bar. The change is session-only. The helper restores the saved bottom edge on disable, exit or dock crash if the monitor still matches and the edge has not been reassigned. Already maximized windows matching the old bounds are resized without activating them. Elevated windows and apps with custom sizing may require restoring and maximizing again.

Prefer **⋮ → Exit ResDock**. Ending both processes together, killing the helper or a stalled Explorer can prevent automatic restoration. If necessary, exit ResDock, restart Windows Explorer in Task Manager and reset settings.json with ResDock closed before relaunching. No Explorer configuration is written. Explorer restart detection, multiple monitors, Windows auto-hide, other virtual desktops and physical drag-to-reveal need further testing.

## Windows taskbar pins

ResDock reads Explorer's taskbar list at startup and checks for changes roughly every 1.5 seconds, including while the taskbar is hidden. **Pin to taskbar** from Start, Explorer or another app works once Explorer records the change. Open menus defer updates. ResDock never edits Windows pins.

Manual pins come first. Additional Windows pins follow Explorer's order until you rearrange icons. New imports then append. Matching paths, shortcut targets and packaged app identities are merged where possible. Shortcuts launch through the original link to retain arguments. Different profiles or arguments can produce separate entries.

**Hide Windows pin in ResDock** hides an import locally. ResDock remembers order, groups and exclusions in %LOCALAPPDATA%\ResDock\windows-pins.json. A Windows unpin removes only the import. A later re-pin returns it if ResDock observed the removal. Running apps remain visible. To clear local order, groups and exclusions, close ResDock and remove only windows-pins.json.

Explorer's Taskband Favorites format is undocumented and may change. Missing or malformed data leaves the last valid list in place for the session. Unrecognized shell items can be skipped. Broken shortcuts may appear but fail to launch. Link metadata is refreshed about every 30 seconds.

## Arrange icons and create groups

Drag an app, file, folder or group left or right. The icon follows the pointer. Release at the vertical line to insert it between icons, or over the highlighted center of another icon to group them. Drop onto an existing group to add to it. Hold near either end of a crowded strip to scroll. Release outside the strip to cancel.

Click a group to open its grid. Click **Unnamed group** or the current name above the icons to edit it. Press Enter or click away to save, or press Escape to cancel. Clear the title to reset it. Click a member to launch or switch to it, or right-click it for app actions. Right-click the group itself to move a member out or ungroup everything.

Drag a member onto another grid position to reorder it. Drag it down to the insertion line on the dock to move it out, or onto the highlighted center of another group to transfer it. A group with only one member left becomes a regular icon.

Grouping a running app pins it to ResDock. Moving an unpinned app only changes its position for the current session. Pinned order and groups survive restart. Windows taskbar pins stay unchanged.

## Drag items onto the dock

Drag one or more desktop or File Explorer items anywhere onto ResDock. A turquoise outline and “Release to pin” prompt indicate a supported drag. Release at the insertion line to place the new pins together in drop order. The confirmation counts added, duplicate and unavailable items. No item opens during the drop. Right-click a pin to move it left or right or unpin it.

- Drop an EXE for app switching and meters. Drop a shortcut (.lnk or .url), document or folder for a dedicated launcher with its Windows shell icon. Clicking opens the original with Windows. A .lnk keeps its arguments, working directory and custom icon. When a shortcut resolves to an executable, it shows the target’s aggregate usage. Its running app can also appear separately.
- Pins reference original paths. Moving or deleting the original can break a pin. Unpinning never deletes the original. Different shortcuts to the same target are independent. Repeated paths ignore case and trailing directory separators.
- Only filesystem drops with Link or Copy available are accepted. ResDock never requests Move. Text, virtual desktop objects such as Recycle Bin, and attachments without a local path are unsupported. Run at the same privilege level as Explorer. Slow network or cloud paths can delay validation or icon loading.
- Existing pins.txt entries keep their order. No migration is required.

## Controls

Click outside a menu once to dismiss it, including on the desktop. Escape closes the deepest open submenu first. While a menu is open, ResDock observes left clicks and temporarily registers plain Escape so the dock can leave focus with another app. If another program reserves Escape, use an outside click.

- Start opens Windows Start. Search and overview open ResDock views. Right-click them for Windows Search and Task View. The sliders use Win+A and the clock uses Win+N. Release modifier keys before clicking.
- Click a closed pin to launch. Click one window to focus, minimize or restore. Multiple windows get a count badge and title picker. Scroll over a group to cycle windows. If the strip overflows, scrolling moves the strip instead.
- The monitor with a cyan pulse on the right opens Windows Task Manager (Ctrl+Shift+Esc).
- Right-click a running app and choose **Close window**. For multiple windows, choose **Close — window title** to close just that window. The app handles save prompts and cancellation. Apps that minimize to the tray can keep running. Windows can block requests to elevated apps.
- Right-click an app for its windows, launch, pin, unpin and move left/right commands. Middle-click requests another launch. Apps decide whether to create a new window.
- CPU and memory bars appear only for detected running processes, including background apps. The same bars appear beneath each visible app in the group preview and open group. Hover over an app on the dock for aggregate figures. Cyan shows CPU across logical processors and violet shows working set as a fraction of physical RAM. Both lengths use square-root scaling so small readings stay visible. The tooltip gives actual CPU percent and MiB. Sampling runs about every 1.5 seconds. CPU needs two samples.
- The chevron opens Explorer's native hidden icons. Right-click it to focus the full notification area with Win+B, then use arrow keys. Visible tray icons remain on the native bar.
- The ⋮ menu includes Show desktop (Win+D), Widgets (Win+W), notification area focus and exit.

## Start, Search and hosted apps

Start and Search keep the dock horizontally centered. The setting controls the reduction in logical pixels, using the same units as Dock height. A 59-unit dock with a 20-unit reduction reaches the 40-unit minimum. ResDock can temporarily use the bottom gap for clearance. Closing the panel restores the normal scale and gap. When the shell panel reaches the bottom of the reclaimed screen, it can share space with the dock. ResDock keeps the selected scale and center in that case.

For ApplicationFrameHost windows, the dock reads the AppUserModelID from the window or a hosted child process, then asks Windows AppsFolder for a localized label and icon. The original frame handle and owning PID remain the activation target. Resource figures aggregate accessible processes with the matching app identity. Unresolved frames fall back to the host executable. Existing pins for the generic host cannot identify a specific app. Unpin those and pin the named app instead.

## Tray approach and limits

Each request looks up Shell_TrayWnd and the English Show Hidden Icons control through UI Automation. ResDock invokes that specific control and checks for a visibility change on TopLevelWindowForOverflowXamlIsland. It never copies icons or simulates clicks at taskbar coordinates. When suppressed, ResDock looks under the hidden XAML bridge. A failed toggle shows a notice and leaves the bar hidden. With the native taskbar visible, Win+B provides fallback focus. A timed-out invocation may finish later.

The control labels and window classes depend on Explorer. Recheck after Windows updates. Other languages, no overflow, auto-hide, shell restarts and changed accessibility trees still need coverage. Keep the native bar available until these cases and direct access to visible icons have been validated.

## Verification

From the project directory with the dock closed and the overflow dismissed, run in an interactive session. The tests briefly show native UI. Leave focus alone during the integration check and close other Windows PowerShell GUI forms first.

~~~powershell
dotnet build -c Release
$exe = '.\bin\Release\net10.0-windows\ResDock.exe'
(Start-Process $exe -ArgumentList '--tray-test' -Wait -PassThru).ExitCode
(Start-Process $exe -ArgumentList '--smoke' -Wait -PassThru).ExitCode
Get-Content "$env:TEMP\ResDock-smoke\results.txt"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\CheckDock.ps1
~~~

Both executable checks return 0 on success. The tray test returns 2 if already open, 3 for open failure and 4–5 for close or visibility failure. Smoke writes results and a dock-only render to %TEMP%\ResDock-smoke. CheckDock uses UI Automation on ResDock and two disposable test windows, then closes its instance.

Tested on Windows 11 build 26300, English Explorer, 3840 × 2160 at 175% scaling. Release built with zero warnings and errors. The native tray round trip passed repeatedly. The smoke check passed CPU normalization, three refreshes, physical memory, live samples, five tiles for five windows, grouping, taskbar visibility and placement. CheckDock passed tray open/close, group selection, minimize, restore and exit. Shell shortcuts, pin edits, launch behavior, wheel gestures, fallback and physical pointer interactions still need hands-on checks.

### Pin sync and menus

Run the Release executable with --pin-test. It checks isolated pin lists and settings, simulated additions, removals, deduplication, order, groups and exclusions across reloads, then compares a read-only snapshot of Explorer pins with manual pins. The local report in %TEMP%\ResDock-pins-test.txt includes app labels. It never changes Windows pins.

At 175% scaling, verify that moving from a tile into its menu and waiting through a refresh leaves the popup bounds unchanged. Check dismissal with a single click on blank desktop space and Escape while Explorer has focus. Use disposable windows when checking commands and submenus.

### Isolated drop test

Run the following with the Release build. It uses a temporary pin list, files, a folder and a shortcut. It passes WPF FileDrop data to the live dock drop handler and clicks the shortcut tile to verify argument delivery to a test process. It leaves the regular pin list and desktop files alone.

~~~powershell
(Start-Process $exe -ArgumentList '--drop-test' -Wait -PassThru).ExitCode
Get-Content "$env:TEMP\ResDock-drop-test.txt"
~~~

The test covers group reordering and transfers, cross-window drop targets, desktop insertion positions, mixed batches, unsupported data, move-only refusal, path deduplication, reload, icons, rendering, shortcut launch, no launch on drop and original contents. A physical Explorer drag, the drag cursor, file associations and cloud-backed items still need manual verification.

### Settings and recovery checks

Run --behavior-test with the Release executable for temporary settings, actual scaled bounds, preview and cancel, save, and simulated overlap, pointer and menu states. The test also samples live overlap. Run --recovery-test separately only with the native taskbar visible and the overflow closed. It briefly hides real taskbars, checks the native overflow opens while taskbars remain hidden, then terminates its disposable owner process to verify recovery. Both checks log to %TEMP%\ResDock-behavior.txt. The behavior test starts a new log.

On the test desktop both checks passed, including measured heights of 52, 76 and 108, zero physical edge gap, normal restoration and forced owner termination. The drop, smoke and CheckDock regression tests passed again. The user's pins file hash was unchanged.

### Shell and hosted app checks

With Settings and Xbox open, run the executable with --app-test. It inspects hosted frames, including cloaked frames for this test only, and writes diagnostics under %TEMP% (ResDock-apps.txt and ResDock-icon-*.png). It does not activate the windows. Exit 14 means no resolved frame or a failed check.

On build 26300 the test returned distinct Settings and Xbox icons, groups and working sets. The live dock opened eight enabled native overflow buttons with the taskbar hidden. Invoking Start opened a SearchHost panel. On the 3840-wide display at 175% scaling, the midpoint of the outer buttons stayed at 1920.5 pixels before, during and after Start. The dock returned to its usual size and gap on dismissal. Activation on other virtual desktops and other Windows builds still need separate checks.

### Window controls, icons and maximization

The behavior test checks live preview, cancellation, theme persistence and Start reductions of 0, 20, 27 and 68 with isolated settings. It also writes dock renders for the four themes to the temporary directory. The test uses disposable windows to check canceling, targeting one member of a group, closing the only window and rejecting stale handles. It also checks the dock and settings icons. The custom icon contains ten sizes from 16 through 256 pixels. Run Assets\BuildIcon.ps1 with Windows PowerShell to regenerate Assets\ResDock.ico from the vector source, then rebuild.

With ResDock closed, run --area-test on a standard desktop with a visible bottom taskbar. It briefly suppresses the bar and measures a disposable maximized window both before and after the change. It also terminates a disposable helper owner to test recovery. Exit 15 indicates an unsupported starting layout. Results append to %TEMP%\ResDock-behavior.txt.

On the test display, existing and newly maximized frames reached pixel 2160 during suppression. Normal and crash recovery both returned them to 2076. With the reclaimed space, Start extended to the bottom and the dock remained centered. The Task Manager button launched the system application. Multiple monitors and third-party app bars still need live testing.

## Parity backlog

| Area | Remaining work |
| --- | --- |
| App identity | Improve unresolved frames, profiles, document shortcuts and direct package launches. The dock skips inaccessible, cloaked, untitled and most owned/tool windows. |
| Metrics | Include helper executables and handle inaccessible processes. Same-path background processes count even without visible windows. Summed working sets can double-count shared pages. |
| Pins and switching | Drag reordering, independent running order, broader Explorer format coverage, previews, jump lists, progress and attention badges. Validate foreground restrictions for elevated apps. |
| Shell | Direct visible tray controls, localization, notification badges, volume/network status, Widgets status, Show Desktop edge and peek. Verify shortcut behavior, keyboard navigation, Win+number and accessibility. |
| Displays | Per-monitor placement and filtering, mixed DPI, desktop changes, full-screen exceptions and native auto-hide compatibility. |
| Recovery | Test Explorer restarts, helper loss and system sleep. Simultaneous termination of both processes can defeat the watchdog. |

## Build Setup.exe

With the .NET 10 SDK and Inno Setup 6 installed, run these commands in PowerShell from the repository root. Keep the project version aligned with DisplayVersion in ResDock.iss.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o bin\setup\payload
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" ResDock.iss
```

The installer is written to `bin\setup\Setup.exe`.
