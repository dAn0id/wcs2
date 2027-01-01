// Run with node tests/builder-roundtrip.mjs. Execute the offline editor's pure conversion functions.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
const read = path => readFileSync(new URL("../src/WCS2/" + path, import.meta.url), "utf8");
const html = read("configs/races/wcs2-race-builder.html");
const section = (start, end) => html.slice(html.indexOf(start), html.indexOf(end, html.indexOf(start)));
const roundTrip = new Function("raw", "const SKILL_ICONS = {};" +
  section("const ICON_COLORS =", "function automaticColor(") +
  section("function skillIcon(", "let state =") +
  section("function sanitizeStringArray(", "function interpolateLevels(") +
  section("function normalizeAction(", "function validateAction(") +
  "return buildExportObject(normalizeRace(raw));");

const action = {type:"health", target:"self"};
const race = {
  key:"example", name:"Example", author:"Test", description:"Example", enabled:false,
  icon:"race_barbarian", player_model:"example.vmdl", required_level:5, max_level:20, team_limit:2, restrict_team:2,
  categories:["Example"], allowed_weapons:["ak47"], restricted_weapons:["awp"],
  spawn_actions:[action], death_actions:[action], round_start_actions:[action], round_end_actions:[action],
  custom_handler:"handler", skills:[{key:"one", name:"One", description:"One", trigger:"PlayerSpawn",
    icon_color:"blue", max_level:8, required_level:1, actions:[action]}]
};
const fields = [...read("Config/RaceDefinition.cs").split("public int GetEffectiveMaxLevel")[0]
  .matchAll(/JsonPropertyName\("([^"]+)"\)/g)].map(m => m[1]);
assert.deepEqual(Object.keys(race).sort(), fields.sort());
assert.deepEqual(roundTrip(race), race);
for (const key of ["fat_guy","human_alliance","field_medic","pyromancer","undead_scourge","barbarian","archon_sorcerer","cryomancer"]) {
  const model = ["human_alliance","field_medic"].includes(key) ? "metro_cop" : key;
  assert.equal(roundTrip({key}).player_model, "models/wcs2/" + model + "/" + model + ".vmdl");
  for (const player_model of ["", "other.vmdl"]) {
    const result = roundTrip({key, enabled:false, player_model});
    assert.equal(result.enabled, false);
    assert.equal(result.player_model, player_model);
  }
}
assert.equal(roundTrip({key:"custom"}).enabled ?? true, true);

// Exercise the same presets and non-blocking warnings as the offline editor.
const { limitWarnings, buildRecommendedSkill, applyRecommendedPresetToSkill, RECOMMENDED, validateAction } = new Function(
  section("const CATALOG =", "const RACE_ICONS =") +
  section("function deepClone(", "function interpolateLevels(") +
  section("function interpolateScaled(", "// Random Race Generator") +
  section("const ACTION_LIMITS =", "function validateRace(") +
  "return { limitWarnings, buildRecommendedSkill, applyRecommendedPresetToSkill, RECOMMENDED, validateAction };"
)();
for (const name of Object.keys(RECOMMENDED)) {
  for (const ranks of [1, 8, 16]) {
    const skill = buildRecommendedSkill(name, ranks);
    assert.deepEqual(limitWarnings(skill.actions[0]), [], name);
  }
}
// Two actions can use the same primitive with independent custom parameters.
const duplicate = buildRecommendedSkill("teleport");
duplicate.trigger = "PlayerSpawn";
duplicate.actions = [111, 222].map(range => ({type:"teleport", params:{range}}));
const original = structuredClone(duplicate);
for (const idx of [undefined, -1, 0.5, "1", 2]) {
  assert.equal(applyRecommendedPresetToSkill(duplicate, "teleport", idx), false);
}
assert.equal(applyRecommendedPresetToSkill(duplicate, "health", 1), false);
assert.deepEqual(duplicate, original);
assert.equal(applyRecommendedPresetToSkill(duplicate, "teleport", 1), true);
assert.equal(duplicate.trigger, "PlayerUltimate");
assert.equal(duplicate.actions.length, 2);
assert.deepEqual(duplicate.actions[0], original.actions[0]);
assert.deepEqual(duplicate.actions[1], buildRecommendedSkill("teleport").actions[0]);

const blink = buildRecommendedSkill("teleport").actions[0];
assert.deepEqual(blink.level_values.range, [600,800,1000,1200,1400,1600,1800,2000]);
blink.level_values.range = [63,64,2500,2501,3000,3001];
const errors = [], warnings = [];
validateAction(blink, "Blink", errors, warnings);
assert.deepEqual(errors, []);
assert.equal(warnings.length, 1);
assert.match(warnings[0], /L1 63 → 64.*L4 2501 → 2500.*L6 3001 → 2500/);
assert.deepEqual(roundTrip({...race,spawn_actions:[blink]}).spawn_actions[0].level_values.range,
  [63,64,2500,2501,3000,3001]);
blink.params.mode = "push";
assert.deepEqual(limitWarnings(blink)[0].ranks, [5]);
const jump = {type:"longjump", params:{multiplier:5}, level_values:{multiplier:[0.1,1,2.5,2.7,3,3.1]}};
assert.deepEqual(limitWarnings(jump)[0].ranks, [3,4,5]);
jump.params.mode = "set";
assert.deepEqual(limitWarnings(jump)[0].ranks, [0,5]);
jump.level_values.multiplier = [];
assert.match(limitWarnings(jump)[0].message, /5 → 3/);
assert.deepEqual(limitWarnings({type:"teleport_dash", params:{force:2500}}), []);
assert.match(limitWarnings({type:"air_dash", params:{grace_period:3}})[0].message, /3 → 2/);
assert.deepEqual(limitWarnings({type:"gravity", params:{mode:"subtract", value:0}}), []);
assert.deepEqual(limitWarnings({type:"beam", params:{segments:20}}), []);
assert.equal(limitWarnings({type:"beam", params:{style:"lightning",segments:20}}).length, 1);

const allowed = new Function(section("const builtInModels =", "function normalizeRace(") + "return playerModelAllowed;")();
const cryo = "models/wcs2/cryomancer/cryomancer.vmdl";
assert.equal(allowed("cryomancer", cryo), true);
assert.equal(allowed("custom", cryo), false);
assert.equal(allowed("field_medic", cryo), false);
assert.equal(allowed("cryomancer", cryo.replace(".vmdl", "_ct.vmdl")), false);
assert.equal(allowed("custom", "models/wcs2/metro_cop/metro_cop.vmdl"), true);
