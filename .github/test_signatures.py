import unittest
from unittest.mock import patch

import signatures as monitor


def document(status="✅", name="CCSPlayer_ItemServices_CanAcquire"):
    return f"""### {name}

<table>
<tr><td>❌</td><td>Windows</td><td>server</td><td></td><td>00</td></tr>
<tr><td>{status}</td><td>Linux</td><td>server</td><td></td><td><pre>AB ?? CD</pre></td></tr>
</table>
"""


class SignatureTests(unittest.TestCase):
    @patch("signatures.sleep")
    @patch("signatures.urlopen")
    def test_transient_failure_retries(self, fetch, sleep):
        response = fetch.return_value
        response.__enter__.return_value.read.return_value = b"data"
        fetch.side_effect = [monitor.HTTPError("url", 503, "busy", {}, None), response]
        self.assertEqual(monitor.download("url"), b"data")
        sleep.assert_called_once_with(2)

    @patch("signatures.urlopen", side_effect=monitor.HTTPError("url", 404, "missing", {}, None))
    def test_missing_source_fails_immediately(self, fetch):
        with self.assertRaises(monitor.HTTPError):
            monitor.download("url")
        fetch.assert_called_once()

    def test_linux_only_and_normalized_wildcards(self):
        self.assertIsNone(monitor.check(document(), "CCSPlayer_ItemServices_CanAcquire", monitor.normalize("ab ? cd")))

    def test_changed_dependency(self):
        self.assertIn("differs", monitor.check(document(), "CCSPlayer_ItemServices_CanAcquire", "FF"))

    def test_dependency_status(self):
        name = "GetCSWeaponDataFromKey"
        self.assertIsNone(monitor.check(document(name=name), name, "AB ? CD"))
        self.assertIn("gamedata", monitor.check(document(name=name), name, "FF"))
        for status in ("❌", "⚠️(2)"):
            self.assertTrue(monitor.check(document(status, name), name, "FF"))

    def test_use_linux_server_gamedata(self):
        data = {n: {"signatures": {"library": "server", "linux": "ab ?? cd", "windows": "00"}}
                for n in monitor.CHECKS["CounterStrikeSharp"]}
        self.assertEqual(set(monitor.css_patterns(data).values()), {"AB ? CD"})
        data["GetCSWeaponDataFromKey"]["signatures"]["library"] = "client"
        with self.assertRaises(ValueError):
            monitor.css_patterns(data)

    def test_unreliable_data_is_not_a_mismatch(self):
        for doc in ("", document("unknown"), document() * 2, document().replace("Linux", "Windows")):
            with self.assertRaises(ValueError):
                monitor.check(doc, "CCSPlayer_ItemServices_CanAcquire", "FF")

    @patch("signatures.gh", side_effect=["", "issue-url"])
    def test_new_issue(self, gh):
        monitor.report("org/repo", "alert")
        self.assertEqual(gh.call_args.args[:2], ("issue", "create"))

    @patch("signatures.gh", side_effect=["42", "alert"])
    def test_no_repeat(self, gh):
        monitor.report("org/repo", "alert")
        self.assertEqual(gh.call_count, 2)

    @patch("signatures.gh", side_effect=["42", "previous", ""])
    def test_changed_findings_update_open_issue(self, gh):
        monitor.report("org/repo", "alert")
        self.assertEqual(gh.call_args.args[:4], ("api", "repos/org/repo/issues/42", "-X", "PATCH"))


if __name__ == "__main__":
    unittest.main()
