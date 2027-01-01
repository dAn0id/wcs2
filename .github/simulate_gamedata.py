"""Exercise the real checker on disposable configs, with no network or publication."""
from itertools import combinations
import json
import os
from pathlib import Path
import tempfile
from unittest.mock import patch

import gamedata_pr as pr


def main():
    if json.loads(Path("result.json").read_text())["failed"]:
        print("Skipping synthetic failures to handle the actual compatibility alert.")
        return
    original = pr.CONFIG.read_text(encoding="utf-8")
    build = os.environ["BUILD"]
    with tempfile.TemporaryDirectory() as work, patch.dict(os.environ, GITHUB_REF="refs/heads/main"), \
            patch.object(pr, "CONFIG", Path(work) / "gamedata.json"), \
            patch.object(pr, "draft", return_value="simulated") as draft:
        for count in range(1, 4):
            for names in combinations(pr.FIELDS, count):
                # Exercise both ambiguous and absent signatures.
                broken = "48" if count == 1 else " ".join(["00", "FF"] * 16)
                corrupted = pr.replace_patterns(original, {key: broken for key in names})
                pr.CONFIG.write_bytes(corrupted.encode())
                result = pr.compare(pr.CONFIG.read_bytes(), build, generate=True)
                if result["failed"] != list(names):
                    raise RuntimeError(f"Unexpected failure list for {names}")
                draft.reset_mock()
                if pr.propose("test/repo", result["failed"], result["candidates"]) != "simulated":
                    raise RuntimeError(f"No complete verified repair for {names}")
                draft.assert_called_once()
                print(f"Verified draft simulation for {', '.join(names)}")

        config = json.loads("\n".join(line for line in original.splitlines() if not line.lstrip().startswith("//")))
        entries = config["linux_signatures"]
        wrong = pr.replace_patterns(original, {"GameTraceManager": entries["trace_filter_vtable"]["pattern"]})
        result = pr.compare(wrong.encode(), build, generate=True)
        # A vtable cannot satisfy the manager's segment contract. The resolver
        # must discard it before address comparison, keeping dynamic resolution intact.
        manager = next(t for t in result["targets"] if t["name"] == "GameTraceManager")
        if (result["failed"] != ["GameTraceManager"] or manager["dynamic"] != "ok"
                or manager["signature"] != "missing" or manager["match"] != "unresolved"
                or manager["signature_offset"] is not None):
            raise RuntimeError("Wrong-segment signature was not rejected before comparison")

        config["dynamic"]["trace_filter_rtti_name"] = "missing_test_anchor"
        result = pr.compare(json.dumps(config).encode(), build, generate=True)
        if "CTraceFilter" not in result["failed"] or result["candidates"]:
            raise RuntimeError("Unsafe repair without a complete dynamic reference")
        print("Wrong target and missing dynamic reference checks passed")


if __name__ == "__main__":
    main()
