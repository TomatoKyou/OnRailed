# OnRailed

An unofficial modding framework and mod loader for **Unrailed!** (Windows / Steam, `.NET Framework 4.5.2 x64`).

> **日本語版 README はこちら / Japanese README:** [README.ja.md](README.ja.md)

> [!WARNING]
> **Early & Incomplete Software:** OnRailed is still under active development and is **incomplete**.
> If a mod fails to load, behaves unexpectedly, or crashes, **the cause is much more likely to be a bug or limitation in OnRailed itself than in the mod.** Please keep this in mind when testing or reporting issues.

---

## Notice to the Game Developers & Rights Holders

OnRailed is an unofficial, fan-made community project and is **not affiliated with, endorsed by, or supported by Indoor Astronaut or Daedalic Entertainment**.

- This repository distributes **no copyrighted game binaries, code, or assets** from *Unrailed!*.
- OnRailed enforces strict isolation by default to protect official services and vanilla players:
  - **Official crash dumper & telemetry uploads are disabled** (crashes are written locally to `onrailed/logs/`).
  - **Official leaderboard & score submissions are blocked** whenever mods are active.
  - **Modded saves are stored separately** (`%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\`) so vanilla save files are never modified.
  - **Multiplayer lobbies are isolated** from vanilla matchmaking and crossplay when gameplay mods are loaded.
- **Immediate Removal Policy:** If we receive a **DMCA notice or any direct request from the game's developers, publishers, or rights holders**, this repository and any distributed packages will be **taken down immediately**.

**Direct Contact for Developers / Rights Holders:**
- **Discord:** `tomato_kurui`
- **Email:** `tomatokurui.dev@gmail.com`

---

## About Development (Human Design & AI-Assisted Implementation)

In the interest of transparency:

- The majority of OnRailed's **architecture, safety model, and high-level design** was created by a human developer.
- Because implementing a loader and bridge for *Unrailed!* requires deep analysis and understanding of decompiled and obfuscated game code, **the majority of the implementation code was written with AI assistance**.
- Consequently, edge cases, imperfect vanilla fidelity, and framework-side bugs are expected at this stage.

---

## Key Features

- **Non-Destructive Installation (`OnRailed.Installer.exe`):** Auto-detects Steam *Unrailed!*, backs up the original `UnrailedGame.exe.config`, verifies installation integrity, and cleanly restores vanilla *Unrailed!* on uninstall.
- **Built-In Safety Isolation:** Crash-reporting guard, leaderboard block, isolated save storage (`%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\`), and isolated modded multiplayer rooms.
- **Multiplayer Sync & Handshake:** Verifies matching gameplay mods and schema hashes between Host and Clients on join, syncs custom entity/biome IDs, and mirrors Host mod settings to all connected clients.
- **Per-World Mod Settings & Lobby UI:**
  - Main Menu **Mod Settings** act as your default settings for new worlds.
  - Lobby / In-Game **Mod Settings** (accessible from the **Mod Settings** ground panel in the Lobby) are stored **per save file** (`*.sav.onrailed.json`) without overwriting your defaults. Non-host clients follow the Host's settings in view-only mode.
- **Asset, Audio & Content Pipelines:** Custom `.vox`/`.obj` 3D models, `.png` sprites, `.ogg`/`.wav` FMOD Core audio & bus control, localization (`assets/lang/*.json`), custom wagons/items/entities/biomes/upgrades/modules, and an opt-in low-level escape hatch (`OnRailed.Api.LowLevel`).

---

## Quick Start (For Players)

### Requirements
- **Windows 10 / 11 (x64)**
- **Steam version of *Unrailed!*** (verified on Steam BuildID `13338815`)

### Installation
1. Download the latest release ZIP (e.g. `OnRailed-v0.1.0-win-x64.zip` or a mod-bundled multiplayer pack) and extract it anywhere.
2. Run **`OnRailed.Installer.exe`**.
3. Choose **`[1] Install / Update OnRailed`** (press Enter). The installer automatically locates your Steam *Unrailed!* folder, backs up `UnrailedGame.exe.config`, and unblocks downloaded DLLs.
4. Launch *Unrailed!* normally from Steam. You should see `OnRailed v0.1.0` next to the build number on the Main Menu.

### Installing Mods
- Place extracted mod folders (each containing `onrailed.mod.json`) inside `<Unrailed>/mods/<mod_folder>/`.
- For multiplayer, make sure the Host and all joining players have the same `Core Build Check` and `Multiplayer Mod Check` codes shown by `OnRailed.Installer.exe --verify`.

### Uninstalling (Restore Vanilla *Unrailed!*)
- Run **`OnRailed.Installer.exe`** and choose **`[3] Uninstall OnRailed`**.
- Your vanilla `UnrailedGame.exe.config` is restored byte-for-byte, while your modded saves under `%LOCALAPPDATA%\Daedalic Entertainment GmbH\Unrailed\GameState\Modded\AllPlayers\` are kept safe.

---

## For Mod Developers

> [!NOTE]
> **Full developer documentation is coming soon!**
> Detailed API guides, examples, and tutorials are still being prepared. In the meantime, you can inspect the XML-documented [`src/OnRailed.Api`](src/OnRailed.Api), the example mods under [`examples/`](examples/) and [`mods/`](mods/), or scaffold a project using the `dotnet new` template below.

### Project Template (`dotnet new onrailed-mod`)

After building the packages locally (see [Building from Source](#building-from-source)):

```powershell
# 1. Install the project template from the generated NuGet package
dotnet new install dist\nuget\OnRailed.Templates.0.1.0.nupkg

# 2. Scaffold a new OnRailed mod project
dotnet new onrailed-mod -n MyAwesomeMod --mod-id my_awesome_mod --mod-author YourName

# 3. Build against the local OnRailed.Api NuGet package
dotnet build MyAwesomeMod\MyAwesomeMod.csproj -c Release --source .\dist\nuget
```

Copy the build output (`MyAwesomeMod.dll`, `onrailed.mod.json`, and `assets/`) into `<Unrailed>\mods\my_awesome_mod\`.

### Single-PC Multiplayer Testing (`OnRailed.Dev.LoopbackMp`)

For testing multiplayer mods on a single PC without touching Photon Cloud, use the standalone developer-only mod under [`tools/OnRailed.Dev.LoopbackMp/`](tools/OnRailed.Dev.LoopbackMp/README.md). It routes Photon traffic over local TCP loopback (`127.0.0.1`) while keeping the core framework and gameplay mods completely clean.

### Building from Source

Requires the **.NET SDK** (tested with .NET 8/9 SDK targeting `net452` via `Microsoft.NETFramework.ReferenceAssemblies`).

```powershell
# Build entire solution, run all unit & network simulation tests, and package releases into dist/
powershell -ExecutionPolicy Bypass -File scripts/package-release.ps1
```

Outputs generated under `dist/`:
- `dist/OnRailed-v0.1.0-win-x64.zip` — Framework + single-EXE installer
- `dist/OnRailed-v0.1.0-TimeRewindWagon-MP-Pack.zip` — Ready-to-share multiplayer test pack
- `dist/mods/time_rewind_wagon-v0.1.0.zip` — Sample custom wagon mod
- `dist/nuget/OnRailed.Api.0.1.0.nupkg` — Public Mod SDK NuGet package
- `dist/nuget/OnRailed.Templates.0.1.0.nupkg` — `dotnet new onrailed-mod` template package
- `dist/SHA256SUMS.txt` — SHA-256 checksums for all packages

---

## Repository Structure

```text
src/
  OnRailed.Api/           Public modding SDK & XML-documented interfaces (net452)
  OnRailed.Bootstrap/     AppDomainManager bootstrap & in-memory assembly capture
  OnRailed.Runtime/       Mod loader, SemVer resolver, EventBus, registries, configs, sync
  OnRailed.GameBridge/    Harmony hooks, FNA/FMOD/UI/Lobby/Save bridges, safety isolation
tools/
  OnRailed.Dev.LoopbackMp/  Developer-only 1-PC TCP loopback multiplayer test mod & launcher
  OnRailed.Installer/     Standalone zero-dependency Windows installer/uninstaller/verifier
  OnRailed.SymbolMapper/  Anchor-based obfuscated symbol mapping generator
templates/
  OnRailed.Templates/     dotnet new onrailed-mod NuGet project template
mods/
  OnRailed.Mods.TimeRewindWagon/  Full custom wagon mod (multiplayer + shaders + audio)
examples/                 Minimal PoC and experimental reference mods
tests/                    Runtime unit tests & multiplayer NetSim integration tests
scripts/                  Reproducible release build & packaging script
docs/                     Internal architecture design notes (Japanese)
```

---

## License

- **OnRailed framework & tools (`src/`, `tools/`, `scripts/`):** Licensed under the [GNU Lesser General Public License v2.1 or later (LGPL-2.1-or-later)](LICENSE). Mods built dynamically against `OnRailed.Api.dll` may use any license you choose.
- **Examples, templates & sample mods (`examples/`, `templates/`, `mods/`):** Licensed under the [MIT License](examples/LICENSE).
