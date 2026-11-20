# Dockside: notes for Claude

Build, test and release recipes, decisions and gotchas, kept in the repo so every computer has them.

Dockside is the owner's lean, layman-friendly Docker Desktop alternative (WPF, .NET 10, one self-contained exe). Started 2026-11-15; v0.1.0 released at github.com/DontGoToCollege/Dockside. The owner asked for "Moby" but chose **Dockside** when told Moby is Docker's own engine project name.

**How it works:** the exe embeds `engine\dockside-engine.tar.gz` (Alpine + Alpine's `docker` packages, built by `engine\build-engine.ps1`). First run does `wsl --import dockside-engine %LOCALAPPDATA%\Dockside\engine`. A hidden `wsl.exe -e /usr/local/bin/dockside-engine` keeper runs dockerd and deliberately outlives the window. Every app is a compose project; recipes are compose files written as JSON. Commands go into the distro as a shell script on stdin (`Engine.In`) to dodge wsl.exe quoting.

**Build/release:** `engine\build-engine.ps1` (once), raise `<Version>` in the csproj, `publish.ps1`, then commit, push, `gh release create` with `Versions\Archive\Dockside-<v>.exe` and the engine tarball.

**Gotchas when testing from Claude's shell (each cost real time):**
- The Claude desktop app is MSIX-packaged, so anything launched from its shell gets `%LOCALAPPDATA%` redirected to `Packages\Claude_*\LocalCache\Local`. WSL can't see those files, so installs fail with "compose file not found". Launch Dockside with `Invoke-CimMethod Win32_Process Create` instead, and delete the redirected `Dockside` folder afterwards.
- `Start-Process -Wait` hangs forever once the engine starts, because it also waits for the keeper. Poll the process id instead.
- `Dockside.exe --selftest full` is the end-to-end check (all four install paths); results in `%LOCALAPPDATA%\Dockside\selftest.log`.
- `InvariantGlobalization=true` crashes WPF context menus. Leave it off.
- UI can be driven and screenshotted with UI Automation from PowerShell (call `SetProcessDPIAware` first; the screen is scaled).

**Deferred, named to the owner at 0.1.0:** app icon, sharing apps on the home network or internet, updating Dockside and its engine in place, private GitHub projects, Node/Python folders without a Dockerfile, dark styling for menus and checkboxes. Only 2 of the 14 catalog recipes (IT Tools, Uptime Kuma) were actually run.
