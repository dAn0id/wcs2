import tempfile
import unittest
from pathlib import Path
from xml.etree import ElementTree

from compatibility_badge import render


class BadgeTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.directory = Path(directory.name)

    def label(self, checked="", binary="success", dependencies="success"):
        render(self.directory, checked, binary, dependencies)
        return ElementTree.parse(self.directory / "compatibility.svg").getroot().get("aria-label")

    def test_cache_hit_and_dependency_alert_retain_binary_time(self):
        first = self.label("1704067200")
        self.assertIn("passing", first)
        self.assertIn("01.01.2024 00:00 UTC", first)
        self.assertEqual(self.label(), first)
        self.assertIn("failed \u00b7 01.01.2024 00:00 UTC", self.label(dependencies="failure"))
        self.assertEqual(self.label(), first)

    def test_only_completed_checks_advance_timestamp(self):
        self.assertIn("not tested", self.label(binary="failure"))
        self.label("1704067200")
        self.assertIn("01.01.2024 00:00 UTC", self.label(binary="failure"))
        self.assertIn("failed \u00b7 01.01.2024 00:01 UTC", self.label("1704067260", binary="failure"))


if __name__ == "__main__":
    unittest.main()
