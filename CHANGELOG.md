# Changelog

All notable changes to **WCS2** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.11] - 2026-11-30 — Server Browser Tag (`sv_tags`)

### Added
- **Automatic `wcs2` Server Browser Tag (`sv_tags`):** Appends `"wcs2"` (configurable via `"server_tag"` in `configs/wcs.json`, set to `""` to disable) to the server's `sv_tags` ConVar on plugin load, map start, and `wcs_reload` without duplicating or overwriting existing server tags, making WCS2 servers discoverable by external CS2 server indexers.

## [1.0.10] - 2026-11-29 — SQLite WAL Hardening

### Fixed
- **SQLite WAL & Unload Hardening (`SqliteWcsRepository`):**
  - Switched connection string from `SqliteCacheMode.Shared` to `SqliteCacheMode.Default` (retaining `PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;`).
  - Added startup `PRAGMA quick_check;` integrity verification logging after schema initialization.
  - Added clean shutdown/hot-reload `PRAGMA wal_checkpoint(TRUNCATE);` + `SqliteConnection.ClearAllPools();` after draining pending writes so WAL data is folded cleanly into `wcs2.sqlite` with zero lingering pooled file handles.

## [1.0.9] - 2026-11-27 — Moving Aura Primitive & HTML Race Editor

### Added
- **New `aura` Skill Primitive (44 Built-In Total):** Moving player-centered aura supporting `burn`, `poison`, `freeze`, `heal`, and `slow` effects with configurable `self`/`team`/`enemy` targeting, per-level `radius`/`chance`/`value`/`interval`, a 3-second ground ripple particle (`particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf`), and per-source `PlayerStateManager.SpeedMultipliers` so each player's exact personal speed is restored when exiting or when a slow aura expires.
- **Offline Single-File HTML Race Editor (`configs/races/wcs2-race-builder.html`):** Zero-dependency English browser editor bundled in `configs/races/` featuring automatic REQUIRED/OPTIONAL parameters and mouseover overlays for all 44 primitives and 6 custom handlers, `Apply Recommended Skill Preset`, `Generate Random Race`, per-skill `Randomize Skill`, `+ Add Random Skill`, JSONC file import, live JSON preview, and schema validation.

### Changed
- **Auto-Updating Bundled Tooling:** `RaceRegistry.EnsureConfigsSeeded` now auto-updates both `.html` (`0644`) and `.py` (`0755`) race editor files on byte diff while keeping all customized `.json` configs untouched.
- **Legacy TUI Designation:** Marked `configs/races/wcs2-race-builder.py` as the Legacy terminal race builder in `README.md` alongside the new HTML editor.

## [1.0.8] - 2026-11-27 — Pyromancer Race & 3 New Skill Primitives

### Added
- **New Standard Race — Pyromancer (`configs/races/pyromancer.json`, 12 Standard Races total):** Unlocked at total level 60, featuring **Explosive Throwables** (`explosive_molotov`), **Restock Throwables** (`instant_restock`), **Ignite Enemies** (`burn_dot`), and **Solar Detonation** (`aim_explosion` ultimate).
- **3 New Skill Primitives (43 Built-In Total):**
  - `explosive_molotov` — Transforms thrown Molotovs/Incendiaries into high-speed orange-red fireballs (`w_muzzlefireshape.vmdl` + parented `molotov_fire01.vpcf` trail) that detonate in a distance-falloff AoE blast with impact particles (`gas_cannister_impact.vpcf` & `ui_electric_exp_glow.vpcf`).
  - `aim_explosion` — Crosshair-targeted AoE fire explosion with Source 2 line-of-sight tracing, distance-falloff damage, burn particles/sound, and automatic cooldown refund if out of range or blocked.
  - `air_dash` — Passive per-tick midair WASD double-jump dash with `FL_ONGROUND` jump-off arming, air press delay, directional launch velocity, and per-dash cooldown.
- **Race Builder & Docs:** Updated `configs/races/wcs2-race-builder.py` (43 primitives, 12 shipped races validated) and `README.md` with full documentation for all new primitives and Pyromancer.

### Fixed
- **Shared CS2 Fire-Grenade Slot in `instant_restock`:** `only_if_missing` now checks both `weapon_molotov` and `weapon_incgrenade` together so players carrying either team's fire grenade are not double-granted.

## [1.0.7] - 2026-11-26 — Version Command

