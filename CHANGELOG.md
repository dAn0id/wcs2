# Changelog

All notable changes to **WCS2** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [4.0.12] - 2027-01-02

- **Shop HP limits** — All 21 bundled races now define `total_max_health`. Positive shop HP bonuses respect the recipient's limit, including delayed bonuses. Race skills, regeneration and lifesteal keep their own rules. A player at 175 HP with a 200 HP limit receives 25 HP from a +50 item.
- **Purchases and gifts** — Pure HP items are blocked at the limit before payment. Mixed items can still grant their other benefits.
- **Race Builder** — Set the shop HP ceiling in the wizard or editor. A missing key or zero leaves the limit disabled. The server rejects negative values and warns when clamping values above 500.
- **Admin menus** — Config actions appear once per list. Returning from Reviewed Changes leads back to pending changes. The update button reads **Update WCS2 Now + Reload**.
- **Chat and console** — The default chat tag is `[WCS2]`. Custom prefixes are preserved. Both `wcs_version` and `wcs2_version` display the running version.

## [4.0.11] - 2027-01-02

- **Preview differences** in **`!wcsadmin` → Configs → View Changes** or run `wcs_sync_defaults diff trickster`. The preview distinguishes missing fields from values that only a full replacement would change.
- **Patch Only Missing Config Keys** fills missing fields without resetting custom prices, race settings or comments. Use `wcs_sync_defaults patch all` for settings and pending race and shop files. Skills and shop items are matched by key.
- **Reject** keeps the working file unchanged. Reviewed differences stay out of bulk operations until the file or template changes. Revisit them in **Reviewed Changes** or with `wcs_sync_defaults reviewed`.
- **Admin scripts** should switch from `wcs_sync_defaults all` to `wcs_sync_defaults replace` only if full replacement is intended. Bare `all` now prints a hint and changes nothing.

## [4.0.10] - 2027-01-02

- **Trickster – Decoy Blink** equips an existing decoy or checks that a new one reached the inventory before starting the cooldown. The HUD shows the remaining blink window. Blocked landings and expired attempts give feedback. Reused projectile indices no longer suppress later throws.
- **Trickster – Position Swap** ignores the player about to vacate the destination during the first move. Walls, other players and rollback checks still apply.
- **Race and shop updates** compare each working race file and the whole shop (`configs/items.json`) with the installed defaults before installation and recheck them on load. Unmodified files receive new defaults automatically, with a `.pre-update.bak` backup. Customized files stay in place. Use `wcs_sync_defaults list` to review differences.
- **Race Builder** applies presets to the selected action when several actions share the same type.

**First upgrade from an older version** — Without a saved baseline, WCS2 preserves existing files and records the bundled defaults for future upgrades. The race and shop JSON templates are unchanged from v4.0.9. Keep `configs/.wcs-defaults.json` when upgrading manually.

## [4.0.9] - 2027-01-01

- Added the Workshop Cryomancer model for `cryomancer` only. Terrorists use the red variant and Counter-Terrorists use the blue variant. The stock agent remains available when the files or engine checks fail. Existing race configs with an empty `player_model` retain that choice. The HTML Race Builder limits this model to Cryomancer.
- Added an opt-in local performance profiler for slow WCS2 ticks and SQLite operations. Root admins can toggle it, save settings, inspect the latest 100 spikes and compare timing statistics from `!wcsadmin` in Panorama or classic menus. The profiler uses the existing Workshop UI.

## [4.0.8] - 2027-01-01

- Updated the offline HTML Race Builder with the 600–2,000 unit teleport preset and per-level warnings for fixed runtime limits. Export preserves custom values.
- Added scheduled, verified SQLite snapshots with a six-hour default interval and 28 shared retention slots. Existing retention settings still apply.
- Require a backup before built-in updates, database migrations and confirmed restores. Root admins can verify and stage snapshots for restart through the admin menu or `wcs_db_*` commands.
- Fixed same-second backup rotation and blocked stale player loads and backups after unconfirmed saves. Schema migrations now run in a transaction.

## [4.0.7] - 2027-01-01

### Fixed
- Safe teleports check the full player hull, account for diagonal walls and test more nearby landing spots. During the first second, WCS2 checks for collisions and sustained movement input with no room to move. It tries a short correction before returning the player to a revalidated starting point. Failed landings show a chat message. Recovery actions appear in the server log.
- Arcane, Eclipse and Totem now show the controlled bot’s health, armor, weapon and ammunition after takeover. Spectators do not receive these values.

