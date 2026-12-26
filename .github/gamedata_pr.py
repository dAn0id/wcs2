"""Propose only consensus TraceShape updates verified against this run's Linux build."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

from signatures import TRACKER, download, gh, linux_entry, local_pattern, normalize, tracker_revision

CONFIG = Path("src/WCS2/configs/gamedata.json")
PROJECTS = ("CS2Fixes", "cs2kz-metamod")


def consensus(revision):
    patterns = set()
    for project in PROJECTS:
        url = f"https://raw.githubusercontent.com/{TRACKER}/{revision}/.github/docs/{project}.md"
        status, pattern = linux_entry(download(url).decode(), "TraceShape")
        if status != "\u2705":
            return None
        patterns.add(normalize(pattern))
    return patterns.pop() if len(patterns) == 1 else None


def replace_pattern(source, pattern):
    # Preserve comments, whitespace and every other key byte for byte.
    field = re.compile(r'("trace_shape"\s*:\s*\{\s*"pattern"\s*:\s*")([^"]+)(")')
    match, = field.finditer(source)
    if normalize(match[2]) != local_pattern():
        raise ValueError("Unexpected TraceShape entry")
    return source[:match.start(2)] + normalize(pattern) + source[match.end(2):]


def verified(config, build):
    library = Path(f"depots/2347773/{build}/game/csgo/bin/linuxsteamrt64/libserver.so").resolve()
    checker = Path(".github/binary-check/bin/Release/net10.0/BinaryCheck.dll").resolve()
    with tempfile.TemporaryDirectory() as work:
        candidate = Path(work) / "gamedata.json"
        candidate.write_bytes(config)
        subprocess.run(["dotnet", str(checker), str(library), str(candidate)], cwd=work, check=True,
                       env={k: v for k, v in os.environ.items() if k != "GH_TOKEN"})
        result = json.loads((Path(work) / "result.json").read_text())
        return result["failed"] == [] and len(result["rows"]) == 3


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def draft(repo, build, config, revision):
    base = os.environ["GITHUB_SHA"]
    if gh("api", f"repos/{repo}/git/ref/heads/main", "--jq", ".object.sha") != base:
        return None
    branch = f"automation/gamedata-{build}-{hashlib.sha256(config).hexdigest()[:12]}"
    # Respect review decisions, including a manually closed proposal.
    pulls = json.loads(gh("pr", "list", "--repo", repo, "--base", "main", "--head", branch,
                          "--state", "all", "--json", "url,state,isCrossRepository"))
    for pr in pulls:
        if not pr["isCrossRepository"]:
            return pr["url"] if pr["state"] == "OPEN" else None

    title = f"fix(gamedata): update Linux TraceShape for CS2 build {build}"
    git("switch", "--detach", base)
    CONFIG.write_bytes(config)
    git("add", "--", CONFIG.as_posix())
    if git("diff", "--cached", "--name-only", base) != CONFIG.as_posix():
        raise ValueError("Unexpected files in proposal")
    git("-c", "user.name=github-actions[bot]", "-c", "user.email=41898282+github-actions[bot]@users.noreply.github.com",
        "commit", "-m", title)
    auth = ("-c", "credential.helper=!gh auth git-credential")
    ref = f"refs/heads/{branch}"
    if git(*auth, "ls-remote", "origin", ref):
        # Recover from a previous failed PR creation without rewriting another branch.
        git(*auth, "fetch", "--depth=1", "origin", ref)
        if git("rev-parse", "FETCH_HEAD^{tree}") != git("rev-parse", "HEAD^{tree}"):
            raise ValueError("Proposal branch has changed")
    else:
        git(*auth, "push", "origin", f"HEAD:{ref}")
    body = (
        f"Linux manifest **{os.environ['MANIFEST']}**. Only the TraceShape fallback changes.\n\n"
        f"[CS2Fixes and cs2kz-metamod references](https://github.com/{TRACKER}/tree/{revision}/.github/docs) agree. "
        f"[Offline verification](https://github.com/{repo}/actions/runs/{os.environ['GITHUB_RUN_ID']}) "
        "matched all three dynamic targets with the proposed file.\n\n"
        "Please test on WCS #2 and review manually before merging."
    )
    return gh("pr", "create", "--repo", repo, "--draft", "--base", "main", "--head", branch,
              "--title", title, "--body", body)


def propose(repo, failed):
    if failed != ["TraceShape"] or os.environ.get("GITHUB_REF") != "refs/heads/main":
        return None
    revision = tracker_revision()
    pattern = consensus(revision)
    if not pattern or pattern == local_pattern():
        return None
    config = replace_pattern(CONFIG.read_bytes().decode(), pattern).encode()
    build = os.environ["BUILD"]
    if not verified(config, build):
        return None
    return draft(repo, build, config, revision)
