# WCS2 skill effects

[See the effects in game](../SCREENSHOTS.md#gameplay)

## Workshop additions (WCS2 3.5.0)

Run `hud/build-rift.ps1` to compile the custom sprite textures before the particle definitions. Include the compiled `materials/wcs2` directory in the VPK alongside `particles/wcs2` and Panorama.

In the advanced Race Builder, add `skill_fx` under Weapons & Effects to show a visual on self, victim or attacker. The action does not apply damage or status effects. Use a separate gameplay action when needed. Some effects include an audio cue. Motion paths for Rewind, Locust Swarm and Siphon Mana come from their gameplay actions.

As root, preview individual effects with `!rifttest phoenix`, `!rifttest clockwork`, `!rifttest serpent`, `!rifttest voodoo` or `!rifttest slam`. Check the HUD with unspent points and after spending the last point. Check death and mid-round revival separately from the end-of-match panel. A normal round MVP should not suppress the bar.

## Ground Slam (WCS2 3.4.0)

Fat Guy unlocks at total level 100. Learn Belly Stomp at race level 8. Cast on solid ground to jump and trigger the impact on landing. Check the expanding amber ring, dust and debris with a second player. A short swish marks takeoff. The impact layers bass, cracking concrete and two fading aftershocks over 0.39 seconds. Damage falls to 25% at the edge. A miss still consumes the cooldown. An airborne cast does not.

In the Race Builder, choose Ground Slam under Ultimate. In the advanced editor, use `ground_slam` with `radius`, `damage`, `force` and `shake_duration`. As root, use `!rifttest slam` to preview the particle independently of the jump. Run `!rifttest shake` while alive to feel the maximum-rank shake for 0.9 seconds on your own client without another player or Workshop assets.

## WCS2 3.2.0

The new effects require the matching plugin and Workshop package. Back up the WCS2 directory, including SQLite, before upgrading. Keep item 3861001356 in `mm_extra_addons`. Restart the server and reconnect for precaching. Verify `wcs_hud_status` and test with two clients. Server precache requests alone cannot confirm rendering.

### Who can see and hear an effect?

WCS2 creates particles and beams in the world. The engine controls entity visibility. Under `!settings`, **Skill Effect Quality** cycles through High (engine visibility), Off (hide WCS beams and particles), Low (450 units) and Medium (1,000 units). This controls draw distance per viewer. Damage, status timers, screen effects and the HUD stay active. SQLite schema 12 saves the choice.

For audible world cues, WCS2 multiplies the cue gain by each listener's skill volume and a linear distance factor. An observer at 400 units receives half gain. At 800 units or farther WCS2 sends no audio event. The caster receives the personal cue at their configured volume. CS2 applies its own sound mixing. Quiet passive effects can be visual only. UI notifications, the ultimate ready chime and explicit local playback stay private.

### Two-player test

1. Set both players to High and 100% skill volume. As root, run `!rifttest ward`, `!rifttest solar`, `!rifttest wings` and `!rifttest knives`. Stand in open space. Measure from the displayed effect, usually 128 units ahead of the tester.
2. Test an observer close to the effect, at 400 units and beyond 800. Mute the observer's Skill Sounds. Repeat with sound enabled and Skill Effect Quality Off. Verify that only the observer's choice changes. Test the ultimate ready chime separately.
3. Reconnect and verify the quality selection. Change race, upgrade a skill, fill a skill to maximum and wait for an ultimate cooldown. Check XP movement and the golden tile highlights.
4. Trigger real attacks, healing and shield hits. Confirm private green healing numbers, larger gold critical numbers, no moving Spirit Walk trail and immediate cessation of Lift Off refreshes on landing. Check ward expiry, player death and round changes.

### Additional effect names for `!rifttest`

| Race or source | Names |
| --- | --- |
| Archmage Proudmoore | quake, lift |
| Archon Sorcerer | bolt, shield, archon |
| Barbarian | frenzy, guard |
| Blood Mage | banish, mana |
| Chronomancer | haste, slow |
| Cryomancer | icearmor, permafrost |
| Crypt Lord | impale, locust, reflect |
| Cyclone Strike Monk | palm, dash, flash |
| Field Medic | dressing |
| Flame Predator | inferno |
| Human Alliance | bash |
| Night Elf | thorns, dodge |
| Orcish Horde | grenade |
| Pyromancer | solar |
| Shadow Hunter | ward, voodoo |
| Succubus Hunter | wings |
| Trickster | decoy |
| Undead Scourge | plague |
| Warden | knives, poison, immune |
| Witch Doctor | cloud, spirit |
| Progression | level, prestige, arrival |

## Audio controls

Open `!wcsadmin` > **Admin Settings** to change server settings in `configs/wcs.json`. Open `!settings` for personal preferences. Server switches take priority and preserve individual choices.

| Setting | Server key | Default | Scope |
| --- | --- | --- | --- |
| Ultimate Ready Sound | `ultimate_ready_sound` | On | Ultimate cooldown chime, independent of Panorama and text alerts |
| Skill Sounds | `skill_sounds` | On | Skill effects, ability alerts and cooldown feedback |
| Skill Sound Volume | `skill_sound_volume` | 100% | Choose 0 to 100% in 10% steps. Players start on **Server Default** and can select it again. |

Each listener's volume scales the existing mix, including the quieter Strike, Frost and Heal cues. The ready chime, XP and shop notifications have separate playback. Legacy custom files played by the client support mute only. Use named CS2 events for volume control.

SQLite schema 11 keeps the previous ultimate sound preference and adds the personal skill switch and optional volume. To test, compare `!rifttest strike` at 100%, 50% and 0%, reconnect and select **Server Default**. Turn off Skill Sounds and let an ultimate recharge with its chime enabled.

## Timing and volume

Use `!rifttest vortex 0.5`, `!rifttest vortex 1.45` and `!rifttest vortex 2` to compare short, fractional and full Monk casts. The optional duration accepts 0.25 through 5 seconds and defaults to 2. Live casts use the configured duration and pulse interval. The rotating arms advance on each pull and the final damage tick does not start another animation.

Roots persist for the freeze, Hex sheds feathers as the target moves, and fire and fury refresh on their gameplay timers. Impact effects stay brief. Strike, frost and heal use 60% of their previous gain in gameplay and the preview command.


## Try each effect

As a root admin, stand alive in open space and run `!rifttest list`, then use a name such as `!rifttest frost`. These demonstrations can be seen by nearby players, play the associated world cue when available and do not activate skills or consume cooldowns. The plain `!rifttest` still compares the stock glow with Human Rift. Test the actual skills with a second player to check target placement and timing.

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
| fire | Flame Strike, Ignite Enemies | Orange and red embers |
| heal | Healing Wave, Curing Ritual | Rising green lights |

## Audio

All cues reference installed CS2 sound events. No game audio is redistributed. Fire uses ignition, frost uses breaking glass, lightning uses taser impact, roots use breaking wood, shadow uses a quiet swish, teleport uses Ghost Knife, healing uses Healthshot, resurrection uses a level-up cue and fury uses a bass impact. Rewind approximates a reverse sound with a rising sequence of swishes and an electric snap. The audio itself is not played backwards.

Short repeat limits keep multi-hit sounds from stacking. Existing beams, cages and other visual cues remain available during Workshop rollout. Particle and beam budgets can suppress extra details in busy fights.
