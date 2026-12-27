"""Build the English Icon Reference in a local WCS2 wiki checkout.

Install resvg-py==0.6.0 and run python hud/wiki-icons.py PATH_TO_WIKI.
The generated PNGs are committed with the wiki and independent of the plugin branch.
"""
import argparse
import json
from pathlib import Path
import re
from xml.etree import ElementTree as ET

import resvg_py

hud = Path(__file__).resolve().parent
src = hud.parent / 'src/WCS2'
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('wiki', type=Path)
wiki = parser.parse_args().wiki.resolve()
if not (wiki / 'Home.md').is_file() or not (wiki / '_Sidebar.md').is_file():
    parser.error('Pass a local WCS2 wiki checkout')
assets = wiki / 'images/icons'
assets.mkdir(parents=True, exist_ok=True)
icons = json.loads((hud / 'menu-contract.json').read_text(encoding='utf-8'))['icons']
visual = (src / 'Hud/SkillVisual.cs').read_text(encoding='utf-8')
auto = {}
for action, key, color in re.findall(r'\["(\w+)"\] = \("(\w+)", "(\w+)"\)', visual):
    if key in auto or 'skill_' + key not in icons:
        raise ValueError(f'Check primitive mapping for {action}')
    auto[key] = (action, color)
if len(auto) != 72:
    raise ValueError('Check the primitive mapping and update the reference')
items = {obj['icon']: obj['name'] for obj in json.loads((src / 'configs/items.json').read_text(encoding='utf-8'))}
palette = dict(red=('#501417','#ff6464','#ffdddd'), blue=('#092846','#63beff','#b9e3ff'),
               brown=('#55220e','#ff9847','#ffe5d1'), gold=('#493108','#ffcc4b','#fff2a8'))
raw = 'https://raw.githubusercontent.com/wiki/dAn0id/wcs2/images/icons/'
skills, shop, menus, races = [], [], [], []
for key, relative in sorted(icons.items()):
    if not re.fullmatch('[a-z][a-z0-9_]*', key):
        raise ValueError(key)
    extended = relative.startswith('wcs2_ui/')
    short = key.split('_', 1)[-1]
    bg, border, tint = '#19222f', '#39495b', None
    image = f'![{key}]({raw}{key}.png)'
    if key.startswith('skill_'):
        action, color = auto.get(short, (None, 'blue'))
        bg, border, tint = palette[color]
        label = f'`{action}`' if action else 'Manual'
        skills.append(f'| {image} | `{short}` | `{key}` | {label} | {"2" if extended else "1, 2"} |')
    elif key.startswith('race_'):
        label = {'custom': 'Custom Race', 'night_elves': 'Night Elf'}.get(short, short.replace('_', ' ').title())
        races.append(f'| {image} | {label} | `{key}` |')
    elif key.startswith('shop_'):
        label = items.get(short, 'Fallback' if short == 'custom' else 'Reserve')
        shop.append(f'| {image} | `{short}` | `{key}` | {label} | {"2" if extended else "1, 2"} |')
    else:
        menus.append(f'| {image} | `{key}` |')
    asset = (hud / 'panorama/images/custom_game' / relative).read_text(encoding='utf-8')
    viewbox = ET.fromstring(asset).attrib['viewBox']
    if tint:
        asset = asset.replace('#ffffff', tint)
    inner = asset.split('>', 1)[1].split('</svg>')[0]
    tile = (f'<svg xmlns="http://www.w3.org/2000/svg" width="48" height="48">'
            f'<rect x="1" y="1" width="46" height="46" rx="6" fill="{bg}" stroke="{border}" stroke-width="2"/>'
            f'<svg x="4" y="4" width="40" height="40" viewBox="{viewbox}">{inner}</svg></svg>')
    (assets / f'{key}.png').write_bytes(resvg_py.svg_to_bytes(svg_string=tile))

