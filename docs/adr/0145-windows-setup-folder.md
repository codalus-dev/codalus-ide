# 0145. A folder choice in Windows' Setup.exe

- **Status:** accepted (2026-12-21; the maintainer's answers, D94: a plain Windows dialog; the chosen folder takes the app, its downloads, caches and logs; in 1.5, first planned for 1.6)
- **Date:** 2026-12-21
- **Deciders:** maintainer
- **Builds on:** ADR 0028 (the Velopack installers), ADR 0029 (self-update), ADR 0119 and 0140 (components and workloads downloaded into the cache)

## Context

Issue #876: Setup.exe installs into `%LocalAppData%\Codalus` without asking, and many PCs have a small `C:`. Velopack's Setup.exe has no wizard; it takes `--installto <folder>` on its command line. Its MSI asks only for the scope (this user or every user), not for a folder: its templates have a browse dialog that nothing opens (vpk 1.2.161). And the folder only moved the app: the downloaded components and workloads, the largest thing that grows, stayed in the profile's cache.

Velopack's installer replaces a folder that exists. With a folder picker in front of it, picking `D:\Tools` must not replace `D:\Tools`.

## Decision

**A program in front of Velopack's installer** (`src/Codalus.Setup`, Native AOT, no dependencies). `eng/package.sh` publishes it and appends Velopack's Setup.exe to it with a footer that holds the installer's length, the version and the app's unpacked size (`SetupPayload`, `codalus-release setup-bundle`). The result is the release's `codalus-<version>-<rid>-setup.exe`; its name, the winget package and the update feed don't change.

- **The window** is Windows' own task dialog and folder picker, so the keyboard, screen readers, scaling and high contrast are Windows'. It shows the folder, the room needed and free, **Install**, **Change Folder…** and **Cancel**, in Windows' display language when the IDE has it (`Strings/*.json`).
- **The folder** (`InstallFolder`): one that's new or empty is used as it is; one with other files, or a drive's root, gets a `Codalus` folder inside it; when that has other files too, it's refused. So are network and removable drives, a folder the user can't write, and a drive without the room. The default folder is exempt: earlier installs keep their data in it.
- **An app that's installed already**: Setup asks whether to install over it, in its folder, and a silent install without a folder goes there too. It doesn't start while the IDE runs. Velopack's installer deletes everything in the folder it replaces (seen on Windows: *Repair* removed the downloaded workloads), and the default folder also has the user's plugins and state. So Setup moves all but the app's own files next to the folder first (`KeptFiles`, renames on one drive), runs Velopack's installer silently, and the new app's install hook moves them back; Setup then starts the IDE, which a silent installer doesn't (nor does a silent Setup); Setup does it when the installer stops before that, and the next Setup when this one was ended: a folder with files kept next to it counts as an install, even without the app. Before, a new Setup.exe run by hand ignored an app installed elsewhere and installed a second one.
- **No window** with `--silent`, `--installto` or `--help`: the arguments go to Velopack's installer, and its exit code comes back.
- **The installer is extracted** to the temp folder, or next to the chosen folder when the temp folder's drive has no room for it.

**Cache and logs next to the app.** Velopack's install hook creates `Cache` and `Logs` in the install folder, and `AppPaths` uses them when the app runs from an install that has a `Cache` folder. In the default folder that's where they were. An install from before 1.5 in another folder has no such folder and keeps its cache in the profile, so its workloads aren't downloaded again. Settings, plugins and state stay in the profile; `CODALUS_USER_DATA_DIR` still moves everything.

## Consequences

- Uninstalling removes the cache and the logs with the folder, and keeps the settings (`%AppData%`).
- An installed app isn't moved: uninstall it, then install it elsewhere.
- Setup.exe grows by the program's size (2.1 MB on x64).
- `TODO(issue)`: code signing (D19). The program must be signed after the installer is appended, and an Authenticode signature goes at the end of the file, so `SetupPayload.Read` must then look for its footer before the certificate table.
- Per-machine installs stay out (Velopack's MSI).