### Added
- **`wcs2_version` Console Command:** Prints the currently running `WCS2` version (`[WCS2] Version <version>`) in server console/RCON, client console, and player chat.

## [1.0.6] - 2026-11-26 — Auto-Updater Hot-Reload Verification Release

### Changed
- Version bump to `1.0.6` to verify in-game auto-updater hot-reload (`1.0.5` -> `1.0.6`).

## [1.0.5] - 2026-11-26 — In-Game Updater Hot-Reload Fix

### Fixed
- **In-Game Updater Live Hot-Reload (`UpdateService`):** Removed `css_plugins reload WCS2` (which reuses CounterStrikeSharp's existing `ManagedLoadContext` and threw `FileLoadException: Assembly with same name is already loaded` across assembly version upgrades). The updater now atomically installs all dependencies/defaults first, moves `WCS2.pdb` then `WCS2.dll` last, and touches `WCS2.dll`'s `LastWriteTimeUtc` to trigger CounterStrikeSharp's native `FileSystemWatcher` (`PluginLoader.Reloaded`) hot-reload with a fresh `ManagedLoadContext` (requires `PluginHotReloadEnabled: true` in `core.json`, or a server restart if disabled).

## [1.0.4] - 2026-11-26 — New Skill Primitives & In-Game Updater

### Added
- **In-Game GitHub Release Updater (`UpdateService`):**
  - Added `[ROOT] WCS2 Updates` submenu inside `!wcsadmin` (restricted to `@css/root` / `admin_steam_ids`) for checking latest GitHub releases, viewing release notes, and downloading/installing updates in-game.
  - Added once-per-map red chat notifications for Root Admins on team join when a newer GitHub release is available (`Current WCS2 Version: ...`, `New Version: ...`).
  - Added `wcs_update_check` console/RCON command and `wcs.json` updater configuration (`update_check_enabled`, `github_repo`, optional `github_token`).
  - Downloads verify strict `SHA256SUMS.txt` checksums, guard against zip-slip, preserve `configs/` and `data/`, replace plugin binaries atomically, and live-reload via `css_plugins reload WCS2`.
- **6 New Skill Primitives (40 Built-In Total):** Added `cheat_death`, `splash_damage`, `revive_teammate`, `player_scale`, `infinite_ammo`, and `instant_restock` — all wired into `SkillExecutionEngine`, documented in `README.md`, and integrated into the interactive Race Builder TUI (`wcs2-race-builder.py`).
- **Teammate Target Selectors:** Added `nearby_teammates` (alive teammates within `radius`, excluding self) and `all_teammates` (all alive teammates, excluding self) target selectors for team-oriented skills such as `instant_restock`.

### Changed
- **Auto-Updating Bundled `.py` Tooling:** `RaceRegistry.EnsureConfigsSeeded` now automatically updates bundled `.py` scripts (`wcs2-race-builder.py`) on byte differences with `0755` permissions while continuing to leave all customized `.json` config files untouched.
- **Clean Packaging:** Excluded `configs/**/__pycache__/**` and `configs/**/*.pyc` from `WCS2.csproj` builds and publish outputs.

## [1.0.3] - 2026-11-26 — Custom Race Builder Tool

### Added
- **Interactive TUI Race Builder (`configs/races/wcs2-race-builder.py`):** Zero-dependency Python 3 `curses` wizard bundled directly in `configs/races/` for creating, editing, previewing, and validating custom WCS2 race JSON files (`./<race_key>.json` default save, plus `--load`, `--list-skills`, and `--validate` CLI helpers).
- **Custom Race Creation & Skill Reference Guide:** Added a complete `## Creating Custom Races` admin guide to `README.md` covering copy-paste race templates, triggers, target selectors, all 34 built-in skill primitives, and all 6 reusable custom handlers.
- **Executable Mode Preservation:** `RaceRegistry.EnsureConfigsSeeded` automatically sets `0755` (`+x`) on seeded `.py` files on Linux, and the release workflow enforces `+x` before packaging `.zip` and `.tar.gz` release archives.

### Changed
- Linked the original Warcraft:Source repository by [ThaPwned](https://github.com/ThaPwned/WCS) in `README.md`.
- Removed the non-standard custom race JSON from the default bundled race set while keeping all reusable C# custom handlers intact for server admins.

## [1.0.2] - 2026-11-26 — Bugfixing

### Fixed
- **WASD Menu Key Hints (`W/S`, `E`, `Shift`, `Tab`):** `WCS2` now calls `CS2MenuManager`'s `MenuManager.ReloadConfig()` on startup and `wcs_reload` so `shared/CS2MenuManager/config.toml` (`[Buttons]`, `[WasdMenu]`, `[Lang]`) loads automatically without requiring the optional `CS2MenuManager_MenuManager` plugin.
- **Update-Safe Config Preservation:** Shipped default configs under `defaults/configs/` instead of `configs/` and added non-overwriting `EnsureConfigsSeeded` on startup and `wcs_reload`, ensuring extracting a new release archive over `plugins/WCS2/` never overwrites customized `wcs.json`, `gamedata.json`, `items.json`, `races/*.json`, or `data/wcs2.sqlite`.

### Changed
- Added inline `//` documentation comments to `configs/gamedata.json` explaining the `auto`, `dynamic`, and `gamedata` symbol resolution modes.

## [1.0.1] - 2026-11-25 — Bugfixing & Consistency

### Changed
- **Consistent `WCS2` Naming:** Standardized project, solution, assembly, plugin directory, namespaces, log prefixes, release archives, and default SQLite database (`WCS2.sln`, `WCS2.csproj`, `WCS2.dll`, `plugins/WCS2/`, `wcs2.sqlite`, `WCS2-v*-linux-x64.{zip,tar.gz}`).
- **Documentation & Visuals:** Added direct official download links for all prerequisites in `README.md` (`Counter-Strike 2 Dedicated Server`, `Metamod:Source`, `CounterStrikeSharp`, `CS2MenuManager`, `.NET 10.0 SDK`) and added the optimized project hero banner (`assets/banner.jpg`).

## [1.0.0] - 2026-11-25 — Initial Release

### Added
- **Core WCS2 Engine:** Data-driven CounterStrikeSharp (`.NET 10.0`) port of Warcraft:Source (WCS) for Counter-Strike 2 Linux x64 dedicated servers, featuring 11 Standard Races, 4 Shop Items, per-race XP & levels, Rested XP (online & offline), Level Bank, bot race support, and `wcsadmin`.
- **SQLite Persistence:** Embedded async WAL-mode SQLite database (`Microsoft.Data.Sqlite` + `Dapper`) with bundled Linux x64 `libe_sqlite3.so` auto-initialized on first boot.
- **Interactive Menus:** Full `CS2MenuManager` integration (`WasdMenu`, `CenterHtmlMenu`, `ChatMenu`, `ConsoleMenu`).
- **Source 2 Collision-Safe Tracing:** Native raycast + standing/crouched player-hull validation (`Source2TraceEngine`) preventing wall/prop clipping on teleport and prop placement, with 32-byte aligned unmanaged trace buffers (`NativeMemory.AlignedAlloc`), dynamic ELF64 auto-resolution (`ElfSymbolResolver`), external `configs/gamedata.json` fallback/override, `use_native_trace` toggle, and `wcs_tracetest` diagnostic command.
- **Dash-Style Teleport Alternative:** Added the `teleport_dash` primitive (velocity launch + sound + electric/distort particles) and included a commented-out alternative in `human_alliance.json` using JSONC comment support.
- **Automated Linux x64 Releases:** Added `.github/workflows/release.yml` to build, verify, and publish `.zip`, `.tar.gz`, and `SHA256SUMS.txt` artifacts on `v*` tags.

[1.0.10]: https://github.com/dAn0id/wcs2/compare/v1.0.9...v1.0.10
[1.0.9]: https://github.com/dAn0id/wcs2/compare/v1.0.8...v1.0.9
[1.0.8]: https://github.com/dAn0id/wcs2/compare/v1.0.7...v1.0.8
[1.0.7]: https://github.com/dAn0id/wcs2/compare/v1.0.6...v1.0.7
[1.0.6]: https://github.com/dAn0id/wcs2/compare/v1.0.5...v1.0.6
[1.0.5]: https://github.com/dAn0id/wcs2/compare/v1.0.4...v1.0.5
[1.0.4]: https://github.com/dAn0id/wcs2/compare/v1.0.3...v1.0.4
[1.0.3]: https://github.com/dAn0id/wcs2/compare/v1.0.2...v1.0.3
[1.0.2]: https://github.com/dAn0id/wcs2/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/dAn0id/wcs2/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/dAn0id/wcs2/releases/tag/v1.0.0
