import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import gamedata_pr as pr
from test_signatures import document


@patch.dict(os.environ, GITHUB_REF="refs/heads/main", BUILD="123", MANIFEST="456", GITHUB_RUN_ID="789")
class ProposalTests(unittest.TestCase):
    def test_only_trace_shape_on_main(self):
        for failures in ([], ["CTraceFilter"], ["TraceShape", "GameTraceManager"]):
            self.assertIsNone(pr.propose("a/b", failures))
        os.environ["GITHUB_REF"] = "refs/heads/test"
        self.assertIsNone(pr.propose("a/b", ["TraceShape"]))

    def test_require_two_matching_healthy_sources(self):
        first = document().encode()
        with patch.object(pr, "download", return_value=first):
            self.assertEqual(pr.consensus("revision"), "AB ? CD")
        for other in (first.replace(b"AB", b"AC"), document("unknown").encode()):
            with patch.object(pr, "download", side_effect=[first, other]):
                self.assertIsNone(pr.consensus("revision"))

    def test_preserve_other_settings(self):
        source = pr.CONFIG.read_bytes().decode()
        self.assertEqual(pr.replace_pattern(source, "AB ?? CD"),
                         source.replace(pr.local_pattern(), "AB ? CD", 1))
        with self.assertRaises(ValueError):
            pr.replace_pattern(source, 'AB " CD')

    @patch.object(pr, "tracker_revision", return_value="revision")
    @patch.object(pr, "consensus", return_value="AB ? CD")
    @patch.object(pr, "verified", return_value=False)
    @patch.object(pr, "draft")
    def test_gate_on_full_validation(self, draft, verified, consensus, revision):
        pr.propose("a/b", ["TraceShape"])
        draft.assert_not_called()
        verified.return_value = True
        pr.propose("a/b", ["TraceShape"])
        draft.assert_called_once()
        self.assertEqual(draft.call_args.args[2], verified.call_args.args[0])

    @patch.dict(os.environ, GITHUB_SHA="current")
    def test_no_duplicate_or_reopened_pull(self):
        for state in ("OPEN", "CLOSED", "MERGED"):
            pulls = [{"state": state, "url": "link", "isCrossRepository": False}]
            with patch.object(pr, "gh", side_effect=["current", json.dumps(pulls)]):
                self.assertEqual(pr.draft("a/b", "123", b"new", "rev"), "link" if state == "OPEN" else None)

    @patch.object(pr, "gh")
    def test_draft_only_with_local_git_remote(self, gh):
        original = Path.cwd()
        with tempfile.TemporaryDirectory() as work:
            try:
                os.chdir(work)
                pr.git("init", "--bare", "-q", "remote.git")
                pr.git("init", "-q", "-b", "main", "checkout")
                os.chdir("checkout")
                pr.git("remote", "add", "origin", "../remote.git")
                pr.CONFIG.parent.mkdir(parents=True)
                pr.CONFIG.write_bytes(b"old")
                pr.git("add", ".")
                pr.git("-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "-m", "base")
                base = pr.git("rev-parse", "HEAD")
                os.environ["GITHUB_SHA"] = base
                gh.side_effect = [base, "[]", "link"]
                self.assertEqual(pr.draft("a/b", "123", b"new", "rev"), "link")
                args = gh.call_args.args
                self.assertEqual(args[:2], ("pr", "create"))
                self.assertIn("--draft", args)
                self.assertEqual(args[args.index("--base") + 1], "main")
                self.assertEqual(pr.git("ls-remote", "origin", "refs/heads/main"), "")
                self.assertIn("refs/heads/automation/gamedata-123-", pr.git("ls-remote", "origin"))
            finally:
                os.chdir(original)


if __name__ == "__main__":
    unittest.main()
