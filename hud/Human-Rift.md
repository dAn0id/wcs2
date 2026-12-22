# WCS2 3.1.0-preview.1

## Human Rift for Human Alliance

The Teleport ultimate now has a contracting blue ring at departure, a cyan wave and rising gold sparks at arrival, and the stock CS2 sound `Player.GhostKnifeSwish` for the caster. No custom audio is bundled. Existing Human Alliance race files with the original safe Teleport work without replacement.

**Preview server setup:** Back up WCS2. In `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`, move [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) from `mm_client_extra_addons` to `mm_extra_addons`. Keep unrelated IDs. The server and clients need the updated item. Install with `wcs_update preview` or the Linux archive, restart the server or reload the map for precaching, then reconnect.

Run `wcs_hud_status` and look for `Human Rift precache requested=True`. This indicates a server request, not verified rendering. The client-only configuration keeps the classic teleport visuals without the new server-side resources. In-game visuals and audio still need testing.

Return to stable with `wcs_update stable`. Stable servers can keep their existing client-only configuration.

## Test with two players

1. Equip Human Alliance, learn Teleport at level 8 or higher and use !ultimate while aiming at a safe surface. A blue ring should contract at the origin. A cyan ring should expand at the destination with rising gold sparks. Only the caster should hear Player.GhostKnifeSwish. Check with a second player. Try failed casts and cooldowns, which must not trigger the rift or its sound. The separate WCS2 cooldown and failure alerts are unchanged.
2. The preset applies to the original human_alliance / teleport safe action even on servers retaining their race JSON. To opt out, set "effect_preset": "classic" and "sound": "" in the action params and run wcs_reload. The push and teleport_dash variants are independent.

## Rebuild

Run `hud/build-rift.ps1 -Cs2 '<CS2 installation folder>'` with Workshop Tools. Preserve all existing Panorama resources, including the legacy layout, and include the three compiled `particles/wcs2/rift*.vpcf_c` files from the addon tree. Keep plugin binaries out of the Workshop package.
