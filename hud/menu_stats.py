"""Read-only statistics inside the existing UI 2 list window."""
stats_contract = dict(modes=['stats_rank', 'stats_top', 'stats_session'],
                      rows=10, metrics=3, columns=12, steps=100)


def stats_xml():
    def label(key, style):
        return f'<Label id="{key}" class="{style}" text="{{s:text}}" hittest="false" />'

    parts = ['<Panel class="Stats" hittest="false">', '<Panel class="Metrics" hittest="false">']
    for i in range(stats_contract['metrics']):
        parts.extend(['<Panel class="Metric" hittest="false">',
                      label(f'metricKey{i}', 'MetricKey'), label(f'metricValue{i}', 'MetricValue'), '</Panel>'])
    parts.extend(['</Panel>', '<Panel class="StatList" hittest="false">'])
    for i in range(stats_contract['rows']):
        parts.append(f'<Panel id="statRow{i}" class="StatRow" hittest="false">')
        for field in ('Index', 'Name', 'Note', 'Value'):
            parts.append(label(f'stat{field}{i}', 'Stat' + field))
        parts.append(f'<Panel class="StatTrack" hittest="false"><Panel id="statFill{i}" class="StatFill" hittest="false" /></Panel></Panel>')
    parts.extend(['</Panel>', '<Panel class="StatChart" hittest="false">',
                  label('chartTitle', 'ChartTitle'), '<Panel class="Columns" hittest="false">'])
    for i in range(stats_contract['columns']):
        parts.extend([f'<Panel id="chartSlot{i}" class="ChartSlot" hittest="false">',
                      f'<Panel class="Plot" hittest="false"><Panel id="chartBar{i}" class="ChartBar" hittest="false" /></Panel>',
                      label(f'chartValue{i}', 'ChartValue'), label(f'chartKey{i}', 'ChartKey'), '</Panel>'])
    parts.extend(['</Panel>', '</Panel>', '</Panel>'])
    return '\n      '.join(parts)


def stats_css():
    rules = [""".Stats { visibility: collapse; width: 694px; height: 426px; margin-left: 22px; margin-top: 86px; }
.Stats Label { white-space: nowrap; text-overflow: shrink; font-size: 17px; vertical-align: center; }
.Metrics { flow-children: right; width: 694px; height: 84px; }
.Metric { width: 226px; height: 84px; margin-right: 7px; background-color: #16374c; border-radius: 6px; }
.Stats .MetricKey { vertical-align: top; margin-top: 9px; margin-left: 14px; color: #a7e1ff; width: 198px; }
.Stats .MetricValue { vertical-align: top; margin-top: 33px; margin-left: 14px; width: 198px; font-size: 29px; font-weight: bold; }
.StatList { flow-children: down; width: 694px; margin-top: 94px; height: 332px; }
.StatRow { background-color: #302722; width: 694px; height: 51px; margin-bottom: 4px; border-radius: 4px; }
.StatRow.ui_self { background-color: #194739; }
.StatRow.ui_medal .StatIndex { color: #ffda7c; }
.StatRow .StatIndex { margin-left: 10px; width: 41px; color: #ffac68; }
.StatName { margin-left: 55px; width: 193px; font-weight: bold; }
.StatRow .StatNote { margin-left: 252px; width: 193px; color: #ddcfc2; }
.StatValue { margin-left: 550px; width: 130px; text-align: right; font-weight: bold; }
.StatTrack { margin-left: 452px; width: 94px; height: 7px; background-color: #514640; vertical-align: center; border-radius: 3px; }
.StatFill { width: 0%; height: 100%; background-color: #73d5ff; }
.StatRow.ui_negative .StatFill { background-color: #ff9186; }
.StatRow.ui_plain .StatTrack { visibility: collapse; }
.ui_stats_rank .StatNote, .ui_stats_rank .StatIndex { visibility: collapse; }
.ui_stats_rank .StatName { margin-left: 14px; width: 275px; }
.ui_stats_rank .StatTrack { margin-left: 304px; width: 204px; }
.ui_stats_rank .StatValue { horizontal-align: right; margin-left: 0px; margin-right: 14px; width: 156px; }
.ui_stats_top .Metrics { visibility: collapse; }
.ui_stats_top .StatList { margin-top: 0px; height: 426px; }
.ui_stats_top .StatRow { height: 39px; margin-bottom: 3px; }
.StatChart { visibility: collapse; width: 694px; height: 208px; margin-top: 218px; background-color: #302722; border-radius: 6px; }
.ui_stats_session .StatChart { visibility: visible; }
.ui_stats_session .StatList { height: 110px; }
.StatChart .ChartTitle { margin-left: 12px; vertical-align: top; margin-top: 7px; width: 668px; color: #ffac68; }
.Columns { flow-children: right; margin-left: 11px; margin-top: 34px; }
.ChartSlot { width: 56px; height: 170px; }
.Plot { width: 32px; height: 118px; horizontal-align: center; margin-top: 24px; }
.ChartBar { vertical-align: bottom; height: 0%; width: 100%; background-color: #73d5ff; border-radius: 3px; }
.ChartBar.ui_peak { background-color: #ffba82; }
.StatChart .ChartValue { vertical-align: top; width: 56px; text-align: center; }
.StatChart .ChartKey { vertical-align: bottom; width: 56px; text-align: center; color: #ddcfc2; }"""]
    for mode in stats_contract['modes']:
        rules.append(f'.ui_{mode} .Rows {{ visibility: collapse; }}')
        rules.append(f'.ui_{mode} .Stats {{ visibility: visible; }}')
    for n in range(stats_contract['steps'] + 1):
        rules.append(f'.StatFill.ui_pct_{n} {{ width: {n}%; }}')
        rules.append(f'.ChartBar.ui_pct_{n} {{ height: {n}%; }}')
    return '\n'.join(rules) + '\n'
