"""Report unresolved builds and request a draft only for fully verified repairs."""
import json
import os
import subprocess
from pathlib import Path

from gamedata_pr import propose
from signatures import report

TITLE = "[Binary Compatibility] Review CS2 Linux trace symbols"


def main():
    result = json.loads(Path("result.json").read_text())
    repo = os.environ["GITHUB_REPOSITORY"]
    workflow = f"https://github.com/{repo}/actions/workflows/binary.yml"
    identity = result.get("build_identity") or {}
    compatibility = result.get("compatibility") or {}
    body = "\n".join([
        f"CS2 public build **{os.environ['BUILD']}** · Linux manifest **{os.environ['MANIFEST']}**",
        "",
        f"Build identity: build-id `{identity.get('build_id') or '<none>'}` · "
        f"SHA-256 `{identity.get('sha256') or '<unknown>'}`",
        f"Compatibility: **{compatibility.get('status', 'unknown')}**"
        + (f" — {compatibility['detail']}" if compatibility.get("detail") else ""),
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
            try:
                url = propose(repo, result["failed"], result.get("candidates", {}))
            except (ValueError, OSError, subprocess.CalledProcessError) as error:
                print(f"Draft unavailable ({type(error).__name__}). See the check logs.")
                url = None
            if url:
                print(f"Draft proposal: {url}")
                with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
                    print(f"\n[Review proposed gamedata]({url})", file=summary)
            else:
                report(repo, body, title=TITLE)
        raise SystemExit("Review Linux trace symbols")


if __name__ == "__main__":
    main()
