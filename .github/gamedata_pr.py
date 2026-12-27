"""Propose complete, independently rechecked fallback updates for a single Linux build."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

from signatures import gh, normalize

CONFIG = Path("src/WCS2/configs/gamedata.json")
FIELDS = {
    "TraceShape": "trace_shape",
    "GameTraceManager": "game_trace_manager",
    "CTraceFilter": "trace_filter_vtable",
}


def replace_patterns(source, patterns):
    # Preserve comments, whitespace, RIP metadata and unaffected entries byte for byte.
    for name, pattern in patterns.items():
        field = re.compile(r'"' + FIELDS[name] + r'"\s*:\s*\{\s*"pattern"\s*:\s*"([^"]+)"')
        match, = field.finditer(source)
        source = source[:match.start(1)] + normalize(pattern) + source[match.end(1):]
    return source


def compare(config, build, *, generate=False):
    library = Path(f"depots/2347773/{build}/game/csgo/bin/linuxsteamrt64/libserver.so").resolve()
    checker = Path(".github/binary-check/bin/Release/net10.0/BinaryCheck.dll").resolve()
    with tempfile.TemporaryDirectory() as work:
        candidate = Path(work) / "gamedata.json"
        candidate.write_bytes(config)
        command = ["dotnet", str(checker), str(library), str(candidate)]
        if generate:
            command.append("--propose")
        subprocess.run(command, cwd=work, check=True,
                       env={k: v for k, v in os.environ.items() if k != "GH_TOKEN"})
        return json.loads((Path(work) / "result.json").read_text())


def git(*args):
    return subprocess.check_output(["git", *args], text=True).strip()


def draft(repo, build, config, failed):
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

    names = ", ".join(failed)
    title = f"fix(gamedata): update Linux {names} for CS2 build {build}"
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
        f"Linux manifest **{os.environ['MANIFEST']}**. Updated fallbacks: {names}.\n\n"
        "The workflow derived these patterns from the dynamic resolver in the public Linux build. "
        f"[Offline verification](https://github.com/{repo}/actions/runs/{os.environ['GITHUB_RUN_ID']}) "
        "matched all three dynamic targets with the proposed file.\n\n"
        "Please test on WCS #2 and review manually before merging."
    )
    return gh("pr", "create", "--repo", repo, "--draft", "--base", "main", "--head", branch,
              "--title", title, "--body", body)


def propose(repo, failed, candidates):
    if not failed or os.environ.get("GITHUB_REF") != "refs/heads/main":
        return None
    if set(failed) != candidates.keys() or not candidates.keys() <= FIELDS.keys():
        return None
    source = CONFIG.read_bytes()
    config = replace_patterns(source.decode(), candidates).encode()
    build = os.environ["BUILD"]
    if config == source:
        return None
    result = compare(config, build)
    if result["failed"] or len(result["rows"]) != 3:
        return None
    return draft(repo, build, config, failed)