page = f"""# Icon Reference

**{len(icons)} icons** · [Skills and primitives ({len(skills)})](#skills-and-primitives) · [Shop items ({len(shop)})](#shop-items) · [Race portraits ({len(races)})](#race-portraits) · [Menus ({len(menus)})](#menus)

**Compatibility** — Race portraits require WCS2 3.7.1 and UI 2. Configurable shop icons and JSON menus require WCS2 3.7.0 or later. UI 2 also requires the matching Workshop package. UI 2 is the default from WCS2 3.7.2 onward. UI 1 remains available as a fallback.

## Which key do I use?

| Where | File under `WCS2/configs/` | Example field |
| --- | --- | --- |
| Race (top level) | `races/*.json` | `"icon": "race_warden"` |
| Skill in a race | `races/*.json` | `"icon": "flame"` |
| Shop item | `items.json` | `"icon": "coin_purse"` |
| Menu entry with skill artwork | `menus/*.json` | `"icon": "skill_flame"` |
| Menu entry with item artwork | `menus/*.json` | `"icon": "shop_coin_purse"` |
| Menu entry with navigation artwork | `menus/*.json` | `"icon": "next"` |

Copy a key into the existing object's `icon` field. Keep the object's own `key`, action and trigger. Artwork does not grant an effect or create a new item. Use `wcs_reload validate` before `wcs_reload`. Reopen the menu after reloading.

The **UI** column applies to the skill bar, skill allocation or equipped items and shop. **Every menu icon requires UI 2**, including artwork also available in UI 1. Check the active layout with `wcs_ui_status`. [UI selection and migration](https://github.com/dAn0id/wcs2/blob/main/hud/Menus.md#ui-selection)

## Skills and primitives

Use the **Race icon** value in a skill. Omit `icon` to let WCS2 choose from the first recognized action, built-in skill or trigger. The **Primitive** column shows the action type that automatically selects this artwork. Manual motifs can be assigned to any skill. UI 1 shows a star for UI 2-only motifs.

All motifs support `"icon_color": "red"`, `"blue"`, `"brown"` or `"gold"` regardless of trigger. The previews show one example per motif. Omit `icon_color` for automatic colors. Gold does not make a skill an ultimate.

[Creating custom races](Creating-Custom-Races#skill-icons-and-cooldowns) · [Skill primitives](Skill-Primitives-Reference)

| Preview | Race icon | Menu icon | Primitive | UI |
| --- | --- | --- | --- | --- |
{chr(10).join(skills)}

## Shop items

The **Item icon** value works in both the [shop](Shop-Items) and the equipped item bar. The full `shop_` key also works in items.json. Without an override, WCS2 uses the item key. Unknown keys and UI 2-only artwork on UI 1 use `shop_custom`. Reserve artwork has no default item. Instant items do not occupy a HUD slot.

| Preview | Item icon | Menu icon | Default item | UI |
| --- | --- | --- | --- | --- |
{chr(10).join(shop)}

## Race portraits

Choose **Race icon** in the Race Builder or set `icon` next to the race name. The same portrait appears in `!changerace`, favorites and `!raceinfo` with UI 2. Leave the field out to match the race key automatically. Custom races without a match and invalid selections show `race_custom`. To reuse a portrait on a menu button, copy the full key.

| Preview | Race | Race or menu icon |
| --- | --- | --- |
{chr(10).join(races)}

## Menus

Use these keys directly or copy any **Menu icon** value above. For example, this entry links to the bundled statistics page.

```json
{{ "id": "scores", "label": "Statistics", "icon": "stats", "action": "open_menu", "target": "statistics" }}
```

For skill artwork use the menu field `color`, for example `"color": "gold"`. An unknown, well-formed menu icon key produces a warning and displays `info`. [Panorama HUD and menus](Panorama-HUD-and-Menus)

| Preview | Menu icon |
| --- | --- |
{chr(10).join(menus)}
"""
(wiki / 'Icon-Reference.md').write_bytes(page.encode())
print(f'Generated {len(skills)} skills, {len(shop)} shop icons, {len(menus)} menu icons, {len(races)} race portraits.')
