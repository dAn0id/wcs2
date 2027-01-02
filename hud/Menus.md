# Server-defined WCS2 menus

The server supplies text, order, navigation and approved actions. CS2 renders precompiled controls.
There is no client scripting, remote image loading or arbitrary console command execution.

Open **!settings → HUD → HUD Design** in Panorama UI 2 with the dashboard enabled. [Compare the five designs](https://github.com/dAn0id/wcs2/wiki/HUD-Designs) and preview effects and shop items while alive. Use `!weekly` to [check objectives and claim rewards](https://github.com/dAn0id/wcs2/wiki/Weekly-Challenge).

See [Menu layouts and mockups](https://github.com/dAn0id/wcs2/wiki/Menu-Layouts) for the WCS2 dashboard, five JSON page layouts and a working configuration.

## Built-in dashboard

Install the matching Workshop assets on servers and clients before enabling the new plugin.
With UI 2 and the bundled, unchanged main page, `!wcs` opens Change Race, Skills and
Shop above Prestige, Player Profile, Level Bank and Settings & Commands. The built-in
screens use English. Custom main pages keep their configured links and translations.
Set `"dashboard": false` in `configs/ui.json` to use the previous UI 2 pages.
Use `!wcsadmin` for the admin hub. The alternate console is under Settings & Commands → Help → Administration.
The classic renderer remains available when Panorama is unavailable.

## Add a page without rebuilding

1. Open `WCS2/configs/menus/player_info.json`. Append this object to the existing `entries` array with a separating comma.

```json
{ "id": "scores", "label": "Scoreboard", "action": "open_menu", "target": "scores", "icon": "stats" }
```

2. Save this file as `WCS2/configs/menus/scores.json`.

```json
{
  "schemaVersion": 1,
  "id": "scores",
  "layout": "list",
  "title": "Scores for {player.name}",
  "entries": [
    { "id": "top", "label": "Top 10", "action": "show_top", "icon": "rank", "color": "gold" },
    { "id": "back", "label": "Back", "action": "back", "icon": "back" }
  ]
}
```

3. Run `wcs_reload validate` in the server console. Correct any errors before using `wcs_reload`. Check `wcs_ui_status` and open `!wcsinfo` → Scoreboard → Back. This example works with the original list layout. Existing UI text translations may override changes to fallback labels.

A successful reload replaces the complete menu catalog and closes open Panorama pages. An invalid catalog leaves the last good definitions active. On first startup with invalid menus WCS2 retains its original menu. Other parts of the existing WCS reload operate independently. Edit active files under `configs`. The plugin seeds missing files from `defaults/configs` and preserves existing JSON. Remove unwanted links from your own menu instead of deleting bundled pages, which are seeded again.

## UI selection

WCS2 has defaulted to UI 2 since 3.7.2. Update the Workshop package on the server and clients before upgrading. At plugin startup, after successful menu validation, WCS2 switches an existing `uiVersion` of 1 to 2 once. It preserves comments and custom settings and saves the original as `configs/ui.json.pre-ui2.bak`. Installations already using UI 2 also receive the `configs/.wcs-ui2-migrated` marker. Keep it when moving an installation.

To use the original layout, set `"uiVersion": 1` in [configs/ui.json](../src/WCS2/configs/ui.json) after migration. Run `wcs_reload validate`, `wcs_reload` and `wcs_ui_status`. This choice survives restarts. To stay on UI 1 before the first startup, create the empty marker file in advance and explicitly set version 1. Neither validation nor reload triggers migration.

Set `main` to a page ID (default `main`), `theme` to classic, ice or ember and `size` to normal, compact or large. The new path is `panorama/layout/custom_game/wcs2_menus_v2.xml`. WCS2 cannot verify client rendering from a Workshop ID or entity. Use `!wcsclose` to release capture. Revert to 1 and reload before rolling back assets. No player data conversion is needed.

## Schema 1

Use UTF-8 JSON. Files may contain comments. Unknown fields and duplicate properties are rejected. Each file has a 64 KiB limit. Use up to 128 pages. IDs and translation keys must match `[a-z][a-z0-9_]{0,47}`. Page IDs must be unique across files. Entry IDs must be unique within their page. Up to eight linked pages are allowed. Use back to return. Cyclic targets are rejected.

| Page field | Meaning |
| --- | --- |
| schemaVersion, id, title, entries | Required. Version 1, ID, fallback title and 1–96 buttons. |
| layout | list by default. home, tiles, detail and confirm use the same six paged slots. confirm takes exactly two entries. |
| titleKey | Optional translation key. |

| Button field | Meaning |
| --- | --- |
| id, label, action | Required. ID, fallback caption and registered handler. |
| target | Required only for open_menu. Must resolve to a page ID. |
| detail, labelKey, detailKey | Optional secondary text and translations. |
| visible, disabled, adminOnly | Defaults are true, false and false. Admin actions always require permission. Existing shop and progression handlers retain their own checks. |
| icon | Optional key from the [icon gallery](menu-icons.html). Unknown valid keys log a warning and show info. |
| color | default, red, blue, brown, gold or green. |
| active, selected, progress | Optional state flags and integer 0–100, rounded down to ten-point steps. Visual options require UI 2. |

Actions are `open_menu`, `back`, `close`, `original_main` (classic WCS menu), `show_rank`, `show_session`, `show_top`, `players`, `shop`, `settings`, `skills`, `my_skills`, `change_race`, `race_info`, `prestige`, `level_bank`, `help` and `admin`. A confirmation page links two actions and never grants extra privileges. New game behavior requires a plugin handler.

Titles and captions accept 80 characters, detail and translation values 160. Expanded text is capped to the destination length. Translation lookup uses the player's two-letter CSS language, then `ui.json` language, then the inline fallback. Define translations as `{"de":{"scores":"Punktestand"}}` under `translations`. Supported placeholders are `{player.name}`, `{player.total}`, `{player.rank}`, `{race.level}`, `{race.xp}`, `{race.points}` and `{server.name}`. Rank is the last result of My Rank in the current session on this map. It displays a dash until fetched. Reopen to refresh.

## Race portraits

WCS2 3.7.1 adds 22 portrait keys to UI 2. Update the Workshop package on the server and clients before enabling UI 2. Set `"icon": "race_warden"` at the top level of a race JSON file, alongside `name`. The Race Builder shows the same choices in the wizard and editor. Skill icons remain independent.

`!changerace`, favorites and the `!raceinfo` list use the portrait. Without an explicit selection the plugin looks up `race_<key>`, so existing standard races need no file changes. Unmatched or unknown portraits use `race_custom`. UI 1 and classic menus keep their text labels. See the [portrait keys](https://github.com/dAn0id/wcs2/wiki/Icon-Reference#race-portraits).

## Shop icons

In an existing item in `configs/items.json`, add `"icon": "coin_purse"` next to its key. Keep the existing key, actions, cost and duration. The [gallery](menu-icons.html) shows the full names. Both `coin_purse` and `shop_coin_purse` select the same artwork. Only shop keys are accepted.

The purchase list and equipped item bar use the same icon. Instant items do not occupy a slot. Omit the field or leave it blank to select artwork by item key. An unknown explicit name produces a validation warning and uses `shop_custom`. UI 1 supports the original 28 icons and substitutes `shop_custom` for newer ones. UI 2 supports all 44 icons with the matching Workshop package.

Run `wcs_reload validate`, then `wcs_reload` and reopen the shop. Equipped items pick up the change on the next HUD refresh. No repurchase is needed.

## Skill colors

All 96 motifs support red, blue, brown and gold independently of the trigger. In race JSON use `"icon": "meteor", "icon_color": "blue"`. Leave icon_color unset for automatic selection. In a menu entry use `"icon": "skill_meteor", "color": "blue"`. Color never changes the trigger or cooldown. Version 1 displays a star for the 16 new motifs. See the [palette preview](skill-palettes.html).

## Asset sources

The [contract](menu-contract.json) maps 80 existing skill keys with the prefix `skill_`, 28 existing shop keys including their `shop_` prefix and ten navigation and status glyphs plus 48 reserve designs in [series 1](reserve-preview.html) and [series 2](reserve-preview-02.html) for future skills, items and menus. The 16 additional skill motifs also work in the version 2 HUD, skill allocation and Race Builder. The 16 additional shop designs also work in the version 2 shop and item bar. Gameplay is unchanged. Existing HUD and Race Builder keys remain unchanged. The SVG sources are in this repository under [panorama/images/custom_game](panorama/images/custom_game) with the repository [MIT license](../LICENSE). The new glyphs use only M, L and Z path commands. No external icon pack was added. Existing packaged model and effect rights are separate. New artwork, geometry and animations require a compatible Workshop build.

See the [local build and acceptance notes](Panorama-Acceptance.md).

## Built-in admin layouts

These layouts are controlled by the plugin and excluded from
the active JSON layout allowlist. The order of rectangles in `preparedLayouts` in
`menu-contract.json` corresponds to zero-based list slots. Coordinates are relative
to the 694 x 426 content area. Apply one window class (`ui_` plus key) at a time.

| Key | Slots | Suggested order |
|---|---:|---|
| admin_hub | 6 | Players, XP event, settings, updates, configs, maintenance |
| admin_console | 6 | Four server rows, players, XP event |
| admin_roster | 6 | Five individual players, separate group action |
| admin_player | 6 | Target, race, XP, bank, reset, deduction |
| admin_grants | 6 | Three XP/level rewards, two bank rewards, cancel |
| admin_event | 6 | Short presets, longer presets, unlimited, reset |
| admin_sync | 6 | Patch menu, validation, three changes, replace review |
| admin_updates | 5 | Status, installed version, available version, check, review |
| admin_settings | 6 | Two featured controls and two columns of settings |
| admin_workshop | 3 | Download status, enable downloads, reload review |
| admin_confirm | 3 | Impact summary, cancel, confirm |
| admin_backup | 4 | SQLite backup, validation, Workshop, plugin reload |

The server checks permission, target identity and confirmations. Run
`python hud/generate-menus.py` and use `build-menus.ps1 -MenusOnly` with an existing
UI 2 baseline to build a local package with only the layout and stylesheet changes.

## Statistics

`!wcsrank` uses three metrics and six detail rows. `!wcstop` shows up to ten
players with bars relative to first place. `!wcstop <race>` preserves prestige,
level and XP ordering and scales levels to the highest level shown.
`!wcssession` shows XP, levels gained, K/D, human kills and deaths and up to
twelve recent rounds including the current round. Round sampling begins on a
non-warmup round start. Map changes and disconnects clear the in-memory history.
Set `"sessionAlias": true` in `configs/ui.json` before plugin startup to also
register `!session` if no other stats plugin owns the command.
