# WCS2 skill effects · 3.1.0-preview.5

Back up WCS2, run `wcs_update preview`, restart CS2 and reconnect. [Workshop item 3861001356](https://steamcommunity.com/sharedfiles/filedetails/?id=3861001356) must be in `mm_extra_addons`. See [channel migration](Human-Rift.md). Existing race files do not need replacement. Check `wcs_hud_status` for both precache requests. A server request does not verify rendering on the client.

The new Workshop manifest is `2990900806838969419` (172,347 bytes across both VPKs). The earlier 133,152-byte package has Human Rift only. Steam may distribute an older version while publishing the update.

## Audio controls in preview.5

Open `!wcsadmin` > **Admin Settings** to change server settings in `configs/wcs.json`. Open `!settings` for personal preferences. Server switches take priority and preserve individual choices.

| Setting | Server key | Default | Scope |
| --- | --- | --- | --- |
| Ultimate Ready Sound | `ultimate_ready_sound` | On | Ultimate cooldown chime, independent of Panorama and text alerts |
| Skill Sounds | `skill_sounds` | On | Skill effects, ability alerts and cooldown feedback |
| Skill Sound Volume | `skill_sound_volume` | 100% | Choose 0 to 100% in 10% steps. Players start on **Server Default** and can select it again. |

Each listener's volume scales the existing mix, including the quieter Strike, Frost and Heal cues. The ready chime, XP and shop notifications have separate playback. Legacy custom files played by the client support mute only. Use named CS2 events for volume control.

SQLite schema 11 keeps the previous ultimate sound preference and adds the personal skill switch and optional volume. To test, compare `!rifttest strike` at 100%, 50% and 0%, reconnect and select **Server Default**. Turn off Skill Sounds and let an ultimate recharge with its chime enabled.

## Timing and volume in preview.4

Use `!rifttest vortex 0.5`, `!rifttest vortex 1.45` and `!rifttest vortex 2` to compare short, fractional and full Monk casts. The optional duration accepts 0.25 through 5 seconds and defaults to 2. Live casts use the configured duration and pulse interval. The rotating arms advance on each pull and the final damage tick does not start another animation.

Roots persist for the freeze, Hex sheds feathers as the target moves, and fire and fury refresh on their gameplay timers. Impact effects stay brief. Strike, frost and heal use 60% of their previous gain in gameplay and the preview command. The new timing requires no Workshop update beyond preview.3.


## Try each effect

As a root admin, stand alive in open space and run `!rifttest list`, then use a name such as `!rifttest frost`. These demonstrations can be seen by nearby players, play the associated cue locally and do not activate skills or consume cooldowns. The plain `!rifttest` still compares the stock glow with Human Rift. Test the actual skills with a second player to check target placement and timing.

| Name | Gameplay | What to look for |
| --- | --- | --- |
| teleport | Human Alliance Teleport | Electric flash over the departure ring, cyan portal, sparks and brief distortion at arrival |
| strike | Chain Lightning | Electric impacts on successful jumps, alongside the lightning arcs |
| roots | Entangling Roots | Four twisting strands growing upwards with leaves on up to four targets |
| frost | Frost Nova | Expanding ice wave with airborne crystals |
| rewind | Temporal Rewind, Time Distortion | Recorded positions replay in reverse before the history is discarded. Distortion uses one pulse. The demo follows a sample curve |
| shadow | Shadow Step | Dark smoke at departure and arrival |
| swap | Position Swap | Two portals collapsing together |
| revive | Reincarnation, Phoenix, Mass Resurrection | Rising gold particles on successful respawn |
| hex | Witch Doctor Hex | Purple smoke with falling feathers |
| soul | Soul Harvest | Green wisps travel from up to five victims to the caster |
| vortex | Vortex / Cyclone Strike | Three rotating arms draw inward and rise |
| fury | Ignore Pain | Red sparks and a short shake for the caster during the real skill |
| blood | Vampiric | A faint red arc to the attacker on actual healing |
| critical | Critical Strike | A short gold impact on the victim |
| fire | Pyro Detonation, Burning Inferno, Flame Strike, Ignite Enemies | Orange and red embers |
| heal | Healing Wave, Field Dressing, Curing Ritual | Rising green lights |

## Audio

All cues reference installed CS2 sound events. No game audio is redistributed. Fire uses ignition, frost uses breaking glass, lightning uses taser impact, roots use breaking wood, shadow uses a quiet swish, teleport uses Ghost Knife, healing uses Healthshot, resurrection uses a level-up cue and fury uses a bass impact. Rewind approximates a reverse sound with a rising sequence of swishes and an electric snap. The audio itself is not played backwards.

Short repeat limits keep multi-hit sounds from stacking. Existing beams, cages and other visual cues remain available during Workshop rollout. Particle and beam budgets can suppress extra details in busy fights.
