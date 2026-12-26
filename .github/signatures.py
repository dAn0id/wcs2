"""Compare Linux server references without loading or changing game binaries."""
import json
import os
from pathlib import Path
import re
import subprocess
from time import sleep
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

TRACKER = "ianlucas/cs2-signatures"
GAMEDATA = "https://gamedata.cssharp.dev/latest.json"
TITLE = "[Signature Health] Review CS2 Linux signatures"
CHECKS = {
    "CS2Fixes": ["TraceShape"],
    "cs2kz-metamod": ["TraceShape"],
    "CounterStrikeSharp": ["CCSPlayer_ItemServices_CanAcquire", "GetCSWeaponDataFromKey"],
}


def download(request):
    for delay in (2, 5, 10, None):
        try:
            with urlopen(request, timeout=20) as response:
                return response.read()
        except (URLError, TimeoutError) as error:
            if delay is None or (isinstance(error, HTTPError) and error.code not in (408, 429, 500, 502, 503, 504)):
                raise
            print(f"Temporary download failure, retrying in {delay}s")
            sleep(delay)


def normalize(pattern):
    tokens = pattern.upper().split()
    if not tokens or any(not re.fullmatch(r"[A-F0-9]{2}|\?{1,2}", t) for t in tokens):
        raise ValueError("Invalid signature format")
    return " ".join("?" if t == "??" else t for t in tokens)


def local_pattern():
    path = Path("src/WCS2/configs/gamedata.json")
    config = json.loads(re.sub(r"(?m)^\s*//.*$", "", path.read_text(encoding="utf-8-sig")))
    return normalize(config["linux_signatures"]["trace_shape"]["pattern"])


def css_patterns(data):
    patterns = {}
    for name in CHECKS["CounterStrikeSharp"]:
        entry = data[name]["signatures"]
        if entry["library"] != "server":
            raise ValueError(f"Unexpected library for {name}")
        patterns[name] = normalize(entry["linux"])
    return patterns


def linux_entry(doc, name):
    sections = re.split(r"(?m)^### ", doc)
    section, = [s for s in sections if s.splitlines()[:1] == [name]]
    rows = []
    for row in re.findall(r"<tr>(.*?)</tr>", section, re.S):
        cells = [re.sub("<[^>]+>", "", c).strip() for c in re.findall(r"<td>(.*?)</td>", row, re.S)]
        if cells[1:3] == ["Linux", "server"]:
            rows.append(cells)
    (status, _, _, _, pattern), = rows
    return status, pattern


def check(doc, name, expected):
    status, pattern = linux_entry(doc, name)
    if status.startswith("❌"):
        return "tracker reports no match"
    if status.startswith("⚠"):
        return "tracker reports an ambiguous match"
    if status != "✅":
        raise ValueError("Unknown tracker status")
    if normalize(pattern) != expected:
        if name == "TraceShape":
            return "static WCS2 fallback differs from the reference"
        return f"[CounterStrikeSharp gamedata]({GAMEDATA}) differs from the tracker"
    return None


def gh(*args):
    return subprocess.check_output(["gh", *args], text=True, encoding="utf-8").strip()


def report(repo, body, *, title=TITLE):
    # Only update our own open alert. Never edit a user's issue or a pull request.
    numbers = gh("api", "--paginate", f"repos/{repo}/issues?state=open&per_page=100",
                 "--jq", f'.[] | select(.pull_request == null and .user.login == "github-actions[bot]" and .title == "{title}") | .number')
    if numbers:
        endpoint = f"repos/{repo}/issues/{int(numbers.splitlines()[0])}"
        if gh("api", endpoint, "--jq", ".body") != body:
            gh("api", endpoint, "-X", "PATCH", "-f", f"body={body}")
    else:
        print(gh("issue", "create", "--repo", repo, "--title", title, "--body", body))


def tracker_revision():
    sha = gh("api", f"repos/{TRACKER}/commits/main", "--jq", ".sha")
    if not re.fullmatch("[0-9a-f]{40}", sha):
        raise ValueError("Missing tracker revision")
    print(f"Tracker revision {sha}")
    return sha


def main():
    request = Request(GAMEDATA, headers={"User-Agent": "WCS2-Signature-Health/1.0 (+https://github.com/dAn0id/wcs2)"})
    expected = css_patterns(json.loads(download(request)))
    expected["TraceShape"] = local_pattern()
    sha = tracker_revision()
    findings, errors = [], []
    for project, names in CHECKS.items():
        path = f".github/docs/{project}.md"
        doc = download(f"https://raw.githubusercontent.com/{TRACKER}/{sha}/{path}").decode("utf-8")
        for name in names:
            label = f"{project} / {name}"
            try:
                result = check(doc, name, expected[name])
            except ValueError:
                errors.append(label)
                continue
            print(f"{label} - {result or 'OK'}")
            if result:
                findings.append(f"- [{label}](https://github.com/{TRACKER}/blob/main/{path}) — {result}")
    if errors:
        raise SystemExit("Incomplete tracker data for " + ", ".join(errors))
    if findings:
        repo = os.environ.get("GITHUB_REPOSITORY")
        if repo and os.environ.get("PUBLISH_ALERT") == "true":
            body = "\n".join(findings) + (
                f"\n\n[Check logs](https://github.com/{repo}/actions/workflows/signatures.yml) · Linux server\n\n"
                "Verify the affected references against the deployed CS2 and CounterStrikeSharp versions. "
                "A difference alone does not establish a runtime failure. No signatures were changed."
            )
            report(repo, body)
        raise SystemExit("Review Linux signatures")


if __name__ == "__main__":
    main()
