![Warcraft Source — WCS for CS2](assets/banner.jpg)

# WCS2 — Warcraft:Source for Counter-Strike 2

A **CounterStrikeSharp** (`.NET 10.0`) port of **Warcraft:Source (WCS)** by [ThaPwned](https://github.com/ThaPwned/WCS) for **Counter-Strike 2** on **Linux x64** dedicated servers.

**Documentation:** **[WCS2 Wiki](https://github.com/dAn0id/wcs2/wiki)** · **[Standard Races (20)](https://github.com/dAn0id/wcs2/wiki/Races)** · **[Shop Items (18)](https://github.com/dAn0id/wcs2/wiki/Shop-Items)** · **[Configuration Guide](https://github.com/dAn0id/wcs2/wiki/Configuration-Guide)** · **[Creating Custom Races](https://github.com/dAn0id/wcs2/wiki/Creating-Custom-Races)** · **[Releases](https://github.com/dAn0id/wcs2/releases)**

> **Platform Support:** **Linux x86_64 dedicated servers only.** Native Source 2 collision tracing (`ElfSymbolResolver` + `Source2TraceEngine`) and the bundled `libe_sqlite3.so` binary target Linux x64.

**[Upgrade from 2.1.x or Preview](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-3.0)** | **[Panorama setup](hud/README.md)** | **[Workshop add-on](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356)**

## Features

- **[20 Standard Races (83 Skills)](https://github.com/dAn0id/wcs2/wiki/Races):**
  - Archmage Proudmoore, Archon Sorcerer, Barbarian, Blood Mage, Chronomancer, Cryomancer, Crypt Lord, Cyclone Strike Monk, Field Medic, Flame Predator, Human Alliance, Night Elves, Orcish Horde, Pyromancer, Shadow Hunter, Succubus Hunter, Trickster, Undead Scourge, Warden, Witch Doctor
- **[18 Shop Items](https://github.com/dAn0id/wcs2/wiki/Shop-Items):** Belt of Vitality, Boots of Speed, Gem of Life, Rune of Wisdom, Amulet of the Cat, Vampire Dagger, Sock of Feathers, Talisman of Evasion, Softlanding Boots, Tome of Experience, Scroll of Respawn, Orb of Frost, Cloak of Shadows, Helm of Excellence, Stoneform Plate, Extended Magazine, Steady Grip, Mirror Shield
- **Core WCS Progression, Prestige & Nemesis Bounty:** Per-race XP & levels (`required_xp = 80 * level`), **Prestige System** (`!prestige` resets a maxed-out race to Lv. 0 for a persistent `★N` badge and `+10` Level Bank bonus while preserving `TotalLevel`), **Nemesis Bounty** (revenge kill bonus XP after repeated deaths to the same human opponent), configurable runtime XP multiplier events (`wcs_xp_multiplier`), Rested XP (online & offline accumulation), Level Bank (with new-player bonus), Bot random race & ability support, and full `wcsadmin` management
- **Kill Recap & Spectator HUD:** Fading death recap (3, 5, 7, 10 or 15 seconds) showing killer, weapon/headshot, race, level, prestige badge, remaining HP, and WCS skill damage share/source (yields to open menus and instant respawns), plus an optional spectator race/level info line and per-player toggles in `!settings`
- **Source 2 Collision Tracing:** Automatic ELF64 RTTI/xref symbol resolution (`configs/gamedata.json` fallback/override) + standing/crouched player-hull validation prevents teleporting or spawning props inside walls, floors, ceilings, or solid props, plus an optional **Dash-style Teleport (`teleport_dash`)** alternative included in teleport race configs
- **Visual Offline HTML Race Editor (`configs/races/wcs2-race-builder.html`):** Single-file, offline browser editor with 37 selectable skill icons and automatic icon mapping bundled directly in `configs/races/` with automatic required/optional parameter forms, English mouseover tooltip overlays for all 64 primitives & 6 custom handlers, 1-click recommended skill presets, Random Race & Per-Skill Randomizers, JSONC file import, live schema validation, and instant JSON export
- **Data-Driven Engine:** JSONC (comments & trailing commas supported) race & item configs (`configs/`) powered by 64 composable skill primitives and 6 reusable custom handlers with live `wcs_reload` support
- **Embedded SQLite Persistence:** Async WAL-mode SQLite database (`Microsoft.Data.Sqlite` + `Dapper`) auto-initialized on first boot
- **Panorama menus and skill bar** with mouse controls, XP, per-race prestige, cooldowns and automatic classic fallback for detected technical failures. Chat and scoreboard show total prestige.

---

## Preview: Skill effects

Preview.3 includes [particle and audio previews](hud/Skill-Effects.md) for individual skills. Use `!rifttest list` as a root admin. Existing race files continue to work.

### Human Rift

See [Human Rift setup and testing](hud/Human-Rift.md) before testing Human Alliance Teleport. The preview installer mounts Workshop item 3861001356 on the server and clients. Starting with preview.2, WCS2 migrates existing Workshop registrations automatically. Use `!rifttest` as a root admin to compare stock and Workshop particles.

## Damage Numbers

WCS2 now includes floating damage numbers adapted from Tactical-Waiting's DmgNumbers 0.1.2. Only the attacker sees the health damage dealt. Numbers rise for one second in white (1-35), yellow (36-75) or red (76+).

- **Server:** Enabled by default, including existing installations. Use **!wcsadmin > Admin Settings > Damage Numbers** or set `damage_numbers_enabled` in `configs/wcs.json`. The admin switch persists across restarts.
- **Size:** Choose **!wcsadmin > Admin Settings > Damage Number Size** or set `damage_numbers_size` in `configs/wcs.json` (1 to 250, default 100). Select 28 for the previous size.
- **Player:** Use **!settings > Damage Numbers** while enabled on the server. Your choice lasts until the plugin reloads or the server restarts.
- **Migration:** Disable the standalone DmgNumbers plugin before enabling the built-in display to avoid duplicate numbers. The effect uses CS2 world text and requires no additional plugin or Workshop update.

## Setup

For server administrators deploying `WCS2` on a **CS2 Linux x64** dedicated server using a prebuilt GitHub Release.

### Interactive SSH Setup

Stop CS2 and sign in as the Linux account that owns the server files. Use an interactive SSH terminal such as PuTTY with Python 3.9+, curl and working CA certificates. Run this command from the server root, its `game` directory or another directory to enter the path manually.

> **Tip:** Check your Python version with `python3 --version` (3.9 or newer required). On Debian or Ubuntu, install missing prerequisites with `sudo apt update && sudo apt install python3 curl ca-certificates`. Run the wizard as the server owner without `sudo`.

Run the WCS2 setup wizard from your SSH terminal.

```sh
(setup=$(curl -fsSL https://raw.githubusercontent.com/dAn0id/wcs2/preview/setup.py) && python3 -I -c "$setup")
```

The command downloads and runs [setup.py](https://github.com/dAn0id/wcs2/blob/preview/setup.py) from the preview branch. This installs the preview package pinned in the installer. Review it before running. Review the server scan. Press **Enter** for Recommended (SteamRT3) or **C** for Custom. Only Custom uses component numbers. The wizard checks selected packages against verified downloads before proposing changes. Check the target and type `INSTALL` to apply changes. See the [SSH setup guide](https://github.com/dAn0id/wcs2/wiki/SSH-Setup) for backups, compatibility and verification.

### Manual Setup

### 1. Prerequisites (Linux x64 CS2 Server)

- **[Counter-Strike 2 Dedicated Server](https://developer.valvesoftware.com/wiki/Counter-Strike_2/Dedicated_Servers)** on **Linux x86_64**
- **[Metamod:Source](https://www.sourcemm.net/downloads.php?branch=master)** `2.x` (`game/csgo/addons/metamod/` registered in `game/csgo/gameinfo.gi`)
- **[CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp/releases)** `v1.0.381+` (**`with-runtime` Linux x64** release bundling the **.NET 10.0** runtime)
- **[CS2MenuManager](https://github.com/schwarper/CS2MenuManager/releases)** `v1.0.43+` extracted to `game/csgo/addons/counterstrikesharp/shared/CS2MenuManager/` (including `config.toml`; `WCS2` loads it automatically on startup and `wcs_reload` so WASD navigation hints `W/S`, `F`, `Shift`, `Tab` display without needing the optional `CS2MenuManager_MenuManager` plugin)
  > **Tip (`CS2MenuManager/config.toml`):** `WCS2` defaults its `WasdMenu` confirm key to **`F`** (Inspect) instead of `E` so confirming menu items inside spawn buyzones does not trigger the CS2 buy menu. Because `CS2MenuManager` ships with `ForceConfigSettings = true` and `Select = "E"` by default, set **`Select = "F"`** under `[Buttons]` (or set `ForceConfigSettings = false`) in `shared/CS2MenuManager/config.toml`.

- Install [MultiAddonManager](https://github.com/Source2ZE/MultiAddonManager/releases). Add [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) to `mm_extra_addons` and remove it from `mm_client_extra_addons` in `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`. Append the ID to existing comma-separated entries. Apply the same value to the running server or restart. Players receive the add-on when joining a correctly configured server.

Back up the plugin and SQLite before updating. See the [upgrade and rollback instructions](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-3.0).

### 2. Download & Extract Prebuilt Release

1. Download the latest `WCS2-v<version>-linux-x64.zip` (or `.tar.gz`) archive from **[GitHub Releases](https://github.com/dAn0id/wcs2/releases)**.
2. Extract it into `game/csgo/addons/counterstrikesharp/plugins/` so the directory layout looks like:
   ```text
   game/csgo/addons/counterstrikesharp/
   ├── shared/
   │   └── CS2MenuManager/
   │       ├── CS2MenuManager.dll
   │       ├── CS2MenuManager.deps.json
   │       └── config.toml
   └── plugins/
       └── WCS2/
           ├── WCS2.dll
           ├── WCS2.deps.json
           ├── Dapper.dll
           ├── Microsoft.Data.Sqlite.dll
           ├── SQLitePCLRaw.batteries_v2.dll
           ├── SQLitePCLRaw.core.dll
           ├── SQLitePCLRaw.provider.e_sqlite3.dll
           ├── libe_sqlite3.so
           ├── defaults/
           │   └── configs/               # Shipped defaults (never overwrites configs/ on update)
           │       ├── wcs.json
           │       ├── gamedata.json
           │       ├── items.json
           │       └── races/
           │           ├── *.json
           │           └── wcs2-race-builder.html
           ├── configs/                   # Auto-seeded from defaults/configs/ on first boot
           │   ├── wcs.json
           │   ├── gamedata.json
           │   ├── items.json
           │   └── races/
           │       ├── archmage_proudmoore.json
           │       ├── archon_sorcerer.json
           │       ├── barbarian.json
           │       ├── blood_mage.json
           │       ├── chronomancer.json
           │       ├── cryomancer.json
           │       ├── crypt_lord.json
           │       ├── cyclone_strike_monk.json
           │       ├── field_medic.json
           │       ├── flame_predator.json
           │       ├── human_alliance.json
           │       ├── night_elves.json
           │       ├── orcish_horde.json
           │       ├── pyromancer.json
           │       ├── shadow_hunter.json
           │       ├── succubus_hunter.json
           │       ├── trickster.json
           │       ├── undead_scourge.json
           │       ├── warden.json
           │       ├── witch_doctor.json
           │       └── wcs2-race-builder.html # Visual offline HTML race editor
           └── data/                      # Auto-created on first boot
               └── wcs2.sqlite            # Fresh WAL-mode SQLite DB
   ```
3. Ensure all files are owned by the Linux user running your CS2 server (e.g. `chown -R <server-user>:<server-user> plugins/WCS2`).

### Inline configuration help (3.0.6+)

The bundled `wcs.json` now includes short English comments for every setting. WCS2 adds missing descriptions on upgrade and with `wcs_sync_defaults patch`. Existing inline notes take priority. Compact lines with several settings are left intact when a comment would hide another value.

WCS Admin edits only the selected setting and preserves comments and custom keys. The template now documents the optional `telemetry.bind_ip` setting. Leave it empty for automatic routing.

### Automatic configuration updates (3.0.4+)

On the first plugin load after a version change, WCS2 automatically adds missing top-level keys from the bundled defaults to `configs/wcs.json`. Existing values and comments stay intact. No admin confirmation is required.

WCS2 creates `wcs.json.bak` before changing the file. If parsing or backup fails, the file is left unchanged and the check runs again on the next plugin load. Use `wcs_sync_defaults patch` for a manual check at any time. This does not merge shop items or race files.

> **Compare Default Configs** lists differences without installing files. Selecting a file opens a confirmation before installation or replacement. Root permissions are still required.

> **Safe Updating:** Release archives ship default config templates under `defaults/configs/` and never include a `configs/` folder. On startup (and `wcs_reload`), `WCS2` copies only *missing* `.json` config files from `defaults/configs/` into `configs/` — so extracting a new release archive directly over `plugins/WCS2/` safely preserves all customized `wcs.json`, `gamedata.json`, `items.json`, `races/*.json`, and `data/wcs2.sqlite` files, while the bundled HTML race editor (`wcs2-race-builder.html`) automatically stays up to date. Root Admins (and server console / RCON) can also install or sync updated default races and `items.json` on demand via `!wcsadmin` -> **`Compare Default Configs`** or `wcs_sync_defaults [list|patch|all|<file>]`.

### 3. Configure Admins

`WCS2` supports two admin permission tiers, configured via **CounterStrikeSharp `admins.json`** and/or **`configs/wcs.json`**:

| Tier | How to Grant | Permissions |
| --- | --- | --- |
| **WCS Admin** | `@wcs/admin` flag in `admins.json` | Player management in `!wcsadmin` (give/take XP, levels, bank levels, force race change, reset skills, Admin Settings, Validate Configs Dry-Run), `wcs_reload [validate]`, `wcs_playerinfo`, `wcs_list_races`, `wcs_export_race`, `wcs_dump_player`, `wcs_top [limit|race] [limit]`, `wcs_give_xp`, `wcs_give_bank`, `wcs_set_race`, `wcs_reset_skills`, `wcs_set_level`, `wcs_set_bank` |
| **Root Admin** | `@css/root` flag in `admins.json` **or** SteamID64 in `configs/wcs.json` (`admin_steam_ids`) | All WCS Admin permissions **plus** exclusive access to **WCS2 In-Game Updates** (`WCS2 Updates` in `!wcsadmin`, once-per-map update chat alert on team join, `wcs_update_check`, `wcs_update` / `wcs_update_install`, download/verify/install releases), **`Compare Default Configs`** (`wcs_sync_defaults`), **`Backup SQLite Database`** (`wcs_db_backup`), **`XP Multiplier Event`** (`wcs_xp_multiplier`), `wcs_race_stats [csv|reset]`, `wcs_admin_log`, `wcs_status`, `wcs_forget_player`, `wcs_export_player`, and `wcs_tracetest` |

> Only **Root Admins** (`@css/root` or `admin_steam_ids`) can check for and install `WCS2` updates in-game; `@wcs/admin` alone cannot trigger updates.

1. **CounterStrikeSharp `admins.json` (Recommended):**
   Create/edit `game/csgo/addons/counterstrikesharp/configs/admins.json` and grant `@css/root` (full access including updates) or `@wcs/admin` (player/config admin only):
   ```json
   {
     "YourName": {
       "identity": "76561197960265728",
       "immunity": 100,
       "flags": [
         "@css/root",
         "@wcs/admin"
       ]
     }
   }
   ```
2. **Plugin config `plugins/WCS2/configs/wcs.json` (`admin_steam_ids`):**
   Ships empty (`"admin_steam_ids": []`) by default so no SteamID is pre-authorized. Add your own 17-digit **SteamID64** integer(s) to grant Root Admin access (look up your SteamID64 via e.g. [steamid.io](https://steamid.io/)):
   ```json
   "admin_steam_ids": [
     76561197960265728
   ]
   ```

### 4. Customize Configs, Gamedata & Optional Dash Teleport

> For a full key-by-key reference of every setting in `wcs.json`, `items.json`, `gamedata.json`, `CS2MenuManager/config.toml`, and admin tiers, see the **[Configuration Guide](https://github.com/dAn0id/wcs2/wiki/Configuration-Guide)** (and **[Troubleshooting Native Tracing](https://github.com/dAn0id/wcs2/wiki/Troubleshooting-Native-Tracing)** for CS2 update recovery).

- **[Preview audio controls](hud/Skill-Effects.md)** in `!wcsadmin` and `!settings` cover the ultimate ready chime, skill sounds and per-listener volume.
- **`configs/wcs.json`**: XP rates (`xp_interval`, `min_players_for_xp`, `kill_xp`, `headshot_xp`, `knife_xp`, `round_win_xp`, `comeback_xp`, `comeback_after_losses`, `mvp_xp` (opt-in round MVP XP, default `0`), `nemesis_kills`, `nemesis_bonus_xp`, etc.), `database_backup_keep`, Rested XP intervals & pool cap (`rested_xp_pool_cap`), Level Bank new-player bonus, Prestige settings (`prestige_bank_bonus`, `prestige_max`), race mastery tiers (`mastery_kill_thresholds`, `mastery_bank_rewards`; empty threshold list disables), Kill Recap toggle (`kill_recap_enabled`), `ultimate_notifications` (`infobox`, `chat`, `off`), bot race behavior (`bot_random_race`, `bot_excluded_races`, `bot_ability_chance`, `bot_ignore_level_requirement`), classic fallback menu style (`wasd`, `html`, `chat`, `console`), `allow_inspect_ultimate_bind`, `server_tag` (automatically ensures both `wcs` and `wcs2` in `sv_tags` while preserving existing tags; leave empty to disable), `use_native_trace` (kill-switch for Source 2 native physics tracing; falls back to safe managed teleport when `false`), GitHub auto-updater settings (`update_check_enabled`, `github_repo`, and optional `github_token` — leave empty for public repos; only needed for private repos), and stock CS2 model paths.
- **`configs/gamedata.json`**: Controls how `Source2TraceEngine` resolves CS2 Linux x64 physics symbols (`TraceShape`, `GameTraceManager`, `CTraceFilter` vtable):
  - `"resolution_mode": "auto"` *(default)* — Automatically resolves all 3 symbols directly from `libserver.so` ELF64 metadata on disk (Itanium RTTI for `12CTraceFilter`, VProf string xref + `.eh_frame_hdr`/prologue for `"Physics/TraceShape (Server)"`, and caller consensus for `GameTraceManager`) so `WCS2` survives CS2 compiler updates without recompiling. Any symbol that cannot be resolved dynamically falls back to `linux_signatures` in `gamedata.json`.
  - `"resolution_mode": "dynamic"` — Dynamic ELF64 resolution only.
  - `"resolution_mode": "gamedata"` — Uses only `linux_signatures` from `gamedata.json` (admin override without recompiling).
- **`configs/items.json`**: Shop item pricing, buy limits (`max_count`, `max_per_round`), duration, and action lists.
- **`configs/races/*.json`**: One JSON file per race (`//` comments and trailing commas are supported). Set `"enabled": false` on any race JSON to disable a bundled or custom race without deleting the file (preventing `EnsureConfigsSeeded` from restoring it on restart).
- **Optional Dash-Style Teleport (`teleport_dash`):** Races with the `teleport` skill (such as `configs/races/human_alliance.json`) include a commented-out `"type": "teleport_dash"` alternative right next to `"teleport"` that launches the player forward with velocity + electric/distort particles instead of instant point-to-point teleport. To switch, comment out `"teleport"`, uncomment `"teleport_dash"`, and run `wcs_reload`.
- **Hot-Reload, Diagnostics & In-Game Updater:**
  - `wcs_reload [validate]` — Reloads `wcs.json`, `gamedata.json`, `items.json`, and all `races/*.json` live without restarting the server. Pass `validate` for a dry-run into a disposable registry that reports skipped files, unknown primitives/handlers, and clamped values with file/field without changing live state.
  - `wcs_status` — Prints a compact support/diagnostic summary (plugin version, loaded races/categories/items, `default_race` check, database file & size, native tracer status, and loaded/total sessions; excludes secrets and SteamIDs) (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_tracetest` — Runs a live Source 2 Line + Player-BBox Hull diagnostic trace on the current map and logs symbol resolution sources and hit results (`@css/root` / `admin_steam_ids` / server console / RCON; respects the `use_native_trace` kill-switch).
  - `wcs_db_backup` — Creates a consistent timestamped online snapshot of the SQLite database next to it (`wcs2.backup-<UTC>.sqlite`, via `VACUUM INTO` after flushing pending saves; no server stop) and prunes older snapshots beyond `database_backup_keep` in `wcs.json` (default 5) (`@css/root` / `admin_steam_ids` / server console / RCON; also available in `!wcsadmin` -> **`Backup SQLite Database`**).
  - `wcs_race_stats [csv|reset]` — Prints per-race balance statistics (picks = human spawns with the race active, kills, deaths, K/D; human-vs-human only, bots/suicides/world deaths excluded) from the local SQLite `race_stats` table, exports as CSV (`csv`), or clears counters (`reset`) (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]` — Queries, sets, or resets a temporary runtime XP multiplier event with optional UTC auto-expiry (`@css/root` / `admin_steam_ids` / server console / RCON; presets also available in `!wcsadmin` -> **`XP Multiplier Event`**).
  - `wcs_playerinfo <name|steamid64>` — Inspects an online or offline player's active race, level, prestige, total level, bank, and race breakdown (WCS Admin / Root Admin / server console / RCON).
  - `wcs_top [limit|race] [limit]` — Prints the global or per-race leaderboard (rank, name, level/prestige; no SteamID64) to the console (WCS Admin / Root Admin / server console / RCON).
  - `wcs_list_races` — Lists all active and `[DISABLED]` races with exact keys, required levels, skill counts, and categories without truncation (WCS Admin / Root Admin / server console / RCON).
  - `wcs_give_xp <name|steamid64> <amount>` / `wcs_give_bank <name|steamid64> <levels>` — Gives XP (1–100000, without the XP-event multiplier) or level-bank levels (1–1000) to a uniquely matched online player, e.g. for community events via RCON; grants are written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_set_race <name|steamid64> <race_key>` — Force-changes a uniquely matched online player's active race via RCON/console and records a `set_race` entry in the admin audit log (WCS Admin / server console / RCON).
  - `wcs_reset_skills <name|steamid64>` — Immediately resets a uniquely matched online player's skills for support/RCON use. This is a deliberate admin override: it ignores `resetskills_next_round` (unlike the player's own `!resetskills`), notifies the target, and is written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_set_level <name|steamid64> <level>` — Sets a uniquely matched online player's active-race level exactly (clamped to the race cap, XP reset to 0) for balance tests/support. Lowering trims invested skill points deterministically (skills gated above the new level first, then last-defined skills) and cleans up active effects; prestige and level bank are untouched, the target is notified, and a `set_level` entry is written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_set_bank <name|steamid64> <levels>` — Sets a uniquely matched online player's level-bank balance exactly (0–10000, including reductions to 0) for corrections/rollbacks; saves immediately, notifies the target, and writes a `set_bank` entry with old/new values to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_forget_player <steamid64> [confirm]` — Previews (without `confirm`) or transactionally deletes (with `confirm`) all stored SQLite rows (`players`, `races`, `skills`) for a player, unloading any active online session cleanly and recording a `forget_player` audit entry (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_export_player <steamid64>` — Exports a player's stored profile, races, and skills as JSON to the console (read-only; `@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_export_race <race_key>` — Exports the loaded race definition (active or `[DISABLED]`, incl. skills/actions after seed/sync/reload) as JSON between BEGIN/END markers to the console (read-only; WCS Admin / Root Admin / server console / RCON). Output over the 64k-char cap is reported as an error instead of being truncated.
  - `wcs_dump_player <name|steamid64>` — Dumps an online player's live session as JSON (current race, level/XP/prestige, invested skills with full definitions, active shop items with full item definitions) for troubleshooting a race + item combination (read-only; WCS Admin / Root Admin / server console / RCON; offline players: `wcs_export_player`).
  - `wcs_admin_log [n]` — Displays the latest `n` entries from the local SQLite `admin_log` audit table (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_update preview` / `wcs_update stable` - Switch channels, including a downgrade to the latest stable release. Root admins can also confirm the switch in **!wcsadmin > WCS2 Updates**. Without an argument the installed version determines the channel. Back up your plugin folder before testing previews.
  - `wcs_update_check` — Forces an async GitHub release check (`@css/root` / `admin_steam_ids` / server console / RCON). Root Admins also receive a once-per-map red chat alert on team join when a newer release exists and can download, SHA256-verify, atomically install (preserving `configs/` and `data/`), and trigger CounterStrikeSharp's native `FileSystemWatcher` hot-reload (requires `PluginHotReloadEnabled: true` in `core.json`, or a server restart if disabled) directly from **`!wcsadmin` -> `WCS2 Updates`**.
  - `wcs_update` / `wcs_update_install` — Checks GitHub (if no fresh update result is cached) and immediately downloads, SHA256-verifies, atomically installs, and triggers hot-reload for the latest release on the installed channel (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_sync_defaults [list|patch|all|<file>]` — Lists pending `[NEW]`/`[UPDATED]` default configs (`list` / no args), adds top-level keys missing from your `wcs.json` compared to the bundled default (`patch` — existing values and comments are kept, a `wcs.json.bak` backup is written first, safe after skipping versions), installs all (`all`), or installs a specific default race / `items.json` (e.g. `barbarian`, `barbarian.json`, `races/barbarian.json`, `items.json`) from `defaults/configs/` and live-reloads `WCS2` (`@css/root` / `admin_steam_ids` / server console / RCON).
- **Pseudonymous Server Statistics (Stable Server Key) / Opt-Out:**
  - By default, `WCS2` sends a periodic pseudonymous server heartbeat (identified by a stable per-server key) to help track active `WCS2` servers and version adoption.
  - **Information collected:** persistent per-server ECDSA public key (generated locally on first run), public server IP (derived from the outbound connection), game port, `WCS2` plugin version, number of installed races, and public A2S server info (server name, current map, player count, max slots — password-protected servers are excluded; **no** player names, SteamIDs, chat logs, or gameplay statistics are ever collected).
  - **How to opt out / multi-homed binding:** In `configs/wcs.json`, set `"telemetry": { "enabled": false }` and run `wcs_reload` (or restart the server). On multi-homed hosts, you can optionally set `"telemetry": { "bind_ip": "1.2.3.4" }` to bind outbound heartbeats to a specific IPv4 address.

### 5. Start & Verify

Restart your CS2 server and verify in the server console / RCON:
- `meta list` -> `CounterStrikeSharp` loaded
- `css_plugins list` -> `[#1:LOADED]: "WCS2" (3.0.0)`
- Server startup logs confirm:
  - `[WCS2] Loaded 20 races across 3 categories.`
  - `[WCS2] Loaded 18 shop items.`
  - `[WCS2] SQLite database initialized cleanly.`
  - `[WCS2] Source2TraceEngine initialized cleanly (mode=auto): TraceShape=[dynamic-elf] ..., GTM*=[dynamic-elf] ..., FilterVtable=[dynamic-elf] ...`

### 6. In-Game Commands & Keybinds

Use `wcs_hud_status` from the server console to check both layouts. The HUD position control in `!wcs` previews each change for 1.5 seconds.

#### Chat Commands (`!` public / `/` silent)
| Command | Description |
| --- | --- |
| `!wcs`, `!wcsmenu` | Open WCS main menu |
| `!settings`, `!wcssettings` | Inspect activation, notifications, sounds, recap duration, spawn and spectator information, auto-buy. Classic controls appear only during fallback. |
| `!wcsclose` | Close the current Panorama menu. Escape opens the CS2 menu. |
| `!skillpreview [race_key]`, `!orcpreview` | Preview a skill bar for 15 seconds without changing progression. |
| `!changerace [name]`, `!cr [name]` | Change your active race (with Favorites, Recently Played, search filter & unlock progress) |
| `!spendskills [all]`, `!spend [all]` | Open skill upgrade menu (including single-point refund at the bottom), or distribute all unused skill points evenly (`!spend all`) |
| `!showskills`, `!myinfo [race]` | Display current race skills & XP; `!myinfo <race>` shows your own level/XP/prestige/unused points on another race without switching (unplayed races show Lv. 0) |
| `!resetskills`, `!reset` | Reset skill points for your current race |
| `!prestige` | Prestige your maxed-out current race for a `★N` badge & Level Bank bonus |
| `!raceinfo [name]`, `!ri [name]`, `!myraceinfo` | View race skill details |
| `!shopmenu`, `!shop [item]`, `!shopinfo [item]` | Open shop menu (view only during warmup), quick-buy a matching item (`!shop boots`), or inspect all WCS shop items / one item's details (`!shopinfo boots`) |
| `!rebuy` | Rebuy your last non-instant shop items |
| `!gift [player] [item]` | Gift a shop item to a teammate (2-stage menu or quick shortcut, when `shop_gift_enabled` is `true`) |
| `!quest` | Show today's Daily Multi-Objective Quest progress (when `daily_quest_xp > 0`) |
| `!predict [t\|ct]`, `!twin`, `!ctwin` | Predict the round winner while dead or spectating for bonus XP (when `prediction_xp > 0`) |
| `!wcssession` | Show your personal map-session stats (kills, deaths, K/D, XP earned, level-ups) |
| `!playerinfo` | Inspect online players' races & levels |
| `!wcsrank`, `!rank`, `!showxp` | Show your XP and server rank |
| `!wcstop [race]` | Show WCS Top 10 leaderboard (with own-rank footer outside Top 10) or Top 10 for a specific race (`!wcstop undead`) |
| `!wcsbank [n\|all]`, `!levelbank`, `!bank [n\|all]` | Open Level Bank menu or withdraw levels directly (`!bank all` caps at open skill points needed for your current race) |
| `!wcshelp` | Print command help |
| `!wcsadmin` | Open WCS Admin menu (`@css/root` / `@wcs/admin` / `admin_steam_ids`) |

#### Console Commands & Recommended Binds
Players can bind their Ultimate and Ability keys in the CS2 console:
```text
bind v ultimate
bind c ability
```
- `ultimate` / `css_ultimate` — Activate your race's Ultimate skill. When `allow_inspect_ultimate_bind` is `true` in `wcs.json`, players can also opt in to triggering their Ultimate with the weapon inspect key (default `F`).
- `ability` / `css_ability` — Activate your race's Ability skill (e.g. Shadow Hunter Serpent Ward).
- `wcs_reload [validate]` — Reload `wcs.json`, `gamedata.json`, `items.json`, and all `races/*.json` configs (admin / server console / RCON); pass `validate` for a dry-run without changing live state.
- `wcs_update_check` — Trigger an immediate async GitHub release check (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_update` / `wcs_update_install` — Check GitHub (when needed), download, SHA256-verify, atomically install the latest `WCS2` release, and trigger hot-reload (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_sync_defaults [list|patch|all|<file>]` — List pending default configs (`list` / no args), patch missing top-level `wcs.json` keys from the bundled default (`patch`, keeps existing values/comments, writes `wcs.json.bak` first), install all (`all`), or install a single default race / `items.json` from `defaults/configs/` and live-reload `WCS2` (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_status` — Print compact diagnostic status (version, content counts, `default_race`, DB size, tracer state, sessions; `@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_db_backup` — Create a timestamped online backup of the SQLite database with rotation (`database_backup_keep`, default 5) (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_tracetest` — Run a live Source 2 Line + Player-BBox Hull trace self-test (`@css/root` / `admin_steam_ids` / server console / RCON; respects `use_native_trace`).
- `wcs_race_stats [csv|reset]` — Print, export (`csv`), or reset (`reset`) per-race picks/kills/deaths/K-D balance statistics from local SQLite (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]` — Get, set, or reset the runtime XP multiplier event (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_playerinfo <name|steamid64>` — Inspect an online or offline player's progression (WCS Admin / Root Admin / server console / RCON).
- `wcs_top [limit|race] [limit]` — Print the global or per-race leaderboard to the console (WCS Admin / Root Admin / server console / RCON).
- `wcs_list_races` — List all active and `[DISABLED]` races with exact keys, categories, required levels, and skill counts (WCS Admin / Root Admin / server console / RCON).
- `wcs_list_items` — List all loaded shop items and any skipped invalid item counts (WCS Admin / Root Admin / server console / RCON).
- `wcs_give_xp <name|steamid64> <amount>` / `wcs_give_bank <name|steamid64> <levels>` — Grant XP or bank levels to an online player (WCS Admin / Root Admin / server console / RCON).
- `wcs_set_race <name|steamid64> <race_key>` — Force-change an online player's active race (WCS Admin / Root Admin / server console / RCON).
- `wcs_reset_skills <name|steamid64>` — Immediately reset an online player's skills (WCS Admin / Root Admin / server console / RCON).
- `wcs_set_level <name|steamid64> <level>` — Set an online player's active-race level exactly, clamped to the race cap (WCS Admin / Root Admin / server console / RCON).
- `wcs_set_bank <name|steamid64> <levels>` — Set an online player's level-bank balance exactly, 0–10000 (WCS Admin / Root Admin / server console / RCON).
- `wcs_forget_player <steamid64> [confirm]` — Preview or transactionally delete a player's stored SQLite data (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_export_player <steamid64>` — Export one player's stored profile, races and skills as JSON to the console (read-only; `@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_export_race <race_key>` — Export the loaded race definition (incl. skills/actions) as JSON to the console (read-only; WCS Admin / Root Admin / server console / RCON).
- `wcs_dump_player <name|steamid64>` — Dump an online player's live race, invested skills and active shop items as JSON (read-only; WCS Admin / Root Admin / server console / RCON).
- `wcs_admin_log [n]` — Print recent local admin audit log entries (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs2_version` — Print the currently running `WCS2` version (server console / RCON / client console).

---

## Creating Custom Races

Create or edit races purely in JSON without recompiling — using the bundled offline **Visual HTML Race Editor** (`configs/races/wcs2-race-builder.html`) or hand-edited JSONC files in `configs/races/` with live `wcs_reload` support.

Full guides and references live in the **[WCS2 Wiki](https://github.com/dAn0id/wcs2/wiki)**:

- **[Creating Custom Races](https://github.com/dAn0id/wcs2/wiki/Creating-Custom-Races)** — HTML Race Editor walkthrough, copy-paste race template, triggers, targets, level scaling & placeholders
- **[Skill Primitives Reference](https://github.com/dAn0id/wcs2/wiki/Skill-Primitives-Reference)** — All 64 built-in skill primitives and parameters
- **[Custom Handlers Reference](https://github.com/dAn0id/wcs2/wiki/Custom-Handlers-Reference)** — All 6 reusable multi-state custom handlers

---

## Building from Source

Developer build instructions (`.NET 10.0 SDK`, Linux x64 publish command, and C# project structure) are documented in the Wiki: **[Building from Source](https://github.com/dAn0id/wcs2/wiki/Building-from-Source)**.

---

## License

`WCS2` is licensed under the **[MIT License](LICENSE)**.
