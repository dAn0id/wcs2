"""Two banks of four tiles per row. Slot zero is closest to the team emblem."""
def markup():
    def tile(i):
        return (f'<Panel id="fxTile{i}" class="FxTile" hittest="false">'
                f'<Panel id="fxIcon{i}" class="Art" hittest="false"/>'
                f'<Label id="fxName{i}" class="FxName" text="{{s:text}}" hittest="false"/>'
                f'<Label id="fxValue{i}" class="FxValue" text="{{s:text}}" hittest="false"/>'
                '<Panel class="FxBorder" hittest="false"/>'
                f'<Panel id="fxSweep{i}" class="FxSweep" hittest="false"/></Panel>')
    return ''.join(f'<Panel id="fxSide{s}" class="FxSide" hittest="false">' +
                   ''.join(tile(i) for i in range(s*8, s*8+8)) + '</Panel>' for s in range(2))


def styles():
    css = """
.FxSide { width: 188px; height: 91px; horizontal-align: center; vertical-align: bottom; margin-bottom: 6px; visibility: collapse; }
#fxSide0 { transform: translateX(-135px); }
#fxSide1 { transform: translateX(135px); }
.FxSide.shown { visibility: visible; }
.FxTile { width: 44px; height: 44px; background-color: #100f0eef; border-radius: 6px; visibility: collapse; }
.FxTile.shown { visibility: visible; }
.FxTile .Art { width: 17px; height: 17px; vertical-align: top; margin-top: 2px; wash-color: #9df6a6; }
.FxTile Label { font-family: Stratum2; horizontal-align: center; text-align: center; width: 42px; height: 12px; text-overflow: shrink; white-space: normal; color: #fff7ee; font-size: 10px; }
.FxTile .FxName { margin-top: 19px; }
.FxTile .FxValue { margin-top: 30px; font-size: 11px; font-weight: bold; color: #9df6a6; }
#fxSide1 .Art { wash-color: #ff7767; }
#fxSide1 .FxValue { color: #ff7767; }
.FxSweep { width: 100%; height: 100%; border-radius: 6px; }
.FxBorder { width: 100%; height: 100%; border: 1px solid #9df6a6; border-radius: 6px; }
#fxSide1 .FxBorder { border: 1px solid #ff7767; }
.FxSweep.active { background-color: #020307a6; transition-property: clip; transition-duration: 0.24s; transition-timing-function: linear; }
"""
    for i in range(16):
        x = (3-i%4 if i<8 else i%4)*47
        css += f'#fxTile{i} {{ margin-left: {x+1}px; margin-top: {i%8//4*47}px; }}\n'
    css += '.FxSide.single .FxTile { transform: translateY(23px); }\n'
    for i in range(1, 101):
        css += f'.FxSweep.arc{i} {{ clip: radial( 50% 50%, 0deg, {i*3.6:.1f}deg ); }}\n'
    return css
