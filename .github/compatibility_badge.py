"""Publish the combined status, retaining the last real binary comparison on cache hits."""
from datetime import datetime, timezone
import os
from pathlib import Path

from badges import badge


def render(directory, checked, binary, dependencies):
    stamp = directory / "compatibility-checked.txt"
    previous = int(stamp.read_text()) if stamp.exists() else 0
    latest = max(previous, int(checked or 0))
    if latest > previous:
        stamp.write_text(f"{latest}\n")
    when = datetime.fromtimestamp(latest, timezone.utc).strftime("%d.%m.%Y %H:%M UTC") if latest else "not tested"
    if binary != "success" or dependencies != "success":
        status, color = "failed", "#bc402d"
    elif latest:
        status, color = "passing", "#26843b"
    else:
        status, color = "unknown", "#ac6600"
    print(f"CS2 compatibility {status}, last binary check {when}")
    svg = badge("CS2 Compatibility", f"{status} \u00b7 {when}", color, 115, 215)
    (directory / "compatibility.svg").write_text(svg, encoding="utf-8")


if __name__ == "__main__":
    render(Path("published"), os.environ["CHECKED"], os.environ["BINARY"], os.environ["DEPENDENCIES"])
