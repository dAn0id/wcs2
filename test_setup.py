"""Run with python3 test_setup.py on Linux."""
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import setup


class SetupTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name) / "csgo"
        self.root.mkdir()
        self.stage = Path(tmp.name) / "stage"
        self.stage.mkdir()

    def test_registration(self):
        text = "\tGame_LowViolence csgo_lv\r\n\tGame csgo\r\n"
        result = setup.register(text)
        self.assertEqual(result, text.replace("\tGame csgo", "\tGame\tcsgo/addons/metamod\r\n\tGame csgo"))
        self.assertEqual(setup.register(result), result)
        with self.assertRaises(ValueError):
            setup.register("// Game csgo")

    def test_workshop(self):
        text = 'mm_client_extra_addons "123,456" // maps\r\n'
        result = setup.workshop(text)
        self.assertEqual(result, text.replace("456", "456," + setup.ITEM))
        self.assertEqual(setup.workshop(result), result)
        with self.assertRaises(ValueError):
            setup.workshop(text * 2)

    def test_conflict(self):
        (self.root / "example.so").write_bytes(b"old")
        (self.stage / "example.so").write_bytes(b"new")
        with self.assertRaises(ValueError):
            setup.plan(self.root, self.stage, [])

    def test_link(self):
        (self.root / "addons").symlink_to(self.stage)
        with self.assertRaises(ValueError):
            setup.safe(self.root, "addons/test")

    def test_rollback(self):
        (self.root / "old").write_bytes(b"original")
        for name in ("old", "new"):
            (self.stage / name).write_bytes(b"test")
        with self.assertRaises(FileNotFoundError):
            setup.install(self.root, self.stage, ["new", "old", "nested/missing"])
        self.assertEqual((self.root / "old").read_bytes(), b"original")
        self.assertFalse((self.root / "new").exists())
        self.assertFalse((self.root / "nested").exists())

    def test_existing_metamod(self):
        for rel in setup.MM:
            for folder in (self.root, self.stage):
                (folder / rel).parent.mkdir(parents=True, exist_ok=True)
                (folder / rel).write_bytes(folder.name.encode())
        with patch("setup.ask", side_effect=["n", "REPLACE"]):
            changes = setup.plan(self.root, self.stage, [setup.OPTIONS[0]])
        self.assertEqual(set(changes), set(setup.MM))
        with patch("setup.ask", return_value="y"):
            self.assertEqual(setup.plan(self.root, self.stage, [setup.OPTIONS[0]]), [])

    @patch("setup.subprocess.run")
    def test_corrupt_download(self, download):
        (self.stage.parent / "download").write_bytes(b"bad")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            setup.unpack(setup.OPTIONS[0], self.stage)
        self.assertFalse(list(self.stage.iterdir()))


if __name__ == "__main__":
    unittest.main()