### Changed
- Human Alliance Teleport now defaults to 600–2,000 units in steps of 200. Cooldowns are unchanged. Existing race files are preserved. After backing up, run `wcs_sync_defaults human_alliance` to replace the whole race with the new defaults, or [merge the range manually](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-4.0#human-alliance-in-v407) to keep custom settings.

## [4.0.6] - 2027-01-01

### Fixed
- Succubus Hunter's Tackle now boosts horizontal speed once at takeoff, even when the server misses the jump event. Jump height stays unchanged.

## [4.0.5] - 2027-01-01

### Changed
- Tracing now reads `defaults/configs/gamedata.json` directly so WCS2 updates refresh the primary signatures. Legacy `configs/gamedata.json` files remain on disk but are ignored. Review any custom patterns and use `configs/gamedata.override.json` for administrator settings.

## [4.0.4] - 2027-01-01

### Added
- WCS2 revalidates native tracing after a CS2 update. Human Alliance uses a physics dash while verification is pending or tracing is unavailable. Normal teleport resumes after successful verification.
- WCS2 creates a commented `configs/gamedata.override.json` when missing. Manual patterns start disabled. Choose `fallback` for automatic discovery first or `override` to try a reviewed manual set first. See the [CS2 update recovery guide](https://github.com/dAn0id/wcs2/wiki/Troubleshooting-Native-Tracing).

### Changed
- Added schema checks for existing SQLite databases, shutdown diagnostics for pending saves, and rate limits on expensive statistics queries.
- Added backups before default sync overwrites, checks for symlinks in update destinations, and tighter configuration and admin ID validation.

### Fixed
- Validate and precache configured models and particles, apply prop models during spawn, and isolate failures in event handlers, commands and timers.
- Spawn weapon/grenade grants are now once per life (Orc HE, Archmage Weapon of the Sorcerer, Pyromancer/Witch Doctor restocks), so switching race or resetting/refunding skills while alive can no longer duplicate them; the Archmage chance attempt is consumed before the roll, so it cannot be re-rolled by cycling races.

## [4.0.3] - 2026-12-30

### Changed
- Panorama UI 2 now opens a category sidebar for `!changerace`, `!cr` and the Change Race dashboard button. Browse six races per page and eight filters per sidebar page. Changing filters returns to the first race page.
- The sidebar reads categories from enabled race JSON files, skips empty groups and includes personal progress and alphabetical filters. Name searches and the separate Categories & Favorites menu remain available.
- Uses the existing 4.0.2 Workshop layout. No new Workshop download or database migration is required.

## [4.0.2] - 2026-12-30

### HUD and Weekly Challenge

- Choose Classic, Arcane, Eclipse or Totem in `!settings` under HUD. Arcane is the default when no supported personal selection or server override is present.
- Arcane uses round health and armor gauges. Eclipse uses faceted crystals and a split XP bar. Totem shows magazine capacity with a segmented gauge.
- The Weekly tracker identifies the challenge race even when progress is paused. Each design remembers its own tracker position.
- Arcane, Eclipse and Totem group buffs and debuffs above the item row and reclaim the space when the row is empty.

### Upgrading

- Update [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients before using the new HUDs.
- Minimal, Vektor, Runes and Orbit have been retired. Players with those selections follow the server default. Set `default_hud_design` in `configs/wcs.json` to override Arcane. Explicit supported player choices take priority.

## [4.0.1] - 2026-12-28

### Witch Doctor

- **Soul Harvest** moves to the ability slot (red skull). **Hex** moves to the ultimate slot (gold mask) and unlocks at race level 8. Learned ranks stay with their skill IDs.
- **Hex** reaches 800–2,000 units. The server now enforces the knife restriction even if a target tries to switch weapons.
- **Toxic Cloud** deals 3–9 damage every 0.5 seconds. The outer detonation ring matches the damage radius at every rank, from 130 to 225 units.
- **Spirit Walk** clears hit slowdown immediately and grants 20–70% movement speed while active. Attacking ends the effect.

### Night Elves

- **Entangling Roots** now has a 20-second cooldown at every rank. Its radius increases from 225 to 600 units and its duration from 1.3 to 2 seconds across eight ranks.

### Restock fix

- One-time and recurring restocks keep your current weapon equipped, including when you hold a knife or the C4.

### Updating an existing server

1. Back up the entire WCS2 plugin folder, including its SQLite database. Run `wcs_update stable` in the server console or install the Linux x64 package from the [latest stable release](https://github.com/dAn0id/wcs2/releases/latest).
2. Existing race configs are preserved. To enable the new balance, merge `witch_doctor.json` and `night_elves.json` from `WCS2/defaults/configs/races/` into `WCS2/configs/races/`. If you use unmodified defaults, copy those two files over their active counterparts.
3. Restart CS2, run `wcs_reload validate` in the server console and reconnect.

[Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) uses the same HUD and particle files as v4.0.0. Players who already have those files need no new download.

## [4.0.0] - 2026-12-28

### Added
- Choose from five Panorama UI 2 HUD designs in `!settings → HUD`. Classic keeps the familiar layout. Minimal, Vektor, Runes and Orbit integrate health, armor, ammo, race progress and skills.
- Preview a full shop row and eight slots each for buffs and debuffs. Live effects stay visible and demo items never enter the inventory.
- Set `default_hud_design` in `configs/wcs.json` for players without a saved selection. The default is Minimal. Player preferences persist in SQLite.

### Upgrade
- Update [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients. Back up the plugin and database before updating. Existing settings are preserved.

## [3.9.1] - 2026-12-28

### Weekly Challenge

- Each of the 21 bundled races now has two objectives in the default six-task draw. Four general goals fill the remaining slots. New options include planting or defusing four bombs in total, assisting 12 kills and surviving eight round wins.
- The tracker shows the featured race and **Paused** when you play another race. Switch back to resume scoring.
- Upgrades add `configs/weekly-objectives.json` alongside your existing schedule. The current draw and progress survive the update. New objectives enter at the next reset. An admin redraw resets unclaimed progress.
- Added regression tests for rotation, rerolls, upgrades, skill activations, the tracker and combined bomb progress.

## [3.9.0] - 2026-12-28

### Upgrade

Update [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients before installing the plugin. Back up the plugin directory and SQLite database. Keep existing configs, restart the server and reconnect. Use Panorama UI 2 with the dashboard enabled for the new HUD settings.

### Added

- Open `!weekly` or `!challenge` to play the featured race, track six objectives, reroll one unfinished task and claim rewards. Five completions unlock the default weekly bonus. The [weekly guide](MANUAL.md#weekly-challenge-390) covers reset times, scheduling and bot scoring.
- Choose Skillbar, Weekly and Buffs & Debuffs under `!settings → HUD`. Each player can cycle through the available positions and Off, with a two-second preview. Grouped effect icons show net modifiers and a radial timer.
- Grant match money to an online player with `wcs_give_money` or the Bank & Money menu in `!wcsadmin`. Grants respect `mp_maxmoney` and log the amount credited.

### Fixed

- Restore persistent movement bonuses after hit slowdown without requiring a weapon switch. Respect active slows and stronger reductions during equipment changes.
- Reset model scale when the game reuses a scaled player pawn.
- Keep weekly tasks and rewards inside the selected panel when changing positions.

## [3.8.0] - 2026-12-27

### Upgrade

Update [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients before installing the plugin. Keep your active configs. The new dashboard opens with Panorama UI 2 and the unchanged stock main page. Set `"dashboard": false` in `configs/ui.json` to keep the previous UI 2 menu flow.

### Added

- Player dashboard with race selection, skill allocation, shop, prestige, profile, level bank and command shortcuts. Race and skill cards show short descriptions.
- Admin dashboard with player tools, XP events, server settings and maintenance actions.
- Personal rank, overall and race leaderboards, and map session statistics with a round-by-round XP chart. Enable the optional `!session` alias with `"sessionAlias": true`.
- [Menu layouts and examples](https://github.com/dAn0id/wcs2/wiki/Menu-Layouts) for server administrators and plugin developers.

### Fixed

- Returning from skill refunds and switching between menu layouts no longer leaves tiles overlapping.
- Back controls use the CS2 navigation translation. The German label reads “Zurück”.

## [3.7.2] - 2026-12-27

- Panorama UI 2 is now the default. Make sure the server and clients have the current [Workshop package](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356).
- At the first valid startup, WCS2 backs up existing UI 1 settings and changes only `uiVersion` to 2. A persistent marker prevents future migrations.
- To return to UI 1 after the migration, set `"uiVersion": 1` in `configs/ui.json` and run `wcs_reload`. See [UI selection](https://github.com/dAn0id/wcs2/blob/v3.7.2/hud/Menus.md#ui-selection) for details.

## [3.7.1] - 2026-12-27

- Show race portraits in the Panorama UI 2 lists for `!changerace`, favorites and `!raceinfo`. Update [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients. UI 1 remains the default.
- All 21 bundled races specify a top-level `icon`. Existing files automatically match by race key. Custom races can use any of the [22 portraits](https://github.com/dAn0id/wcs2/wiki/Icon-Reference#race-portraits) and default to `race_custom`.
- Preview and select race portraits offline in both Race Builder modes. Portraits are independent of skill artwork.

## [3.7.0] - 2026-12-27

- Configure menu pages, translations, button order and navigation in server JSON. Try `!wcsinfo` and check the active configuration with `wcs_ui_status`. Invalid menu definitions keep the previous catalog active.
- UI 1 remains the default. After updating [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) on the server and clients, set `uiVersion` to `2` in `configs/ui.json` for the configurable home screen, layouts and additional icons. Run `wcs_reload validate` before `wcs_reload`.
- Choose from 96 skill motifs in four colors, 44 shop icons and 26 navigation icons. The optional `icon` field in `items.json` controls both shop and equipped-item artwork. Existing prices, effects and inventories are unchanged.
- See the [menu guide](https://github.com/dAn0id/wcs2/blob/v3.7.0/hud/Menus.md) and [illustrated icon reference](https://github.com/dAn0id/wcs2/wiki/Icon-Reference).

## [3.6.12] - 2026-12-27

- Use `!wcsrank` or `!showxp` to see your WCS rank. WCS2 now leaves `!rank` available for statistics plugins.
- Admin XP grants report the amount actually credited. The updater rejects packages whose filename or plugin DLL version disagrees with the release tag.
- Added validity checks before reading player and weapon data in HUD, spectator and combat events.
- The SSH setup doctor flags symlink issues for review and continues checking the installation.
- Expanded automated tests to over 80% line coverage. GitHub Actions now checks CS2 Linux compatibility hourly.
- No Workshop update is required.

## [3.6.11] - 2026-12-26

- Corrected percentages, multipliers and units in the skill upgrade preview. A lifesteal value of 0.15 now displays as 15%, and Longjump and Tackle previews respect the 3.5x cap. Skill balance is unchanged.
- Synced Race Builder icons with the published Workshop artwork.
- Added preview tests for all 72 skill primitives and expanded coverage of skill execution, cooldowns, progression, shop purchases, automatic rebuy and updates. GitHub Actions now reports coverage regressions.
- No Workshop or installer update is required.

## [3.6.10] - 2026-12-26

- Pickpocket now tells both players who stole the money and how much changed hands. Bounty Contract shows the extra cash earned on a kill. Payout rules are unchanged.
- The skill bar now shows only points you can spend on eligible skills. The SP badge disappears when all skills are fully upgraded and reappears after a reset if points are available.
- No Workshop or installer update is required.

## [3.6.9] - 2026-12-26

- Fixed Workshop configuration lookup on AMP and other installations where the engine reports a different game directory. The Workshop admin menu, `wcs_workshop`, config migration and updater now locate the CS2 instance using the installed WCS2 plugin path.
- Missing configuration files and permission errors now have separate diagnostics. A missing file reports the attempted path in the server console.
- No new Workshop package or installer update is required. After updating, run `wcs_workshop` to check the saved and live settings.

## [3.6.8] - 2026-12-26

- Open **!wcsadmin → Workshop Downloads** or run `wcs_workshop` to compare the saved and live values of `mm_addon_mount_download`. This checks the download policy, not the installed Workshop revision.
- `wcs_workshop fix` enables downloads on mount for all add-ons and backs up the config before changing it. It does not reload the map.
- WCS admins, including `@wcs/admin`, can confirm a reload of the current map from the menu or run `wcs_workshop reload CONFIRM`. This ends the current round.
- All SSH installer profiles and Metamod Installer v1.0.5 enable downloads on mount. No new Workshop package is required for v3.6.8. See the [Workshop guide](https://github.com/dAn0id/wcs2/wiki/Workshop-Downloads).

## [3.6.7] - 2026-12-26

- All 72 skill primitives now have distinct icons. The skill bar and skill point menu use red for offense, blue for defense, brown for utility and gold for ultimates. Race authors can override the icon and color independently.
- All 88 skills across the 21 bundled races specify their artwork and colors. The Race Builder offers 80 reusable icons, documents global settings and exports inline comments or strict JSON.
- Refreshed shop and equipped-item artwork. Rune of Wisdom now costs $10,000 by default. Existing $9,000 entries use the new price at runtime.
- Removed the preview update channel from the updater and admin menu. The SSH installer resolves the latest stable Linux ZIP and verifies its GitHub SHA-256 digest.
- Update Workshop item 3861001356 for the new artwork and colors. Existing server configurations are preserved. Compare custom races with the bundled defaults to adopt the explicit icon assignments.

## [3.6.6] - 2026-12-26

- Custom player models now wait at least one second after spawn before switching. WCS2 avoids repeated switches to the same target to reduce client instability during spawn.
- When CS2 reuses a player pawn, WCS2 clears leftover transparency from the previous life if the render color still matches the old effect. Current skills and shop items apply as usual.
- No Workshop update is required.

## [3.6.5] - 2026-12-26

- Player model checks now pass each model path to CS2 during spawn. This avoids calling `SetModel` on a staged probe entity, which could trigger repeated `EF_IN_STAGING_LIST` assertions at map start. Both team variants still require a matching model path and a valid resource handle.
- No Workshop or installer update is required.

## [3.6.4] - 2026-12-26

- Equipped shop items appear as a single row of icons above the skill bar in both HUD positions. Empty inventories and hidden bars hide the row. Update Workshop item 3861001356 on the server and clients.
- Players can switch back to the spawn chat list in `!settings` under **Item HUD**. The server-wide `item_hud_enabled` switch defaults to `true`.
- `shop_max_items` in `wcs.json` defaults to 8 equipped copies per player (1–64). Purchases, gifts, rebuy and auto-buy respect available space. Instant items need no space.

## [3.6.3] - 2026-12-26

- Track the actual levels spent on prestige. Admins can use `wcs_give_prestige` with positive or negative amounts to grant or revoke ranks separately from earned prestige. New configurations default to 60 earned ranks per race. An existing `prestige_max` of 0 remains unlimited.
- Enable multikill XP and team announcements with `multikill_xp` (off by default). Use `map_race_restrictions` to restrict voluntary race changes by map prefix. The longest matching prefix wins.
- Filter `wcs_admin_log` by exact action before applying the result limit. Prevent stale saves from restoring deleted player data.
- Keep mastery rewards paired with their kill thresholds, preserve shop shields across race changes and skill resets, and allow Pickpocket against same-team opponents in FFA.
- Preserve disabled races and player model overrides in the Race Builder. Validate `xp_interval` against the runtime minimum of 10.

**Upgrade:** Back up the plugin and database before updating. WCS2 migrates SQLite to schema 13 on first load. This release uses the existing Workshop package.

## [3.6.2] - 2026-12-25

- Check both team variants of each Workshop model on temporary server entities after map start. Keep default agents for models that fail the check.
- Report all six models in `wcs_hud_status` and distinguish missing downloads, missed precache windows and server-side model failures. WCS2 recommends a map change or restart when appropriate and leaves timing to the admin.
- Recheck missing Workshop assets for up to 90 seconds after map start. This patch uses the existing Workshop package.

## [3.6.1] - 2026-12-25

- Added Barbarian and Archon Sorcerer models to their races and the Race Builder. Existing race configs inherit them unless overridden or disabled with an empty `player_model`.
- Added the white skeleton (nozb1) for Undead Scourge and the Race Builder.
- Added a Workshop player model for Pyromancer (Darnias) and made it selectable in the Race Builder. Existing Pyromancer configurations inherit it unless they specify a model or opt out with an empty `player_model`.
- Added red and blue team materials for all six models, including the Pyromancer helmet, lenses and vest, Metro Cop mask and vest, Fat Guy shorts and sock stripes, and the full skeleton. Existing race files select the team variant automatically.

## [3.6.0] - 2026-12-25

- Added Metro Cop (Kolka) for Human Alliance and Field Medic. Both models are selectable in the Race Builder and verified independently.
- Added the optional Fat Guy player model with first-person arms and weapon holsters. Existing Fat Guy race files use the model automatically. Set `player_model` to an empty string to keep the default agent.
- Added a player model selector to the Race Builder and a server-wide Custom Player Models switch in WCS Admin and `wcs.json`. WCS2 keeps the original agent if the server cannot verify the Workshop assets during map precache.
- Moved unspent skill points to the right of the abbreviated level in the skill bar and centered the count in its badge.

## [3.5.0] - 2026-12-23

- Added an Economy shop category with Bounty Contract ($600, double enemy weapon kill rewards) and Pickpocket ($500, up to $100 every two seconds, capped at $300 per victim per round). Both last until death. Servers with a customized items.json can merge the two entries from the packaged defaults.
- Added 27 illustrated shop icons and a fallback for custom items. Fully owned equipment disappears from the shop until it leaves your inventory. Instant items and partially filled stacks remain available.
- Added 23 particle systems and 12 custom textures to Workshop item 3861001356. Phoenix now spreads fiery wings, Locust Swarm sends scarabs toward the caster, and Time Distortion shows a clock dome. Belly Stomp adds glowing cracks and a layered impact sound.
- Added the cosmetic `skill_fx` action to the advanced Race Builder. Choose from 78 named effects for the caster, attacker or victim.
- Automatic hit, defense and kill skills briefly highlight their own slot when triggered. Rapid hits share one flash per skill to avoid flicker.
- The skill bar now shows unspent points for the active race, highlights newly mastered skills and flashes when the ultimate is ready. It hides during the final match panel and returns after a mid-round revive or a new round for living players.
- Keep Workshop item 3861001356 in `mm_extra_addons`. Restart the server and reconnect to load the updated HUD and particles.

## [3.4.0] - 2026-12-23

- Added Fat Guy, a 40-level tank unlocked at total level 100. Trade speed and jump height for health, armor, regeneration, reactive knockback and fall immunity. Spend $300 on Midnight Snack or use Belly Stomp to scatter nearby enemies.
- Added the reusable `ground_slam` primitive with landing detection, distance-based damage, knockback, camera shake, dust, debris and a spatial impact sound. Update Workshop item 3861001356 and reconnect for the new particles.
- Added a four-step offline Race Builder wizard with validated presets, optional fifth skills and a handoff to the advanced editor. Both editors support Ground Slam.
- Fixed Steady Grip to reset weapon recoil indices and predictable aim punch in addition to the accuracy penalty.
- Corrected the screen shake message and added a root-only `!rifttest shake` self-test.

## [3.3.2] - 2026-12-23

- Added a server-wide chat message when teleport switches from native tracing to Dash-Teleport after failed checks or a configuration reload. Individual retries and empty servers stay silent.

## [3.3.1] - 2026-12-23

- Fixed false Dash-Teleport fallback on join. The native tracer now checks living T and CT players or bots, tries other positions and retries before falling back. Empty servers wait for a spawn. A single stationary player in solid geometry no longer disables tracing.
- Updated `wcs_tracetest` to use a living player or bot and report when none is available.
- Restricted round-win XP to members of the winning T or CT team. Spectators and unassigned players no longer earn win XP on round restarts.

## [3.3.0] - 2026-12-23

- Added shop categories, a Panorama category sidebar and classic submenus. The default shop now has 25 items in seven categories.
- Added Antidote, Fireproof Vest and Rubber Gloves. Each costs $1,500 and reduces its matching skill damage by 30%. Arcane Barrier, Holy Water, Flaming Bullets and Berserker's Ring complete the new lineup.
- Added damage types, armor overrides and four Race Builder primitives: `damage_resistance`, `energy_shield`, `cleanse` and `elemental_weapon`.
- Added skill damage numbers, blue shield feedback and a shield bar above XP. Personal healing numbers start higher in the player's view.
- Added Preserve, Development and Production profiles to the MultiAddonManager installer and improved Workshop retry diagnostics.

**Upgrading:** Keep Workshop item `3861001356` in `mm_extra_addons`. Existing shop and race files are preserved. Back up your customizations, then review `items.json` and the changed races under **!wcsadmin → Compare Default Configs**. Merge custom files manually to retain local edits.

## [3.2.0] - 2026-12-23

- Added an SSH launcher with an optional Python installation, keyboard navigation and a scrollable file review.

- Added 39 Workshop particle systems, world effects for all 20 standard races and new `!rifttest` choices.
- Nearby listeners hear spatial skill cues with a linear fade to zero at 800 units. Personal skill volume and mute preferences still apply.
- Added per-player effect visibility in `!settings`, stored in SQLite schema 12. High is the default.
- Added skill upgrade and ultimate ready highlights, maximum rank borders, animated XP progress, gold critical damage and green healing numbers.
- Spirit Walk marks entry and exit without drawing a trail during stealth.

## [3.1.0] - 2026-12-22

### Added

- Workshop particles and CS2 sound cues for skill effects, including Human Rift, Frost Nova and Vortex. Root admins can use `!rifttest list` to test individual cues.
- Independent ultimate ready and skill sound switches in `!wcsadmin` and `!settings`. Players can follow the server volume or choose 0 to 100% in 10% steps. SQLite schema 11 preserves these preferences.

### Changed

- Existing registrations of Workshop item `3861001356` move from `mm_client_extra_addons` to `mm_extra_addons` for server precaching. Upgrades preserve other IDs and back up changed files. Restart CS2 and reconnect after migration.
- Skill effects follow gameplay timing. Strike, Frost and Heal use quieter audio. The ultimate ready chime works independently of Panorama text alerts.

### Upgrade

Back up WCS2 and SQLite. Run `wcs_update stable` from 3.0.x or 3.1 previews. Both 3.1 channels share the server mount. Workshop moderation can delay particle availability independently of the plugin update.

## [3.0.5] - 2026-12-22

### Changed

The default damage number size increases from 28 to 100. Choose **!wcsadmin > Admin Settings > Damage Number Size** to apply a preset to future hits, including 28 for the previous appearance. The choice is saved server-wide.

For a custom size, set `damage_numbers_size` in `configs/wcs.json` to a number from 1 to 250 and run `wcs_reload`. Missing settings are added automatically on upgrade. Existing valid values are preserved.

## [3.0.4] - 2026-12-22

### Changed

On the first plugin load after a version change, WCS2 automatically adds missing top-level keys from the bundled defaults to `configs/wcs.json`. Existing values and comments stay intact. No admin confirmation is required.

WCS2 creates `wcs.json.bak` before changing the file. If parsing or backup fails, the file is left unchanged and the check runs again on the next plugin load. Use `wcs_sync_defaults patch` for a manual check at any time. This does not merge shop items or race files.

## [3.0.3] - 2026-12-22

### Added

WCS2 now includes floating damage numbers adapted from Tactical-Waiting's DmgNumbers 0.1.2. Only the attacker sees the health damage dealt. Numbers rise for one second in white (1-35), yellow (36-75) or red (76+).

- **Server:** Enabled by default, including existing installations. Use **!wcsadmin > Admin Settings > Damage Numbers** or set `damage_numbers_enabled` in `configs/wcs.json`. The admin switch persists across restarts.
- **Player:** Use **!settings > Damage Numbers** while enabled on the server. Your choice lasts until the plugin reloads or the server restarts.
- **Migration:** Disable the standalone DmgNumbers plugin before enabling the built-in display to avoid duplicate numbers. The effect uses CS2 world text and requires no additional plugin or Workshop update.

## [3.0.2] - 2026-12-22

### Changed

- Rebalanced all 18 default shop prices around a $10,000 cash limit. Tome of Experience costs $3,000, Scroll of Respawn $8,000 and Rune of Wisdom $9,000. Effects and purchase limits are unchanged.
- Existing servers keep their active `configs/items.json`. Back up custom settings and merge the new prices manually, or use `wcs_sync_defaults items.json` to replace the entire item list with the bundled defaults.

## [3.0.1] - 2026-12-22

### Changed

- Renamed the shared Panorama layout and stylesheet to `wcs2_hud.xml` and `wcs2_hud.css` for all races. Workshop item 3861001356 retains the previous assets for servers running 3.0.0.
- Refresh the Workshop add-on before updating the plugin. No configuration or database changes are required.

## [3.0.0] - 2026-12-22

### Upgrade

- Configure MultiAddonManager and Workshop item [3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) before updating. Keep CS2MenuManager for fallback. See the [upgrade guide](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-3.0).
- Back up WCS2 and SQLite first. Run `wcs_update` on 2.1.0 or `wcs_update stable` on 2.1.1 and previews. The automatic migration adds `players.kill_recap_seconds` with a seven-second default. Existing JSON files remain in place.

### Added

- Panorama player and admin menus, clickable skill allocation, refunds and a live skill bar with rank, XP, race prestige and independent ability and ultimate countdowns. The position switch previews the new anchor for 1.5 seconds.
- Custom races use automatic artwork or one of 37 icons from the offline race builder. Up to six slots fit at once. Longer lists rotate every six seconds. Test with `!skillpreview [race_key]`.
- Fading skill, daily quest and kill recap notifications. Players can toggle the recap and choose 3, 5, 7, 10 or 15 seconds. The live HUD replaces passive ultimate-ready notifications.
- Total prestige badges in chat and the scoreboard. The skill bar retains race-specific prestige.

### Changed

- Panorama is the default. Detected layout, rendering and input failures trigger classic fallback. The classic style and WASD confirmation key appear only where applicable. Use the close button or `!wcsclose`. Escape remains under CS2 control.
- The shop stays browsable during warmup while purchases, gifts, rebuys and auto-buy are blocked. Standardized English menu capitalization.

### Fixed

- Extended Magazine preserves spare magazines, reconciles clamped shots and recognizes manual and empty reloads.
- Inspect activation uses the player's Inspect button once per press outside menus. Named audio events and file paths use separate playback routes.
- Clarified the level bonus in kill XP messages and removed duplicate scoreboard brackets.

## [2.1.1] - 2026-12-22 - Stable and Preview Updates

### Added

- Switch channels in the root admin update menu or with `wcs_update preview` and `wcs_update stable`. Explicitly switching back to Stable permits a downgrade. Regular checks and updates follow the installed channel.
- Preview tags publish as GitHub pre-releases and leave the latest stable release in place.

## [2.1.0] - 2026-12-22 — Race Mastery, Daily Quests, Shop Gifting, Opt-In Match Events, Safe Config Patching & Expanded Diagnostics

### Added
- **Per-Race Mastery Tiers (`MasteryTiers`, `SqliteWcsRepository`, `ProgressionService`, `WcsMenuService`):**
  - Track persistent human-vs-human kills per race in SQLite (`schema_version = 9`: `races.mastery_kills`, `races.mastery_tier`) with configurable Bronze / Silver / Gold thresholds (`mastery_kill_thresholds`, default `[100, 500, 2000]`) and one-time Level Bank rewards (`mastery_bank_rewards`, default `[1, 3, 5]`).
  - Displays mastery tier and kill progress in `!myraceinfo` / `!raceinfo` and includes mastery fields in `wcs_export_player`.
- **Opt-In Daily Multi-Objective Quest (`DailyQuestState`, `SqliteWcsRepository`, `WcsPlugin`, `WcsConfig`):**
  - New `daily_quest_xp` setting (default `0` = disabled, clamped `[0, 1000]`) with SQLite persistence (`schema_version = 10`: `players.quest_date`, `players.quest_progress`) tracking 4 daily objectives (5 headshot kills, 1 bomb plant/defuse, 5 assists, 1 knife kill).
  - Adds `!quest` chat command and a 5-second round-start HTML progress toast showing remaining open objectives, paying out strictly once per UTC day without event-multiplier stacking.
- **Opt-In Shop Item Gifting (`ShopGiftHelper`, `ShopGiftTracker`, `ShopService`, `WcsMenuService`, `WcsConfig`):**
  - New `shop_gift_enabled` toggle (default `false`) enabling `!gift` (2-stage CS2MenuManager flow: pick teammate -> pick item) and optional `!gift <teammate> <item>` chat shortcut.
  - Re-validates alive/dead state, affordability, level requirement, and recipient limits at confirmation with zero cash deduction on failure, capped at 1 gift per payer per round.
- **Opt-In Weekly Featured Race (`FeaturedRaceHelper`, `ProgressionService`, `WcsMenuService`, `WcsConfig`):**
  - Deterministically rotates a weekly featured race per ISO-8601 week (`featured_race_enabled` default `false`, `featured_race_xp_factor` default `1.25` clamped `[1.0, 2.0]`, `featured_race_max_required_level` default `60`), highlighted in `!changerace` and spawn summaries with a combined `3.0x` multiplier cap alongside runtime XP events.
- **Opt-In Match & Team XP Events (`MostWantedTracker`, `MvpXpHelper`, `ReviveContractTracker`, `PredictionTracker`, `TeamDiversityBonusHelper`):**
  - **Most-Wanted Bounty:** `bounty_streak_threshold` (default `0` = disabled) and `bounty_xp` (default `50`, clamped `[0, 1000]`) award a map kill-streak bounty on human enemies without event-multiplier stacking and only announce XP actually granted.
  - **Dead/Spectator Round-Winner Predictions:** `prediction_xp` (default `0` = disabled, clamped `[0, 200]`) lets dead players and spectators lock one team prediction per round via `!predict [t|ct]`, `!twin`, or `!ctwin` (with a 6-second delayed hint when the Kill Recap toast is active).
  - **Team Race-Diversity Bonus:** `team_diversity_bonus` (default `false`), `team_diversity_bonus_xp` (default `10`, clamped `[0, 200]`), and `team_diversity_min_races` (default `4`, clamped `[2, 10]`) reward teams fielding diverse races at round end using each player's first spawn race of the round.
  - **Teammate Revive Support Contracts:** `revive_contract_xp` (default `0` = disabled, clamped `[0, 100]`) pays a once-per-round bonus to the reviver when a revived human teammate survives to round end on the same team.
  - **Round MVP XP:** `mvp_xp` (default `0` = disabled, clamped `[0, 200]`) awards bonus XP to the round MVP with warmup guard.
- **Player Info & Session Commands (`MapSessionStats`, `ShopInfoFormatter`, `WcsPlugin`):**
  - **`!wcssession`:** Personal in-memory map-session summary showing human-vs-human kills, deaths, K/D ratio, actual XP awarded, and level-ups on the current map (resets on map change and disconnect).
  - **`!shopinfo <query>`:** Inspect a single shop item's detailed description, cost, duration, buy mode, and limits directly in chat (calling `!shopinfo` without arguments preserves the full list).
- **Safe Config Patching, Log Filtering & Security Hardening (`WcsJsonPatcher`, `FilteringLogger`, `RaceRegistry`, `ConfigTokenPermissions`):**
  - **`wcs_sync_defaults patch`:** Textually appends missing top-level default keys from the bundled `wcs.json` into `configs/wcs.json` while preserving comments, formatting, and existing values across skipped versions, creating a mandatory `wcs.json.bak` backup with pre-/post-write validation and automatic rollback on failure.
  - **Configurable `log_level`:** New `log_level` setting in `wcs.json` (`debug|info|warn|error`, default `"info"`) backed by a thread-safe `FilteringLogger` that updates live on `wcs_reload` while keeping explicit console command replies and startup/reload summaries visible.
  - **Atomic `wcs.json.bak` Backup:** `RaceRegistry.SaveConfig` writes an atomic `wcs.json.bak` snapshot before overwriting a parseable `wcs.json`, preserving Unix file permissions (`0600`) without blocking saves on backup I/O errors.
  - **`github_token` Permission Warning:** Startup and `wcs_reload` warn in the server console/log when `wcs.json` contains a `github_token` and is group- or world-readable (without logging the token value or modifying file permissions).
- **Expanded RCON / Admin Commands (`AdminSetLevelCommand`, `AdminSetBankCommand`, `TopConsoleFormatter`, `ItemListFormatter`, `RaceExport`):**
  - **`wcs_set_level <name|steamid64> <level>`:** Sets an online player's active race level exactly (clamped to race cap, zeroes XP, deterministically trims invested skills to preserve `Unused + sum(Skills) == Level`, triggers `OnSkillsReset` cleanup when trimmed, audited as `set_level`).
  - **`wcs_set_bank <name|steamid64> <levels>`:** Sets an online player's Level Bank balance directly (`0..10000`, audited as `set_bank`).
  - **`wcs_top [limit|race] [limit]`:** Prints the global or per-race leaderboard (`1..50`) to the console/RCON without exposing SteamID64s.
  - **`wcs_list_items`:** Lists loaded shop items in the console alongside skipped invalid item counts.
  - **`wcs_export_race <race_key>` & `wcs_dump_player <name|steamid64>`:** Read-only JSON diagnostics for inspecting loaded race definitions and an online player's live race, skills, and active shop items (with an explicit 64k-char cap error instead of silent truncation).
- **Automated Resilience & Restore Tests (`tests/WCS2.Tests`, 549 tests total):**
  - Added deterministic seeded config mutation tests (`ConfigMutationTests`) verifying malformed `wcs.json`, `items.json`, and `races/*.json` inputs never crash config loading or dry-run validation.
  - Extended `DbBackupTests` with `PRAGMA quick_check`, `players`/`races`/`skills` restore verification, and snapshot immutability checks after post-backup writes.

### Changed & Fixed
- **Consistent `respect_immunity` Across Control Primitives (`SkillHelpers`, `FreezePrimitive`, `PushPrimitive`, `VortexPrimitive`, `AuraPrimitive`):** Standardized ultimate-immunity handling across `freeze`, `push`, `vortex`, and `aura` (defaulting to `true` for active `PlayerUltimate` / `PlayerAbility` triggers and `false` for passive spawns/procs; bundled standard races unchanged).
- **Shop Item Action Failure Refund & Honest Reporting (`SkillExecutionEngine`, `ShopService`):** `ExecuteItemActions` now distinguishes `FullSuccess`, `PartialFailure`, and `TotalFailure`; `TryBuyItem` and `TryGiftItem` automatically refund/roll back on `TotalFailure` and clearly report partial application on `PartialFailure`.
- **Database Backup Flush Guard (`SqliteWcsRepository`):** `FlushAsync` now reports whether queued writes were confirmed flushed (`Task<bool>`); `CreateBackupAsync` aborts without writing an incomplete snapshot or pruning older backups if a flush times out or the repository is disposed.

## [2.0.0] - 2026-12-20 — Milestone Release: Shop Expansion, Player QoL Shortcuts, RCON Admin Suite, Anti-Farm/Comeback XP & Automated Consistency Tests

### Added
- **2 New Shop Items (`configs/items.json`, 18 items total):**
  - **Steady Grip (`steady_grip`, `$5500`):** Activates `no_recoil` for 18 seconds (`PlayerBuy` / `AliveOnly` / `Instant`, 1 per round, excluded from `!rebuy`/Auto-Buy, expires via timer and `ResetTransientState`).
  - **Mirror Shield (`mirror_shield`, `$4500`):** Defensive `PlayerVictim` proc item (`max_count: 1`, 25% chance to reflect 6–12 damage via `reflect_damage`).
- **Player QoL Chat Shortcuts & Leaderboards (`WcsPlugin`, `WcsMenuService`, `ProgressionService`, `SqliteWcsRepository`):**
  - **`!shop <query>` Quick-Buy (`ShopQuickBuyHelper`):** Match shop items directly by key/name (exact > prefix > substring, underscores normalized to spaces) to purchase through `ShopService.TryBuyItem` without opening the menu.
  - **`!bank <amount|all>` & Aligned Level Bank Menu (`BankWithdrawCommand`):** Withdraw a positive number of levels directly or withdraw only up to the open skill points still needed to max every skill on the active race (`!bank all` and `!wcsbank` *Withdraw All Needed*, bounded by race `max_level` and available balance).
  - **`!wcstop <race>` & Own-Rank Footer (`RaceLeaderboardHelper`, `TopPlayersFooter`):** View the Top 10 leaderboard for any active race (ordered by `Prestige DESC, Level DESC, XP DESC`) and display your own rank footer automatically under `!wcstop` when outside the Top 10.
  - **`!myinfo <race>` (`MyInfoFormatter`, `PlayerSession.GetOrPeekRaceProgress`):** Inspect your own level, XP, prestige, unused points, and invested skills on any active race without switching (pure read-only peek that creates no DB entry and shows Lv. 0 for unplayed races).
- **Match Balance & Bot Controls (`WcsConfig`, `ProgressionService`, `TeamStreakTracker`, `BotRaceService`):**
  - **`min_players_for_xp` (default `0`):** Optional minimum connected human player gate for match XP (with a once-per-round notice) to prevent empty-server XP farming while keeping admin grants and skill/item `give_xp` unaffected.
  - **`comeback_xp` (default `0`, clamped `[0, 200]`) & `comeback_after_losses` (default `4`, clamped `>= 2`):** Opt-in comeback XP bonus awarded at most once per round to human players on a losing streak (disabled in FFA, resets on win/draw/warmup/map change, no event-multiplier stacking).
  - **`bot_excluded_races` (`string[]`, default `[]`):** Exclude specific race keys (case-insensitive) from random bot race assignment, with a dry-run warning in `wcs_reload validate` for unknown keys.
- **RCON & Admin Automation Suite (`WcsPlugin`, `SqliteWcsRepository`, `ProgressionService`, `RaceRegistry`):**
  - **`wcs_give_xp <name|steamid64> <amount>`** and **`wcs_give_bank <name|steamid64> <levels>`** (`AdminGrantCommand`): Grant XP (without event multiplier) or bank levels to a uniquely matched online player with audit logging.
  - **`wcs_set_race <name|steamid64> <race_key>`** (`AdminSetRaceCommand`): Force-switch an online player's active race via RCON/console with audit logging.
  - **`wcs_reset_skills <name|steamid64>`** (`AdminResetSkillsCommand`): Immediate admin skill-reset override (ignores `resetskills_next_round`, rejects unloaded sessions, notifies target, audited).
  - **`wcs_list_races`** (`RaceListFormatter`): Unabridged console list of active and `[DISABLED]` races with exact keys, categories, required levels, and skill counts.
  - **`wcs_forget_player <steamid64> [confirm]`** (`ForgetPlayerCommand`, `ForgottenSessionTombstone`): Two-step preview and transactional deletion across `skills`, `races`, and `players` on the single-writer queue, unloading active online sessions with a disconnect tombstone and recording `forget_player` with target SteamID in `admin_log`.
  - **`wcs_export_player <steamid64>`** (`PlayerExport`): Read-only Root-Admin JSON export of a player's stored profile, races, and skills to the console.
- **Database Hardening & Automated Consistency Tests (`tests/WCS2.Tests`, 362 tests total):**
  - Extracted `SqliteWcsRepository.CheckIntegrityAsync` returning all `PRAGMA quick_check` rows and logging a clear `wcs_db_backup` restore hint on errors without hard-blocking startup (`SqliteQuickCheckTests`).
  - Added `LegacySchemaMigrationTests` (full migration fixture from earliest legacy schema through schema v8 + idempotency verification), `BundledWcsJsonKeysTests` (bidirectional reflection parity between `WcsConfig` and `configs/wcs.json`), and `HelpCommandsConsistencyTests` (ensuring every registered `css_*` player command is documented in `WcsMenuService.HelpLines`).

### Changed & Fixed
- **Flat Shop Menu Smart Sorting (`ShopMenuSorter`, `WcsMenuService.OpenShopMenu`):** Keeps `!shop` flat (no submenus) while stably sorting currently buyable items first and owned/round-capped/level-locked/wrong-state (`AliveOnly`/`DeadOnly`)/unaffordable items to the bottom with clear `[OWNED]`, `[LIMIT]`, `[LVL N]`, `[ALIVE]`, `[DEAD]` tags.
- **Admin & Chat Consistency Polish (`WcsMenuService`, `WcsPlugin`, `README.md`):**
  - Updated `!wcsadmin -> Admin Settings` *Ultimate Notifications* to cycle all 3 modes (`INFOBOX -> CHAT -> OFF`), unified audit action naming (`set_race`), standardized quote trimming (`CleanChatQuery`) across `!cr`, `!ri`, `!myinfo`, `!wcstop`, and `!shop`, and synchronized `README.md` permissions, commands, and config keys.

## [1.9.0] - 2026-12-19 — 3 New Standard Races, Extended Magazine, Nemesis Bounty, Favorites, Spectator HUD & Admin/Diagnostic Suite

### Added
- **3 New Standard Races (20 races / 83 skills total):**
  - **Chronomancer (`configs/races/chronomancer.json`):** Time-themed caster (required level 65, 4 skills) built around time-slow, rewind, haste, and temporal control.
  - **Trickster (`configs/races/trickster.json`):** Mobility & deception specialist (required level 75, 4 skills) built around `decoy_teleport`, `shadow_step`, and `swap_position` (with new optional `face_target` parameter on `SwapPositionPrimitive`).
  - **Field Medic (`configs/races/field_medic.json`):** Support/sustain race (required level 50, 4 skills) built around `revive_teammate` and timed regeneration (new optional `duration` parameter on `RegenPrimitive`).
- **Extended Magazine Shop Item (`configs/items.json`, `ShopService`, 16 items total):**
  - Grants `+50%` clip size on primary and secondary weapons persisting across reloads (deducted cleanly from reserve ammo, tracked per weapon handle to prevent weapon-switch exploits).
- **Nemesis Bounty (`NemesisTracker`, `ProgressionService`, `WcsConfig`):**
  - In-memory human-vs-human pair kill-streak tracker (`nemesis_kills`, default `3`; `<= 0` disables) that marks an opponent as your nemesis and awards flat bonus XP (`nemesis_bonus_xp`, default `25`, clamped `[0, 1000]`) on a revenge kill with private chat alerts only to the two players; resets on map change and disconnect.
- **Runtime XP Multiplier Events (`wcs_xp_multiplier`, `XpMultiplierState`, `WcsMenuService`):**
  - New `wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]` command (WCS Admin / Root Admin / console) with optional UTC auto-expiry and quick presets inside `!wcsadmin`.
- **Race Favorites, Recently Played & Unlock Progress (`WcsMenuService`, `SqliteWcsRepository`):**
  - Added Favorites (`Manage Favorites` with `[*]`/`[ ]` toggles) and Recently Played (last 3 races) filters in `!changerace` (persisted in SQLite, `schema_version = 7`), plus `[Req N, you: M]` unlock progress labels on locked races.
- **Single-Skill-Point Refund (`ProgressionService`, `WcsMenuService`):**
  - Added `>> Refund a Skill Point` at the bottom of `!spendskills` opening a submenu for invested skills (`> 0`), respecting `resetskills_next_round` when alive and `PendingSkillReset`, preserving `Unused + sum(Skills) == Level`, and refreshing passive spawn effects via `OnSkillsReset`.
- **Per-Race `enabled` Flag (`RaceDefinition`, `RaceRegistry`, `ConfigValidationReport`):**
  - Added optional `"enabled"` boolean (defaults to `true`) in race JSON files so admins can disable bundled races without deleting files that `EnsureConfigsSeeded` would restore; tracked cleanly as `DisabledRaceCount` in `wcs_reload validate`.
- **HUD & Settings Upgrades (`WcsPlugin`, `WcsMenuService`, `SqliteWcsRepository`, `KillRecapGuard`):**
  - **Spectator Race/Level Info:** Shows the spectated player's race, level, and prestige (default ON, per-player opt-out in `!settings`, SQLite `schema_version = 8`).
  - **Spawn Text Opt-Out:** Added per-player `Spawn Text: ON/OFF` toggle in `!settings` (SQLite `schema_version = 6`).
  - **Kill Recap Skill Damage Share & Deferred Display:** Added WCS skill damage percentage share and last skill source to the Kill Recap toast, and deferred toast display by `0.4s` (with `KillRecapGuard` checking unload, slot/SteamID, `!PawnIsAlive`, menu-free, and round generation) so death-tick messages no longer overwrite it.
- **Admin, Audit & Diagnostics (`WcsPlugin`, `WcsMenuService`, `SqliteWcsRepository`, `WcsStatusFormatter`, `RaceStatsService`):**
  - **`wcs_status`:** Compact console/Root-Admin diagnostic summary (version, races/categories/items, `default_race` check, DB filename & size with safe `unknown` fallback, native tracer state, and loaded/total sessions; excludes secrets and SteamIDs).
  - **`wcs_playerinfo <name|steamid64>`:** Online and offline player progression lookup for WCS Admins and server console.
  - **`wcs_admin_log [n]` & `admin_log` table:** Local SQLite audit log recording admin actions (XP/level/bank grants, race changes, resets, backups, reloads, multiplier changes).
  - **`wcs_race_stats reset|csv`:** Added CSV export and single-writer counter reset modes.
  - **`!wcsadmin` Entries:** Added **`[ROOT] Backup SQLite Database`** (with root re-check and in-flight serialization) and **`Validate Configs (Dry-Run)`**.
  - **Expanded `wcs_reload validate` Warnings:** Warns when `default_race` is missing/disabled, when all races are disabled, or when a race defines both `allowed_weapons` and `restricted_weapons`.

### Changed & Fixed
- **Particle Budget Cap (`EffectsService`):** Capped concurrent managed particle entities (`MaxConcurrentParticles = 64`) to prevent entity pressure during heavy fights.
- **Heal Cap vs. Lowered Race MaxHealth (`CombatService`):** `ResolveHealCap` now respects races with a lowered `max_health` instead of overhealing up to 100 HP.

## [1.8.0] - 2026-12-18 — Witch Doctor, Shop Rebuy & Auto-Buy, Race Stats, DB Backup, Dry-Run Validate & Hardening

### Added
- **Witch Doctor Standard Race (`configs/races/witch_doctor.json`, 17 races / 71 skills total):** Diablo 3 inspired voodoo caster (required level 50, 4 skills at max level 8) built on the `poison_smoke`, `hex_chicken`, `spirit_walk`, and `soul_harvest` primitives: *Toxic Cloud* turns smokes into slowing poison clouds with automatic smoke restock, *Hex* (ability) polymorphs the aimed enemy into a knife-only chicken, *Spirit Walk* procs on being hit as a short escape, and *Soul Harvest* (ultimate) drains nearby enemies for temporary HP and damage per soul.
- **Shop Rebuy & Optional Auto-Buy (`ShopService`, `WcsMenuService`, `WcsPlugin`, `SqliteWcsRepository`):**
  - Added `!rebuy` (`css_rebuy`) to re-purchase the player's last non-instant shop items (preserving stack multiplicity up to `max_count` and ignoring `ItemDuration.Instant` items) with a compact chat summary of bought and skipped items, plus a `>> Rebuy Last Items` quick entry in `!shop` when history is non-empty.
  - Added a per-player **Shop Auto-Buy** toggle in `!shop` (live in-place toggle) and `!settings` (default `false`), persisted in SQLite (`players.shop_auto_buy`, idempotent migration to `schema_version = 5`). When enabled, automatically rebuys after spawn (0.15s delay with live/identity/round guards) and stays silent when nothing is purchased.
- **Online Database Backup (`wcs_db_backup`, `SqliteWcsRepository`, `WcsConfig`):**
  - New console/Root-Admin command creating a consistent timestamped snapshot of the SQLite database next to it (`wcs2.backup-<UTC>.sqlite`) via `VACUUM INTO` after flushing the write queue — no server stop and no inconsistent file copy while WAL is active.
  - Rotation keeps the newest `database_backup_keep` snapshots (new `wcs.json` option, default `5`, min `1`) and only deletes files matching the exact backup naming pattern.
- **Dry-Run Config Validation (`wcs_reload validate`, `ConfigValidationReport`, `RaceRegistry`, `WcsPlugin`):**
  - Extended `wcs_reload` with a side-effect-free `validate` dry-run mode (`RaceRegistry.ValidateConfigDirectory`) that loads `wcs.json`, `gamedata.json`, `races/*.json`, and `items.json` into a disposable registry without seeding files or mutating live state/sessions.
  - Reports skipped/malformed files, duplicate keys, unknown primitives/custom handlers, unrecognized target selectors, and clamped config values with exact file and field paths (summary in player chat + full list in caller/server console). Unknown arguments print usage instead of triggering a live reload.
- **Race Balance Statistics (`RaceStatsService`, `SqliteWcsRepository`, `WcsPlugin`):**
  - New local `race_stats` SQLite table (idempotent migration) tracking picks, kills, and deaths per race for balancing. Counts aggregate in memory and flush in batches through the single-writer queue (60s timer, map end, unload); event handlers never touch SQLite.
  - Semantics: a pick is a human spawn with the race active; kills/deaths count human-vs-human opposing-team kills only (FFA mirrors kill XP). Bots, suicides, world deaths, and team kills are excluded.
  - New `wcs_race_stats` console command (server console / Root Admin) printing a compact picks/kills/deaths/K-D table, most-picked race first.
- **Strict Config & Race-Builder Validation Suite (`tests/WCS2.Tests/StrictConfigValidationTests.cs`, `.github/workflows/ci.yml`):**
  - Added dedicated `Category=ConfigValidation` xUnit tests and CI step validating all bundled configs (`wcs.json`, `gamedata.json`, `items.json`, `races/*.json`) and HTML Race Builder presets against the live skill engine with zero unknown references or silent sanitization.

### Changed
- **Cryomancer Frost Nova Balance (`configs/races/cryomancer.json`):** Ultimate cooldown 15–4s → 18–10s, radius 220–400u → 220–350u, freeze 1.0–2.4s → 1.0–2.0s, and damage 20–55 → 20–45, ending the permastun outlier versus Night Elf Entangling Roots while keeping Frost Nova the stronger level-60 ultimate.
- **Orcish Horde Chain Lightning (`configs/races/orcish_horde.json`):** Switched *Chain lightning* from `aoe_damage` to the dedicated `chain_lightning` primitive with multi-target bounce visuals and level-scaled damage/range/bounces.
- **Cheat Death vs. Skill Damage (`CombatService`, `WcsPlugin`):** Lethal synthetic skill damage (burn/ward/chain-lightning ticks) now runs the `cheat_death` lethal-save phase before killing, respecting the existing per-round limit; normal weapon evasion/absorb remain bypassed for skill damage.
- **Ultimate-Ready Indicator (`WcsPlugin`, `WcsMenuService`, `SkillExecutionEngine`):** Added `"off"` mode alongside `"infobox"` and `"chat"` for `ultimate_notifications` and enabled ultimate-ready audio cues in `"chat"` mode when Ultimate Sounds are active.
- **Runtime & Persistence Hardening (`PlayerStateManager`, `ProgressionService`, `SqliteWcsRepository`, `WcsConfig`):**
  - Added timer owner identity/generation guards so delayed timers never fire on a disconnected or reused player slot.
  - Added configurable `rested_xp_pool_cap` in `wcs.json` (default `5000`, `0` = unlimited) to bound unbounded rested-XP growth without reducing existing pools above cap.
  - Switched hot-path session/effect iterations to safe snapshots and upgraded the SQLite write queue to coalescing bounded pending saves.

### Fixed
- **Update Install Rollback (`UpdateService`):** Installing an update now backs up every existing destination file to a sibling `.bak` before replacing it. If any file fails mid-install, all already-replaced files are rolled back from their backups (newly created files are removed again) instead of leaving a mix of old and new versions; backups are cleaned up on success, and `configs/`/`data/` remain completely untouched.
- **HTML Race Builder Presets (`configs/races/wcs2-race-builder.html`):** Normalized the `archon`, `rewind`, `shadow_step`, and `vortex` recommended presets to `[start, end, decimals]` tuples so interpolated level values export cleanly across any `max_level`.

## [1.7.3] - 2026-12-18 — Armor Primitive, Stoneform Plate & Build Polish

### Added
- **`armor` Skill Primitive & Stoneform Plate Shop Item (`AttributePrimitives`, `SkillExecutionEngine`, `WcsMenuService`, `configs/items.json`, `wcs2-race-builder.html`):**
  - New composable `armor` primitive (64 primitives total): add or set a target's armor with `amount` (level-scaled), `mode` (`add`/`set`), `max_cap`, optional `helmet`, and optional `message`. Armor above the vanilla 100 is kept (engine clamp `250`), so races and items can grant bonus armor pools; positive `add` preserves higher existing armor when a player is already above `max_cap`.
  - Added `armor` buff color (`LightBlue`) and spawn summary tags in `SkillExecutionEngine`, `!spendskills` next-level upgrade previews in `WcsMenuService`, and `CATALOG` entry plus recommended preset parity in the offline HTML Race Editor (`configs/races/wcs2-race-builder.html`).
  - New shop item **Stoneform Plate** ($3500, 15 shop items total): +75 bonus armor (cap 175) and a helmet until death, at the cost of -10% movement speed — a deliberate tank-versus-mobility trade-off.
- **Unit Tests (`tests/WCS2.Tests/CoreAndConfigTests.cs`):**
  - Added 9 new xUnit tests covering `ArmorPrimitive.ResolveArmor` add/set, cap, clamp, and preserve-higher-armor rules (35 tests total).

### Changed
- **Build & Dependency Security (`WCS2.csproj`, `WCS2.Tests.csproj`):**
  - Pinned transitive `MySqlConnector` to `2.6.2` past `GHSA-473q-m89c-ghf8` (fixed in `2.6.1`, pulled in transitively by `CS2MenuManager` `1.0.43`) with runtime assets excluded, eliminating the `NU1902` restore warning.
- **Documentation (`TeleportService`):**
  - Documented the deliberate fail-open degraded mode in `TeleportService` (`GetCrosshairPoint`, `HasLineOfSight`, and `TeleportSafe`) when native Source 2 tracing is unavailable, clarifying why permissive fallbacks keep ultimates functional until tracing is restored via `wcs_reload`.

## [1.7.2] - 2026-12-18 — Silent Native Tracer Self-Test & Automatic Fallback

### Added
- **Silent Once-Per-Map Native Tracer Self-Test (`Source2TraceEngine`, `WcsPlugin`):**
  - Added an automatic, lightweight native tracer self-test (`Source2TraceEngine.VerifyAtOrigin` / `IsProbeResultSane`) scheduled once per map at the first `EventRoundStart` (0.5s delay, probing at an alive player/bot origin or CT/T spawn point when `use_native_trace` is enabled).
  - Validates both `LineDown` (call success, not starting in solid, finite floor fraction, finite `EndPos`, upward floor normal `Z > 0.5`) and `HullClear` (call success, not starting in solid, finite fraction) probe plausibility.
  - On failure, automatically logs a warning, marks native tracing unavailable (`IsAvailable = false`), and falls back cleanly to managed **Dash-Teleport** until `wcs_reload` clears the failure state and re-verifies (while `wcs_tracetest` remains usable for diagnostics and reports `selfTestFailed`).
- **Unit Tests (`tests/WCS2.Tests/CoreAndConfigTests.cs`):**
  - Added 8 new xUnit tests covering `Source2TraceEngine.IsProbeResultSane` valid and invalid probe cases (26 tests total).

## [1.7.1] - 2026-12-17 — Persistent `!wcsadmin` Menu & Submenus

### Changed
- **Persistent WCS Admin Menu & Submenus (`WcsMenuService`):**
  - Removed the 30-second auto-close timeout (`MenuTime = 0`) across `!wcsadmin` and all admin submenus so admin menus stay open until explicitly exited.
  - Kept admin actions open in-place at the current cursor position (`PostSelectAction.Nothing`) for *WCS2 Updates* (*Current Version*, *Status*, and *Check for Updates Now*), *Admin Settings* toggles (updating ON/OFF & mode labels live), *All Online Players* and per-player *Give XP / Give Levels / Take Level / Give Bank Levels / Reset Target Skills* actions, and *Force Change Race* selections.
  - Preserved the `!wcsadmin` cursor position when selecting *Reload WCS Mod* and across *Sync Default Configs* installs (staying in the pending list while diffs remain and returning cleanly to `!wcsadmin` once all defaults are synced).

## [1.7.0] - 2026-12-17 — 3D Visual Effects Upgrade, Security & Stability Hardening, Tests & CI

### Added
- **3D Visual Effects Upgrade (`EffectsService`, `WeaponAndEffectPrimitives`, `CombatPrimitives`, `ControlAndMovementPrimitives`, `AttributePrimitives`, Custom Handlers, `WcsPlugin`, `ProgressionService`, `wcs2-race-builder.html`):**
  - Added 6 server-side composite 3D effects (zero client downloads, zero camera shake or FOV changes): **`DrawHelix`**, expanding/imploding **`DrawShockwave`**, **`DrawJaggedLightning`**, **`DrawCage`**, **`DrawPillar`**, and **`DrawPlayerTrail`**.
  - Integrated the new 3D visuals across Level-Up, Level Bank withdrawals, Prestige, combat/control/movement skills (`chain_lightning`, `aoe_damage`, `aoe_freeze`, `vortex`, `swap_position`, `hex_chicken`, `spirit_walk`, `soul_harvest`, `teleport`, `rewind`, `shadow_step`, `archon`, `respawn`, `revive_teammate`), Serpent Ward, Blood Mage Phoenix, Succubus Skulls, Poison Smoke, and Decoy Teleport.
  - Added backwards-compatible 3D `style` parameters to **`beam`** (`style: "straight"|"lightning"`, `segments`, `jitter`) and **`beam_ring`** (`style: "ring"|"shockwave"|"helix"|"cage"|"pillar"`, `end_radius`, `waves`, `height`, `pillars`, `secondary_color`), with full `CATALOG` support in the offline HTML Race Builder (`configs/races/wcs2-race-builder.html`).
- **Testing, CI & Licensing (`tests/WCS2.Tests`, `.github/workflows/ci.yml`, `.github/workflows/release.yml`, `LICENSE`):**
  - Added the `WCS2.Tests` xUnit test suite covering core progression, config validation, SQLite persistence, and schema v4 migration (18 unit tests).
  - Added Push/PR GitHub Actions CI workflow (`.github/workflows/ci.yml`) running `dotnet build` and `dotnet test` on `.NET 10`.
  - Updated `.github/workflows/release.yml` to run `dotnet test` before publishing and verify all 16 bundled default race JSONs.
  - Added the MIT `LICENSE`.

### Security & Hardening
- **Config, Audio & HTML Race Builder (`configs/wcs.json`, `WcsConfig`, `EffectsService`, `wcs2-race-builder.html`):**
  - Changed default `admin_steam_ids` in `configs/wcs.json` to an empty array `[]` so no external SteamID is pre-authorized out of the box.
  - Enforced a strict sound-event character/format allowlist in `EffectsService` before dispatching client/global sound commands.
  - Hardened the offline HTML Race Builder (`configs/races/wcs2-race-builder.html`) against XSS, prototype pollution (`__proto__`/`constructor`/`prototype` stripping), and malformed/oversized JSONC imports.
- **In-Game Updater (`UpdateService`):**
  - Made `SHA256SUMS.txt` verification mandatory before installing any release archive (aborting if missing or mismatched).
  - Enforced an official GitHub host allowlist for API/asset downloads and added zip-bomb extraction caps (entry count and total extracted byte limits).
- **Native Tracing & Diagnostics (`ElfSymbolResolver`, `Source2TraceEngine`, `WcsPlugin`):**
  - Switched native symbol resolution to all-or-nothing activation so partial symbol sets never invoke native traces.
  - Restricted `wcs_tracetest` to Root Admins (`@css/root` / `admin_steam_ids` / server console / RCON) and made it respect the `use_native_trace` kill-switch.

### Fixed
- **Skill Execution, Combat & Weapons (`SkillExecutionEngine`, `CombatService`, `WeaponService`, `CombatPrimitives`, `ControlAndMovementPrimitives`, `WeaponAndEffectPrimitives`, `ShadowHunterWardHandler`, `SuccubusSkullsHandler`):**
  - Isolated per-action and custom-handler exceptions in `SkillExecutionEngine` so one faulty action cannot break the rest of an event pipeline.
  - Deferred `damage_absorb` mirror reflect damage to avoid re-entrant `OnTakeDamage` mutation and added finite-value (`float.IsFinite`) damage guards.
  - Fixed active skill (`PlayerUltimate` / `PlayerAbility`) chance rolls so configured per-level `chances` are properly evaluated.
  - Cleaned up weapon restriction tracking and enforced allowed/restricted weapon checks inside `GiveWeapon`.
  - Enforced per-round Shadow Hunter Serpent Ward charges and Succubus Incantation usage limits.
  - Re-validated player slot/SteamID/bot identity and liveness in delayed skill actions before execution.
- **Config Validation & Persistence (`WcsConfig`, `RaceDefinition`, `ItemDefinition`, `RaceRegistry`, `ProgressionService`, `SqliteWcsRepository`, `PlayerSession`):**
  - Added centralized config validation and `RaceRegistry.ValidateAgainstEngine` to catch invalid primitives, handlers, and parameters on load and `wcs_reload`.
  - Fixed reconnect/disconnect save recovery, unified `TotalLevel` calculation with SQLite schema v4 migration, and added a resilient native `e_sqlite3` resolver fallback.

## [1.6.0] - 2026-12-12 — Hex Chicken, Spirit Walk, Soul Harvest & Decoy Teleport (63 Built-In Primitives)

### Added
- **4 New Skill Primitives (`ControlAndMovementPrimitives`, `CombatPrimitives`, `WeaponAndEffectPrimitives`, `WcsPlugin`, `PlayerStateManager`, `SkillExecutionEngine`, `WcsMenuService`, 63 Built-In Primitives Total):**
  - **`hex_chicken`**: Polymorphs a target enemy (direct victim on attack triggers or crosshair-aimed enemy within `range` / `aim_cone_degrees` / optional `require_los`) into a chicken (`models/chicken/chicken.vmdl` by default, configurable `model`) for `duration` seconds with optional `knife_only` weapon lock and incoming `damage_amp`, respecting `respect_immunity`, skipping already-hexed targets, and cleanly restoring the real agent model on expiry, death, round reset, or disconnect.
  - **`spirit_walk`**: Phases the caster into a spectral state for `duration` seconds with `speed_multiplier`, translucent `alpha`, tint `color`, GodMode invulnerability, and NoBlock collision, with optional `break_on_attack` early cancellation on weapon fire or attack hits.
  - **`soul_harvest`**: AoE enemy harvest within `radius` (up to `max_stacks` nearest valid non-immune enemies, dealing optional `damage` with `ignore_armor`) granting stack-scaled temporary HP (`hp_per_stack`, clamped `>= 1 HP` on rollback), bonus damage (`damage_bonus_per_stack`), and bonus speed (`speed_bonus_per_stack`) for `duration` seconds; does not consume cooldown if 0 valid enemies are in range.
  - **`decoy_teleport`**: Turns a player's thrown Decoy Grenades (passive on `PlayerSpawn` or timed via `duration` on `PlayerUltimate`/`PlayerAbility`) into safe hull-traced teleports triggered on landing (`trigger_on: "land"` via `EventDecoyStarted`) or detonation (`trigger_on: "detonate"` via `EventDecoyDetonate`), with `max_distance`, optional `remove_decoy`, colored beam VFX (`color`), and optional `sound`.
  - Added `!spendskills` next-level upgrade previews and full `CATALOG`, preset, and randomizer parity in the offline HTML Race Editor (`configs/races/wcs2-race-builder.html`, 63/63 primitives).

## [1.5.0] - 2026-12-12 — Poison Smoke Primitive (59 Built-In Primitives)

### Added
- **New Skill Primitive — `poison_smoke` (`WeaponAndEffectPrimitives`, `WcsPlugin`, `PlayerStateManager`, `SkillExecutionEngine`, `WcsMenuService`, 59 Built-In Primitives Total):**
  - Turns a player's thrown Smoke Grenades (passive on `PlayerSpawn` or timed via `duration` on `PlayerUltimate`/`PlayerAbility`) into tinted toxic clouds using native CS2 volumetric smoke coloring (`CSmokeGrenadeProjectile.SmokeColor`, defaulting to toxic green `"40,220,60"` with configurable RGB `color`).
  - Tracks mid-flight smoke grenades for reliable thrower attribution and binds periodic poison DoT clouds directly to smoke detonation and expiry events (`damage` / `damage_per_tick`, `interval`, `radius`, `ignore_armor`, `can_kill`, `fade`, `slow_amount`, `affect_self`, `hit_allies`, `max_cloud_duration`, and optional `message`).
  - Added `!spendskills` next-level upgrade previews (`dmg/interval (radius)`) and full `CATALOG` + randomizer parity in the offline HTML Race Editor (`configs/races/wcs2-race-builder.html`).

## [1.4.1] - 2026-12-10 — Kill Recap Toast Blinking Fix & 7s Duration

### Fixed
- **Kill Recap HTML Toast (`WcsPlugin`):**
  - Replaced the 8-tick `OnTick` re-emission loop (`TickHtmlToasts`) with a single-shot `PrintToCenterHtml(html, 7)` call when no `CS2MenuManager` menu is open, eliminating the constant Panorama open/flash animation blinking and removing unnecessary per-tick overhead.
  - Extended the native Kill Recap toast display duration from 5 seconds to 7 seconds while ensuring it never overwrites menus opened afterward.

## [1.4.0] - 2026-12-10 — Prestige System, 5 New Shop Items, 6 New Primitives, Spend All & Kill Recap

### Added
- **Prestige System (`!prestige`, `!wcs` -> `Prestige Race`, `ProgressionService`, `WcsMenuService`, `SqliteWcsRepository`, `WcsConfig`):**
  - Allows players with a maxed-out race to reset that race back to Lv. 0 (and clear its invested skills) in exchange for a persistent **`★N` Prestige badge** (displayed in scoreboard clan tags, `!changerace`, `!raceinfo`, `!playerinfo`, and `!wcstop`) and **`+10` Level Bank levels** (`prestige_bank_bonus`, configurable `prestige_max`, no XP multiplier).
  - Preserves each player's `TotalLevel` across prestiges so unlocked higher-tier races are never lost.
  - Added idempotent SQLite schema v3 migration (`races.prestige` column).
- **5 New Shop Items & Per-Round Cap (`configs/items.json`, `ItemDefinition`, `ShopService`, 14 Shop Items Total):**
  - Added optional per-round purchase cap **`max_per_round`** (`0` = unlimited) in `items.json`.
  - **Tome of Experience** (`$5000`, `1x/round`): Instantly grants `+120 XP` via `give_xp`.
  - **Scroll of Respawn** (`$10000`, `1x/round`): Respawns the buyer 2s after death once per round.
  - **Orb of Frost** (`$4500`): 35% chance on hit to slow the enemy by 30% for 2s with an icy screen tint.
  - **Cloak of Shadows** (`$5500`): Grants 40% invisibility until death while preserving any stronger race invisibility.
  - **Helm of Excellence** (`$5000`): Blocks the first headshot taken (`headshot_block` 1 charge).
- **6 New Skill Primitives (58 Total — synced in HTML Race Builder & `!spendskills` Previews):**
  - **`chain_lightning`**: Arcs lightning from the caster to an initial target (victim or crosshair/nearest enemy within `range`) and jumps hop-to-hop across up to `max_jumps` unvisited enemies within `jump_radius`, decaying damage by `damage_decay` per hop with chest-height beams.
  - **`swap_position`**: Exchanges world positions (and optionally view angles via `swap_angles`) with an enemy target using safe hull-traced teleportation and automatic rollback if either destination is blocked.
  - **`attack_speed`**: Boosts weapon fire rate (`multiplier` `1.0–2.5`, permanent or timed `duration`).
  - **`no_recoil`**: Suppresses weapon recoil/aim punch until death/reset or for a timed `duration`.
  - **`give_xp`**: Awards instant race XP (`amount`, optional `reason`) to a connected player.
  - **`headshot_block`**: Grants consumable headshot-block `charges` that negate incoming headshots one by one.
  - Added next-level upgrade previews in `!spendskills` and full `CATALOG` entries + presets in `configs/races/wcs2-race-builder.html`.
- **Spend All Evenly (`!spend all`, `!spendskills` -> `Spend All Evenly`, `WcsPlugin`, `ProgressionService`, `WcsMenuService`):**
  - Distributes all unused skill points round-robin (lowest-level eligible skill first) with a compact chat summary and automatic menu close.
- **Kill Recap HTML Toast (`WcsPlugin`, `WcsConfig`, `CombatService`, `WcsMenuService`, `SqliteWcsRepository`):**
  - Displays a 5-second `PrintToCenterHtml` recap on death showing killer name, weapon/headshot indicator, killer race, level, prestige badge, remaining HP, and WCS bonus damage dealt.
  - Automatically yields to open WASD menus and clears on respawn; configurable globally (`kill_recap_enabled` in `wcs.json`) and per player in `!settings` (`players.kill_recap_enabled`).

## [1.3.7] - 2026-12-10 — Console Updater, Default Config Sync & Code Documentation

### Added
- **Console / RCON / Root-Admin Update Commands (`WcsPlugin`, `UpdateService`, `README.md`):** Added `wcs_update` and `wcs_update_install` console commands (Root Admin `@css/root` / `admin_steam_ids` / server console / RCON) that automatically query GitHub when no fresh update check is cached, then download, SHA256-verify, atomically install the latest release, and trigger hot-reload.
- **Console / RCON / Root-Admin Default Config Sync (`WcsPlugin`, `RaceRegistry`, `README.md`):** Added `wcs_sync_defaults [list|all|<name>]` to list pending `[NEW]`/`[UPDATED]` default configs or install all / individual default races and `items.json` from `defaults/configs/` with path-traversal protection and immediate live reload.

### Changed
- **Extended `sv_tags` Server Discovery (`WcsPlugin`, `README.md`):** Updated `EnsureServerTag()` to register both `wcs` and `wcs2` (plus any custom `server_tag` entries) in `sv_tags` while deduplicating, sanitizing, and preserving existing server tags.
- **Codebase Documentation (`src/WCS2/**/*.cs`):** Added concise English block and section comments across all 35 C# source files to clarify architecture, lifecycle, and service responsibilities.

## [1.3.6] - 2026-12-10 — Additional Short Command Aliases

### Added
- **Short Command Aliases (`WcsPlugin`, `WcsMenuService`, `README.md`):** Added short chat and console aliases `!shop` (`css_shop` -> `!shopmenu`), `!reset` (`css_reset` -> `!resetskills`), and `!ri [name]` (`css_ri` -> `!raceinfo [name]`), and documented them in `!wcshelp` and `README.md`.

## [1.3.5] - 2026-12-10 — Short Commands, Bugfixes & Hot-Path Optimizations

### Added
- **Short Command Aliases (`WcsPlugin`, `README.md`):** Added short chat and console aliases `!bank` (`css_bank`), `!cr [name]` (`css_cr`), and `!spend` (`css_spend`).
- **`burn_dot` Options (`CombatPrimitives`, `wcs2-race-builder.html`):** Added `ignore_burn_immunity` (`false` default) for non-fire DoTs such as poison and `weapon_hint` (`"inferno"` default) for custom killfeed/damage attribution.

### Fixed
- **Spawn, Session & Reset Lifecycle (`WcsPlugin`, `ProgressionService`, `PlayerStateManager`):**
  - Fixed double-spawn behavior on pending race change / skill reset and preserved `RoundProcCounts` across non-disconnect resets.
  - Applied spawn skills after async DB hydration for default-race players and added `_unloaded` guards across async callbacks.
  - Replaced `_quietServices` spawn chat suppression with `SuppressGenericSpawnChat` so spawn summaries stay accurate without losing service state.
  - Fixed stale player captures and added `CancelPlayerTimersBySlot` cleanup across repeating/delayed timers, plus full session cleanup on map change.
  - `!resetskills` now re-applies active spawn passives and shop items cleanly; `wcs_reload` validates active sessions when a race is removed.
- **Combat, Skills & Weapon Restrictions (`SkillExecutionEngine`, `CombatPrimitives`, `ControlAndMovementPrimitives`, `WeaponService`, `WcsPlugin`):**
  - Improved `cheat_death` with post-armor lethality estimation and lethal-save support for skill and shop damage.
  - Fixed Molotov fireball tracking to use `EntityHandle.Raw` and added smoke-extinguish safety checks.
  - Allowed `item_*` gear (e.g. Kevlar/defuser) under `WeaponService` `allowed_weapons` restrictions.
  - Fixed `{amount}` placeholder in Exploding Palm and `{victim}` placeholder in `ShadowStep` / `AimExplosion`.
  - Added FFA guard to `ReviveTeammate`, deduplicated `Vortex` immunity chat messages, and handled immune/GodMode edge cases in `RandomEnemyDrain`.
  - Raised `longjump` and `teleport` level-scaling clamps and fixed `warden.json` poison (`ignore_burn_immunity`) and `archmage_proudmoore.json` (`weapon_m4a1_silencer`).
- **Menus (`WcsMenuService`, `WcsDescriptionWasdMenu`):** Fixed cursor positioning, wrap-around, back-navigation, stale-race references, and menu cache cleanup, and improved `archon` and `cheat_death` next-level previews.

### Performance
- **64Hz Tick & Hot-Path Allocations (`WcsPlugin`, `PlayerStateManager`, `SkillExecutionEngine`):**
  - Replaced `OnTick()` rewind history with a circular `Vector3` buffer for tracked slots only, and cached speed modifiers and service wrappers.
  - Eliminated per-tick/per-hit heap allocations in `OnCheckTransmit`, `OnCanAcquire`, UserMessage 208 footstep filtering, and `SkillExecutionEngine` hit dispatch.
- **Database, Effects & Tracing (`SqliteWcsRepository`, `EffectsService`, `Source2TraceEngine`):**
  - Added incremental dirty-race saves, SQLite busy retry handling, and leak-free `FlushAsync()`.
  - Consolidated `DrawBeamRing` cleanup onto a single timer, switched `Source2TraceEngine` to 32-byte-aligned `stackalloc`, and skipped redundant `libserver.so` rescans on `wcs_reload` when the binary is unchanged.

## [1.3.4] - 2026-12-09 — Reload WCS Mod in Admin Menu

### Added
- **In-Menu Live Reload (`!wcsadmin` -> `Reload WCS Mod`, `WcsMenuService`, `WcsPlugin`):** Added a dedicated **`Reload WCS Mod`** menu item directly in `!wcsadmin` that triggers the same full live reload as `wcs_reload` (`wcs.json`, races, shop items, `gamedata.json`, `CS2MenuManager` config, server tag & timers) and refreshes the admin menu in place.

## [1.3.3] - 2026-12-09 — Barbarian

### Added
- **New Standard Race — Barbarian (`configs/races/barbarian.json`, Req Lvl 40, 16 Standard Races / 67 Skills Total):** Diablo-3-inspired frontline juggernaut with permanent `1.2x` player scale (`player_scale`) & `fall_dmg_immunity` (`spawn_actions`), **Tough as Nails** (`+20–75` bonus HP & `6–20%` damage reduction), **Frenzy** (`PlayerKill` `3.0–6.0s` rampage: `50–100%` infinite ammo, `+12–28%` speed, `+5–15` HP on kill up to `200 HP` cap), **Nerves of Steel** (`PlayerVictim` `cheat_death`: `45–100%` chance once per round to survive fatal damage with `15–45 HP` + `0.8–2.0s` invulnerability), and **Ignore Pain (Ultimate)** (`1.2–2.8s`, `28–16s` cooldown: `100%` weapon-damage evasion, `85%` skill-damage reduction, `+15–30%` fire rate, infinite ammo, `+10–20%` speed, fiery red glow/tint & temporary `1.28x` scale surge). Automatically seeded into `configs/races/` on update.

## [1.3.2] - 2026-12-09 — Cyclone Strike Monk & Archon Sorcerer Balance

### Added
- **New Standard Race — Cyclone Strike Monk (`configs/races/cyclone_strike_monk.json`, Req Lvl 70, 15 Standard Races / 63 Skills Total):** Diablo-3-inspired agile martial artist with flat `+20%` movement speed & `silent_footsteps` (`spawn_actions`), **Exploding Palm** (`PlayerKill` victim-centered `aoe_damage`, `25–65` AoE damage within `220u`), **Dashing Strike** (`air_dash`, `650–950` force, `5.0–2.0s` cooldown), **Blinding Flash** (`PlayerVictim` `14–42%` chance to blind the attacker for `0.9–2.0s` with `6.0–2.5s` internal cooldown), and **Cyclone Strike (Ultimate)** (`vortex` at crosshair pulling all non-immune enemies within `400u` for `0.5–2.0s`, `20–10s` cooldown). Automatically seeded into `configs/races/` on update.
- **Victim-Centered `aoe_damage` (`CombatPrimitives`):** `aoe_damage` now supports `"center": "victim"` (or `"target": "victim"`) so kill/hit AoE detonations originate at the victim's position while excluding the victim from being hit again.

### Changed
- **Archon Sorcerer Balance (`configs/races/archon_sorcerer.json`, `AttributePrimitives`, `PlayerStateManager`):**
  - Archon Sorcerer now spawns with **50 base HP** (`spawn_actions` `health` `mode: "set"` with `update_max_health: true`), making **Energy Armor** (`+10–45 HP`, up to `95 HP`) a meaningful survivability choice.
  - `health` (`mode: "set"`, `update_max_health: true`) now also lowers `pawn.MaxHealth` cleanly so regeneration and lifesteal cannot over-heal past a reduced base HP cap.
  - **Archon Form** `bonus_hp` now scales from **`+10` to `+50` HP** (`[10, 15, 20, 26, 32, 38, 44, 50]`) and is **temporary** (`temporary_bonus_hp: true`, default): added without inflating `MaxHealth` and cleanly subtracted (clamped `>= 1 HP`) when Archon Form expires.
- **Visual HTML Race Editor (`configs/races/wcs2-race-builder.html`):** Synced updated `archon` (`temporary_bonus_hp`, `10–50` temp HP), `health` (`update_max_health`), and `aoe_damage` (`center`) catalog fields.

## [1.3.1] - 2026-12-09 — Archon Sorcerer & Legacy TUI Race Builder EOL

### Added
- **New Standard Race — Archon Sorcerer (`configs/races/archon_sorcerer.json`, Req Lvl 80, 14 Standard Races / 59 Skills Total):** Arcane battle mage with passive `fall_dmg_immunity` (`spawn_actions`), **Arcane Bolts** (`bonus_damage` + purple `beam`), **Energy Armor** (`damage_absorb` 8–22%, `2–8` reflected damage, `+10–45` bonus HP), **Arcane Splash** (`splash_damage` 25–50% within 180u), and **Archon Form (Ultimate)** (`archon`, 4.0–7.5s transformation, 28–16s cooldown). Automatically seeded into `configs/races/` on update.

### Removed
- **Legacy Python TUI Race Builder (`configs/races/wcs2-race-builder.py`):** Retired (End-of-Life) in favor of the actively maintained, zero-dependency offline **Visual HTML Race Editor** (`configs/races/wcs2-race-builder.html`).

## [1.3.0] - 2026-12-09 — Archon Form, 4 New Primitives, Softlanding Boots & Chat/Menu Polish

### Added
- **5 New Built-In Skill Primitives (52 Total — synced in HTML & Python Race Builders):**
  - **`archon`**: Diablo-3-inspired timed power transformation — darkens player model tint (`model_color`), applies a vivid glowing outline (`glow_color` via CS2 `CGlowProperty`), optional scale boost, periodic purple aura rings, optional AoE activation blast, and configurable timed buffs (`damage_multiplier`, `speed_multiplier`, `damage_absorb`, `attack_speed`, `infinite_ammo_chance`, `bonus_hp`) that cleanly revert to exact prior values on expiry, death, or race change.
  - **`fall_dmg_immunity`**: Grants full fall damage immunity until death/round end.
  - **`rewind`**: Records a lightweight 0.25s history ring buffer (up to 12s) per alive player and safely teleports the caster back in time (`seconds`, `restore_health`, `only_higher_health`, `max_health_restore`) with beam/fade FX and cooldown refund if blocked or insufficient history.
  - **`vortex`**: Gravity pull / black hole pulling nearby non-immune enemies toward the crosshair (`mode: "crosshair"`) or caster (`mode: "self"`), supporting both instant pulls and multi-pulse vortices (`duration`, `interval`, `force`, `z_lift`, optional `damage`, ring/distort FX).
  - **`shadow_step`**: Safely teleports behind the aimed enemy within crosshair cone & LOS (`max_distance`, `aim_cone_degrees`, `back_distance`, flank fallbacks against walls) and rotates the caster to face their target's back.
- **New Shop Item — Softlanding Boots (`configs/items.json`, 9 Shop Items Total):** `$1500`, grants fall damage immunity until death via `fall_dmg_immunity`.
- **Buff-Colored 2-Line Spawn Chat Summary (`WcsPlugin`, `SkillExecutionEngine`, `ShopService`):**
  - Consolidates all individual `PlayerSpawn` skill and shop item notifications (including delayed items and double-spawns on team join) into at most two clean, debounced chat lines: `[WCS] Skills: ...` and `[WCS] Items: ...`.
  - Automatically colors each skill and shop item (including `Purchased ...` feedback) according to its buff theme (vitality lime, speed yellow, frost/air light-blue, stealth silver, evasion/arcane purple, fire/lifesteal light-red, gold/orange).

### Changed
- **Persistent `!shopmenu` (`WcsMenuService`):** `!shopmenu` now stays open in-place (`PostSelectAction.Nothing`) after buying an item, live-updating cash balance, `[OWNED]` tags, and affordability, and advancing the cursor to the next buyable item so players can buy multiple items in one session.
- **Smart `!spendskills` Auto-Close (`WcsMenuService`):** Automatically closes `!spendskills` both when the last skill point is spent and when all skills of the current race reach `[MAX]` (or are level-locked).
- **Cleaner Talisman of Evasion Text (`configs/items.json`):** Simplified activation text to `"Talisman of Evasion - {value}% chance to evade incoming attacks."`.

## [1.2.1] - 2026-12-09 — Default Config Sync & Per-Player `!settings`

### Added
- **Root Admin Default Config Sync (`!wcsadmin` -> `[ROOT] Sync Default Configs`, `RaceRegistry`, `WcsMenuService`):**
  - Automatically compares `defaults/configs/items.json` and all `defaults/configs/races/*.json` against the live `configs/` directory (line-ending normalized) and lists only `[NEW]` or `[UPDATED]` files.
  - Lets Root Admins cherry-pick individual default race/shop files (keeping custom races untouched) or install all pending defaults at once (with confirmation), atomically writing with `0644` permissions and reloading races & items live without a server restart.
- **Per-Player `!settings` Command & SQLite Persistence (`WcsPlugin`, `WcsMenuService`, `SqliteWcsRepository`, `SkillExecutionEngine`):**
  - Added `!settings` / `!wcssettings` chat & console commands opening the personal WCS Settings menu (also accessible via `!wcs` -> `Settings`).
  - Added three new per-player SQLite-persisted preferences (with automatic, lossless `ALTER TABLE` schema migration to `schema_version = 2`):
    - **Menu Confirm Key (`F` / `E`):** Lets each player independently choose `F` (Inspect) or `E` (Use) to confirm WASD menus (updating both the actual binding and the menu footer hint, even when `CS2MenuManager/config.toml` has `ForceConfigSettings = true`).
    - **Ultimate Notifications (`DEFAULT` / `INFOBOX` / `CHAT`):** Lets each player override the server default notification mode for ultimate/ability cooldown & ready alerts.
    - **Ultimate Sounds (`ON` / `OFF`):** Lets each player toggle the Zeus ready chime (`taser_charge_ready.vsnd`) and cooldown click sound (`talk.vsnd`).

## [1.2.0] - 2026-12-09 — Cryomancer, New Shop Items, Ultimate Toasts & Menu UX

### Added
- **New Standard Race — Cryomancer (`configs/races/cryomancer.json`, Req Lvl 60, 13 Standard Races Total):** Frost counterpart to Pyromancer with passive `freeze_immunity` (`spawn_actions`), **Chilling Bullets** (multiplicative slow that restores exact personal speed on expiry + ice-blue beam/fade), **Frost Armor** (10–50% damage absorb + 1–5 to 20–30 reflected cold damage), **Permafrost Aura** (AoE slow aura), and **Frost Nova (Ultimate)** (220–400u AoE freeze + 20–55 cold damage, 15–4s cooldown).
- **4 New Shop Items (`configs/items.json`, 8 Shop Items Total):**
  - **Amulet of the Cat** (`$4000`, `silent_footsteps`): Silent footsteps until death via UserMessage 208 footstep soundevent filtering.
  - **Vampire Dagger** (`$4000`, `PlayerAttacker`, 50% chance): Heals 15% of weapon damage dealt (capped at 150 dmg / player `MaxHealth`).
  - **Sock of Feathers** (`$1500`, `gravity` `mode: "multiply"`): Reduces gravity by 50% (stacks cleanly with racial gravity).
  - **Talisman of Evasion** (`$4000`, `evasion` `mode: "add"`): Adds +20% evasion chance (stacks cleanly with racial evasion, capped at 85%).
- **2 New Built-In Skill Primitives (47 Total):**
  - **`freeze_immunity`**: Grants round immunity to `freeze`, `aoe_freeze`, and `aura` (`effect: "freeze"`).
  - **`silent_footsteps`**: Mutes player footstep & movement sounds until death/round end.
  - Both added to the offline HTML Race Editor (`wcs2-race-builder.html`) and Python validator (`wcs2-race-builder.py`), alongside new options (`speed` `mode: "multiply"`, `gravity` `mode: "multiply"`, `evasion` `mode: "add"`, `damage_absorb` `reflect_label`, `aoe_freeze` optional `damage` & custom messages, `vampiric` percentage weapon-only healing).
- **Event-Driven Ultimate / Ability Notifications & Sounds (`SkillExecutionEngine`, `WcsConfig`, `WcsMenuService`):**
  - New config key `"ultimate_notifications": "infobox"` (`"infobox"` or `"chat"`) in `configs/wcs.json`, live-toggleable and atomically saved from `!wcsadmin` -> **Admin Settings**.
  - In `infobox` mode (default), pressing Ultimate/Ability while on cooldown/unavailable displays a clean center toast with remaining time + subtle sound (`sounds/common/talk.vsnd`) instead of chat spam; when the cooldown finishes, a one-shot `"{SkillName} is ready!"` notification + Zeus ready sound (`sounds/weapons/taser/taser_charge_ready.vsnd`) fires.
- **`!wcsadmin` Bulk Grants & 32-Level Bank Support (`WcsMenuService`):**
  - Added **All Online Players** submenu in `!wcsadmin` to grant `+100 XP`, `+1 Level`, `+5 Levels`, `+10 Bank Levels`, or `+32 Bank Levels` to all loaded human players simultaneously.
  - Added **Give +32 Bank Levels** for individual players in `!wcsadmin` (Level Bank only) and **Withdraw 32 level(s)** in `!wcsbank`.
- **Selected-Item Descriptions & Live `Old → New` Next-Level Preview (`WcsDescriptionWasdMenu`, `WcsMenuService`):**
  - `!spendskills` and `!shopmenu` now render a compact single-line description exclusively for the currently highlighted option right above the keybind bar, without expanding the menu height.
  - `!spendskills` additionally shows a live-updating `Lvl X: Old → New` stat preview line for the highlighted skill (automatically computed from `chances`, `cooldowns`, and `level_values` for all built-in and custom races).

### Changed
- **Slow & Gravity Multipliers (`PlayerStateManager`):** Active timed slows are protected against CS2's built-in `m_flVelocityModifier` drift during their duration and restore the victim's exact prior speed (`BaseSpeed + AdditiveSpeed` + remaining buffs) on expiry; added `GravityMultipliers` for multiplicative gravity stacking.
- **Event-Driven Shop Items (`ShopService`, `SkillExecutionEngine`, `ItemDefinition`):** Added `chance` to `ItemDefinition`, executed owned `PlayerAttacker`/`PlayerVictim`/`PlayerKill`/`PlayerDeath` items in `SkillExecutionEngine`, prevented non-spawn/non-buy items from firing on purchase, and re-applied active spawn shop items on immediate race change.
- **Player Scale Replication (`PlayerStateManager`):** Hardened `ApplyScale` (`AcceptInput("SetScale")` + `SkeletonInstance.Scale` + next-frame `m_CBodyComponent` state update); continues to reset to `1.0` on death, spawn, race change, team change, skill reset, and unload.
- **Compact Race & Item Descriptions (`configs/races/*.json`, `configs/items.json`):** Streamlined all 55 skill descriptions and 8 shop item descriptions to ≤ 60 characters for crisp single-line display in `WasdMenu`.

### Fixed
- **HTML Race Editor (`wcs2-race-builder.html`):** Fixed a malformed JSON key token next to `ultimate_immunity` introduced in `v1.1.2`.

## [1.1.2] - 2026-12-09 — SpendSkills Cursor Persistence & Burn Immunity

### Added
- **New `burn_immunity` Skill Primitive (45 Built-In Total):** Grants full round immunity to burn and fire damage — including enemy and self Molotov/Incendiary flames (`DMG_BURN`, `inferno`, `entityflame`, `env_fire`), `burn_dot` skills, `ApplyBurn`, and `aura` (`effect: "burn"`). Added to both the offline HTML Race Editor (`wcs2-race-builder.html`) and legacy Python race builder/validator (`wcs2-race-builder.py`).

### Changed
- **Pyromancer Burn Immunity (`configs/races/pyromancer.json`):** Added `burn_immunity` to Pyromancer's `spawn_actions` so Pyromancer is immune to all burn damage, including its own fire. *(Note: On existing servers, update `configs/races/pyromancer.json` or delete it before `wcs_reload` to re-seed the updated file.)*
- **Persistent `!spendskills` Cursor (`WcsMenuService`):** `WasdMenu` now updates `!spendskills` in-place via `PostSelectAction.Nothing`, keeping the cursor on the selected skill so players can press `F` repeatedly without re-scrolling, automatically advancing to the next upgradable skill when a skill hits `[MAX]`, and remembering the last spent (or first non-maxed) skill when reopening `!spendskills`.

## [1.1.1] - 2026-12-07 — Menu Confirm Key (`F`) & Dash-Teleport Fallback

### Changed
- **WasdMenu Confirm Key (`WcsMenuService`, `WcsPlugin`):** Switched `WasdMenu_SelectKey` from `E` (Use) to `F` (Inspect) so confirming menu items inside spawn buyzones does not open the CS2 buy menu, and guarded the optional `+lookatweapon` ultimate trigger when an active `CS2MenuManager` menu is open.
- **Physics-Based Dash-Teleport Fallback (`TeleportService`):** Replaced the blind 384-unit ray-march managed fallback with a physics-based dash launch (`TeleportManagedFallback`) whenever native tracing is unavailable or disabled via `"use_native_trace": false`, ensuring 100% crash-safe and wall-safe movement after CS2 updates.

## [1.1.0] - 2026-12-06 — Stability, Concurrency & Gameplay Hardening

### Fixed
- **SQLite Persistence & Async Concurrency (`SqliteWcsRepository`, `ProgressionService`, `PlayerSession`):**
  - Clear old per-race rows from `skills` before upserting inside the save transaction so `!resetskills` and admin level removals persist cleanly (prevents skill-point duplication on reconnect).
  - Set `PRAGMA busy_timeout=5000;` before `synchronous=NORMAL` on connection open (moving `PRAGMA journal_mode=WAL;` to one-time initialization), drain pending writes before `LoadPlayerAsync` to prevent stale reads on quick reconnects (`retry`), wrap multi-query loads/rank queries in read transactions, and harden `Dispose()` with `Interlocked` guards and scoped `SqliteConnection.ClearPool(conn)`.
  - Clear temporary placeholder races (`ClearRaces()`) before hydrating returning players from SQLite, guard XP/level/skill/race/bank/shop/settings mutations on `session.IsLoaded`, verify player identity (`SteamID` + session reference) across async callbacks, re-apply the loaded race if a player spawns before DB hydration finishes, and retry once on transient DB load errors.
  - Verify slot/SteamID identity on session lookups, remove stale `_sessionsBySlot` entries when re-indexing, block mid-round re-selection of the already-`[ACTIVE]` race, include `PendingRaceKey` in `TeamLimit` checks, and re-validate team constraints when applying pending races on spawn.
- **Combat, Death & Respawn Reliability (`CombatService`, `WcsPlugin`, `ControlAndMovementPrimitives`, `BloodMagePhoenixHandler`):**
  - Eliminated duplicate `EventPlayerDeath` firing on lethal skill kills by rewriting `CommitSuicide` attribution once in `HookMode.Pre` (preserving scoreboard kills and preventing double Suicide Bomber / Phoenix / Reincarnation triggers).
  - Replaced boolean `IsApplyingSkillDamage` with a re-entrancy depth counter, fixed Spectator/ally handling and accurate hit counts in `DealAreaDamage`, and validated attacker/victim identity across burn/regen timers.
  - Moved `PendingRespawn` tracking into the round-scoped `RoundTracker` so death-time `ResetTransientState` no longer clears it; added `SteamID`/`IsBot`/`Team`/round-ID validation to Reincarnation and Phoenix countdown/respawn timers.
  - Evaluated `cheat_death` in a dedicated post-attacker lethal-save phase (`IsLethalSavePhase`) against final post-absorb + post-bonus damage and broke out of `PlayerVictim` skill loops once `CancelDamage` is set.
- **State, Map Transitions, Reloads & Menus (`PlayerStateManager`, `EffectsService`, `WcsMenuService`, `UpdateService`, `RaceRegistry`):**
  - Reset `_activeBeamCount`, transient player state/disguise props, weapon restrictions, pending skill kills, and round state cleanly across map transitions (`OnMapStart`/`OnMapEnd`), added `OnClientDisconnect` slot cleanup, and guarded all `Server.NextFrame` callbacks against post-`Unload()` execution.
  - Propagated `wcs_reload` config updates to all services (`ProgressionService`, `EffectsService`, `BotRaceService`, `WcsMenuService`, `UpdateService`), restarted the rested-XP timer on reload, kept previous live configs/races/items on parse errors, null-guarded race `categories`, deduplicated duplicate race/item keys, and isolated per-file default config seeding.
  - Separated base vs. timed state for gravity, render color/invisibility, attack speed, and evasion (`Big Bad Voodoo`), tracked timed speed effects per source so overlapping slows/buffs (e.g. Hex + Serpent Ward) compose without cancelling each other, cancelled stale timers across freeze/godmode/jetpack/norecoil/fov, and validated prop creation before hiding the player in `SetPropDisguise`.
  - Verified `(Slot, SteamID, IsBot)` identity in Admin, PlayerInfo, Top 10, and Rank callbacks (plus exception handling on async menu queries), removed duplicate `Withdraw All` bank entries, and hardened `UpdateService` disposal/caching with ref-counted operations and config generations.
- **Teleport, Native Tracing, Weapons & Skills/Handlers (`TeleportService`, `Source2TraceEngine`, `ElfSymbolResolver`, `WeaponService`, `SkillExecutionEngine`, Primitives & Custom Handlers):**
  - Stopped `RespawnPlayer` from force-teleporting into obstructed geometry when `TeleportSafe` fails, added LOS checks for shifted `TeleportSafe` offsets, added `HasLineOfSight` + `UltimateImmunity` support to `aim_explosion`, validated `float.IsFinite` on native trace inputs, fixed `TraceShapeDelegate` `UnmanagedType.I1` return marshaling, aligned `Cs2InteractionLayers` enum bits, and fixed `/proc/self/maps` paths with spaces plus overflow-safe ELF64 header bounds checks.
  - Switched inventory stripping/restriction enforcement to synchronous `RemoveItemByDesignerName`, added slot-targeted `StripSlotWeapons` for `give_weapon`, dropped primary weapons instead of deleting them in `DropWeapon(primaryOnly: true)`, unified knife/bayonet/`item_*` handling, and enforced `Blocked` rules ahead of `RestrictAllExcept`.
  - Fixed round-end regen leaks and per-ally caps/FFA checks in `regen`, over-cap HP reduction in `health`, `totalDamageDealt` accumulation in `aoe_damage`, `duration <= 0` lock & attacker identity in `burn_dot`, `PlayerKill` friendly-fire procs, delayed `PlayerDeath`/multi-action cooldown bypass in `ExecuteActionList`, `EvasionHistory` consumption & survivor recording, `BotRaceService` team constraints & mid-round revival race stability, `ShopService` dead-buyer spawn execution, `ArchmageLiftOffHandler` `MaxHealth` inflation, `ShadowHunterWardHandler` configured `charges` & multiplier slow, `SuccubusSkullsHandler` slow-safe speed tracking & `ctx.Activated`, `DefiladedDestructorHandler` steep-down wall checks, and dynamic race-handler cleanup across custom races.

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
[1.0.0]: https://github.com/dAn0id/wcs2/tree/v1.0.0
