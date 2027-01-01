"""Run with python3 test_setup.py on Linux."""
from contextlib import redirect_stdout
from pathlib import Path
import io
import json
import subprocess
import sys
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

    def test_stable_release_metadata(self):
        filename = "WCS2-v9.10.11-linux-x64.zip"
        url = "https://github.com/dAn0id/wcs2/releases/download/v9.10.11/" + filename
        asset = dict(name=filename, browser_download_url=url, state="uploaded",
                     size=100, digest="sha256:" + "a" * 64)
        release = dict(tag_name="v9.10.11", draft=False, prerelease=False, assets=[asset])
        with patch("setup.subprocess.run") as request:
            request.return_value.stdout = json.dumps(release).encode()
            self.assertEqual(setup.latest_wcs2(), (url, "a" * 64, setup.CSS + "plugins/"))
            request.assert_called_once()
            self.assertEqual(request.call_args.args[0][-1], setup.LATEST_URL)
        for bad in [dict(draft=True), dict(prerelease=True), dict(tag_name="v9.10.11-beta"),
                    dict(assets=[]), dict(assets=[asset, asset]), dict(assets=None)]:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                setup.stable_package({**release, **bad})
        for bad in [dict(digest=None), dict(digest="sha256:abc"), dict(state="new"),
                    dict(size=0), dict(size=129 << 20), dict(browser_download_url=url + "?other")]:
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                setup.stable_package({**release, "assets": [{**asset, **bad}]})

    @patch("setup.subprocess.run")
    def test_release_lookup_failure_stops_before_download(self, request):
        request.side_effect = subprocess.CalledProcessError(22, "curl")
        with self.assertRaisesRegex(ValueError, "api.github.com"):
            setup.unpack(setup.WCS2, self.stage)
        request.assert_called_once()
        self.assertFalse(list(self.stage.iterdir()))

    @patch("setup.latest_wcs2")
    @patch("setup.subprocess.run")
    def test_wcs2_hash_checked_before_extraction(self, download, latest):
        latest.return_value = ("https://github.com/test.zip", "0" * 64, setup.CSS + "plugins/")
        (self.stage.parent / "download").write_bytes(b"bad")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            setup.unpack(setup.WCS2, self.stage)
        latest.assert_called_once()
        self.assertFalse(list(self.stage.iterdir()))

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
        self.assertEqual((self.stage / setup.CFG).read_bytes(), setup.configure(data, "preserve").encode("utf-8-sig"))
        self.assertEqual(path.read_bytes(), data.encode("utf-8-sig"))

    def test_shared_profiles(self):
        admin = "3861642963"
        item = setup.ITEM
        before = (f'mm_extra_addons "11,{item},{admin},{item},22" // shared\r\n'
                  f'mm_client_extra_addons "33,{item},44" // private\r\n'
                  'mm_addon_debug "7" // custom\r\nunrelated 42\r\n')
        preserved = setup.configure(before, "preserve")
        self.assertEqual(preserved, before.replace(f"{item},{admin},{item},22", f"{admin},22,{item}")
                         .replace(f"33,{item},44", "33,44") + "mm_addon_mount_download 1\r\n")
        for profile, cache, duration, debug in [("development", 0, 0, 1), ("production", 1, 3600, 0)]:
            after = setup.configure(preserved, profile)
            self.assertIn(f'mm_addon_debug "{debug}" // custom\r\n', after)
            self.assertIn(f'mm_cache_clients_with_addons {cache}\r\n', after)
            self.assertIn(f'mm_cache_clients_duration {duration}\r\n', after)
            for pair in ("mm_extra_addons_timeout 15", "mm_addon_connection_timeout 60",
                         "mm_addon_mount_download 1", "mm_block_disconnect_messages 1"):
                self.assertIn(pair + "\r\n", after)
            self.assertEqual(after.splitlines()[:2], preserved.splitlines()[:2])
            self.assertEqual(setup.configure(after, profile), after)
            self.assertEqual(setup.configure(after, "preserve"), after)
            self.assertNotIn(admin, setup.configure("", profile))
            preserved = after

    def test_mount_download_all_profiles(self):
        for profile in setup.PROFILES:
            key = "mm_addon_mount_download"
            result = setup.configure(f'{key} "false" // keep\r\n', profile)
            self.assertIn(f'{key} "1" // keep\r\n', result)
            self.assertEqual(result, setup.configure(result, profile))
            for bad in ["2", "0;quit", "0\n"+key+" 1", "unknown"]:
                with self.assertRaises(ValueError):
                    setup.configure(key+" "+bad, profile)

    def test_profile_plan(self):
        path = self.root / setup.CFG
        path.parent.mkdir(parents=True)
        old = setup.configure('mm_extra_addons "3861642963"\r\n', "development")
        path.write_bytes(old.encode("utf-8-sig"))
        option = setup.OPTIONS[6]
        self.assertEqual(setup.inspect(self.root)[option], "Configured")
        self.assertEqual(setup.inspect(self.root, "production")[option], "Needs setup")
        self.assertEqual(setup.plan(self.root, self.stage, [option], "production"), [Path(setup.CFG)])
        self.assertEqual((self.stage / setup.CFG).read_bytes(),
                         setup.configure(old, "production").encode("utf-8-sig"))
        self.assertEqual(setup.plan(self.root, self.stage, [], "production"), [])
        self.assertEqual(path.read_bytes(), old.encode("utf-8-sig"))

    def test_profile_conflict(self):
        for bad in ["mm_addon_debug 1\nmm_addon_debug 0", "mm_cache_clients_duration never",
                    "echo test; mm_extra_addons 123", 'mm_extra_addons "123";echo test']:
            with self.assertRaises(ValueError):
                setup.configure(bad, "development")
        with self.assertRaises(ValueError):
            setup.configure("echo test; mm_extra_addons 123", "preserve")

    def test_profile_concurrent_edit(self):
        from types import SimpleNamespace
        path = self.root / setup.CFG
        path.parent.mkdir(parents=True)
        path.write_text('mm_extra_addons "42"\n')
        def change_during_review(*args, **kwargs):
            path.write_text('mm_extra_addons "42,3861642963"\n')
            return True
        with patch("setup.assume_owner"), patch("setup.check_stopped"), \
                patch("setup.select", return_value=[setup.OPTIONS[6]]), patch("setup.ask", return_value="y"), \
                patch("setup.panel", side_effect=change_during_review), patch("setup.install") as install:
            with self.assertRaisesRegex(ValueError, "changed during review"):
                setup.install_wizard(SimpleNamespace(game=self.root.parent, profile="production"))
            install.assert_not_called()
        self.assertEqual(path.read_text(), 'mm_extra_addons "42,3861642963"\n')

    def test_doctor_retries(self):
        log = self.stage / "current.log"
        def check(events):
            log.write_text("\n".join("[MultiAddonManager] " + event for event in events))
            with patch("setup.inspect", return_value={}), patch("builtins.print"):
                return setup.doctor(self.root.parent, "development", log)
        cfg = self.root / setup.CFG
        cfg.parent.mkdir(parents=True)
        original = setup.configure('mm_extra_addons "3861642963"\n', "development")
        cfg.write_bytes(original.encode())
        events = [f"Adding search path: /steam/{setup.ITEM}/{setup.ITEM}.vpk",
                  f"DownloadAddon: Addon download for {setup.ITEM} failed to start, server is not logged on Steam",
                  "DownloadAddon: Addon download for 3861642963 failed to start"]
        self.assertEqual(check(events), 1)
        events.append(f"Addon {setup.ITEM} downloaded successfully")
        self.assertEqual(check(events), 1)
        events.append("Addon download started for 3861642963")
        self.assertEqual(check(events), 0)
        self.assertEqual(check(events + ["Failed to lookup signature"]), 1)
        self.assertEqual(check(events[1:]), 1)
        self.assertEqual(check(events + events[1:2]), 1)
        self.assertEqual(cfg.read_bytes(), original.encode())

    def test_doctor_unsafe_markers(self):
        for case in ("file link", "linked parent", "directory", "glob link"):
            with self.subTest(case=case), tempfile.TemporaryDirectory() as tmp:
                game = Path(tmp) / "game"
                root = game / "csgo"
                root.mkdir(parents=True)
                option = setup.OPTIONS[4]
                marker = root / setup.MARKERS[option][0]
                reason = "Refusing a symbolic link"
                if case == "file link":
                    marker.parent.mkdir(parents=True)
                    target = Path(tmp) / "real.dll"
                    target.write_bytes(b"test")
                    marker.symlink_to(target)
                elif case == "linked parent":
                    external = Path(tmp) / "plugins"
                    (external / "WCS2").mkdir(parents=True)
                    (external / "WCS2/WCS2.dll").write_bytes(b"test")
                    (root / setup.CSS).mkdir(parents=True)
                    (root / setup.CSS / "plugins").symlink_to(
                        external, target_is_directory=True)
                elif case == "directory":
                    marker.mkdir(parents=True)
                    reason = "Expected a regular file"
                else:
                    option = setup.OPTIONS[1]
                    pattern = next(p for p in setup.MARKERS[option] if "*" in p)
                    marker = root / pattern.replace("10.*", "10.0.0")
                    marker.parent.mkdir(parents=True)
                    target = Path(tmp) / "real.so"
                    target.write_bytes(b"test")
                    marker.symlink_to(target)
                stream = io.StringIO()
                with redirect_stdout(stream):
                    result = setup.doctor(game)
                output = stream.getvalue()
                self.assertEqual(result, 1)
                self.assertIn("FAIL", output)
                self.assertIn(f"{option} [Review]", output)
                self.assertIn(reason, output)
                self.assertIn(str(marker), output)
                self.assertIn(setup.OPTIONS[0], output)
                self.assertNotIn("Traceback", output)

    def test_wizard_symlink_marker_blocks_selected_review(self):
        from types import SimpleNamespace
        api = self.root / setup.CSS / "api/CounterStrikeSharp.API.dll"
        api.parent.mkdir(parents=True)
        target = self.stage / "real.dll"
        target.write_bytes(b"test")
        api.symlink_to(target)
        stream = io.StringIO()
        with patch("setup.assume_owner"), patch("setup.check_stopped"), \
                patch("setup.select", return_value=[setup.OPTIONS[1]]), \
                redirect_stdout(stream):
            with self.assertRaisesRegex(ValueError, "Review this setting first"):
                setup.install_wizard(
                    SimpleNamespace(game=self.root.parent, profile="preserve"))
        self.assertIn("Refusing a symbolic link", stream.getvalue())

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

    def backup_dirs(self):
        return sorted(self.root.parent.glob(".wcs2-backup-*"))

    def test_install_journal_committed(self):
        (self.root / "old").write_bytes(b"original")
        (self.stage / "old").write_bytes(b"updated")
        (self.stage / "new").write_bytes(b"created")
        with patch("setup.fsync_file", wraps=setup.fsync_file) as fsync_file, \
                patch("setup.fsync_dir", wraps=setup.fsync_dir) as fsync_dir:
            setup.install(self.root, self.stage, ["old", "new"])
        self.assertEqual((self.root / "old").read_bytes(), b"updated")
        self.assertEqual((self.root / "new").read_bytes(), b"created")
        self.assertTrue(fsync_file.called)
        self.assertTrue(fsync_dir.called)
        (backup,) = self.backup_dirs()
        journal = setup.read_journal(backup)
        self.assertEqual(journal["state"], "committed")
        self.assertEqual(journal["root"], str(self.root.resolve()))
        self.assertEqual(journal["changes"], [["old", True], ["new", False]])
        self.assertEqual((backup / "old").read_bytes(), b"original")
        self.assertEqual((backup / "new-files.txt").read_text(), "new\n")
        # A committed journal is a finished install: recovery is a no-op.
        self.assertEqual(setup.recover_interrupted(self.root), [])
        self.assertEqual((self.root / "old").read_bytes(), b"updated")

    def test_killed_install_is_rolled_back_by_recovery(self):
        (self.root / "old").write_bytes(b"original")
        (self.stage / "old").write_bytes(b"updated")
        (self.stage / "new").write_bytes(b"created")
        # Kill the installer process right after the first destination file
        # lands, so no in-process rollback can run: only the journal and the
        # backup directory survive, exactly like a real kill/power loss.
        script = (
            "import os, sys\n"
            "from pathlib import Path\n"
            "import setup\n"
            "root, stage = Path(sys.argv[1]), Path(sys.argv[2])\n"
            "real_replace = os.replace\n"
            "def kill_after_first(src, dst):\n"
            "    real_replace(src, dst)\n"
            "    if Path(dst).is_relative_to(root):\n"
            "        os._exit(42)\n"
            "os.replace = kill_after_first\n"
            "setup.install(root, stage, ['old', 'new'])\n"
        )
        result = subprocess.run(
            [sys.executable, "-c", script, str(self.root), str(self.stage)],
            cwd=Path(setup.__file__).parent, capture_output=True, text=True)
        self.assertEqual(result.returncode, 42, result.stderr)
        # The partial install a crash used to leave behind silently:
        self.assertEqual((self.root / "old").read_bytes(), b"updated")
        self.assertFalse((self.root / "new").exists())
        (backup,) = self.backup_dirs()
        self.assertEqual(setup.read_journal(backup)["state"], "installing")

        recovered = setup.recover_interrupted(self.root)

        self.assertEqual(recovered, [backup])
        self.assertEqual((self.root / "old").read_bytes(), b"original")
        self.assertFalse((self.root / "new").exists())
        self.assertEqual(setup.read_journal(backup)["state"], "rolled-back")
        self.assertEqual(setup.recover_interrupted(self.root), [])

    def test_recovery_removes_created_files_and_directories(self):
        # Hand-built interrupted state: one file replaced, one created in a
        # new directory, one not yet reached.
        (self.root / "old").write_bytes(b"updated")
        nested = self.root / "nested"
        nested.mkdir()
        (nested / "new").write_bytes(b"created")
        (self.root / "untouched").write_bytes(b"original")
        backup = self.root.parent / ".wcs2-backup-manual"
        backup.mkdir()
        (backup / "old").write_bytes(b"original")
        (backup / "untouched").write_bytes(b"original")
        setup.write_journal(backup, {
            "version": 1, "root": str(self.root.resolve()), "state": "installing",
            "started": 0,
            "changes": [["old", True], ["nested/new", False],
                        ["untouched", True]],
            "directories": ["nested"],
        })

        self.assertEqual(setup.recover_interrupted(self.root), [backup])
        self.assertEqual((self.root / "old").read_bytes(), b"original")
        self.assertFalse(nested.exists())
        self.assertEqual((self.root / "untouched").read_bytes(), b"original")

    def test_recovery_ignores_legacy_backup_without_journal(self):
        (self.root / "old").write_bytes(b"updated")
        backup = self.root.parent / ".wcs2-backup-legacy"
        backup.mkdir()
        (backup / "old").write_bytes(b"original")
        (backup / "new-files.txt").write_text("")

        self.assertEqual(setup.recover_interrupted(self.root), [])
        self.assertEqual((self.root / "old").read_bytes(), b"updated")

    def test_install_recovers_interrupted_predecessor_first(self):
        (self.root / "old").write_bytes(b"half-updated")
        backup = self.root.parent / ".wcs2-backup-manual"
        backup.mkdir()
        (backup / "old").write_bytes(b"original")
        setup.write_journal(backup, {
            "version": 1, "root": str(self.root.resolve()), "state": "installing",
            "started": 0, "changes": [["old", True]], "directories": [],
        })
        (self.stage / "old").write_bytes(b"updated")

        setup.install(self.root, self.stage, ["old"])

        self.assertEqual((self.root / "old").read_bytes(), b"updated")
        self.assertEqual(setup.read_journal(backup)["state"], "rolled-back")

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

    def _unpack_archive(self, name, files, kind):
        """Run unpack() against a crafted archive with a matching pinned hash."""
        import hashlib
        import tarfile
        import zipfile
        buffer = io.BytesIO()
        if kind == "zip":
            with zipfile.ZipFile(buffer, "w") as archive:
                for path, data in files.items():
                    archive.writestr(path, data)
        else:
            with tarfile.open(fileobj=buffer, mode="w:gz") as archive:
                for path, data in files.items():
                    info = tarfile.TarInfo(path)
                    info.size = len(data)
                    archive.addfile(info, io.BytesIO(data))
        data = buffer.getvalue()
        url, _, prefix = setup.PACKAGES[name]
        pinned = (url, hashlib.sha256(data).hexdigest(), prefix)

        def download(args, check):
            (self.stage.parent / "download").write_bytes(data)
            return subprocess.CompletedProcess(args, 0)

        with patch.dict(setup.PACKAGES, {name: pinned}), \
                patch("setup.subprocess.run", side_effect=download) as run:
            setup.unpack(name, self.stage)
        return run

    def test_package_download_size_limit(self):
        run = self._unpack_archive(setup.OPTIONS[1], {"addons/test.dll": b"data"}, "zip")
        args = run.call_args.args[0]
        self.assertEqual(args[args.index("--max-filesize") + 1],
                         str(setup.MAX_DOWNLOAD_BYTES))
        self.assertEqual((self.stage / "addons/test.dll").read_bytes(), b"data")

    def test_archive_entry_limit(self):
        for name, kind in [(setup.OPTIONS[1], "zip"), (setup.OPTIONS[3], "tar")]:
            files = {f"{kind}{i}.txt": b"x" for i in range(3)}
            with self.subTest(kind=kind), \
                    patch.object(setup, "MAX_ARCHIVE_ENTRIES", 2), \
                    self.assertRaisesRegex(ValueError, "entries"):
                self._unpack_archive(name, files, kind)

    def test_archive_size_limits(self):
        with patch.object(setup, "MAX_ENTRY_BYTES", 10), \
                self.assertRaisesRegex(ValueError, "exceeds"):
            self._unpack_archive(setup.OPTIONS[1], {"big.bin": b"x" * 100}, "zip")
        with patch.object(setup, "MAX_ENTRY_BYTES", 10), \
                self.assertRaisesRegex(ValueError, "exceeds"):
            self._unpack_archive(setup.OPTIONS[3], {"big.bin": b"x" * 100}, "tar")
        files = {"a.bin": b"x" * 60, "b.bin": b"y" * 60}
        with patch.object(setup, "MAX_EXTRACTED_BYTES", 100), \
                self.assertRaisesRegex(ValueError, "extracts to more"):
            self._unpack_archive(setup.OPTIONS[1], files, "zip")

    def test_backup_rotation(self):
        import os
        parent = self.root.parent
        backups = []
        for i in range(7):
            backup = parent / f".wcs2-backup-{i}"
            backup.mkdir()
            os.utime(backup, (1000 + i, 1000 + i))
            backups.append(backup)
        outside = parent / "outside"
        outside.mkdir()
        (outside / "keep.txt").write_text("keep")
        (parent / ".wcs2-backup-link").symlink_to(outside, target_is_directory=True)
        (parent / "unrelated").mkdir()
        setup.rotate_backups(parent, keep=5)
        self.assertEqual([b.exists() for b in backups],
                         [False, False, True, True, True, True, True])
        self.assertTrue((parent / ".wcs2-backup-link").is_symlink())
        self.assertEqual((outside / "keep.txt").read_text(), "keep")
        self.assertTrue((parent / "unrelated").is_dir())

    def test_install_rotates_backups(self):
        import os
        parent = self.root.parent
        for i in range(6):
            backup = parent / f".wcs2-backup-old{i}"
            backup.mkdir()
            os.utime(backup, (1000 + i, 1000 + i))
        (self.stage / "new").write_bytes(b"test")
        setup.install(self.root, self.stage, ["new"])
        remaining = [p for p in parent.iterdir()
                     if p.name.startswith(".wcs2-backup-") and p.is_dir()]
        self.assertEqual(len(remaining), setup.BACKUP_KEEP)
        self.assertFalse((parent / ".wcs2-backup-old0").exists())
        self.assertFalse((parent / ".wcs2-backup-old1").exists())
        self.assertTrue(any((p / "new-files.txt").exists() for p in remaining))

    def test_install_refuses_symlinked_parent(self):
        outside = self.stage.parent / "outside"
        outside.mkdir()
        (self.root / "addons").symlink_to(outside, target_is_directory=True)
        staged = self.stage / "addons/file"
        staged.parent.mkdir(parents=True)
        staged.write_bytes(b"test")
        with self.assertRaisesRegex(ValueError, "symbolic link"):
            setup.install(self.root, self.stage, ["addons/file"])
        self.assertFalse((outside / "file").exists())

    def test_wizard_pin(self):
        # The bootstrap must run the reviewed wizard, not an old release:
        # pin an immutable commit (full SHA, never a branch) and verify the
        # digest. The digest must equal this repository's setup.py, which
        # is byte-identical to setup.py at the pinned commit, so any
        # setup.py change fails here until the pin is refreshed -- the
        # pinned payload can never silently lag behind the protections
        # below again (as the v4.0.3 pin did).
        import hashlib
        import re
        script = Path("setup.sh").read_text()
        self.assertRegex(script, r"WIZARD_REF=[0-9a-f]{40}\b")
        digest = re.search(r"WIZARD_SHA256=([0-9a-f]{64})", script)
        self.assertIsNotNone(digest)
        wizard = Path("setup.py").read_bytes()
        self.assertEqual(hashlib.sha256(wizard).hexdigest(), digest.group(1),
                         "refresh WIZARD_REF/WIZARD_SHA256 in setup.sh for the new setup.py")
        self.assertIn("$WIZARD_REF/setup.py", script)
        self.assertNotIn("/main/setup.py", script)
        self.assertIn("--max-filesize", script)
        # The pinned payload (== setup.py above, by digest) must contain
        # the protections this pin exists to deliver to bootstrap users:
        # install journal + recovery (H6), download/extraction limits,
        # backup rotation and the no-follow backup copy (M12).
        for marker in (b"JOURNAL_NAME", b"write_journal", b"recover_interrupted",
                       b"MAX_DOWNLOAD_BYTES", b"MAX_ARCHIVE_ENTRIES",
                       b"MAX_ENTRY_BYTES", b"MAX_EXTRACTED_BYTES",
                       b"rotate_backups", b"O_NOFOLLOW"):
            self.assertIn(marker, wizard)


class DiscoveryTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.a = self.root / "host/.ampdata/instances/CS201/counter-strike2/730/game"
        self.b = self.root / "custom/serverfiles/game"
        for game in [self.a, self.b]:
            for rel in ("csgo/gameinfo.gi", setup.CS2_BINARY):
                file = game / rel
                file.parent.mkdir(parents=True)
                file.touch()

    def test_search(self):
        (self.root / "alias").symlink_to(self.a, target_is_directory=True)
        self.assertEqual(setup.find_servers([self.root, self.root, self.b], {self.a: "12"}),
                         sorted([self.a, self.b]))
        self.assertIn("RUNNING", setup.server_label(self.a, {self.a: "12"}))
        (self.a / setup.CS2_BINARY).unlink()
        self.assertEqual(setup.find_servers([self.root], {}), [self.b])
        (self.b / "csgo/gameinfo.gi").unlink()
        self.assertEqual(setup.find_servers([self.root], {}), [])

    def test_server_config(self):
        cfg = self.b / "csgo/cfg/server.cfg"
        cfg.parent.mkdir()
        self.assertEqual(setup.server_details(self.b, None), ("Unknown server", "?"))
        cfg.write_text('// hostname Fake\nhostname "Public #2" // note\nhostport "27019"\nrcon_password hidden\n')
        self.assertEqual(setup.server_details(self.b, None), ("Public #2", "27019"))
        cfg.write_text('port 65536\nhostname "Test\x1bName"\n')
        self.assertEqual(setup.server_details(self.b, None), ("TestName", "?"))
        cfg.rename(cfg.with_suffix(".other"))
        cfg.symlink_to(cfg.with_suffix(".other"))
        self.assertEqual(setup.server_details(self.b, None), ("Unknown server", "?"))

    def test_amp_game_port(self):
        module = self.a.parents[2] / "GenericModule.kvp"
        module.write_text('App.AppSettings={"hostname":"Test Server","password":"hidden"}\n'
                          'App.PrimaryApplicationPortRef=GamePort\n'
                          'App.Ports=[{"Ref":"AdminPort","Port":8085},{"Ref":"GamePort","Port":27016}]\n')
        self.assertEqual(setup.server_details(self.a, None), ("Test Server", "27016"))
        module.write_text('App.AppSettings=broken\nApp.Ports=[]\n')
        self.assertEqual(setup.server_details(self.a, None), ("Unknown server", "?"))

    def test_launch_arguments(self):
        args = "\0".join(["cs2", "-port", "27015", "+hostname", "Live Server", "+rcon_password", "hidden"])
        with patch("os.readlink", return_value=str(self.b / setup.CS2_BINARY)), \
             patch("setup.metadata_text", side_effect=lambda path: args if path.name == "cmdline" else ""):
            self.assertEqual(setup.server_details(self.b, "12"), ("Live Server", "27015"))

    def test_running_then_stopped(self):
        with patch("setup.Path.cwd", return_value=self.root), patch("setup.search_roots", return_value=[self.root]), \
             patch("setup.running_games", return_value=[(self.a, "12")]), \
             patch("setup.menu", side_effect=[2, 1]), patch("setup.ask", side_effect=["", "yes"]):
            self.assertEqual(setup.choose_game(), self.b)
            with self.assertRaises(ValueError):
                setup.check_stopped(self.a)

    def test_manual_and_current_directory(self):
        with patch("setup.Path.cwd", return_value=self.a.parent):
            self.assertEqual(setup.choose_game(), self.a)
        with patch("setup.Path.cwd", return_value=self.root), patch("setup.search_roots", return_value=[]), \
             patch("setup.running_games", return_value=[]), patch("setup.ask", return_value=str(self.b)):
            self.assertEqual(setup.choose_game(), self.b)


