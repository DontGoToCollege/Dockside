# Dockside

Run apps in containers without knowing what a container is.

Dockside is a small Windows program that does what Docker Desktop does for the things most people actually want: pick an app, press Install, press Open. It uses the same open-source Docker Engine underneath, but it comes as one file with everything inside, starts in about a second, and closes completely while your apps keep running.

## Download and use

1. Download `Dockside-<version>.exe` from the [Releases page](https://github.com/DontGoToCollege/Dockside/releases/latest) and put it anywhere.
2. Double-click it. The first start takes a few seconds while it sets up its engine. There is nothing else to install.
3. Go to **Get apps**, pick something, press **Install**. When it's ready it appears under **My apps** with an **Open** button.

If Windows has never had its WSL feature turned on, Dockside offers to turn it on for you the first time. Windows asks for permission and may need one restart.

## What you can do

- **Get apps.** A built-in list of ready-to-go apps: Jellyfin, Nextcloud, WordPress, a Minecraft server, a password manager and more. The list updates itself from this page, so new apps appear without a new Dockside.
- **Search Docker Hub.** Type a name in the same search box to find anything in Docker's public library. Dockside works out the ports and the data folders by itself.
- **Paste a GitHub link.** Dockside downloads the project and starts it, if it has a compose file, a Dockerfile, or is a plain website.
- **Make your own.** Pick a folder on your PC. A folder of web pages is put online on your PC straight away; a project with a Dockerfile or compose file is built and started.
- **My apps.** Open, Stop, Start, see what an app is doing, or remove it (keeping or deleting what it saved).

Apps open at addresses like `localhost:8096`, which work on the PC Dockside runs on.

## Good to know

- Closing Dockside doesn't stop your apps; Dockside itself uses no memory while closed. Settings has a switch if you'd rather closing stops everything, and another to bring your apps back when you sign in to Windows.
- **Settings > Engine > Turn off** stops every app and hands the memory back to your PC.
- Dockside keeps its engine and your apps' data in `%LOCALAPPDATA%\Dockside`. It doesn't touch Docker Desktop if you have that too.
- Apps from Docker Hub and GitHub are other people's software running on your PC. Install the ones you trust.
- To see the newest app list, Dockside reads one file from this GitHub page when it starts. It sends nothing about you.

## What's inside

Dockside is not made by, or connected to, Docker, Inc. It bundles these open-source parts, unchanged, inside a small Alpine Linux that Windows runs through WSL:

| Part | Licence | Source |
| --- | --- | --- |
| Docker Engine (the Moby project), Docker CLI, Compose, Buildx | Apache-2.0 | [moby/moby](https://github.com/moby/moby), [docker/cli](https://github.com/docker/cli), [docker/compose](https://github.com/docker/compose), [docker/buildx](https://github.com/docker/buildx) |
| containerd, runc | Apache-2.0 | [containerd](https://github.com/containerd/containerd), [runc](https://github.com/opencontainers/runc) |
| Alpine Linux base, BusyBox, Git, iptables | Various (MIT, GPL-2.0 and others) | [Alpine packages and their sources](https://pkgs.alpinelinux.org/packages) |

The exact engine in each release is attached to it as `dockside-engine.tar.gz`, and `engine/build-engine.ps1` shows how it's put together.

## Building it yourself

You need Windows with WSL and the .NET 10 SDK.

```powershell
.\engine\build-engine.ps1   # once: builds the engine (downloads Alpine Linux and the Docker packages)
.\publish.ps1               # builds Dockside.exe with the engine inside
```

`Dockside.exe --selftest` checks the app's logic. `Dockside.exe --selftest full` also installs, loads and removes a test app each way Dockside can get one; the results go to `%LOCALAPPDATA%\Dockside\selftest.log`.

## License

MIT: free for anyone to use, change and share. See [LICENSE](LICENSE).
