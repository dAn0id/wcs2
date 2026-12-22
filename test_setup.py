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
        self.assertEqual(result, text + 'mm_extra_addons "' + setup.ITEM + '"\r\n')
        self.assertEqual(setup.workshop(result), result)
        with self.assertRaises(ValueError):
            setup.workshop(text * 2)

    def test_workshop_migration(self):
        item = setup.ITEM
        before = (f'mm_client_extra_addons "1,{item},2" // keep\r\n'
                  f'mm_extra_addons "{item},3,{item}"\r\n')
        after = 'mm_client_extra_addons "1,2" // keep\r\nmm_extra_addons "3,' + item + '"\r\n'
        self.assertEqual(setup.workshop(before), after)
        self.assertEqual(setup.workshop(after), after)
        self.assertEqual(setup.workshop(""), f'mm_extra_addons "{item}"\n')
        for bad in ['mm_extra_addons "x"', 'mm_extra_addons ""\nmm_extra_addons ""']:
            with self.assertRaises(ValueError):
                setup.workshop(bad)

    def test_workshop_plan(self):
        path = self.root / setup.CFG
        path.parent.mkdir(parents=True)
        data = f'mm_client_extra_addons "{setup.ITEM}" // HUD\r\n'
        path.write_bytes(data.encode("utf-8-sig"))
        self.assertEqual(setup.plan(self.root, self.stage, []), [])
        self.assertEqual(setup.plan(self.root, self.stage, [setup.OPTIONS[6]]), [Path(setup.CFG)])
        self.assertEqual((self.stage / setup.CFG).read_bytes(), setup.workshop(data).encode("utf-8-sig"))
        self.assertEqual(path.read_bytes(), data.encode("utf-8-sig"))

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

    def test_mode_and_component_numbers_are_separate(self):
        states = setup.inspect(self.root)
        with patch("setup.ask", side_effect=["1", "c", "99", "2,5"]):
            self.assertEqual(setup.select(states), [setup.OPTIONS[1], setup.OPTIONS[4]])
        with patch("setup.ask", return_value=""):
            self.assertEqual(setup.select(states), setup.OPTIONS)

    def test_detection_and_registration(self):
        for rel in setup.MM:
            (self.root / rel).parent.mkdir(parents=True, exist_ok=True)
            (self.root / rel).write_bytes(b"test")
        (self.root / "gameinfo.gi").write_text(setup.register("Game csgo"))
        states = setup.inspect(self.root)
        self.assertEqual(states[setup.OPTIONS[0]], "Detected")
        with patch("setup.ask", return_value="r"):
            self.assertNotIn(setup.OPTIONS[5], setup.select(states))
        (self.root / setup.MM[0]).unlink()
        self.assertEqual(setup.inspect(self.root)[setup.OPTIONS[0]], "Partial")

    def test_css_repair_or_skip_whole_package(self):
        name = setup.OPTIONS[1]
        loader, binary = map(Path, setup.MARKERS[name][:2])

        def unpack(_, folder):
            for rel in (loader, binary):
                (folder / rel).parent.mkdir(parents=True, exist_ok=True)
                (folder / rel).write_bytes(b"pinned")

        (self.root / binary).parent.mkdir(parents=True)
        (self.root / binary).write_bytes(b"other")
        with patch("setup.unpack", unpack):
            with patch("setup.ask", return_value=""):
                with self.assertRaises(EOFError):
                    setup.prepare(self.root, self.stage, name, setup.inspect(self.root))
            with patch("setup.ask", return_value="KEEP"):
                self.assertEqual(setup.prepare(self.root, self.stage, name, setup.inspect(self.root)), "skip")
            self.assertFalse((self.stage / loader).exists())
            self.assertEqual((self.root / binary).read_bytes(), b"other")
            (self.root / binary).write_bytes(b"pinned")
            self.assertEqual(setup.prepare(self.root, self.stage, name, setup.inspect(self.root)), "stage")
            self.assertEqual(setup.plan(self.root, self.stage, [name]), [loader])

    @patch("setup.subprocess.run")
    def test_corrupt_download(self, download):
        (self.stage.parent / "download").write_bytes(b"bad")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            setup.unpack(setup.OPTIONS[0], self.stage)
        self.assertFalse(list(self.stage.iterdir()))


if __name__ == "__main__":
    unittest.main()
