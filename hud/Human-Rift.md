# WCS2 3.1.0-preview.1

## Human Rift for Human Alliance

The Teleport ultimate now has a contracting blue ring at departure, a cyan wave and rising gold sparks at arrival, and the stock CS2 sound `Player.GhostKnifeSwish` for the caster. No custom audio is bundled. Existing Human Alliance race files with the original safe Teleport work without replacement.

**Preview server setup:** Back up WCS2. In `game/csgo/cfg/multiaddonmanager/multiaddonmanager.cfg`, move [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) from `mm_client_extra_addons` to `mm_extra_addons`. Keep unrelated IDs. The server and clients need the updated item. Install with `wcs_update preview` or the Linux archive, restart the server or reload the map for precaching, then reconnect.

Run `wcs_hud_status` and look for `Human Rift precache requested=True`. This indicates a server request, not verified rendering. The client-only configuration keeps the classic teleport visuals without the new server-side resources. In-game visuals and audio still need testing.

Return to stable with `wcs_update stable`. Stable servers can keep their existing client-only configuration.

## Channel changes in the preview branch

The published preview.1 plugin still needs manual configuration. The preview SSH installer already selects the server mount for that package. Recommended setup adds the item if missing. Custom setup can skip Workshop registration.

The following behavior starts with the next plugin build from this branch:

- WCS2 3.1.0 and its previews use `mm_extra_addons`. Earlier versions such as 3.0.7 use `mm_client_extra_addons`. The target version determines the mount, including after 3.1.0 becomes stable.
- The in-game updater moves an existing WCS2 ID before replacing the plugin DLL. If installation fails, rollback restores the previous configuration. An older updater cannot do this, so the new plugin also checks on first load after a version change.
- Missing files and unregistered items stay untouched. Changed files have a sibling `multiaddonmanager.cfg.wcs2-*.bak` backup. Ambiguous lists require manual review. A failed first-load migration logs a warning and retries on reload.
- Restart CS2 after a mount change and reconnect players. If hot reload is disabled, check the log on first start. A migration during startup may require a second restart.

Before releasing, update the installer archive and SHA-256, the stable SSH guide and the release notes. Verify both channel directions with a live server.

## Particle diagnostic (next preview build)

As a root admin, stand in open space, look straight ahead and run `!rifttest`. This creates two short bursts without moving the player, spending resources or starting a cooldown. The left burst is a stock CS2 glow. The right burst is Human Rift. Other players can also see these effects.

The command reports the active flag and resource index for each server entity. These values cannot confirm rendering on the client. If only the left burst appears, check the client console for `particles/wcs2/` errors. If both appear, compare with a real Teleport. If neither appears, record both status values and the CS2 console output.

## Test with two players

1. Equip Human Alliance, learn Teleport at level 8 or higher and use !ultimate while aiming at a safe surface. A blue ring should contract at the origin. A cyan ring should expand at the destination with rising gold sparks. Only the caster should hear Player.GhostKnifeSwish. Check with a second player. Try failed casts and cooldowns, which must not trigger the rift or its sound. The separate WCS2 cooldown and failure alerts are unchanged.
2. The preset applies to the original human_alliance / teleport safe action even on servers retaining their race JSON. To opt out, set "effect_preset": "classic" and "sound": "" in the action params and run wcs_reload. The push and teleport_dash variants are independent.

## Rebuild

Run `hud/build-rift.ps1 -Cs2 '<CS2 installation folder>'` with Workshop Tools. Preserve all existing Panorama resources, including the legacy layout, and include the three compiled `particles/wcs2/rift*.vpcf_c` files from the addon tree. Keep plugin binaries out of the Workshop package.
