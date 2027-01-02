# WCS2 installation and server reference

For new servers, use the [recommended Metamod installer](README.md#setup) with **server console access** or the [SSH wizard](https://github.com/dAn0id/wcs2/wiki/SSH-Setup). This reference covers manual installation, permissions, configuration and commands.

### 1. Prerequisites (Linux x64 CS2 Server)

- **[Counter-Strike 2 Dedicated Server](https://developer.valvesoftware.com/wiki/Counter-Strike_2/Dedicated_Servers)** on **Linux x86_64**
- **[Metamod:Source](https://www.sourcemm.net/downloads.php?branch=master)** `2.x` (`game/csgo/addons/metamod/` registered in `game/csgo/gameinfo.gi`)
- **[CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp/releases)** `v1.0.381+` (**`with-runtime` Linux x64** release bundling the **.NET 10.0** runtime)
- **[CS2MenuManager](https://github.com/schwarper/CS2MenuManager/releases)** `v1.0.43+` extracted to `game/csgo/addons/counterstrikesharp/shared/CS2MenuManager/` (including `config.toml`; `WCS2` loads it automatically on startup and `wcs_reload` so WASD navigation hints `W/S`, `F`, `Shift`, `Tab` display without needing the optional `CS2MenuManager_MenuManager` plugin)
  > **Tip (`CS2MenuManager/config.toml`):** `WCS2` defaults its `WasdMenu` confirm key to **`F`** (Inspect) instead of `E` so confirming menu items inside spawn buyzones does not trigger the CS2 buy menu. Because `CS2MenuManager` ships with `ForceConfigSettings = true` and `Select = "E"` by default, set **`Select = "F"`** under `[Buttons]` (or set `ForceConfigSettings = false`) in `shared/CS2MenuManager/config.toml`.

#### Configure MultiAddonManager

Install [MultiAddonManager](https://github.com/Source2ZE/MultiAddonManager/releases). Open or create `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`. Edit existing lines in place so each setting appears only once.

**WCS2 is your only add-on**

```cfg
mm_extra_addons "3861001356"
mm_client_extra_addons ""
mm_addon_mount_download 1
```

This loads the [WCS2 Workshop item](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on both the server and connecting clients for the HUD and particles. If the client-only line is absent, you can leave it out.

**You already use other add-ons**

Keep your existing IDs. The other numbers below are placeholders. Move only `3861001356` from the client-only list to the shared list, separating IDs with commas.

Before

```cfg
mm_extra_addons "1111111111,2222222222"
mm_client_extra_addons "3861001356,3333333333"
```

After

```cfg
mm_extra_addons "1111111111,2222222222,3861001356"
mm_client_extra_addons "3333333333"
```

**Sharing MultiAddonManager with CS2-AdvancedAdmin**

With both projects installed, the shared list includes both IDs. Keep any other IDs on their original lists. This example assumes there are no other add-ons.

```cfg
mm_extra_addons "3861001356,3861642963"
mm_client_extra_addons ""
mm_addon_mount_download 1
```

The [installer profiles](https://github.com/dAn0id/wcs2/wiki/SSH-Setup#shared-multiaddonmanager-profiles) apply to all add-ons. Every profile enables `mm_addon_mount_download 1`. **Preserve** keeps the other shared settings. A download request on mount does not guarantee a particular Workshop version or automatic map reload. See [Workshop downloads](https://github.com/dAn0id/wcs2/wiki/Workshop-Downloads) for the admin check, repair and confirmed reload of the current map.

After installation, restart CS2 and reconnect. Run `mm_extra_addons` and `mm_client_extra_addons` in the server console. Verify that `3861001356` appears exactly once in the first list and is absent from the second.

Back up the plugin and SQLite before updating. See the [upgrade and rollback instructions](https://github.com/dAn0id/wcs2/wiki/Updating-WCS2).

### 2. Download & Extract Prebuilt Release

1. Download the `WCS2-v<version>-linux-x64.zip` (or `.tar.gz`) archive from **[the latest release](https://github.com/dAn0id/wcs2/releases/latest)**.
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
           │       ├── gamedata.json           # Release-managed primary
           │       ├── gamedata.override.json  # Disabled starter template
           │       ├── items.json
           │       └── races/
           │           ├── *.json
           │           └── wcs2-race-builder.html
           ├── configs/                   # Auto-seeded from defaults/configs/ on first boot
           │   ├── wcs.json
           │   ├── gamedata.override.json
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

WCS Admin edits only the selected setting and preserves comments and custom keys.

### Automatic configuration updates (3.0.4+)

On the first plugin load after a version change, WCS2 automatically adds missing top-level keys from the bundled defaults to `configs/wcs.json`. Existing values and comments stay intact. No admin confirmation is required.

WCS2 creates `wcs.json.bak` before changing the file. If parsing or backup fails, the file is left unchanged and the check runs again on the next plugin load. Use `wcs_sync_defaults patch` for a manual check at any time. This does not merge shop items or race files.

> **Compare Default Configs** lists differences without installing files. Selecting a file opens a confirmation before installation or replacement. Root permissions are still required.

> **Safe updating** — Before installing a release, the built-in updater compares each working file in `configs/races/*.json` and the entire shop in `configs/items.json` with its counterpart in `defaults/configs/`. It records SHA-256 fingerprints of matching files in `configs/.wcs-defaults.json`. On upgrade WCS2 checks those files again before replacing them and saves the previous file as `.pre-update.bak`. CRLF and LF line endings are equivalent. Local changes, including comments and custom prices, protect that file. Other stock files can still update.
>
> For manual upgrades, keep the hidden fingerprint file created on plugin load. Without a trusted baseline, existing files stay in place and the new bundle becomes the reference for future upgrades. Missing defaults are still seeded. Review outstanding differences with `wcs_sync_defaults list` or **Compare Default Configs**. Use `wcs_sync_defaults <file>` to explicitly restore a default. The HTML race editor refreshes separately.

### Shop health limits

Set `total_max_health` at the top level of a race JSON file. Missing or zero disables the ceiling. Negative values are invalid. Values above 500 produce a warning and are capped at 500. The limit applies to positive shop `health` bonuses, including delayed custom items. At 175 HP with a ceiling of 200, a +50 bonus grants 25 HP. At 225 HP the player keeps 225 HP. Race skills, regeneration and lifesteal keep their own rules.

### Sync default configs

Start with `wcs_sync_defaults list`. WCS2 compares the installed templates in `defaults/configs/` with your active files in `configs/`. **[NEW]** means the active file is missing. **[UPDATED]** means the files differ, which can include your own edits. A patched file can still appear in the list.

#### In game with `!wcsadmin` (recommended)

Open **Configs** as a Root Admin. In the classic menu choose **Compare Default Configs**.

- **Patch Only Missing Config Keys** lets you choose **All Configs**, **wcs.json**, **All Races**, **Shop Items** or an individual changed race. Check the selection, then choose **Yes — Patch & Reload** or **Cancel**.
- Select a file and open **View Changes**. Up to 12 differences show the working value on the left and the bundled value on the right. **Patch** fills missing fields while keeping your values. **Replace** overwrites the entire file, including the fields marked Patch. For a missing file choose **Install**. **Reject** keeps the working file unchanged. Confirm your choice or cancel without recording a decision.
- **Reviewed Changes** shows accepted or rejected files that still differ. Open a file here to reconsider your decision. If the files match after a replacement, there is no remaining difference to display.

Decisions apply to all admins on this server and survive restarts in `configs/.wcs-config-reviews.json`. A change to either the working file or the template brings the entry back. **Replace All Pending**, **All Races** and **All Configs** skip reviewed differences. A command naming a specific file can still patch or replace it.

For example, `[Patch] team_limit: missing → 0` means Patch can add that setting. `[Replace] belt.cost: 900 → 1800` means Patch keeps your price. Long values are shortened. Compare the files directly before replacing them if you need every detail.

#### Server console or RCON

Console commands apply immediately. Back up your active files before replacing them.

| Command | Effect |
| --- | --- |
| `wcs_sync_defaults list` | List pending races and shop changes. |
| `wcs_sync_defaults diff trickster` | Preview up to 12 differences for Trickster, including reviewed changes. Use `diff items` for the shop. |
| `wcs_sync_defaults reject trickster` | Hide this difference without editing the race. Use `reject items` for the shop. |
| `wcs_sync_defaults reviewed` | List reviewed differences and decisions. |
| `wcs_sync_defaults patch` | Add missing top-level settings and help comments in `wcs.json`. |
| `wcs_sync_defaults patch trickster` | Fill missing fields in the existing Trickster file and its matching skills. |
| `wcs_sync_defaults patch races` | Patch pending bundled races. Custom-only race files stay untouched. |
| `wcs_sync_defaults patch items` | Patch existing shop items and keep your prices. |
| `wcs_sync_defaults patch all` | Patch `wcs.json` and pending race and shop files in one pass. |
| `wcs_sync_defaults replace trickster` | Install or replace the entire Trickster file. The existing shortcut `wcs_sync_defaults trickster` also replaces it. |
| `wcs_sync_defaults replace items` | Replace the entire shop, including local prices and custom items. The shortcut `wcs_sync_defaults items.json` does the same. |
| `wcs_sync_defaults replace` | Install missing defaults and overwrite all pending bundled race and shop files. Leaves `wcs.json` and custom-only races alone. |

**Keeping a custom price.** Suppose you changed a shop item's `cost` to 900 and a new release adds `max_per_round`. Use `patch items` to add the missing field while keeping 900. With `replace items`, the bundled cost returns and custom-only shop entries disappear.

**How matching works.** WCS2 preserves existing values and comments. Skills and shop items match by `key`, even after reordering. Removed skills, items and actions stay removed. An action can receive missing parameters when its type is unique in both action lists. Repeated action types are skipped. A fixed parameter stays in effect if the template supplies a per-level value for the same setting.

**After patching**, check the summary and run `wcs_reload validate`. Changes are saved per file with a sibling `.bak` backup. One file can fail while others succeed. Check the server log for details. Keep a separate backup before replacing files.

**Upgrading scripts.** Bare `all` prints a migration hint and changes nothing. Use `replace` only when you want complete file replacement. For automatic updates since v4.0.10, WCS2 refreshes unmodified working files against the previous release's defaults. Without a trusted baseline it keeps existing files.

### Race balance in 4.0.1

| Skill | Rank 1 | Rank 8 |
| --- | --- | --- |
| [Toxic Cloud](https://github.com/dAn0id/wcs2/wiki/Witch-Doctor) | 3 damage every 0.5 s within 130 units | 9 damage every 0.5 s within 225 units |
| Soul Harvest (`ability`) | 8 damage per enemy within 325 units | 20 damage per enemy within 500 units |
| Spirit Walk | +20% speed for 1.2 s | +70% speed for 2.4 s |
| Hex (`ultimate`, race level 8) | 800 units for 1.2 s | 2,000 units for 2.6 s |
| [Entangling Roots](https://github.com/dAn0id/wcs2/wiki/Night-Elf) | 225 units for 1.3 s | 600 units for 2 s |

Entangling Roots has a 20-second cooldown at every rank. Spirit Walk clears hit slowdown immediately. The outer Toxic Cloud ring matches its damage radius. Restocks keep the equipped weapon selected.

**Existing servers** keep locally customized race files after `wcs_update`. Back up the entire WCS2 folder including SQLite before updating. Restart CS2 after the update and run `wcs_sync_defaults list` in the server console.

If you use stock races, run the following commands to replace just these two race files with the bundled versions.

```text
wcs_sync_defaults witch_doctor
wcs_sync_defaults night_elves
wcs_reload validate
```

If you customized either race, merge its changes from `defaults/configs/races/` into `configs/races/` manually instead. Run `wcs_reload validate` before `wcs_reload`. Reconnect and spawn again to refresh passive effects. The 4.0.0 Workshop files already contain the required assets.

### 3. Configure Admins

The [SSH wizard](https://github.com/dAn0id/wcs2/wiki/SSH-Setup) can grant these flags during installation or later through **Admin setup only**. It accepts a SteamID64 directly or lists players who joined during setup. Check the full identity against your Steam account before granting access.

`WCS2` supports two admin permission tiers, configured via **CounterStrikeSharp `admins.json`** and/or **`configs/wcs.json`**:

| Tier | How to Grant | Permissions |
| --- | --- | --- |
| **WCS Admin** | `@wcs/admin` flag in `admins.json` | Player management in `!wcsadmin` (give/take XP, levels, bank levels, force race change, reset skills, Admin Settings, Validate Configs Dry-Run), `wcs_reload [validate]`, `wcs_playerinfo`, `wcs_list_races`, `wcs_export_race`, `wcs_dump_player`, `wcs_top [limit|race] [limit]`, `wcs_give_xp`, `wcs_give_bank`, `wcs_set_race`, `wcs_reset_skills`, `wcs_set_level`, `wcs_set_bank` |
| **Root Admin** | `@css/root` flag in `admins.json` **or** SteamID64 in `configs/wcs.json` (`admin_steam_ids`) | All WCS Admin permissions **plus** exclusive access to **WCS2 In-Game Updates** (`WCS2 Updates` in `!wcsadmin`, once-per-map update chat alert on team join, `wcs_update_check`, `wcs_update` / `wcs_update_install`, download/verify/install releases), **`Compare Default Configs`** (`wcs_sync_defaults`), **[SQLite backups and recovery](#sqlite-backups-and-recovery)** (`wcs_db_*`), **`XP Multiplier Event`** (`wcs_xp_multiplier`), `wcs_race_stats [csv|reset]`, `wcs_admin_log`, `wcs_status`, `wcs_forget_player`, `wcs_export_player`, and `wcs_tracetest` |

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

- **[Audio controls](hud/Skill-Effects.md)** in `!wcsadmin` and `!settings` cover the ultimate ready chime, skill sounds and per-listener volume.
- **Multikills**: Set `multikill_xp` (0 disables, maximum 200) per extra kill in a rolling `multikill_window_seconds` (default 4, range 1–15). Bonus caps at 5x. Set `multikill_count_bots` to include bot victims. An Ace requires killing all opposing humans (at least five distinct opponents) in one life during a round with a stable roster. Ace announcements grant no separate bonus. FFA messages are private.
- **`configs/wcs.json`**: XP rates (`xp_interval`, `min_players_for_xp`, `kill_xp`, `headshot_xp`, `knife_xp`, `round_win_xp`, `comeback_xp`, `comeback_after_losses`, `mvp_xp` (opt-in round MVP XP, default `0`), `nemesis_kills`, `nemesis_bonus_xp`, etc.), `database_backup_keep`, Rested XP intervals & pool cap (`rested_xp_pool_cap`), Level Bank new-player bonus, Prestige settings (`prestige_bank_bonus`, `prestige_max` defaults to 60 earned ranks per race, 0 for unlimited), race mastery tiers (`mastery_kill_thresholds`, `mastery_bank_rewards`; empty threshold list disables), Kill Recap toggle (`kill_recap_enabled`), `ultimate_notifications` (`infobox`, `chat`, `off`), bot race behavior (`bot_random_race`, `bot_excluded_races`, `bot_ability_chance`, `bot_ignore_level_requirement`), classic fallback menu style (`wasd`, `html`, `chat`, `console`), `allow_inspect_ultimate_bind`, `server_tag` (automatically ensures both `wcs` and `wcs2` in `sv_tags` while preserving existing tags; leave empty to disable), `use_native_trace` (kill-switch for Source 2 native physics tracing; falls back to safe managed teleport when `false`), GitHub auto-updater settings (`update_check_enabled`, `github_repo`, and optional `github_token` — leave empty for public repos; only needed for private repos), and stock CS2 model paths.
- **`defaults/configs/gamedata.json`**: Controls how `Source2TraceEngine` resolves CS2 Linux x64 physics symbols (`TraceShape`, `GameTraceManager`, `CTraceFilter` vtable) and which `libserver.so` builds it may call into:
  - `"abi_gate"` — Record of `libserver.so` builds whose native trace ABI was verified (shipped verified: Steam build 27459479, manifest 1437290436937770657, 2026-12-15, build-id `2717dd30c603c052982756cd4e957368a78afe02`). **A new build-id/SHA-256 alone does not force degraded mode and needs no admin approval:** an unknown build triggers revalidation (next bullet), and normal Human Alliance teleport keeps working without admin intervention when the existing signatures still resolve or dynamic discovery finds the targets again and the compatibility checks pass. Recorded builds may run gameplay traces before the probe; unknown builds wait for the probe (dash fallback meanwhile). `abi_gate.allow_unverified_build: true` skips that wait at your own crash risk and is never the default or needed for normal updates.
  - **Native trace revalidation after a CS2 update** — Before the first gameplay trace on an unknown build (or after failed probes + `wcs_reload`; reload alone never re-enables gameplay), all of these must pass, in order. Gameplay stays on the automatic physics dash (no race JSON edit) until the last one passes; only the controlled diagnostic probe may make native calls before that.
    1. **Module identity** — the file on disk must be the module actually mapped into the server process (exact path + inode via `/proc/self/maps` and `statx`), with PT_LOAD bounds. If that cannot be verified (restricted `/proc`, ambiguous/deleted mapping, `libserver.so` replaced while the server keeps running), tracing disables early with the reason logged; restart the server to recover. *Confidence: the addresses below belong to the code that will actually run. Says nothing about ABI.*
    2. **Resolution, all-or-nothing** — dynamic discovery (Itanium RTTI for `12CTraceFilter`, VProf string xref + FDE-verified `.eh_frame_hdr`/prologue for `"Physics/TraceShape (Server)"`, strict caller consensus for `GameTraceManager`) and/or `linux_signatures`; never mixed, never partial. Patterns must pass a minimum-strength check and match **uniquely** (ambiguous = unresolved); RIP-relative metadata must be in bounds. In `auto` mode both routes are resolved and must **agree** when both are complete — disagreement means uncertain target identity and disables tracing; stale signatures do not block a complete dynamic rediscovery. *Confidence: each address is the intended symbol with high probability. Finding the expected addresses alone cannot establish ABI compatibility.*
    3. **Segment contracts** — TraceShape in executable `.text`, GameTraceManager slot in writable aligned data, CTraceFilter vtable in `.data.rel.ro`, all inside PT_LOAD bounds/permissions, with the required symbol sizes. *Confidence: the addresses have the right kind of storage; a wrong-but-plausible match in the wrong segment is rejected before any call.*
    4. **Pre-call pointer plausibility** — the dereferenced `g_pGameTraceManager` must be an aligned canonical user-space pointer before every native call, and inputs/outputs must be finite. *Confidence: the global slot holds a live object pointer, not a stale integer.*
    5. **Diagnostic probe at known geometry** — line trace down from a living player must hit a floor (sane fraction, up normal, not start-in-solid) and a player-bbox hull must be clear at the player's origin; repeated failures at distinct positions disable tracing, a single blocked spot does not. `wcs_tracetest` runs the same probe manually and completes revalidation on success. *Confidence: this is the only check that exercises the actual calling convention and the `Ray`/`CTraceFilter`/`CGameTrace` layouts end-to-end — argument order, filter fields the engine reads, and result fields WCS2 reads (`Fraction`, `EndPos`, `Normal`, `StartInSolid`) behave as expected on real geometry.*
    - **Residual risk, honestly:** no combination of the above *proves* ABI compatibility. A layout change in fields the probe does not exercise (e.g. rarely-read filter bytes, hit-entity offsets) or a calling-convention change that happens to produce sane probe output could still corrupt state on some later trace. The checks make that unlikely — addresses, identity, segment kinds, consensus, and end-to-end behaviour must all line up — and any failure degrades to dash-teleport instead of guessing, but the first native call on a new build is the probe itself, and it carries the same theoretical risk as any unverified native call. That is the accepted trade-off for updates not breaking teleport until an admin acts; `use_native_trace: false` remains the zero-risk kill-switch.
  - `"resolution_mode": "auto"` *(default)* — Dynamic ELF64 resolution first, `linux_signatures` fallback, plus the agreement cross-check described above.
  - `"resolution_mode": "dynamic"` — Dynamic ELF64 resolution only.
  - `"resolution_mode": "gamedata"` / `"manual"` — Skips dynamic discovery. Tries the primary signature set first and the optional admin set only if the primary set is incomplete.

### Tracer resolution flow

The diagram assumes the standard `auto` policy. Each route must provide a complete set of three targets. WCS2 never combines partial results. The dash stays available while a required diagnostic probe is pending.

```mermaid
flowchart TD
    Start([Startup or reload]) --> Safe{Tracing enabled and module identity valid?}
    Safe -- No --> Dash([Physics dash])
    Safe -- Yes --> Prefer{Enabled override mode?}
    Prefer -- Yes --> First{Admin set resolves?}
    First -- Yes --> Probe
    Prefer -- No --> Auto
    First -- No --> Auto
    Auto["Dynamic discovery + primary signatures"] --> Result{Primary results}
    Result -- "Complete and consistent" --> Check
    Result -- "Complete but conflicting" --> Dash
    Result -- "Neither complete" --> Reserve{Enabled fallback set resolves?}
    Reserve -- No --> Dash
    Reserve -- Yes --> Check
    Check{Probe required?} -- No --> Normal([Normal teleport])
    Check -- Yes --> Probe{Diagnostic probe passes?}
    Probe -- Yes --> Normal
    Probe -- No --> Dash
    classDef good fill:#dcfce7,stroke:#15803d,color:#14532d
    classDef degraded fill:#fef3c7,stroke:#b45309,color:#78350f
    class Normal good
    class Dash degraded
```

A new engine build normally requires a successful probe. An explicit override that resolves also requires one, even for a known build. If the override is stale, WCS2 tries the primary routes. A failed safety check leaves tracing disabled. A blocked landing spot alone does not trigger a dash.

#### Manual fallback after a CS2 update

The plugin reads **`defaults/configs/gamedata.json`** directly at startup and on `wcs_reload`. Updating WCS2 replaces this file with the version in the release. A CS2 update alone does not download patterns. Keep the release file unchanged. If it is missing or unreadable, WCS2 logs the problem and uses built-in defaults.

**Upgrading from 4.0.4 or earlier** — An existing `configs/gamedata.json` stays on disk for rollback. WCS2 ignores it and no longer creates it. If you used only stock settings, no migration is needed. If you maintained custom signatures, back up both local files and review the complete `linux_signatures` set against the current Linux build. Transfer only the reviewed set to `configs/gamedata.override.json` if needed. Keep existing working admin settings. Legacy search modes, dynamic anchors and build approvals are not imported. Run `wcs_reload validate`, then `wcs_reload` and `wcs_tracetest` with a live player or bot. No `wcs_sync_defaults` step is required.

WCS2 creates **`configs/gamedata.override.json`** from the commented template on startup or `wcs_reload` if missing. It ships with `"enabled": false` and `"mode": "fallback"`. Updates and `wcs_sync_defaults` leave existing files intact. Set `enabled` to `false` and reload to turn manual settings off. Deleting the file restores the disabled template at the next startup or reload.

| Setting in the admin file | Behavior |
| --- | --- |
| `"enabled": false` | Use the primary configuration. Leave this setting in place during normal operation. |
| `"enabled": true, "mode": "fallback"` | Recommended. With primary `resolution_mode` set to `auto`, try manual patterns only when neither dynamic discovery nor the primary signatures resolve all three targets. Conflicting complete results stop tracing. Primary `dynamic` mode skips signature fallbacks. |
| `"enabled": true, "mode": "override"` | Try the manual set first. If it resolves, require a successful diagnostic probe even on a known build. If the patterns are stale, retry the normal routes. A failed safety probe does not trigger another attempt with different patterns. |

An invalid admin file produces a validation error. WCS2 can still use a working primary configuration. Older files containing just `linux_signatures` continue to work as enabled fallbacks. The optional legacy `resolution_mode` inside the admin file accepts only `manual` or `gamedata`. Use `mode` to select priority. Neither mode re-enables a disabled tracer.

1. Back up the current file. Copy all three entries together from one reviewed `linux_signatures` object into the empty object in the template. Use patterns and their matching `rip_offset` and `instr_size` metadata. Direct numeric addresses are rejected.
2. Set `enabled` to `true` and select the mode. Run `wcs_reload validate` before applying changes. This checks file structure and pattern rules. It cannot confirm live compatibility.
3. Run `wcs_reload`, then `wcs_tracetest` with a living T or CT player or bot on clear ground. Look for `dynamic-elf`, `gamedata` or `manual-override` in the initialization log. A successful test of automatic resolution does not test an unused fallback.
4. If the test fails, keep Human Alliance on its physics dash. Restore your backup or set `enabled` to `false`, reload and recheck. For suspected crashes, disable native tracing before restarting.

### Finding and checking Linux signatures

1. Check the [hourly CS2 Compatibility reports](https://github.com/dAn0id/wcs2/actions/workflows/binary.yml). Compare the public Linux build and manifest with your server. A green report for a different build cannot confirm your installation.
2. Start with the [latest compatible WCS2 release](https://github.com/dAn0id/wcs2/releases/latest). Look in `defaults/configs/gamedata.json` in the release package. Also check the [gamedata history](https://github.com/dAn0id/wcs2/commits/main/src/WCS2/configs/gamedata.json) and [proposed changes](https://github.com/dAn0id/wcs2/pulls?q=is%3Apr+gamedata). An automated draft needs review. Copy the complete `linux_signatures` object for the matching Linux build, including any RIP metadata. Keep it separate from build approvals.
3. To investigate locally, use the same offline compatibility checker as the WCS2 workflow. On Linux x64 with the .NET 10 SDK, start from the WCS2 source root. Substitute the absolute path to a copy of your own server library. Run in a temporary directory to keep the report separate from the server.

```bash
repo="$PWD"
library="/path/to/game/csgo/bin/linuxsteamrt64/libserver.so"
work=$(mktemp -d)
cp "$repo/src/WCS2/configs/gamedata.json" "$work/check.json"
cd "$work"
dotnet run --project "$repo/.github/binary-check" -c Release -- "$library" check.json --propose
cat result.json
```

The checker reads the library offline. It writes `result.json` in the working directory. It does not update WCS2 or publish anything. If the checker cannot resolve all targets, it may have no proposals. Never substitute addresses from the report for patterns.

| Report key | Entry in `linux_signatures` |
| --- | --- |
| `TraceShape` | `trace_shape` |
| `GameTraceManager` | `game_trace_manager` |
| `CTraceFilter` | `trace_filter_vtable` |

If `failed` is empty and all three results agree, keep automatic resolution. Otherwise, check whether `candidates` covers every failed entry. If it does, review the proposed patterns in the temporary copy of the full configuration and run the checker again with the same library. Require three matching results and an empty `failed` list before staging. If results are missing or disagree, stay on dash and [report the issue](https://github.com/dAn0id/wcs2/issues) with the build identity, WCS2 version and redacted diagnostic output.

Matching patterns do not establish that the engine's calling convention and data layouts are compatible. Test with a live player or bot on a staging server before production. If tracing crashes the server, disable `use_native_trace` before restarting and wait for a compatible plugin build.

- **`configs/items.json`**: Shop item pricing, [optional icons shared by the shop and equipped item bar](hud/Menus.md#shop-icons), buy limits (`max_count`, `max_per_round`), duration, and action lists.
- **`configs/races/*.json`**: One JSON file per race (`//` comments and trailing commas are supported). Set `"enabled": false` on any race JSON to disable a bundled or custom race without deleting the file (preventing `EnsureConfigsSeeded` from restoring it on restart).
- **Optional Dash-Style Teleport (`teleport_dash`):** Races with the `teleport` skill (such as `configs/races/human_alliance.json`) include a commented-out `"type": "teleport_dash"` alternative right next to `"teleport"` that launches the player forward with velocity + electric/distort particles instead of instant point-to-point teleport. To switch, comment out `"teleport"`, uncomment `"teleport_dash"`, and run `wcs_reload`.
- **Hot-Reload, Diagnostics & In-Game Updater:**
  - `wcs_reload [validate]` — Reloads `wcs.json`, `defaults/configs/gamedata.json`, `configs/gamedata.override.json`, `items.json`, and all `races/*.json` live without restarting the server. Pass `validate` for a dry-run into a disposable registry that reports skipped files, unknown primitives/handlers, and clamped values with file/field without changing live state.
  - `wcs_status` — Prints a compact support/diagnostic summary (plugin version, loaded races/categories/items, `default_race` check, database file & size, native tracer status, and loaded/total sessions; excludes secrets and SteamIDs) (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_tracetest` — Runs a live Source 2 Line + Player-BBox Hull diagnostic trace from a living T or CT player or bot and logs symbol resolution sources and hit results (`@css/root` / `admin_steam_ids` / server console / RCON; respects the `use_native_trace` kill-switch).
  - `wcs_db_backup` — Creates a consistent timestamped online snapshot of the SQLite database next to it (`wcs2.backup-<UTC>.sqlite`, via `VACUUM INTO` after flushing pending saves; no server stop) and prunes older snapshots beyond `database_backup_keep` in `wcs.json` (default 28) (`@css/root` / `admin_steam_ids` / server console / RCON; also available in `!wcsadmin` -> **`Backup SQLite Database`**).
  - `wcs_race_stats [csv|reset]` — Prints per-race balance statistics (picks = human spawns with the race active, kills, deaths, K/D; human-vs-human only, bots/suicides/world deaths excluded) from the local SQLite `race_stats` table, exports as CSV (`csv`), or clears counters (`reset`) (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]` — Queries, sets, or resets a temporary runtime XP multiplier event with optional UTC auto-expiry (`@css/root` / `admin_steam_ids` / server console / RCON; presets also available in `!wcsadmin` -> **`XP Multiplier Event`**).
  - `wcs_playerinfo <name|steamid64>` — Inspects an online or offline player's active race, level, prestige, total level, bank, and race breakdown (WCS Admin / Root Admin / server console / RCON).
  - `wcs_top [limit|race] [limit]` — Prints the global or per-race leaderboard (rank, name, level/prestige; no SteamID64) to the console (WCS Admin / Root Admin / server console / RCON).
  - `wcs_list_races` — Lists all active and `[DISABLED]` races with exact keys, required levels, skill counts, and categories without truncation (WCS Admin / Root Admin / server console / RCON).
  - `wcs_give_money <name|steamid64> <amount>` adds a positive integer amount to one online player's CS2 balance up to `mp_maxmoney`. Available to WCS admins, server console and RCON. In `!wcsadmin` select Players → player → Bank & Money for $1000, $2000, $5000 or $10000. The audit log records the credited amount.
  - `wcs_give_xp <name|steamid64> <amount>` / `wcs_give_bank <name|steamid64> <levels>` — Gives XP (1–100000, without the XP-event multiplier) or level-bank levels (1–1000) to a uniquely matched online player, e.g. for community events via RCON; grants are written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_set_race <name|steamid64> <race_key>` — Force-changes a uniquely matched online player's active race via RCON/console and records a `set_race` entry in the admin audit log (WCS Admin / server console / RCON).
  - `wcs_reset_skills <name|steamid64>` — Immediately resets a uniquely matched online player's skills for support/RCON use. This is a deliberate admin override: it ignores `resetskills_next_round` (unlike the player's own `!resetskills`), notifies the target, and is written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_set_level <name|steamid64> <level>` — Sets a uniquely matched online player's active-race level exactly (clamped to the race cap, XP reset to 0) for balance tests/support. Lowering trims invested skill points deterministically (skills gated above the new level first, then last-defined skills) and cleans up active effects; prestige and level bank are untouched, the target is notified, and a `set_level` entry is written to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_give_prestige <name|steamid64> <amount>` - WCS admin or console. Grant active-race prestige or revoke grants with a negative amount (minimum zero). Chat and scoreboard show the sum. Only earned prestige counts toward prestige_max, unlocks and rankings. See `!myinfo` for both values.
  - `wcs_set_bank <name|steamid64> <levels>` — Sets a uniquely matched online player's level-bank balance exactly (0–10000, including reductions to 0) for corrections/rollbacks; saves immediately, notifies the target, and writes a `set_bank` entry with old/new values to the admin audit log (WCS Admin / server console / RCON).
  - `wcs_forget_player <steamid64> [confirm]` — Previews (without `confirm`) or transactionally deletes (with `confirm`) all stored SQLite rows (`players`, `races`, `skills`) for a player, unloading any active online session cleanly and recording a `forget_player` audit entry (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_export_player <steamid64>` — Exports a player's stored profile, races, and skills as JSON to the console (read-only; `@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_export_race <race_key>` — Exports the loaded race definition (active or `[DISABLED]`, incl. skills/actions after seed/sync/reload) as JSON between BEGIN/END markers to the console (read-only; WCS Admin / Root Admin / server console / RCON). Output over the 64k-char cap is reported as an error instead of being truncated.
  - `wcs_dump_player <name|steamid64>` — Dumps an online player's live session as JSON (current race, level/XP/prestige, invested skills with full definitions, active shop items with full item definitions) for troubleshooting a race + item combination (read-only; WCS Admin / Root Admin / server console / RCON; offline players: `wcs_export_player`).
  - `wcs_admin_log [action] [count]` — Displays the latest entries (default 20, range 1-200), optionally filtered by exact action ignoring case (e.g. `wcs_admin_log set_level 10` or `wcs_admin_log 25`) from the local SQLite `admin_log` audit table (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_update` or **!wcsadmin > Updates > Update WCS2 Now + Reload** installs the latest release when a newer version is available.
  - `wcs_update_check` — Forces an async GitHub release check (`@css/root` / `admin_steam_ids` / server console / RCON). Root Admins also receive a once-per-map red chat alert on team join when a newer release exists and can download, SHA256-verify, atomically install (preserving `configs/` and `data/`), and trigger CounterStrikeSharp's native `FileSystemWatcher` hot-reload (requires `PluginHotReloadEnabled: true` in `core.json`, or a server restart if disabled) directly from **`!wcsadmin` -> `WCS2 Updates`**.
  - `wcs_update` / `wcs_update_install` — Checks GitHub (if no fresh update result is cached) and immediately downloads, SHA256-verifies, atomically installs, and triggers hot-reload for the latest release (`@css/root` / `admin_steam_ids` / server console / RCON).
  - `wcs_sync_defaults` — Compare, patch or replace defaults as root admin or via server console / RCON. See [Sync default configs](#sync-default-configs).

#### Public community server listing and statistics

- Keep `"telemetry_enabled": true` (the default) in `configs/wcs.json` to list your public server on [wcs2.org](https://wcs2.org/). Password-protected servers are excluded. WCS2 sends periodic reports using a stable server key to track active servers and version adoption.
- **Information collected:** persistent per-server ECDSA public key (generated locally on first run), public server IP (derived from the outbound connection), game port, `WCS2` plugin version, number of installed races, and public A2S server info (server name, current map, player count, max slots — password-protected servers are excluded; **no** player names, SteamIDs, chat logs, or gameplay statistics are ever collected).
- **Opt out of listing and reporting** by setting `"telemetry_enabled": false` in `configs/wcs.json`, then running `wcs_reload` or restarting. See [listing requirements and troubleshooting](https://github.com/dAn0id/wcs2/wiki/Configuration-Guide#community-server-listing).

### 5. Start & Verify

Restart your CS2 server and verify in the server console / RCON:
- `meta list` -> `CounterStrikeSharp` loaded
- `css_plugins list` -> `[#1:LOADED]: "WCS2" (4.0.12)`
- Server startup logs confirm:
  - `[WCS2] Loaded 20 races across 3 categories.`
  - `[WCS2] Loaded 18 shop items.`
  - `[WCS2] SQLite database initialized cleanly.`
  - `[WCS2] Source2TraceEngine initialized cleanly (mode=auto): TraceShape=[dynamic-elf] ..., GTM*=[dynamic-elf] ..., FilterVtable=[dynamic-elf] ...`

### 6. In-Game Commands & Keybinds

Use `wcs_hud_status` and `wcs_ui_status` in the server console. See [HUD designs](#hud-designs) for player controls and server defaults.

### Equipped shop items

Update Workshop item `3861001356` on both server and clients. The item row follows the selected HUD layout and skill bar visibility. Icons shrink above eight copies and stay on one line. The row disappears when empty or when the skill bar is hidden.

In `configs/wcs.json`, set `item_hud_enabled` to `false` to use the spawn chat list for everyone. With the default `true`, each player can toggle **Item HUD** in `!settings`. The preference survives reconnects.

Set `shop_max_items` to the number of copies each player can equip (default 8, range 1–64). Instant purchases use no slots. Each stacked copy uses one slot. Gifts use the recipient's capacity. Lowering the limit keeps existing items until they expire and blocks new equipment while full. Individual item and round limits still apply.

### Workshop model diagnostics

Run `wcs_hud_status` in the server console after the map has been running for at least 10 seconds. WCS2 checks both team variants with temporary server entities. Only models that pass both checks can replace an agent. The status shows `ready=True` when all seven models pass. This checks server-side resolution only. A client may still have an older Workshop package.

- **unverified** — Check MultiAddonManager and Workshop item `3861001356` in `mm_extra_addons`. WCS2 rechecks missing files for up to 90 seconds after map start.
- **next-map** — The package passed verification after precache. Change the map when convenient, then check again.
- **failed:T**, **failed:CT** or **failed:T+CT** — CS2 did not resolve the indicated variant. If the files are current and the retry fails, restart the dedicated server and check again.
- **failed:probe error** — Check the server log and entity limit before retrying.

WCS2 never changes the map or restarts the server as part of this check.


#### Chat Commands (`!` public / `/` silent)
| Command | Description |
| --- | --- |
| `!wcs`, `!wcsmenu` | Open WCS main menu |
| `!settings`, `!wcssettings` | Inspect activation, notifications, sounds, recap duration, spawn and spectator information, auto-buy. Classic controls appear only during fallback. |
| `!wcsclose` | Close the current Panorama menu. Escape opens the CS2 menu. |
| `!skillpreview [race_key]`, `!orcpreview` | Preview a skill bar for 15 seconds without changing progression. |
| `!changerace [name]`, `!cr [name]` | Browse race categories or search by name or key. A unique match requests a switch immediately. |
| `!spendskills [all]`, `!spend [all]` | Open skill upgrade menu (including single-point refund at the bottom), or distribute all unused skill points evenly (`!spend all`) |
| `!showskills`, `!myinfo [race]` | Display current race skills & XP; `!myinfo <race>` shows your own level/XP/prestige/unused points on another race without switching (unplayed races show Lv. 0) |
| `!resetskills`, `!reset` | Reset skill points for your current race |
| `!prestige` | Prestige your maxed-out current race for a `★N` badge & Level Bank bonus |
| `!raceinfo [name]`, `!ri [name]`, `!myraceinfo` | View race skill details |
| `!shopmenu`, `!shop [item]`, `!shopinfo [item]` | Open shop menu (view only during warmup), quick-buy a matching item (`!shop boots`), or inspect all WCS shop items / one item's details (`!shopinfo boots`) |
| `!rebuy` | Rebuy your last non-instant shop items |
| `!gift [player] [item]` | Gift a shop item to a teammate (2-stage menu or quick shortcut, when `shop_gift_enabled` is `true`) |
| `!weekly` / `!challenge` | Open the Weekly Challenge in Panorama UI 2. Also available in Player Profile or via menu action `weekly`. |
| `!quest` | Show today's Daily Multi-Objective Quest progress (when `daily_quest_xp > 0`) |
| `!predict [t\|ct]`, `!twin`, `!ctwin` | Predict the round winner while dead or spectating for bonus XP (when `prediction_xp > 0`) |
| `!wcssession` | Show your personal map-session stats (kills, deaths, K/D, XP earned, level-ups) |
| `!playerinfo` | Inspect online players' races & levels |
| `!wcsrank`, `!showxp` | Show your XP and server rank (no `!rank` alias, to avoid colliding with stats plugins like gameWE/HLstatsX) |
| `!wcstop [race]` | Show WCS Top 10 leaderboard (with own-rank footer outside Top 10) or Top 10 for a specific race (`!wcstop undead`) |
| `!wcsbank [n\|all]`, `!levelbank`, `!bank [n\|all]` | Open Level Bank menu or withdraw levels directly (`!bank all` caps at open skill points needed for your current race) |
| `!wcshelp` | Print command help |
| `!wcsadmin` | Open WCS Admin menu (`@css/root` / `@wcs/admin` / `admin_steam_ids`) |

Set `map_race_restrictions` in `wcs.json` to e.g. `{"awp_":["trickster"]}`. The longest matching map prefix wins (case insensitive). Only voluntary changes are restricted, including pending choices at spawn. Existing races, forced admin changes and random bot assignments are unaffected.

#### Console Commands & Recommended Binds
Players can bind their Ultimate and Ability keys in the CS2 console:
```text
bind v ultimate
bind c ability
```
- `ultimate` / `css_ultimate` — Activate your race's Ultimate skill. When `allow_inspect_ultimate_bind` is `true` in `wcs.json`, players can also opt in to triggering their Ultimate with the weapon inspect key (default `F`).
- `ability` / `css_ability` — Activate your race's Ability skill (e.g. Shadow Hunter Serpent Ward).
- `wcs_reload [validate]` — Reload `wcs.json`, `defaults/configs/gamedata.json`, `configs/gamedata.override.json`, `items.json`, and all `races/*.json` configs (admin / server console / RCON); pass `validate` for a dry-run without changing live state.
- `wcs_update_check` — Trigger an immediate async GitHub release check (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_update` / `wcs_update_install` — Check GitHub (when needed), download, SHA256-verify, atomically install the latest `WCS2` release, and trigger hot-reload (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_sync_defaults` — Compare, patch or replace defaults as root admin or via server console / RCON. See [Sync default configs](#sync-default-configs).
- `wcs_status` — Print compact diagnostic status (version, content counts, `default_race`, DB size, tracer state, sessions; `@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_db_backup` — Create a timestamped online backup of the SQLite database with rotation (`database_backup_keep`, default 28) (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_tracetest` — Run a live Source 2 Line + Player-BBox Hull trace self-test from a living T or CT player or bot (`@css/root` / `admin_steam_ids` / server console / RCON; respects `use_native_trace`).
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
- `wcs_give_prestige <name|steamid64> <amount>` - WCS admin or console. Grant active-race prestige or revoke grants with a negative amount (minimum zero). Chat and scoreboard show the sum. Only earned prestige counts toward prestige_max, unlocks and rankings. See `!myinfo` for both values.
- `wcs_set_bank <name|steamid64> <levels>` — Set an online player's level-bank balance exactly, 0–10000 (WCS Admin / Root Admin / server console / RCON).
- `wcs_forget_player <steamid64> [confirm]` — Preview or transactionally delete a player's stored SQLite data (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_export_player <steamid64>` — Export one player's stored profile, races and skills as JSON to the console (read-only; `@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs_export_race <race_key>` — Export the loaded race definition (incl. skills/actions) as JSON to the console (read-only; WCS Admin / Root Admin / server console / RCON).
- `wcs_dump_player <name|steamid64>` — Dump an online player's live race, invested skills and active shop items as JSON (read-only; WCS Admin / Root Admin / server console / RCON).
- `wcs_admin_log [action] [count]` — Print recent local admin audit log entries (`@css/root` / `admin_steam_ids` / server console / RCON).
- `wcs2_version` / `wcs_version` — Print the currently running `WCS2` version (server console / RCON / client console).

---

## Cryomancer team models

The bundled `cryomancer` race uses the red T and blue CT models from Workshop item `3861001356`. WCS2 verifies both variants and their materials before use. The HTML Race Builder restricts this model to the `cryomancer` key.

On existing servers, an empty `player_model` preserves the stock agent. To opt in without replacing custom skill settings, change only that field in `configs/races/cryomancer.json` to `"models/wcs2/cryomancer/cryomancer.vmdl"`. This is a logical identifier. WCS2 precaches and applies only `cryomancer_t.vmdl` and `cryomancer_ct.vmdl` in that folder. Keep `custom_player_models_enabled` enabled, update the mounted Workshop item, restart the server or change maps for precaching, and check `wcs_hud_status` for `cryomancer=OK`.

## Diagnosing slow server ticks

The local performance profiler is **off by default**. Root admins can open **`!wcsadmin` → Maintenance → Performance Profiler**. The classic menu lists **Performance Profiler** directly under `!wcsadmin`. Both use existing menu layouts and require no Workshop update.

1. Select **Profiler [OFF]** to start measuring. **Warning Threshold** and **Warning Cooldown** offer presets. Changes take effect immediately and persist in `configs/wcs.json`. If saving fails, the previous settings remain active.
2. Reproduce the slowdown. Use **Refresh** to update the current results. Select **Profiler [ON]** to pause recording while reviewing results.
3. Open **Performance Overview** for active time, measured ticks, average, peak and P95. Slow ticks meet the configured threshold at the time of measurement. Critical ticks reach the full 64-tick budget of 15.625 ms in measured WCS2 work alone. These counts can overlap.
4. **Recent Spikes** keeps the last 100 slow ticks, including ones suppressed in the log. Select one for server-local time, map, tick number and the eight costliest sections. Compare the tick number with CS2's `UNEXPECTED LONG FRAME DETECTED` report.
5. **Most Expensive Operations** ranks game sections by peak cumulative time in a single tick. Select a row for call count and timings per tick in which that section ran. **Database Performance** ranks SQLite operations by peak elapsed time per call.
6. **Reset Statistics** asks for confirmation and clears all results for the server without changing the enabled state. Statistics stay in memory while paused and survive `wcs_reload`. A plugin or server restart clears them. Only settings are saved. The standard admin audit log records setting changes.

Averages and peaks cover the current recording history. P95 uses the latest 1,024 samples in each series and means that at least 95% of those measurements were at or below the displayed time. Reset before comparing runs with different settings.

For custom values, edit these fields in `configs/wcs.json` and run `wcs_reload`.

```json
{
  "performance_profiler_enabled": true,
  "performance_profiler_threshold_ms": 5,
  "performance_profiler_cooldown_seconds": 10
}
```

Search the WCS2 log for `[Perf]`. These are warning-level messages, so use `log_level` of `info`, `warn` or `debug`. The threshold accepts 0.1–60000 ms. The cooldown accepts 1–3600 seconds. Changing profiler settings resets the log cooldown and keeps recorded results.

- **Game reports** show the engine tick and elapsed time spent in instrumented WCS2 callbacks. Compare the tick with the CS2 spike report. WCS2 writes the report at the first measured callback of the next observed tick. The eight most expensive sections show cumulative time, call count and the slowest individual call. For example, `Trace.Hull=3.00ms/12x/max=0.60ms` means twelve hull traces took three milliseconds in total. Sections include their children. Never add nested times together. The `measured` total counts the outer calls only.
- **SQLite reports** measure individual operations, including waits. Database work can run concurrently with gameplay. A slow backup alone does not establish that it delayed a tick.
- **Suppression** applies separately to game reports and each SQLite operation type. `suppressed` counts skipped reports since the last message of that type. Reduce the cooldown for short reproductions.

The profiler measures WCS2 events, timers, spawn processing, combat, bot abilities, HUD updates, skills, line and hull traces, teleports and landing corrections. It does not measure the whole CS2 frame or attribute time to other plugins. Profiling itself adds some overhead.

## SQLite backups and recovery

Root admins can use `!wcsadmin` → **Maintenance** → **SQLite Backup** or **Database Management**. The classic menu lists **Backup SQLite Database** and **Database Management** directly. The commands below also work from the server console or RCON.

| Command | Purpose |
| --- | --- |
| `wcs_db_status` | Show database health mode, backup count, retention, interval and pending restore status. |
| `wcs_db_check` | Run full SQLite integrity, foreign key and WCS2 compatibility checks. |
| `wcs_db_backup` | Save pending player progress and create a verified online snapshot. |
| `wcs_db_backups` | List exact snapshot filenames, newest first. |
| `wcs_db_verify <filename>` | Check a local snapshot without scheduling a restore. |
| `wcs_db_restore <filename> confirm` | Stage a verified copy for the next cold plugin load. Restart the server to apply it. |
| `wcs_db_cancel_restore` | Remove the pending copy before restarting. |

The shipped `configs/wcs.json` includes these settings.

```json
{
  "database_backup_keep": 28,
  "database_backup_interval_hours": 6
}
```

All snapshots share one limit (minimum 1). Existing configurations retain their values, including the previous default of 5. At four scheduled backups per day, 28 slots cover about a week. Extra snapshots shorten that history. Set the interval to 1–168 hours or use 0 to disable only the schedule. The save timer checks the newest snapshot on disk every minute while running. If none exists or the interval has elapsed, it starts a backup. A hibernating server may defer the check until it wakes up.

The built-in updater requires a successful backup before installing files. This protection starts with updates **initiated by a build containing this feature**. Back up manually before installing this build or replacing files externally. WCS2 also backs up existing WCS2 data before schema migrations. Failed migrations roll back. Snapshots are stored next to the database under `data/`. Plan for temporary copies and keep separate off-host copies to protect against disk loss.

**Restoring replaces all progress, including changes made after confirmation.** Schedule downtime, verify the selected filename, confirm, then restart promptly. Hot reload skips the restore. WCS2 rechecks the staged copy and creates a safety snapshot of the latest database before the switch. With one slot this may replace the original selected snapshot. The staged copy is independent. A pending restore blocks the built-in updater.

If startup reports degraded mode, inspect the log, disk space, permissions and other processes first. A failed restore can be cancelled before another restart. For offline recovery, stop every process using the database. Preserve the entire data directory, including any `-wal`, `-shm`, `-journal` and `.restore-pending` files. Move the original database and all its sidecars and pending copy aside together. Copy a verified standalone backup to the configured `database_file` name with the correct ownership and permissions. Start WCS2, run `wcs_db_check` and check player progress before reopening the server.

## Change Race sidebar

With the Panorama UI 2 dashboard enabled, open `!changerace` or `!cr`. The left column pages through eight filters at a time. The arrows below the race list page through six races at a time. Only nonempty filters appear.

- **All Races** includes every enabled race. The sidebar displays `Standard races` as **Standard** and `Knife races` as **Knife-Only**. These labels group races and do not change weapon restrictions.
- Set `"categories": ["Custom", "Knife races"]` in a race JSON to include it in both groups. Other category names appear as additional filters. The server does not infer Custom from a filename.
- **Already Played** includes the current race and races with an existing progress record, even at level zero. **Not Played** shows the rest.
- **A – H** and **I – Z** sort by race name. Other initials appear under **#**.

## HUD designs

In Panorama UI 2 with the dashboard enabled, open **!settings → HUD → HUD Design**. Each click advances one row and wraps back to Classic. The choice saves automatically. See [HUD designs and troubleshooting](https://github.com/dAn0id/wcs2/wiki/HUD-Designs).

| Design | Layout | Weekly |
| --- | --- | --- |
| Classic | Standard CS2 vitals and separate skills | Below radar by default, beside radar, below score, between buy and armor, or Off |
| Arcane | Gold frame and round health and armor gauges | Beside radar, below radar, beside armor or Off |
| Totem | Horizontal health and armor bars with a 13-segment ammo gauge scaled to magazine capacity | Beside radar, below radar, beside armor or Off |
| Eclipse | Faceted crystals and XP split around the portrait | Beside radar, below radar, beside armor or Off |

In Classic, **Skillbar** cycles through Bottom Right (default), Bottom Center, Bottom Left and Off. Bottom Left shares space with Weekly and may overlap chat while typing. The last panel selected there takes priority and the other returns to its default. Arcane, Eclipse and Totem share a Skillbar switch and save Weekly positions separately. These three designs center the visible effects as a single row, with buffs on the left and debuffs on the right. When the item row disappears, effects move down to fill the gap. Opening the CS2 buy menu hides the WCS panels.

Update Workshop item `3861001356` on the server and clients before enabling the new designs. While alive with the HUD menu open, enabled rows show eight sample shop items and fill unused effect slots with tiles marked Demo. Closing the menu restores the live display.

Set `"default_hud_design": "Arcane"` in `configs/wcs.json` and run `wcs_reload` to change the server default. Names are case-insensitive. Missing or unknown values select Arcane. Players who previously chose Minimal, Vektor, Runes or Orbit follow the server default. A player's explicit choice is stored in SQLite and overrides the server default.

**!settings → HUD → Buffs & Debuffs** shows up to eight buffs and eight debuffs in Panorama UI 2. Classic places them beside the team emblem in two rows of four. If more effects are active, the last slot counts the remaining effects. Speed and gravity show the net change. The green tiles **Fall OFF**, **Steps OFF** and **Recoil OFF** indicate that fall damage, footstep sounds or recoil are disabled. They disappear when the respective buff ends. A clockwise shade tracks the next timed change. Drain on the drop indicates the activation chance of Vampiric Aura, while Leech on the fang indicates the damage fraction healed on a successful proc. The settings preview uses sample values.

<a id="weekly-challenge-390"></a>

## Weekly Challenge

Open `!weekly` or `!challenge` to see the featured race, objectives and reset countdown. While alive on a different race, the tracker shows the featured race and **Paused**. Switch to that race to resume progress. Blue tracks progress, gold marks an available reward and green marks a claimed task. Parentheses show the reward for each task. XP means Race XP, RXP means Rested XP, Bank Lv. means Bank Levels and CP means Challenge Points. Hiding the panel does not affect scoring. Set an optional `hudLabel` of up to 16 characters per task to override its short event name.

Play the featured challenge race during live rounds. Open **Weekly Tasks** to claim a completed objective or **Claim Rewards** to collect all ready rewards. Claim before the reset. The default bonus unlocks at five of six tasks. One free reroll replaces an unfinished objective, clears its progress and keeps its reward. Challenge Points are recorded in History & Streak.

Bot opponents count by default. Scheduled weeks inherit this setting unless they explicitly set `countBots`. In **!wcsadmin → Server Settings → Weekly Challenge**, toggle **Count bot opponents** to save `weekly_count_bots` in `configs/wcs.json`. Both true and false override every week. **Use weekly schedule** restores null. **Redraw Weekly Challenge** requires confirmation and replaces the draw for everyone. Unclaimed progress resets. Paid slots and the paid bonus stay claimed. Players should reopen the menu after a redraw.

Edit [configs/weekly.json](src/WCS2/configs/weekly.json). Run `wcs_reload validate` before `wcs_reload`. The current draw is saved in `data/weekly-active.json` across restarts. Pool edits apply on redraw or rollover. The default reset is Monday at midnight in Europe/Berlin.

- Set `enabled`, `timeZone`, `resetDay`, `seed`, `countBots`, `reroll`, `windowSeconds`, `taskCount` (1–6), `required`, `title` and `bonus`. Empty `races` selects enabled races without team or level restrictions. Otherwise list race keys.
- Give each pool entry a unique `id`, event, goal, label, icon and reward. Keep labels consistent with goals. Use an optional `race` key for specific tasks. Provide distinct general events for every slot plus one spare when rerolls are enabled.
- [weekly-objectives.json](src/WCS2/configs/weekly-objectives.json) extends the pool on upgrade. Entries in `weekly.json` take precedence by ID. Set the additional file to `[]` to use only your original pool.
- The default draw gives the featured race two specific objectives and four general ones. Only the featured race earns progress. Human Alliance can trigger Bash 10 times and use Teleport 5 times. Undead Scourge can drain 750 HP and trigger Suicide Bomber 4 times. A reroll can replace a race objective.
- Use `skill:<skill_key>` with `race` and a short `hudLabel`. Combat skills, abilities and ultimates count once per successful activation, even when several enemies are hit. The draw skips skills missing from the selected race. Spawn passives and shop items do not count.
- The `bomb` objective combines successful plants and defuses. Two of each complete the default goal of four. The `win_alive` objective requires winning and surviving the same round.
- Other events include rounds, wins, survived, kills, damage, headshots, assists, mvp, plants, defuses, knife, grenade, double, triple, quad and leech (requires a race key). Multikills use the configured time window within one life. Leech counts actual HP restored. Rewards can combine xp, rested, bank and points.
- To schedule a special week, set an entry in `overrides` keyed by its local start date. Use exactly `taskCount` compatible, distinct objectives.

```json
{
  "2026-12-21": {
    "race": "undead_scourge",
    "title": "Rise of the Undead",
    "tasks": ["rounds", "kills", "damage", "wins", "leech", "triple"],
    "countBots": true
  }
}
```

## Creating Custom Races

Create or edit races purely in JSON without recompiling — using the bundled offline **Visual HTML Race Editor** (`configs/races/wcs2-race-builder.html`) or hand-edited JSONC files in `configs/races/` with live `wcs_reload` support.

Full guides and references live in the **[WCS2 Wiki](https://github.com/dAn0id/wcs2/wiki)**:

- **[Creating Custom Races](https://github.com/dAn0id/wcs2/wiki/Creating-Custom-Races)** — HTML Race Editor walkthrough, copy-paste race template, triggers, targets, level scaling & placeholders
- **[Skill Primitives Reference](https://github.com/dAn0id/wcs2/wiki/Skill-Primitives-Reference)** — All 64 built-in skill primitives and parameters
- **[Custom Handlers Reference](https://github.com/dAn0id/wcs2/wiki/Custom-Handlers-Reference)** — All 6 reusable multi-state custom handlers

---

## Building from Source

Developer build instructions (`.NET 10.0 SDK`, Linux x64 publish command, and C# project structure) are documented in the Wiki: **[Building from Source](https://github.com/dAn0id/wcs2/wiki/Building-from-Source)**.
