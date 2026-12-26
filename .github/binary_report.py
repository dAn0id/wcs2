"""Only completed symbol comparisons should create issues, including cached failures."""
import json
import os
from pathlib import Path

from signatures import report

TITLE = "[Binary Compatibility] Review CS2 Linux trace symbols"


def main():
    result = json.loads(Path("result.json").read_text())
    repo = os.environ["GITHUB_REPOSITORY"]
    workflow = f"https://github.com/{repo}/actions/workflows/binary.yml"
    body = "\n".join([
        f"CS2 public build **{os.environ['BUILD']}** · Linux manifest **{os.environ['MANIFEST']}**",
        "",
        "| Symbol | Dynamic | Static | Same target |",
        "| --- | --- | --- | --- |",
        *result["rows"],
        "",
        f"[Check logs]({workflow}) · Offline comparison only. Runtime behavior still needs in-game validation.",
    ])
    print(body)
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
        if os.environ.get("CACHE_HIT") == "true":
            print("Reused the comparison for this build and resolver.\n", file=summary)
        print(body, file=summary)
    if result["failed"]:
        if os.environ.get("PUBLISH_ALERT") == "true":
            report(repo, body, title=TITLE)
        raise SystemExit("Review Linux trace symbols")


if __name__ == "__main__":
    main()
