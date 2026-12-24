# Install Change Tracker

A Windows app that records your PC before and after you install something, shows exactly what the
installer changed, and helps you safely reverse the parts you don't want (a new startup entry, an
always-running "updater" service, a scheduled task, a right-click menu item, a PATH entry, a firewall rule).

## Run it on Windows

This repo holds the source only, not ready-made exe files. Build one first (see [Build from source](#build-from-source)). There are two kinds:

| Build | Size | Needs |
| --- | --- | --- |
| Standalone | ~50 MB | Nothing. Just run it. |
| Small | ~0.5 MB | The free **.NET 10 Desktop Runtime (x64)** from Microsoft. Windows offers to download it the first time if it's missing. |

1. Copy the exe somewhere permanent, e.g. `C:\Tools\InstallChangeTracker\`.
2. Double-click it. Windows SmartScreen may say "Windows protected your PC" because the exe isn't
   code-signed; choose **More info → Run anyway**.
3. It opens as a normal user. For the most complete snapshots, and to undo system-wide changes, use
   **Restart as administrator** on the toolbar. Take the "before" and "after" snapshots the same way
   (both as administrator, or both not), or the comparison will warn you that some items may only look
   added or removed.

## Using it

**By hand**

1. **Take "before" snapshot** and give it a name, like "Before Zoom".
2. Install the program.
3. **Take "after" snapshot and compare**. The comparison opens on the right, grouped by kind, with
   **Added**, **Changed** (old → new value) and **Removed** items.

**Automatically:** turn on **Watch for installers**. The app takes a starting snapshot, then notices when
an installer runs (`msiexec`, `*setup*`, `*install*`, `unins*`, plus any names you add in Settings).
About 20 seconds after the last installer closes, it takes an "after" snapshot, opens the comparison and
pops up a notification. Chained installers (a setup that runs a redistributable and then an MSI) count as
one install. Minimise the window to keep watching from the tray. Anything else that changed while you
were watching also shows up, so for a clean result run one installer at a time.

**In a comparison**

- Click a change to see its details and what undoing it would do. **Open Services / Startup apps /
  Task Scheduler / …** jumps to Windows' own tool for that item; for files and folders it's **Show in
  Explorer**.
- **Hide changes like this…** adds an ignore rule (a pattern with `*`) for noise you don't care about,
  such as Windows' own scheduled tasks. Rules are listed, and removable, in Settings.
- **Export report…** saves the comparison as a web page (HTML) or Markdown.
- Select two snapshots on the left and press **Compare selected** to compare any pair. Right-click a
  snapshot to rename or delete it.

## What it records

| Kind | Where it looks |
| --- | --- |
| Installed programs | Uninstall registry keys: all users 64-bit and 32-bit, and your own |
| Services and drivers | `HKLM\SYSTEM\CurrentControlSet\Services` (start type, program, account) |
| Startup entries | Run and RunOnce keys (both hives, 32 and 64-bit), policy Run keys, Winlogon Shell/Userinit, both Startup folders, and Task Manager's on/off state |
| Scheduled tasks | Every task, hidden ones too, with its actions, triggers and on/off state |
| Shell extensions | Right-click, drag-drop and property-sheet handlers, right-click commands, approved extensions, icon overlays |
| File associations | Each file type's default program and your own choice, plus link (protocol) handlers |
| Browser extensions | Chrome, Edge, Brave and Vivaldi profiles; extensions pushed by installers through the registry or policy; Firefox profiles |
| Environment variables | System and user variables; PATH is split so each added folder shows separately |
| Firewall rules | Every Windows Firewall rule with its program, ports, direction and on/off state |
| Files and folders | Folders in Program Files (both), ProgramData, AppData (Roaming and Local) two levels deep, Start Menu shortcuts, desktop shortcuts, and driver files. Folders that change all the time, like Temp and Microsoft's own, are recorded but not looked inside. |

Snapshots usually take a few seconds and only record names and settings, never file contents.

## Undo: what it can and can't do

Nothing is ticked for undo by default. Tick the changes you want reversed, then **Review undo** shows
every exact registry value or setting that will change. You confirm with a tick box before anything
happens. Then the app:

1. makes a **System Restore point** (on by default; needs administrator, and Windows only allows one
   every 24 hours unless you change that, so if Windows refuses you're asked whether to go on with only
   the backup),
2. saves a `.reg` **backup** of every registry key it will touch, and the XML of every scheduled task,
3. reads each setting's current value, makes the change, and records how to put it back,
4. keeps a journal, so **Undo history → Put these changes back** restores exactly what was there before.

| Change | What undo does | Needs admin |
| --- | --- | --- |
| New startup entry (Run key or Startup folder) | Turns it off the same way Task Manager's Startup apps does. The entry stays and can be turned back on there. | Only for all-users entries |
| New service that starts automatically | Sets it to **Manual** (or **Disabled**, your choice in Settings). Its files stay. | Yes |
| Service whose start type the installer changed | Sets it back to its old start type | Yes |
| New or re-enabled scheduled task | Turns the task off (it isn't deleted) | Yes |
| New right-click handler, icon overlay or approved shell extension | Adds it to Windows' own "Blocked" list of shell extensions. Takes effect after Explorer restarts or you sign out. | Yes |
| New right-click command | Hides it with Windows' `LegacyDisable` marker | Only for all-users commands |
| New PATH folder | Removes just that folder from PATH, leaving the rest as it was | Only for system PATH |
| New, changed or removed environment variable | Deletes it, or puts back its old value | Only for system variables |
| New or re-enabled firewall rule | Turns the rule off (it isn't deleted) | Yes |

Only reported, never changed: installed programs (use the program's uninstaller or Settings > Apps),
drivers (turning off the wrong one can stop Windows from starting), RunOnce, policy and Winlogon startup
entries, file associations (Windows protects these; use Settings > Default apps), browser extensions
(remove them in the browser), and files and folders. **The app never deletes program files, and never
deletes registry keys.**

## Where your data lives

`%LOCALAPPDATA%\InstallChangeTracker\`

- `snapshots\` one JSON file per snapshot, plus `index.json`
- `undo\` a folder of backups for each undo run, and `journal-*.json` records
- `settings.json` ignore rules and preferences

Delete the folder to start over. Times are shown as yyyy-mm-dd and 24-hour clock in your PC's time zone.

## What was and wasn't tested

The app was built on Linux, where the MSTest and Moq tests of its core logic run. **It hasn't been run on
Windows yet**, so the windows, the snapshots of a live system and the undo steps
haven't been tried on a real PC. Please treat the first session as a trial.

## Build from source

Requires the .NET 10 SDK. It builds on Windows, macOS or Linux (it uses `EnableWindowsTargeting`), but
only runs on Windows.

```
dotnet test
dotnet publish src/InstallChangeTracker.App -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none -o publish
```

For the standalone build, add `-p:SelfContained=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true`.

### Layout

- `src/InstallChangeTracker.Core` plain .NET with no Windows calls: the snapshot model, the comparison
  (`SnapshotDiffer`, `IgnoreRule`), undo planning (`UndoPlanner`) and running (`UndoRunner`, which only
  touches the system through the `ISystemEditor` interface), the installer watcher, reports and JSON storage.
- `src/InstallChangeTracker.App` the Windows part: `Windows\` has one collector per kind of item
  (`ISnapshotCollector`) and `WindowsSystemEditor` (registry, `sc.exe`, Task Scheduler, `Set-NetFirewallRule`,
  `Checkpoint-Computer`, `reg.exe export`); `Ui\` has the windows.
- `tests/InstallChangeTracker.Core.Tests` MSTest + Moq tests for the core (101 tests).
