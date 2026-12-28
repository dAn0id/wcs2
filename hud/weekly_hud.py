"""Weekly panel anchors independently of the skill bar and chat."""
def markup():
    def label(key, style):
        return f'<Label id="wk{key}" class="Weekly{style}" text="{{s:text}}" hittest="false" />'

    rows = []
    for i in range(6):
        rows.append(f'<Panel id="wkRow{i}" class="WeeklyRow" hittest="false">'
                    + '<Panel class="WeeklyTask" hittest="false">'
                    + label(f'Name{i}', 'Name') + label(f'Reward{i}', 'Reward')
                    + '</Panel>' + label(f'Value{i}', 'Value')
                    + f'<Panel class="WeeklyTrack" hittest="false"><Panel id="wkFill{i}" class="WeeklyFill" hittest="false" /></Panel></Panel>')
    return ('<Panel id="wkHud" class="WeeklyArea" hittest="false">'
            '<Panel class="WeeklyBox" hittest="false">'
            '<Panel class="WeeklyHead" hittest="false"><Label class="WeeklyTitle" text="Weekly" hittest="false"/>'
            + label('Race', 'Race') + label('Score', 'Score') + '</Panel>'
            + ''.join(rows) + '</Panel></Panel>')


def styles():
    css = """
.WcsBar.bottomLeft { horizontal-align: left; margin-left: 272px; margin-right: 0px; }
.WeeklyArea { visibility: collapse; width: 358px; height: 104px; vertical-align: top; }
.WeeklyArea.shown { visibility: visible; }
/* Only the lower anchor reserves room for money and armor. */
.WeeklyArea.betweenBuyArmor { width: 50%; vertical-align: bottom; margin-bottom: 11px; padding-left: 222px; padding-right: 348px; }
.WeeklyArea.belowRadar { width: 250px; height: 176px; margin-left: 25px; margin-top: 340px; }
.WeeklyArea.besideRadar { margin-left: 290px; width: 324px; margin-top: 12px; }
.WeeklyArea.belowScore { horizontal-align: center; margin-top: 110px; }
.belowRadar .WeeklyRow { width: 94%; }
.belowRadar .WeeklyTask .WeeklyName { font-size: 13px; }
.belowRadar .WeeklyTask .WeeklyReward { font-size: 12px; }
.belowRadar .WeeklyRow .WeeklyValue { font-size: 12px; }
.WeeklyBox { width: 100%; max-width: 358px; height: 100%; horizontal-align: center; border-radius: 7px; background-color: #120f0dec; }
.WeeklyBox Label { font-family: Stratum2; white-space: normal; text-overflow: shrink; font-size: 13px; color: #fff4ea; }
.WeeklyHead { width: 94%; height: 21px; margin-top: 4px; horizontal-align: center; }
.WeeklyHead .WeeklyTitle, .WeeklyHead .WeeklyScore { font-weight: bold; color: #ffab62; font-size: 16px; }
.WeeklyScore { horizontal-align: right; }
.WeeklyHead .WeeklyRace { horizontal-align: center; width: 47%; text-align: center; margin-top: 2px; color: #e3d6c9; }
.WeeklyRow { width: 44%; height: 22px; visibility: collapse; }
.WeeklyRow.shown { visibility: visible; }
.WeeklyTask { width: 57%; height: 16px; flow-children: right; }
.WeeklyTask .WeeklyName { width: 44%; height: 16px; font-size: 12px; }
.WeeklyTask .WeeklyReward { width: fill-parent-flow(1); margin-left: 2px; margin-top: 1px; height: 15px; font-size: 10px; color: #ffd198; }
.WeeklyRow .WeeklyValue { width: 42%; height: 16px; font-size: 11px; margin-top: 1px; horizontal-align: right; text-align: right; color: #88ddff; }
.WeeklyTrack { width: 100%; height: 3px; margin-top: 17px; background-color: #59524d; border-radius: 1px; }
.WeeklyFill { height: 100%; width: 0%; background-color: #75d7ff; }
.WeeklyRow.done .WeeklyFill { background-color: #75d8ae; }
.WeeklyRow.done .WeeklyValue { color: #8ce4c1; }
.WeeklyRow.ready .WeeklyFill { background-color: #ffd37b; }
.WeeklyRow.ready .WeeklyValue { color: #ffd37b; }
"""
    for i in range(6):
        css += f'#wkRow{i} {{ margin-left: {3 + i//3*50}%; margin-top: {26 + i%3*24}px; }}\n'
        css += f'.belowRadar #wkRow{i} {{ margin-left: 3%; margin-top: {26 + i*24}px; }}\n'
    for i in range(101):
        css += f'.WeeklyFill.wk{i} {{ width: {i}%; }}\n'
    return css
