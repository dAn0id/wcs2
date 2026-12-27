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
for (const key of ["fat_guy","human_alliance","field_medic","pyromancer","undead_scourge","barbarian","archon_sorcerer"]) {
  const model = ["human_alliance","field_medic"].includes(key) ? "metro_cop" : key;
  assert.equal(roundTrip({key}).player_model, "models/wcs2/" + model + "/" + model + ".vmdl");
  for (const player_model of ["", "other.vmdl"]) {
    const result = roundTrip({key, enabled:false, player_model});
    assert.equal(result.enabled, false);
    assert.equal(result.player_model, player_model);
  }
}
assert.equal(roundTrip({key:"custom"}).enabled ?? true, true);
