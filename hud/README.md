# WCS2 Panorama HUD and skill allocation (3.0.0-preview.5)

Install MultiAddonManager and add the [Workshop item](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) to `mm_client_extra_addons` in `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`. Preserve existing IDs in a comma-separated list. Apply the same setting to the running server and reconnect. Verify with `meta list`, `mm_client_extra_addons` and `wcs_hud_status`.

Use `!orcpreview` in chat for a 15-second player-only sample with a 12-second cooldown. Live mode shows the four stock Orcish Horde skills while alive. The demo does not grant skills or change progress. Other races have no live bar yet.

Open the Panorama main menu with `!wcs`. The HUD position button switches between bottom right (default) and bottom center for your session. `!wcs classic` opens the previous main menu. All WCS menus use Panorama by default, including admin tools. Use `!settings` or `!wcssettings` to toggle Menu interface and choose your classic style. Settings always use Panorama. The choice is saved per player. Existing unprefixed preferences supply the initial classic style. Admin menus stay open until closed.

Use `!spendskills` or `!spend` for the interactive skill menu. Each +1 button spends one real point. Spend evenly distributes available points. Refund opens the skill refund menu. Close with the top-right button or repeat the command. Player menus release the mouse after 30 seconds of inactivity. If the Workshop files are missing, use `!spendskills classic` to return to the original menu. Restart CS2 after Workshop updates.

Build the ten resources with `./hud/build.ps1 -Cs2 '<CS2 installation folder>'` on Windows with Workshop Tools. Package only the compiled panorama subtree under game/csgo_addons/wcs2_preview into the Workshop VPK. Restart the client after asset updates.

Run `wcs_update stable` to return to Stable. To stop the Workshop download as well, remove only 3861001356 from the live and persistent client addon list.
