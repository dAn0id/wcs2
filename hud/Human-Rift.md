# Human Alliance | Human Rift | 3.1.0-preview.1

This is a private test build. The public Workshop version does not contain these particles. Use an isolated test server and clients. Do not use the stable SSH installer or the in-game updater to install this build.

## Local test

1. Stop the test server and back up WCS2. Install the Linux x64 WCS2 folder into game/csgo/addons/counterstrikesharp/plugins/. Keep the existing dependencies and Panorama setup.
2. Copy the supplied loose particles/wcs2 folder to game/csgo/particles/wcs2 on the test server and each test client. Use a private, insecure development environment that permits loose content. Restart CS2 and change the map so the precache listener runs. Loose assets are for testing and should be removed after the test.
3. Run wcs_hud_status. Look for "Human Rift precache requested=True". This confirms a server request only. It cannot verify rendering or audio on a client.
4. Equip Human Alliance, learn Teleport at level 8 or higher and use !ultimate while aiming at a safe surface. A blue ring should contract at the origin. A cyan ring should expand at the destination with rising gold sparks. Only the caster should hear Player.GhostKnifeSwish. Check with a second player. Try failed casts and cooldowns, which must not trigger the rift or its sound. The separate WCS2 cooldown and failure alerts are unchanged.
5. The preset applies to the original human_alliance / teleport safe action even on servers retaining their race JSON. To opt out, set "effect_preset": "classic" and "sound": "" in the action params and run wcs_reload. The push and teleport_dash variants are independent.

## Workshop staging

The Workshop directory contains the two VPK parts for item 3861001356. Keep the pair together. It preserves all 43 previous resources and adds only the three compiled particle files. The stock glow texture and sound event are supplied by CS2. No audio files are bundled.

After a future upload, verify the new revision is installed before moving this item from mm_client_extra_addons to mm_extra_addons in the MultiAddonManager config. Preserve all unrelated IDs. Restart the server, change the map and reconnect clients. Do not switch to a full mount of the old public revision for this test. A configured full mount is treated as an operator assertion that the package is current.

Without a server asset source or full mount, the original beam and helix are used. The local sound can still play. Missing or outdated client assets cannot be detected from server code.

## Rebuild

Run hud/build-rift.ps1 with -Cs2 pointing at the CS2 installation containing Workshop Tools. Keep the existing Workshop files and add only particles/wcs2/ from the compiled addon tree (the three rift_*.vpcf_c files). Never upload the test bundle or plugin binaries to the Workshop.
