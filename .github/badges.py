"""Build README badges from the successful .NET test run."""
import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def badge(label, value, color, left, right):
    width = left + right
    return f"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="20" role="img" aria-label="{label}: {value}">
  <title>{label}: {value}</title>
  <clipPath id="round"><rect width="{width}" height="20" rx="3"/></clipPath>
  <g clip-path="url(#round)">
    <path fill="#555" d="M0 0h{left}v20H0z"/>
    <path fill="{color}" d="M{left} 0h{right}v20H{left}z"/>
  </g>
  <g fill="#fff" text-anchor="middle" font-family="Verdana,DejaVu Sans,sans-serif" font-size="11">
    <text x="{left/2}" y="14">{label}</text>
    <text x="{left+right/2}" y="14">{value}</text>
  </g>
</svg>
"""


if __name__ == "__main__":
    results = Path(sys.argv[1])
    counts = ET.parse(results / "tests.trx").find(".//{*}Counters")
    passed = int(counts.attrib["passed"])
    if not passed or int(counts.attrib["failed"]):
        raise ValueError("Expected a successful test run")

    # The collector also measures test code and dependencies. Only report the plugin.
    report, = results.glob("*/*.cobertura.xml")
    plugin, = ET.parse(report).findall("./packages/package[@name='WCS2']")
    rate = float(plugin.attrib["line-rate"])
    if not 0 <= rate <= 1:
        raise ValueError("Invalid line coverage")
    color = "#26843b" if rate >= .8 else "#ac6600" if rate >= .5 else "#bc402d"
    out = results / "badges"
    out.mkdir(exist_ok=True)
    (out / "tests.svg").write_text(badge("tests", f"{passed} passed", "#26843b", 42, 84))
    (out / "coverage.svg").write_text(badge("coverage", f"{rate:.1%}", color, 67, 54))
    summary = f"**{passed} .NET tests passed** · **{rate:.1%} WCS2 line coverage**"
    # Preserve full precision even though the README rounds to one decimal.
    (out / "line-rate.txt").write_text(f"{rate}\n")
    if len(sys.argv) > 2:
        baseline = Path(sys.argv[2]) / "line-rate.txt"
        # First run after migration from SVG-only badges (main run 52013429731).
        previous = float(baseline.read_text()) if baseline.exists() else 0.22114561444470388
        if not 0 <= previous <= 1:
            raise ValueError("Invalid previous line coverage")
        delta = (rate - previous) * 100
        comparison = f"Previous main: {previous:.4%} to {rate:.4%} ({delta:+.4f} percentage points)"
        if rate < previous:
            print(f"::warning title=WCS2 line coverage decreased::{comparison}")
            comparison = "**Coverage decreased.** " + comparison
        summary += "\n\n" + comparison
    print(summary)
    if "GITHUB_STEP_SUMMARY" in os.environ:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as log:
            print(summary, file=log)