class AdminTests(unittest.TestCase):
    sid = "76561198012345678"

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.game = Path(temp.name).resolve()
        self.root = self.game / "csgo"
        api = self.root / setup.CSS / "api/CounterStrikeSharp.API.dll"
        api.parent.mkdir(parents=True)
        api.touch()

    def test_existing_flags(self):
        import json
        admins = {"Owner": {"identity": self.sid, "immunity": 55, "flags": ["@css/ban"]},
                  "Other": {"identity": "other"}}
        data = setup.admin_data(json.dumps(admins).encode(), self.sid, setup.FLAGS)
        admins["Owner"]["flags"].extend(setup.FLAGS)
        self.assertEqual(json.loads(data), admins)
        self.assertEqual(setup.admin_data(data, self.sid, setup.FLAGS), data)

    def test_invalid_records(self):
        for sid in ("", "0", "99999999999999999", "76561197960265728", self.sid + "0"):
            self.assertFalse(setup.valid_id(sid))
        for raw in (b'{"a":{},"a":{}}', b'[]', b'// comments', b'{"a": null}'):
            with self.assertRaises(ValueError):
                setup.admin_data(raw, self.sid, setup.FLAGS)

    def test_role_selection_grants_without_extra_prompt(self):
        import json
        path = self.root / setup.ADMIN_FILE
        for role in (1, 2, 2):
            with patch("setup.menu", side_effect=[1, role]), patch("setup.ask", side_effect=[self.sid]):
                self.assertTrue(setup.configure_admin(self.game))
            self.assertEqual(list(json.loads(path.read_text()).values()),
                             [{"identity": self.sid, "flags": list(setup.FLAGS[:role])}])

    def test_skip_admin(self):
        with patch("setup.menu", return_value=0):
            self.assertFalse(setup.configure_admin(self.game))
        self.assertFalse((self.root / setup.ADMIN_FILE).exists())

    def test_join_hint(self):
        for admin, command in [(True, "!wcsadmin"), (False, "!wcs")]:
            with patch("builtins.print") as output:
                setup.join_hint(admin)
            self.assertIn(command, output.call_args.args[0].split())

    def test_join(self):
        import sqlite3
        path = self.root / setup.WCS_DIR / "data/wcs2.sqlite"
        path.parent.mkdir(parents=True)
        db = sqlite3.connect(path)
        db.execute("CREATE TABLE players (steamid INTEGER, name TEXT, lastconnect INTEGER)")
        db.executemany("INSERT INTO players VALUES (?, ?, ?)",
                       [(self.sid, "test\n\x1b", 20), (0, "fake", 30), (int(self.sid)+1, "old", 2)])
        db.commit()
        db.close()
        with patch("time.time", return_value=15), patch("setup.ask"), patch("setup.menu", side_effect=[1, 1]):
            self.assertEqual(setup.discover(self.game), self.sid)
        self.assertEqual(setup.recent_players(self.root, 15), [(self.sid, "test")])

    def test_instance_match(self):
        path = Path("/home/server/.ampdata/instances/CS202")
        listing = f"Instance ID | 123\nInstance Name | CS202\nRunning | No\nData Path | {path}\n"
        self.assertTrue(setup.stopped_instance(listing.replace("|", chr(0x2502)), path))
        self.assertFalse(setup.stopped_instance(listing.replace("No", "Yes"), path))
        self.assertFalse(setup.stopped_instance(listing, path.parent / "CS201"))

    def test_owner_switch(self):
        import os
        from types import SimpleNamespace
        account = SimpleNamespace(pw_name="server", pw_uid=1234, pw_gid=1235, pw_dir="/srv")
        with patch.dict(os.environ, {"TERM": "xterm"}), patch("pwd.getpwuid", return_value=account), \
             patch("setup.ask", return_value="yes"), patch("os.geteuid", side_effect=[0, 0, 1234]), \
             patch("os.getuid", return_value=1234), patch("os.initgroups") as groups, \
             patch("os.setgid") as gid, patch("os.setuid") as uid, patch("os.chdir"), patch("os.umask"):
            setup.assume_owner(self.game)
            groups.assert_called_once_with("server", 1235)
            gid.assert_called_once_with(1235)
            uid.assert_called_once_with(1234)
            self.assertEqual(os.environ["HOME"], "/srv")
            self.assertEqual(os.environ["TERM"], "xterm")


