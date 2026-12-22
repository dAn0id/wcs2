# WCS2 Panorama HUD and skill allocation (3.0.0-preview.19)

Install MultiAddonManager and add the [Workshop item](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) to `mm_client_extra_addons` in `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`. Preserve existing IDs in a comma-separated list. Apply the same setting to the running server and reconnect. Verify with `meta list`, `mm_client_extra_addons` and `wcs_hud_status`.

All active races now use their configured skills in order. Up to six slots fit on one bar. Longer lists rotate every six seconds. Unknown skills use their configured name and an icon based on the action or trigger. No extra Workshop upload is needed for custom races. Use `!skillpreview [race_key]` for a 15-second sample without changing progression, or `!orcpreview` for Orcish Horde. The sample uses illustrative ranks and a simulated ultimate timer. Live play uses actual ranks and cooldowns.

Open the Panorama main menu with `!wcs`. The HUD position button switches between bottom right (default) and bottom center for your session. All WCS menus use Panorama by default, including settings and admin tools. Only classic settings show the saved fallback style. Old interface preferences no longer override Panorama.

If the server detects a menu layout, rendering or input capture failure, WCS2 falls back to classic menus for that player until reconnect or map change. If the click listener cannot register, classic menus are used until plugin reload. Inactivity never switches the interface. Missing or broken client assets can go undetected when the server layout and cursor remain valid.

Use `!spendskills` or `!spend` for the interactive skill menu. Each +1 button spends one real point. Spend evenly distributes available points. Refund opens the skill refund menu. Close with the top-right button or repeat the command. Player menus release the mouse after 30 seconds of inactivity. Restart CS2 after Workshop updates.

Build the Panorama resources with `./hud/build.ps1 -Cs2 '<CS2 installation folder>'` on Windows with Workshop Tools. Package only the compiled panorama subtree under game/csgo_addons/wcs2_preview into the Workshop VPK. Restart the client after asset updates.

Run `wcs_update stable` to return to Stable. To stop the Workshop download as well, remove only 3861001356 from the live and persistent client addon list.

Panorama notifications fade out automatically. In `!settings`, toggle Kill Recap and select 3, 5, 7 (default), 10 or 15 seconds. The recap closes on respawn. Skills and daily quests use a separate notification panel. The live skill HUD replaces the passive ultimate-ready alert. Update Workshop item 3861001356 and restart CS2 to load the new panels.

In the offline race builder, expand Skill Icon to select artwork for the skill bar and skill allocation menu. Automatic omits the optional `icon` field. A manual selection such as `"icon": "flame"` overrides the artwork only. Unknown keys fall back to automatic selection. Both abilities and ultimates display independent cooldowns in the live HUD and sample countdowns in the preview.
