"""Optional UI 2 geometry. Coordinates are relative to the 694 x 426 row area."""
layouts = {}
for count in (2, 3, 4):
    width = (694 - 10 * (count - 1)) // count
    height = 254 if count == 4 else 138
    cards = [[i * (width + 10), 0, width, height] for i in range(count)]
    rows = 4 if count == 3 else 6 - count
    stride = 82 if count == 4 else 70
    layouts[f'hero_{count}'] = cards + [[0, height + 12 + stride*i, 694, stride-6] for i in range(rows)]
layouts['dashboard'] = [[0, 0, 250, 426]] + [[262, 86*i, 432, 82] for i in range(5)]
layouts['sidebar'] = [[0, 72*i, 694, 66] for i in range(6)]
layouts['grid_3'] = [[234*(i%3), 216*(i//3), 226, 210] for i in range(6)]
layouts['split'] = [[352*(i//3), 144*(i%3), 342, 138] for i in range(6)]
layouts['banner'] = [[0, 0, 694, 106]] + [[0, 116+62*i, 694, 60] for i in range(5)]


# Admin surfaces are opt-in. Coordinates also feed the offline preview.
def stack(x, y, width, height, count, gap=8):
    step = (height + gap) // count
    return [[x, y + i * step, width, step - gap] for i in range(count)]


admin_layouts = {
    'admin_hub': [[0, 0, 342, 208]] + stack(352, 0, 342, 208, 2)
                 + [[234*i, 218, 226, 208] for i in range(3)],
    'admin_console': stack(0, 0, 428, 426, 4) + stack(438, 0, 256, 426, 2),
    'admin_roster': stack(0, 0, 694, 350, 5, 6) + [[0, 360, 694, 66]],
    'admin_player': [[0, 0, 216, 426], [226, 0, 468, 104]]
                    + [[226+238*(i%2), 114+160*(i//2), 230, 152] for i in range(4)],
    'admin_grants': [[234*i, 0, 226, 190] for i in range(3)]
                    + [[352*i, 200, 342, 150] for i in range(2)] + [[0, 360, 694, 66]],
    'admin_event': [[0, 0, 342, 160], [352, 0, 342, 160]]
                   + [[352*(i%2), 170+132*(i//2), 342, 124] for i in range(4)],
    'admin_sync': [[0, 0, 694, 80]] + stack(0, 90, 694, 258, 4, 6) + [[0, 358, 694, 68]],
    'admin_updates': [[0, 0, 694, 152], [0, 162, 342, 90], [352, 162, 342, 90]]
                     + [[0, 262, 694, 80], [0, 352, 694, 74]],
    'admin_settings': [[0, 0, 342, 156], [352, 0, 342, 156]]
                      + stack(0, 166, 342, 260, 2) + stack(352, 166, 342, 260, 2),
    'admin_workshop': [[0, 0, 694, 208], [0, 218, 694, 100], [0, 326, 694, 100]],
    'admin_confirm': [[0, 0, 694, 258], [0, 270, 342, 156], [352, 270, 342, 156]],
    'admin_backup': [[0, 0, 342, 426]] + stack(352, 0, 342, 426, 3),
}
layouts.update(admin_layouts)


def layout_css():
    rules = []
    def rule(selector, props):
        rules.append(f'{selector} {{ {props} }}')

    # All UI 2 views reuse the same buttons. Set both offsets for every slot.
    for i in range(6):
        rule(f'.ListWindow .Slot{i}', f'margin-left: 0px; margin-top: {72*i}px;')
        rule(f'.ui_tiles .Slot{i}', f'margin-left: {347*(i%2)}px; margin-top: {138*(i//2)}px;')
    for i in range(2):
        rule(f'.ui_confirm .Slot{i}', f'margin-left: 0px; margin-top: {88*i}px;')
    for rank in range(1, 9):
        rule(f'.ListItem.ui_eighth_{rank} .UiMeter', f'width: {rank * 12.5:g}%;')
    rule('.ui_sidebar .ListItem.ui_badge .ListName', 'width: 516px;')
    # Tighter spacing below the three tiles on the footerless home page.
    for i in range(3):
        rule(f'.ui_no_footer.ui_hero_3 .Slot{i}', 'height: 148px;')
    for i in range(4):
        rule(f'.ui_no_footer.ui_hero_3 .Slot{i+3}', f'margin-left: 0px; margin-top: {162+59*i}px; height: 52px;')
        rule(f'.ui_no_footer.ui_hero_3 .Slot{i+3}.single .ListName', 'margin-top: 13px;')
    for layout, slots in layouts.items():
        window = '.ui_' + layout
        if layout == 'sidebar':
            # Reuse the shop tab controls without showing buy/rebuy.
            rule('.ListWindow.ui_sidebar', 'width: 970px;')
            rule(window + ' .Rows', 'margin-left: 252px;')
            rule(window + ' .Footer', 'width: 924px;')
            rule(window + ' .ShopRail', 'visibility: visible; margin-left: 22px; margin-top: 86px; width: 212px; flow-children: down;')
            continue
        for unused in range(len(slots), 6):
            rule(f'{window} .Slot{unused}', 'visibility: collapse;')
        for i, (x, y, w, h) in enumerate(slots):
            slot = f'{window} .Slot{i}'
            rule(slot, f'margin-left: {x}px; margin-top: {y}px; width: {w}px; height: {h}px; margin-bottom: 0px;')
            card = layout == 'grid_3' or (layout.startswith('hero_') and i < int(layout[-1])) or (layout == 'dashboard' and i == 0)
            if layout in admin_layouts:
                card = h >= 150
            if card:
                size = 136 if h > 300 else 52 if layout == 'grid_3' else 76 if h > 180 else 52
                top = (h - size - 60)//2
                if layout in ('grid_3', 'hero_4'):
                    top = 24 if layout == 'grid_3' else 28
                    summary = top + size + 55
                    rule(slot + '.ui_summary .ListDetail', 'height: 21px;')
                    rule(slot + ' .CardSummary', f'width: {w-18}px; margin-left: 9px; margin-top: {summary}px; height: {h-summary-10}px;')
                rule(slot + ' .Arrow', 'visibility: collapse;')
                rule(slot + '.product .ShopIcon', f'width: {size}px; height: {size}px; horizontal-align: center; vertical-align: top; margin-left: 0px; margin-top: {top}px;')
                rule(slot + ' .Ordinal', f'horizontal-align: center; vertical-align: top; margin-left: 0px; margin-top: {top+size//2-10}px;')
                rule(slot + ' .ListName', f'width: {w-16}px; margin-top: {top+size+5}px; horizontal-align: center; margin-left: 0px; white-space: normal; text-align: center;')
                rule(slot + ' .ListDetail', f'width: {w-16}px; margin-left: 8px; margin-top: {top+size+31}px; text-align: center;')
                rule(slot + '.ui_badge .SlotBadge', 'margin-top: 3px; margin-right: 5px;')
            else:
                left = 96 if h == 106 else 58
                if h == 106:
                    rule(slot + '.product .ShopIcon', 'width: 72px; height: 72px;')
                top = (h - 56)//2
                rule(slot + ' .ListName', f'width: {w-left-36}px; margin-left: {left}px; margin-top: {top}px;')
                rule(slot + '.single .ListName', f'margin-top: {(h-25)//2}px;')
                rule(slot + ' .ListDetail', f'width: {w-left-36}px; margin-left: {left}px; margin-top: {top+25}px;')
                rule(slot + '.ui_badge .ListName', f'width: {w-left-120}px;')
    return '\n'.join(rules) + '\n'
