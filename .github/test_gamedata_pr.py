import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import binary_report
import gamedata_pr as pr
from signatures import local_pattern


@patch.dict(os.environ, GITHUB_REF="refs/heads/main", BUILD="123", MANIFEST="456", GITHUB_RUN_ID="789")
class ProposalTests(unittest.TestCase):
    def test_require_exact_set_and_main(self):
        for failures, candidates in [
            ([], {}), (["CTraceFilter"], {}), (["unknown"], {"unknown": "AA"}),
            (["TraceShape"], {"TraceShape": "AA", "CTraceFilter": "BB"}),
            (["TraceShape", "GameTraceManager"], {"TraceShape": "AA"}),
        ]:
            self.assertIsNone(pr.propose("a/b", failures, candidates))
        os.environ["GITHUB_REF"] = "refs/heads/test"
        self.assertIsNone(pr.propose("a/b", ["TraceShape"], {"TraceShape": "AA"}))

    def test_preserve_other_settings(self):
        source = pr.CONFIG.read_bytes().decode()
        self.assertEqual(pr.replace_patterns(source, {"TraceShape": "AB ?? CD"}),
                         source.replace(local_pattern(), "AB ? CD", 1))
        with self.assertRaises(ValueError):
            pr.replace_patterns(source, {"CTraceFilter": 'AB " CD'})
        with self.assertRaises(ValueError):
            pr.replace_patterns(source + source, {"GameTraceManager": "AA"})

    @patch.object(pr, "compare")
    @patch.object(pr, "draft")
    def test_gate_on_full_validation(self, draft, compare):
        patterns = {key: "AB ? CD" for key in pr.FIELDS}
        compare.return_value = {"rows": ["a", "b", "c"], "failed": ["CTraceFilter"]}
        pr.propose("a/b", list(patterns), patterns)
        draft.assert_not_called()
        compare.return_value["failed"] = []
        pr.propose("a/b", list(patterns), patterns)
        draft.assert_called_once()
        self.assertEqual(draft.call_args.args[2], compare.call_args.args[0])

    @patch.object(binary_report, "report")
    @patch.object(pr, "draft")
    @patch.dict(os.environ, GITHUB_REPOSITORY="a/b", PUBLISH_ALERT="true", GITHUB_STEP_SUMMARY="summary")
    def test_incomplete_repair_reports_issue_only(self, draft, report):
        original = Path.cwd()
        with tempfile.TemporaryDirectory() as work:
            try:
                os.chdir(work)
                result = {"failed": ["TraceShape", "CTraceFilter"], "rows": [],
                          "candidates": {"TraceShape": "AA"}}
                Path("result.json").write_text(json.dumps(result))
                with self.assertRaises(SystemExit):
                    binary_report.main()
                draft.assert_not_called()
                report.assert_called_once()
            finally:
                os.chdir(original)

    @patch.dict(os.environ, GITHUB_SHA="current")
    def test_no_duplicate_or_reopened_pull(self):
        for state in ("OPEN", "CLOSED", "MERGED"):
            pulls = [{"state": state, "url": "link", "isCrossRepository": False}]
            with patch.object(pr, "gh", side_effect=["current", json.dumps(pulls)]):
                self.assertEqual(pr.draft("a/b", "123", b"new", ["TraceShape", "CTraceFilter"]), "link" if state == "OPEN" else None)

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
                self.assertEqual(pr.draft("a/b", "123", b"new", ["TraceShape", "CTraceFilter"]), "link")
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
