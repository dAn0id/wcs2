# WCS2 Panorama HUD and skill allocation

[Configure server-defined menus](Menus.md) · [Icon gallery](menu-icons.html)

[See the Panorama menus](../SCREENSHOTS.md#player-menus)

**Skill effects** See [Human Rift](Human-Rift.md) for Workshop setup and particle testing. The server mount supplies both the HUD and particle assets.

Install [MultiAddonManager](https://github.com/Source2ZE/MultiAddonManager/releases) and add the [Workshop item](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) to `mm_extra_addons` and remove it from `mm_client_extra_addons` in `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`. See [configuration examples for new and existing servers](../MANUAL.md#configure-multiaddonmanager). Apply the same setting to the running server and reconnect. Verify with `meta list`, `mm_client_extra_addons`, `mm_extra_addons` and `wcs_hud_status`.

The equipped item row shares the skill bar’s position and visibility. See [equipped shop items](../MANUAL.md#equipped-shop-items) for server limits and player preferences.

All active races now use their configured skills in order. Up to six slots fit on one bar. Longer lists rotate every six seconds. Unknown skills use their configured name and an icon based on the action or trigger. No extra Workshop upload is needed for custom races. Use `!skillpreview [race_key]` for a 15-second sample without changing progression, or `!orcpreview` for Orcish Horde. The sample uses illustrative ranks and simulated ability and ultimate timers. Live play uses actual ranks and cooldowns.

Open the Panorama main menu with `!wcs`. The HUD position button switches between bottom right (default) and bottom center for your session. Each click previews the new position for 1.5 seconds. The bar shows active race prestige and level. The scoreboard and chat show total prestige across races. All WCS menus use Panorama by default, including settings and admin tools. Only classic settings show the saved fallback style. Old interface preferences no longer override Panorama.

If the server detects a menu layout, rendering or input capture failure, WCS2 falls back to classic menus for that player until reconnect or map change. If the click listener cannot register, classic menus are used until plugin reload. Inactivity never switches the interface. Missing or broken client assets can go undetected when the server layout and cursor remain valid.

Use `!spendskills` or `!spend` for the interactive skill menu. Each +1 button spends one real point. Spend evenly distributes available points. Refund opens the skill refund menu. Close with the top-right button or `!wcsclose`. Escape opens the native CS2 menu. Player menus release the mouse after 30 seconds of inactivity. Restart CS2 after Workshop updates.

The shared skill bar and notifications use `wcs2_hud.xml` and `wcs2_hud.css` from 3.0.1 onward. Keep the two compiled legacy resources from the 3.0.0 Workshop package when publishing updates for older servers.

Build the Panorama resources with `./hud/build.ps1 -Cs2 '<CS2 installation folder>'` on Windows with Workshop Tools. Package only the compiled panorama subtree under game/csgo_addons/wcs2_preview into the Workshop VPK. Restart the client after asset updates.

See the [upgrade guide](https://github.com/dAn0id/wcs2/wiki/Upgrading-to-3.0) before switching from a preview with `wcs_update stable`. To stop the Workshop download as well, remove only 3861001356 from the live and persistent client addon list.

Panorama notifications fade out automatically. In `!settings`, toggle Kill Recap and select 3, 5, 7 (default), 10 or 15 seconds. The recap closes on respawn. Skills and daily quests use a separate notification panel. The live skill HUD replaces the passive ultimate-ready alert. Update Workshop item 3861001356 and restart CS2 to load the new panels.

In the offline race builder, expand Skill Icon to select artwork for the skill bar and skill allocation menu. Automatic omits the optional `icon` field. A manual selection such as `"icon": "flame"` overrides the artwork only. Unknown keys fall back to automatic selection. Both abilities and ultimates display independent cooldowns in the live HUD and sample countdowns in the preview.
