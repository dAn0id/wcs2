[![Watch the official WCS2 gameplay teaser on YouTube](assets/banner.jpg)](https://youtu.be/yRFQyK-6vAw)

<p align="center"><a href="https://youtu.be/yRFQyK-6vAw"><strong>▶ Watch the official gameplay teaser on YouTube</strong></a></p>

# WCS2 for Counter-Strike 2

<table cellpadding="2" cellspacing="0">
  <tr>
    <th scope="row" align="left"><sub>Release</sub></th>
    <td>
      <a href="https://github.com/dAn0id/wcs2/releases/latest"><img height="17" alt="Latest release" src="https://img.shields.io/github/v/release/dAn0id/wcs2"></a>
      <a href="https://github.com/dAn0id/wcs2/releases/latest"><img height="17" alt="Release downloads" src="https://img.shields.io/github/downloads/dAn0id/wcs2/total"></a>
    </td>
  </tr>
  <tr>
    <th scope="row" align="left"><sub>Platform</sub></th>
    <td>
      <img height="17" alt="Platform" src="https://img.shields.io/badge/platform-Linux%20x64-orange">
      <img height="17" alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4">
    </td>
  </tr>
  <tr>
    <th scope="row" align="left"><sub>Tests</sub></th>
    <td>
      <a href="https://github.com/dAn0id/wcs2/actions/workflows/ci.yml"><img height="17" alt="Build and tests" src="https://github.com/dAn0id/wcs2/actions/workflows/ci.yml/badge.svg?branch=main"></a>
      <a href="https://github.com/dAn0id/wcs2/actions/workflows/ci.yml"><img height="17" alt="Passed .NET tests" src="https://raw.githubusercontent.com/dAn0id/wcs2/refs/heads/badges/tests.svg"></a>
      <a href="https://github.com/dAn0id/wcs2/actions/workflows/ci.yml"><img height="17" alt="WCS2 line coverage" src="https://raw.githubusercontent.com/dAn0id/wcs2/refs/heads/badges/coverage.svg"></a>
    </td>
  </tr>
  <tr>
    <th scope="row" align="left"><sub>CS2</sub></th>
    <td>
      <a href="https://github.com/dAn0id/wcs2/actions/workflows/binary.yml"><img height="17" alt="CS2 Compatibility" src="https://raw.githubusercontent.com/dAn0id/wcs2/refs/heads/badges/compatibility.svg"></a>
      <br><sub>3 Linux symbols and 2 CounterStrikeSharp checks.</sub>
      <br><sub>Time shown is the last binary test (UTC).</sub>
    </td>
  </tr>
</table>

Choose a race, earn XP and build your skills across matches. WCS2 brings 21 playable races, a shop, prestige ranks and custom abilities to **Linux x64 CS2 dedicated servers**. Players spend skill points in Panorama and track cooldowns on a live skill bar.

WCS2 began as a CS2 port of [Warcraft:Source](https://github.com/ThaPwned/WCS) by [ThaPwned](https://github.com/ThaPwned). That work inspired the progression system at the heart of WCS2. Today, WCS2 is developed independently on CounterStrikeSharp, with its own skill engine, race builder and Workshop effects.

**[Official website](https://wcs2.org/)** · [Screenshots](SCREENSHOTS.md) · [Latest release](https://github.com/dAn0id/wcs2/releases/latest) · [Changelog](CHANGELOG.md) · [Wiki](https://github.com/dAn0id/wcs2/wiki) · [Race guide](https://github.com/dAn0id/wcs2/wiki/Races)

## Setup

<details open>
<summary><strong>Recommended for new servers — Metamod installer</strong></summary>

**Server console access is required.** You need startup logs, the ability to enter server commands, file access and restart control. A hosting panel works if it allows native plugins and a local executable. In-game chat and the client console cannot perform this setup.

#### Install and activate Metamod

Back up your server. If your host already installed Metamod, run `meta version` in the **server console**. If it reports a current 2.0 build, skip to **Install WCS2**.

1. Stop your CS2 server. On the [official Metamod:Source Dev Builds page](https://www.metamodsource.net/downloads.php?branch=master), select **Linux** under the latest **2.0** build. [Build 1494 for Linux](https://mms.alliedmods.net/mmsdrop/2.0/mmsource-2.0.0-git1494-linux.tar.gz) was current when this guide was updated. If a newer build is listed, use it.
2. Extract the `.tar.gz` archive. Copy the entire `addons` folder into `game/csgo/`, merging any existing folders. Check that these two files are present.

```text
game/csgo/
└── addons/
    └── metamod/
        └── bin/
            └── linuxsteamrt64/
                ├── libserver.so
                └── metamod.2.cs2.so
```

3. Open `game/csgo/gameinfo.gi`. In `SearchPaths`, add `Game csgo/addons/metamod` directly below `Game_LowViolence csgo_lv` and above `Game csgo`. Add it only once. Keep the rest of the file unchanged.

```text
SearchPaths
{
    Game_LowViolence    csgo_lv
    Game                csgo/addons/metamod
    Game                csgo
    Game                core
    Mod                 csgo
    // Remaining entries unchanged
}
```

4. Save the file and start your CS2 server. Run `meta version` and then `meta list` in the **server console**. An empty plugin list is normal on a fresh install. If your CS2 server reports an unknown command, check the two file paths and the order in `SearchPaths` before proceeding.

#### Install WCS2

**Check ownership before setup.** The Linux user running the CS2 server must own `game/csgo/addons/metamod/` and be able to write to it. Check with `ls -ld game/csgo/addons/metamod` after uploading the files. If the owner differs, reset ownership in your hosting panel or ask your host to assign the directory to the game server user.

1. Stop your CS2 server. Extract the [WCS2 Installer ZIP](https://github.com/dAn0id/wcs2-installer/releases/latest/download/wcs2-installer-linux-x64.zip?v=1.0.5) into `game/csgo/`. Merge the `addons` folder. For FTP uploads, set `addons/wcs2_installer/bin/linuxsteamrt64/wcs2-setup` to mode 755.
2. Start the server. On a fresh installation, look for `[WCS2 Setup] WCS2 Installation starts in 10 seconds...` in the server console. The countdown updates once per second. Regular restarts skip it. Keep the server running until setup asks you to restart.
3. **Fully restart CS2 server** and run `wcs_install_status` in the server console. A map change alone cannot load the new plugins.
4. Look for **`[WCS2 Setup] SUCCESS! WCS2 is installed and ready.`** Then join the server and type `!wcs`. If setup cannot confirm readiness, follow its instructions and run `wcs_install_status` again.
5. **Optional full admin access** — Run `wcs_install_admin` in the server console to list authenticated players. For player 1, run `wcs_install_admin 1` and verify the SteamID64. Only then enter `wcs_install_admin 1 CONFIRM`. This grants **both `@wcs/admin` and `@css/root`**, including full CounterStrikeSharp access.
6. After a verified grant the installer removes itself from disk and preserves backups. **Fully restart CS2 server** to unload it and activate the permissions. Rejoin and test `!wcsadmin`.

Both installers enable [Workshop downloads on mount](https://github.com/dAn0id/wcs2/wiki/Workshop-Downloads) for all mounted add-ons.

The installer selects the latest stable WCS2 Linux release and verifies package hashes. CounterStrikeSharp with .NET 10, CS2MenuManager and MultiAddonManager use tested versions. Existing WCS2 installations keep their version. [Requirements, admin access and recovery](https://github.com/dAn0id/wcs2/wiki/Metamod-Installer).

</details>

<details>
<summary><strong>Alternative — SSH installer</strong></summary>

Stop CS2 and automatic restarts. Back up the server. Run the command from any directory as the server owner or root. Choose a detected server by name, game port, owner and path, or enter a path manually. Starting in a server root or its game directory selects it directly.

```sh
(setup=$(curl -fsSL https://raw.githubusercontent.com/dAn0id/wcs2/main/setup.sh) && sh -c "$setup")
```

The SSH wizard fetches the latest stable WCS2 Linux archive and its SHA-256 digest from GitHub. It verifies the download before extraction. Dependencies stay on tested versions. For existing WCS2 installations, use `wcs_update stable`.

Use an interactive terminal such as PuTTY with `curl` and CA certificates installed. The [shell launcher](setup.sh) checks for Python 3.9+ and offers to install it on supported systems. When launched as root, the [wizard](setup.py) asks before switching to the owner of `game/csgo` for all server changes.

1. Keep **Preserve** (default) to enable Workshop downloads on mount while retaining other shared settings, or [choose a profile](https://github.com/dAn0id/wcs2/wiki/SSH-Setup#shared-multiaddonmanager-profiles). Press **Enter** for Recommended to check Metamod, CounterStrikeSharp with .NET 10, CS2MenuManager, MultiAddonManager and WCS2. Use **C** for Custom, then the **arrow keys** and **Space** to select components.
2. Confirm the download. Review the file changes and type **INSTALL** to apply them.
3. Optionally enter your SteamID64 or join and disconnect using your server manager. Verify the ID and choose WCS Admin or CounterStrikeSharp Root with WCS Admin. You can run **Admin setup only** later.
4. Start CS2. Check `meta list`, `css_plugins list` and `wcs_hud_status` in the server console. Join and type `!wcsadmin` if you configured admin access, or `!wcs` to check Panorama.

The wizard registers [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) in `mm_extra_addons` for the server and clients. Players normally receive the HUD, particles and [optional player models](https://github.com/dAn0id/wcs2/wiki/Player-Models) when they connect.

**[HUD designs](https://github.com/dAn0id/wcs2/wiki/HUD-Designs)** · Choose Classic, Arcane, Eclipse or Totem in `!settings → HUD`. Preview a full shop row, buffs and debuffs while you choose. Panorama UI 2 starts with Arcane unless the server sets another `default_hud_design` in `configs/wcs.json`. Your own choice takes priority.

Open `!weekly` for two race-specific goals and four general objectives. All 21 bundled races have their own tasks. A paused tracker shows which race to play. Use `!settings → HUD` to position or hide the skillbar, weekly tracker and status effects. [Weekly Challenge and HUD guide](https://github.com/dAn0id/wcs2/wiki/Weekly-Challenge)

See [Menu layouts and mockups](https://github.com/dAn0id/wcs2/wiki/Menu-Layouts) for the WCS2 dashboard, five JSON page layouts and a working configuration.

**Panorama UI 2** is the default from 3.7.2. Check `wcs_ui_status` after upgrading. Existing UI 1 settings migrate once. See [UI selection and fallback](hud/Menus.md#ui-selection).

[SSH setup and recovery](https://github.com/dAn0id/wcs2/wiki/SSH-Setup) · [Manual installation and admin permissions](MANUAL.md) · [Panorama setup](hud/README.md)

</details>

<details>
<summary><strong>Alternative — manual installation</strong></summary>

Use the [manual server guide](MANUAL.md) if the host blocks helper processes or you want to manage each dependency separately.

</details>

<details>
<summary><strong>After a CS2 update (native tracing / manual gamedata)</strong></summary>

WCS2 identifies the loaded `libserver.so` by build-id/SHA-256, but a new build alone never forces degraded mode and needs no admin approval: an unknown build (typically right after a CS2 update) triggers revalidation — dynamic rediscovery and/or the shipped signatures must resolve all three trace targets uniquely, pass bounds/segment/consensus checks, and pass a diagnostic probe at known geometry before gameplay traces run; until then Human Alliance teleport uses the physics dash automatically, then normal teleport resumes on its own. Finding the expected addresses alone cannot establish ABI compatibility; MANUAL.md documents exactly which checks establish which confidence and the residual risk. Admins can always go manual without waiting for a WCS2 update: create `configs/gamedata.override.json` with your own `linux_signatures` (patterns + RIP metadata only, no numeric addresses); it is signatures-only, revalidated against every changed module, and never overwritten by updates or defaults sync. An invalid override keeps tracing degraded instead of falling back silently. Full procedure, example file, and upgrade path: [MANUAL.md](MANUAL.md#after-a-cs2-update-going-manual-with-gamedataoverridejson).

</details>

<details>
<summary><strong>Updating an existing server</strong></summary>

Back up the complete WCS2 directory, including SQLite. Run `wcs_update stable` in the server console, restart CS2 and reconnect. Read the [upgrade guide](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-3.0) before upgrading from 2.x.

</details>

<details open>
<summary><strong>In the game</strong></summary>

<p align="center">
  <a href="SCREENSHOTS.md#gameplay"><img src="assets/screenshots/previews/teleport.webp" width="32%" alt="Teleport particles on Dust II"></a>
  <a href="SCREENSHOTS.md#player-menus"><img src="assets/screenshots/previews/spend-skills.webp" width="32%" alt="Human Alliance skill upgrades"></a>
  <a href="SCREENSHOTS.md#gameplay"><img src="assets/screenshots/previews/spiked-carapace.webp" width="32%" alt="Spiked Carapace reflecting damage"></a>
</p>

[View all 13 screenshots](SCREENSHOTS.md)

| Command | What it opens |
| --- | --- |
| `!wcs` | Main menu and race selection |
| `!wcsinfo` | [Configurable player information](hud/Menus.md) and statistics |
| `!spendskills` | Skill descriptions, ranks and upgrades |
| `!shop` | [Shop items](https://github.com/dAn0id/wcs2/wiki/Shop-Items) and [icon reference](https://github.com/dAn0id/wcs2/wiki/Icon-Reference) |
| `!settings` | HUD design and position, notifications, [effects and sound](hud/Skill-Effects.md) |
| `!wcsadmin` | Administration and updates for authorized admins |

</details>

<details>
<summary><strong>Server customization</strong></summary>

[Configure WCS2](https://github.com/dAn0id/wcs2/wiki/Configuration-Guide) · [Create races](https://github.com/dAn0id/wcs2/wiki/Creating-Custom-Races) · [Command reference](MANUAL.md#6-in-game-commands--keybinds) · [Build from source](https://github.com/dAn0id/wcs2/wiki/Building-from-Source)

The Race Builder lets you choose the default CS2 agent, Fat Guy, Metro Cop (Kolka), Pyromancer (Darnias), or Undead Scourge (nozb1). Custom models use red team materials for Terrorists and blue for Counter-Terrorists. The plugin selects the variant automatically and keeps the default agent if either team variant is missing on the server. Human Alliance and Field Medic use Metro Cop by default. Set `player_model` to an empty string in a race file to keep the default agent. To disable custom models for everyone, turn off **Custom Player Models** in `!wcsadmin` or set `custom_player_models_enabled` to `false` in `wcs.json`. After updating the Workshop files, change maps and check `wcs_hud_status` for model readiness. The server verifies its own files only. Players with stale Workshop caches may still see an older model.

</details>

<details>
<summary><strong>Community server listing</strong></summary>

Want players to find your server on [wcs2.org](https://wcs2.org/)? Leave `"telemetry_enabled": true` in `configs/wcs.json`. **Telemetry is on by default** and lets eligible servers appear in the public community server list.

To opt out of public listing and statistics reporting, set `"telemetry_enabled": false` and run `wcs_reload`. [Listing requirements and troubleshooting](https://github.com/dAn0id/wcs2/wiki/Configuration-Guide#community-server-listing)

</details>

[MIT License](LICENSE)