class TerminalTests(unittest.TestCase):
    def test_real_terminal(self):
        import os
        import pty
        import subprocess
        import sys

        script = """
import setup
from pathlib import Path
states = dict.fromkeys(setup.OPTIONS, 'Not detected')
game = Path.cwd()
assert setup.menu('Choose server', ['Manual', ':27016 Server #2\\namp  /srv/CS202/game'], 'SERVER SELECTION') == 1
assert setup.menu('Choose access', ['Skip', 'Root']) == 1
assert setup.choose_profile() == 'preserve'
assert setup.select(states, game) == [setup.OPTIONS[1]]
assert setup.panel(game, changes=[Path(str(i)) for i in range(50)]) is True
try:
    setup.select(states, game)
except EOFError:
    print('cancelled safely')
"""
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        self.addCleanup(os.close, slave)
        env = dict(os.environ, TERM="xterm", LINES="24", COLUMNS="80")
        import select
        with subprocess.Popen([sys.executable, "-c", script], stdin=slave, stdout=slave,
                              stderr=slave, env=env) as child:
            try:
                for prompt, keys in [(b"Choose server", b"\x1bOB\r"), (b"ADMIN ACCESS", b"\x1bOB\r"), (b"MULTIADDONMANAGER", b"\r"), (b"COMPONENTS", b"c\x1bOB \r"), (b"REVIEW", b"\x1b[6~INSTALL\r"),
                                     (b"COMPONENTS", b"q"), (b"cancelled safely", b"")]:
                    data = b""
                    while prompt not in data:
                        self.assertTrue(select.select([master], [], [], 4)[0], data[-500:])
                        data += os.read(master, 8192)
                    os.write(master, keys)
                self.assertEqual(child.wait(timeout=5), 0)
            finally:
                if child.poll() is None:
                    child.kill()

    def _bootstrap_stubs(self, directory, python_code):
        import shutil
        import sys

        def stub(name, code):
            path = directory / name
            path.write_text("#!/bin/sh\n" + code + "\n")
            path.chmod(0o755)
        stub("uname", "echo Linux x86_64")
        stub("id", "echo 1000")
        stub("sudo", 'echo "$@" >> actions; exec "$@"')
        stub("apt-get", 'if [ "$1" = install ]; then echo installed > ready; fi')
        stub("curl", 'out=; while [ $# -gt 0 ]; do if [ "$1" = -o ]; then shift; out=$1; fi; '
                     'shift; done; printf "wizard\\n" > "$out"')
        stub("python3", python_code + '; exec ' + sys.executable + ' "$@"')
        for tool in ("mktemp", "cat", "rm"):
            stub(tool, f'exec {shutil.which(tool)} "$@"')

    def _pinned_script(self, directory, wizard=b"wizard\n"):
        import hashlib
        import re
        script = re.sub(r"WIZARD_SHA256=[0-9a-f]{64}",
                        "WIZARD_SHA256=" + hashlib.sha256(wizard).hexdigest(),
                        Path("setup.sh").read_text())
        path = directory / "setup.sh"
        path.write_text(script)
        return path

    def test_shell_bootstrap(self):
        import os
        import pty
        import subprocess
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            self._bootstrap_stubs(
                directory,
                'test -f ready || exit 1; '
                'if [ "$3" = wizard ]; then echo started >> actions; exit 0; fi')
            script = self._pinned_script(directory)
            master, slave = pty.openpty()
            self.addCleanup(os.close, master)
            self.addCleanup(os.close, slave)
            for answer, expected in [(b"n\n", 1), (b"y\n", 0), (b"", 0)]:
                os.write(master, answer)
                result = subprocess.run(["/bin/sh", str(script)], env={"PATH": tmp},
                                        cwd=tmp, stdin=slave, stdout=slave, timeout=5)
                self.assertEqual(result.returncode, expected)
                if expected:
                    self.assertFalse((directory / "actions").exists())
            self.assertEqual((directory / "actions").read_text().splitlines(),
                             ["apt-get update", "apt-get install python3", "started", "started"])

    def test_shell_bootstrap_rejects_tampered_wizard(self):
        import subprocess
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            self._bootstrap_stubs(
                directory,
                'if [ "$3" = wizard ]; then echo started >> actions; exit 0; fi')
            # Unmodified pin: the stub wizard does not match the pinned hash.
            script = directory / "setup.sh"
            script.write_text(Path("setup.sh").read_text())
            result = subprocess.run(["/bin/sh", str(script), "--help"], env={"PATH": tmp},
                                    cwd=tmp, capture_output=True, text=True, timeout=5)
            self.assertNotEqual(result.returncode, 0)
            self.assertIn("SHA-256 mismatch", result.stderr)
            self.assertFalse((directory / "actions").exists())
            # Same download with the matching pin starts the wizard.
            script = self._pinned_script(directory)
            result = subprocess.run(["/bin/sh", str(script), "--help"], env={"PATH": tmp},
                                    cwd=tmp, capture_output=True, text=True, timeout=5)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual((directory / "actions").read_text().splitlines(), ["started"])


if __name__ == "__main__":
    unittest.main()
