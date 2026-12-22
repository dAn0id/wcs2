#!/usr/bin/env python3
"""Interactive WCS2 installation for Linux x86-64. No third-party Python modules."""
import fcntl
import hashlib
import os
from pathlib import Path
import platform
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import tempfile
import zipfile

CSS = "addons/counterstrikesharp/"
CFG = "cfg/multiaddonmanager/multiaddonmanager.cfg"
ITEM = "3861001356"
GH = "https://github.com/"
# Review package layout and update hashes together when changing versions.
PACKAGES = {
    "Metamod:Source 2.0 build 1494": (
        "https://mms.alliedmods.net/mmsdrop/2.0/mmsource-2.0.0-git1494-linux.tar.gz",
        "5f9bd83abd8a3188e048c1c6ff6c4e8fee50ec2e982f6dd277262c3e8c5b7881", ""),
    "CounterStrikeSharp 1.0.381 with .NET 10": (
        GH + "roflmuffin/CounterStrikeSharp/releases/download/v1.0.381/counterstrikesharp-with-runtime-linux-1.0.381.zip",
        "3de07c58ebc152dc4121e45c6cd58622566df2146ae6ccf134f6b44aa339782a", ""),
    "CS2MenuManager 1.0.43 (shared library)": (
        GH + "schwarper/CS2MenuManager/releases/download/v1.0.43/CS2MenuManager-v43.zip",
        "4298588c37955704a206fe185cfddf1d422075e33be3aca7627cce92391ad013", CSS),
    "MultiAddonManager 1.7.5 (SteamRT3)": (
        GH + "Source2ZE/MultiAddonManager/releases/download/v1.7.5/MultiAddonManager-v1.7.5-steamrt3.tar.gz",
        "e6e6ff6470153b4579f7d668871c3562184ef325d9934bdfb6566c34cae274b3", ""),
    "WCS2 3.1.0": (
        GH + "dAn0id/wcs2/releases/download/v3.1.0/WCS2-v3.1.0-linux-x64.zip",
        "c9b6ead8e19b289aeb252665337791d94448273dc8b43f4e26c53e20ede96f9b", CSS + "plugins/"),
}
OPTIONS = list(PACKAGES) + ["Register Metamod in gameinfo.gi", "Mount HUD and particles / " + ITEM]


def ask(prompt):
    answer = input(prompt + " ").strip()
    if answer.lower() == "q":
        raise EOFError
    return answer


def choose_game():
    base = Path.cwd()
    while True:
        for game in (base, base / "game"):
            if (game / "csgo/gameinfo.gi").is_file():
                return game.resolve()
        raw = ask("CS2 game directory (or server root):").strip("'\"")
        base = Path(raw).expanduser()
        if not any((base / p).is_file() for p in ("csgo/gameinfo.gi", "game/csgo/gameinfo.gi")):
            print("Cannot find csgo/gameinfo.gi. Check the directory and permissions.")


def inspect(root):
    states = {}
    for name, markers in MARKERS.items():
        missing = []
        for pattern in markers:
            candidates = root.glob(pattern) if "*" in pattern else [root / pattern]
            if not any(safe(root, p.relative_to(root)).is_file() and p.stat().st_size
                       for p in candidates):
                missing.append(pattern)
        if not missing:
            states[name] = "Detected"
        elif len(missing) == len(markers):
            states[name] = "Not detected"
        else:
            states[name] = "Partial"
            print(f"  Missing for {name}: {', '.join(missing)}")
    for option, rel, transform in REGISTRATIONS:
        try:
            path = safe(root, rel)
            text = path.read_bytes().decode("utf-8-sig") if path.exists() else ""
            states[option] = "Configured" if transform(text) == text else "Needs setup"
        except (ValueError, OSError) as error:
            print(f"  {rel}: {error}")
            states[option] = "Review"
    return states


def terminal():
    if not sys.stdout.isatty() or not sys.stdin.isatty() or os.getenv("TERM", "dumb") == "dumb":
        return None
    try:
        import curses
    except ImportError:
        return None
    return curses


def panel(game, states=None, changes=None):
    """Return None for the line interface. Never approve a write on terminal failure."""
    c = terminal()
    if not c:
        return None

    def draw(win):
        if hasattr(c, "set_escdelay"):
            c.set_escdelay(120)
        try:
            c.curs_set(0)
        except c.error:
            pass
        accent, muted, focus = c.A_BOLD, c.A_NORMAL, c.A_REVERSE
        if c.has_colors() and "NO_COLOR" not in os.environ and c.COLORS >= 8 and c.COLOR_PAIRS >= 4:
            try:
                c.use_default_colors()
                c.init_pair(1, c.COLOR_YELLOW, -1)
                c.init_pair(2, c.COLOR_CYAN, -1)
                c.init_pair(3, c.COLOR_BLACK, c.COLOR_CYAN)
                accent, muted, focus = c.color_pair(1) | c.A_BOLD, c.color_pair(2), c.color_pair(3) | c.A_BOLD
            except c.error:
                pass

        review = changes is not None
        if review:
            rows = [(str(path), "Replace" if (game / "csgo" / path).exists() else "New") for path in changes]
        else:
            rows = list(states.items())
        recommended = [name for name, state in rows if state != "Configured"]
        chosen = set(recommended)
        custom = False
        pos = offset = 0
        typed = ""
        while True:
            height, width = win.getmaxyx()
            if height < 19 or width < 68:
                return None
            w = min(100, width - 2)
            x = (width - w) // 2

            def put(y, label, style=0):
                win.addnstr(y, x, label, w, style)

            win.erase()
            step = "03   REVIEW" if review else "02   COMPONENTS"
            put(1, " WCS2   /   SERVER SETUP".ljust(w - 18) + step, accent)
            put(2, "=" * (w * (3 if review else 2) // 4), muted)
            put(3, " " + str(game)[-w+3:])
            if review:
                count = sum(status == "Replace" for _, status in rows)
                put(5, f" {len(rows)-count} new files    {count} replacements    Backup before writing", accent)
                put(6, " Review the plan. No server files have changed yet.")
            else:
                put(5, "  [R] Recommended    [C] Custom", muted)
                win.addstr(5, x + (20 if custom else 1), " [C] Custom " if custom else " [R] Recommended ", focus)
                put(6, " Select components to verify or configure." if custom else
                    " Verify packages and configure missing registrations.")
            put(8, (" STATUS".ljust(17) + ("FILE" if review else "COMPONENT")), muted)
            limit = height - 12
            offset = max(0, min(pos, max(offset, pos - limit + 1)))
            for index in range(offset, min(offset + limit, len(rows))):
                name, state = rows[index]
                marker = "" if review else ("[x] " if name in chosen else "[ ] ")
                room = w - 18 - len(marker)
                name = "".join(ch if ch.isprintable() else "?" for ch in name)
                short = name if len(name) <= room else "..." + name[3-room:]
                line = (" " + state).ljust(17) + marker + short
                put(9 + index - offset, line.ljust(w), focus if index == pos else
                    accent if state in ("Review", "Partial", "Replace") else c.A_NORMAL)
            if review:
                hint = " Type INSTALL to apply   > " + typed
                keys = " Up/Down  PgUp/PgDn   |   Esc/Q cancel"
            else:
                hint = f" {len(chosen)} selected   /   Detected files still need verification."
                keys = " Up/Down   Tab mode   Space toggle   Enter continue   Q quit"
            put(height - 3, hint, accent)
            put(height - 2, keys, muted)
            win.refresh()
            key = win.getch()
            if key in (27, ord("q"), ord("Q")):
                raise EOFError
            if key in (c.KEY_UP, c.KEY_DOWN, c.KEY_PPAGE, c.KEY_NPAGE):
                delta = {c.KEY_UP: -1, c.KEY_DOWN: 1, c.KEY_PPAGE: -limit, c.KEY_NPAGE: limit}
                pos = max(0, min(len(rows)-1, pos + delta[key]))
            elif key in (10, 13, c.KEY_ENTER):
                if review and typed == "INSTALL":
                    return True
                if not review and chosen:
                    return [name for name, _ in rows if name in chosen]
                c.beep()
            elif review:
                if key in (8, 127, c.KEY_BACKSPACE):
                    typed = typed[:-1]
                elif 32 <= key <= 126 and len(typed) < 12:
                    typed += chr(key)
            elif key in (9, ord("r"), ord("R"), ord("c"), ord("C")):
                custom = not custom if key == 9 else key in (ord("c"), ord("C"))
                chosen = set() if custom else set(recommended)
            elif key == 32:
                custom = True
                chosen.symmetric_difference_update([rows[pos][0]])

    try:
        return c.wrapper(draw)
    except c.error:
        return None


def heading(step, title):
    print(f"\n  WCS2   /   {step:02d} of 04   {title}")
    print("  " + "-" * 54)


def select(states, game=None):
    if game is not None:
        result = panel(game, states)
        if result is not None:
            return result
    print("\nServer scan                   Target packages and settings")
    for name, state in states.items():
        print(f"  {state:<26} {name}")
    print("\nDetected means key files exist. Selected packages are verified against downloads.")
    print("Recommended checks all packages and moves the WCS2 item from client-only to server and clients.")
    while True:
        mode = ask("[Enter/R] Recommended   [C] Custom   [Q] Quit:").lower()
        if mode in ("", "r"):
            return [name for name in OPTIONS if states[name] != "Configured"]
        if mode != "c":
            print("Press Enter for Recommended or C to choose components.")
            continue
        for number, name in enumerate(OPTIONS, 1):
            print(f"  {number}. {name} [{states[name]}]")
        while True:
            ids = ask("Component numbers (e.g. 3,5) or B to go back:").replace(",", " ").split()
            if len(ids) == 1 and ids[0].lower() == "b":
                break
            if ids and set(ids) <= set(map(str, range(1, len(OPTIONS) + 1))):
                return [name for i, name in enumerate(OPTIONS, 1) if str(i) in ids]
            print("Invalid component numbers. Please try again.")


def register(text):
    if re.search(r'(?im)^[ \t]*"?Game"?[ \t]+"?csgo[/\\]addons[/\\]metamod[/\\]?"?(?=[ \t\r\n]|$)', text):
        return text
    match = re.search(r'(?im)^([ \t]*)"?Game"?[ \t]+"?csgo"?(?=[ \t\r\n]|$)', text)
    if not match:
        raise ValueError("Cannot locate Game csgo in gameinfo.gi. Check SearchPaths.")
    line = match[1] + "Game\tcsgo/addons/metamod" + newline(text)
    return text[:match.start()] + line + text[match.start():]


def newline(text):
    return "\r\n" if "\r\n" in text else "\n"


def workshop(text):
    """WCS2 serves both HUD and particle resources from the same item."""
    target = "mm_extra_addons"
    for key in ("mm_client_extra_addons", target):
        lines = list(re.finditer(r'(?im)^[ \t]*"?' + key + r'\b[^\r\n]*', text))
        if not lines:
            if key == target:
                nl = newline(text)
                text += (nl if text and not text.endswith("\n") else "") + key + ' "' + ITEM + '"' + nl
            continue
        match = re.fullmatch(r'([ \t]*\w+[ \t]+)("[0-9, \t]*"|[0-9,]+)([ \t]*(?://.*)?)', lines[0][0])
        if len(lines) != 1 or not match:
            raise ValueError("Ambiguous " + key + " in " + CFG + ". Review it manually.")
        ids = [v.strip() for v in match[2].strip('"').split(",") if v.strip()]
        if ids.count(ITEM) == int(key == target):
            continue
        ids = [v for v in ids if v != ITEM]
        if key == target:
            ids.append(ITEM)
        text = (text[:lines[0].start()] + match[1] + '"' + ",".join(ids) +
                '"' + match[3] + text[lines[0].end():])
    return text


MM = tuple(Path("addons/metamod/bin/linuxsteamrt64") / file
           for file in ("libserver.so", "metamod.2.cs2.so"))


MARKERS = {
    OPTIONS[0]: tuple(map(str, MM)),
    OPTIONS[1]: ("addons/metamod/counterstrikesharp.vdf",
                 CSS + "bin/linuxsteamrt64/counterstrikesharp.so",
                 CSS + "api/CounterStrikeSharp.API.dll",
                 CSS + "dotnet/host/fxr/10.*/libhostfxr.so",
                 CSS + "dotnet/shared/Microsoft.NETCore.App/10.*/libcoreclr.so"),
    OPTIONS[2]: (CSS + "shared/CS2MenuManager/CS2MenuManager.dll",
                 CSS + "shared/CS2MenuManager/config.toml"),
    OPTIONS[3]: ("addons/metamod/multiaddonmanager.vdf",
                 "addons/multiaddonmanager/bin/multiaddonmanager.so"),
    OPTIONS[4]: (CSS + "plugins/WCS2/WCS2.dll", CSS + "plugins/WCS2/libe_sqlite3.so",
                 CSS + "plugins/WCS2/defaults/configs/wcs.json"),
}
REGISTRATIONS = ((OPTIONS[5], "gameinfo.gi", register), (OPTIONS[6], CFG, workshop))


def prepare(root, stage, name, states):
    """Compare one whole package before admitting any files to the install plan."""
    candidate = stage.parent / "candidate"
    candidate.mkdir()
    try:
        unpack(name, candidate)
        conflicts = []
        missing = []
        for src in sorted(candidate.rglob("*")):
            if not src.is_file():
                continue
            rel = src.relative_to(candidate)
            dest = safe(root, rel)
            if not dest.exists():
                missing.append(rel)
            elif src.read_bytes() != dest.read_bytes() and (
                    dest.suffix in (".dll", ".so", ".vdf") or
                    dest.name.endswith((".deps.json", ".runtimeconfig.json"))):
                conflicts.append(rel)
        if name == OPTIONS[1]:
            # Runtime version directories differ even when no filenames collide.
            for pattern in MARKERS[name][-2:]:
                for existing in root.glob(pattern.replace("10.*", "*")):
                    rel = existing.relative_to(root)
                    if not (candidate / rel).exists():
                        conflicts.append(rel)
        if conflicts and name != OPTIONS[0]:
            print(f"\n{name}: {len(conflicts)} different binaries, runtimes or loaders.")
            for rel in conflicts[:3]:
                print("  ", rel)
            if name == OPTIONS[1]:
                print("Check meta list and css_plugins list. WCS2 needs CounterStrikeSharp 1.0.381+ with .NET 10.")
            if name == OPTIONS[4]:
                print("Use wcs_update stable for existing WCS2 installations.")
            print("Setup will not mix builds. Verify compatibility before keeping this package.")
            if states[name] != "Detected":
                print("Warning: key files are missing. Repair this component separately.")
            if ask("Type KEEP to skip the entire package or Enter to cancel:") != "KEEP":
                raise EOFError
            print("Skipped:", name)
            return "skip"
        if not missing and not conflicts:
            print("No changes needed:", name)
            return "unchanged"
        print(f"  {len(missing)} missing files, {len(conflicts)} conflicting files.")
        shutil.copytree(candidate, stage, dirs_exist_ok=True, copy_function=os.link)
        return "stage"
    finally:
        shutil.rmtree(candidate)


def unpack(name, stage):
    url, digest, prefix = PACKAGES[name]
    print("Downloading and verifying", name, flush=True)
    package = stage.parent / "download"
    subprocess.run(["curl", "-q", "-fsSL", "--proto", "=https", "--retry", "3",
                    "--connect-timeout", "15", "--max-time", "300", "-o", str(package), url], check=True)
    if hashlib.sha256(package.read_bytes()).hexdigest() != digest:
        raise ValueError("SHA-256 mismatch for " + name)

    def save(path, source):
        if name == OPTIONS[0] and Path(path) not in MM:
            source.close()
            return
        if prefix == CSS and not path.startswith("shared/CS2MenuManager/"):
            source.close()
            return
        if path.startswith("/") or ".." in Path(path).parts:
            raise ValueError("Unsafe archive path")
        target = stage / prefix / path
        target.parent.mkdir(parents=True, exist_ok=True)
        with source, target.open("xb") as out:
            shutil.copyfileobj(source, out)

    if url.endswith(".zip"):
        with zipfile.ZipFile(package) as archive:
            for entry in archive.infolist():
                if not entry.is_dir():
                    save(entry.filename, archive.open(entry))
    else:
        with tarfile.open(package) as archive:
            for entry in archive:
                if entry.isfile():
                    save(entry.name, archive.extractfile(entry))
    package.unlink()


def safe(root, rel):
    path = root / rel
    if path.resolve() != path:
        raise ValueError(f"Refusing a symbolic link at {path}")
    if path.exists() and not path.is_file():
        raise ValueError(f"Expected a regular file at {path}")
    return path


def plan(root, stage, selected):
    edits = {}
    for option, rel, transform in REGISTRATIONS:
        if option in selected:
            dest = safe(root, rel)
            source = stage / rel
            old = dest if dest.exists() else source
            data = old.read_bytes() if old.exists() else b""
            source.parent.mkdir(parents=True, exist_ok=True)
            source.write_bytes(transform(data.decode("utf-8-sig")).encode(
                "utf-8-sig" if data.startswith(b"\xef\xbb\xbf") else "utf-8"))
            edits[Path(rel)] = option
    if OPTIONS[0] in selected:
        if not all((stage / rel).is_file() for rel in MM):
            raise ValueError("Missing CS2 Metamod files in download. No server files changed.")
        existing = [rel for rel in MM if safe(root, rel).exists()]
        if any((root / rel).read_bytes() != (stage / rel).read_bytes() for rel in existing):
            print("Existing Metamod files differ from the recommended CS2 build.")
            if len(existing) == 2:
                print("Keep only if you have verified Metamod 2.x with meta version.")
                if ask("Keep existing Metamod? [y/N]").lower() in ("y", "yes"):
                    for rel in MM:
                        (stage / rel).unlink()
                    existing = []
            if existing:
                if ask("Back up and replace the CS2 Metamod pair? Type REPLACE:") != "REPLACE":
                    raise EOFError
                edits.update(dict.fromkeys(MM))
    changes = []
    for src in sorted(stage.rglob("*")):
        if not src.is_file():
            continue
        rel = src.relative_to(stage)
        dest = safe(root, rel)
        if dest.exists():
            if src.read_bytes() == dest.read_bytes():
                continue
            if rel not in edits:
                if dest.suffix in (".dll", ".so", ".vdf"):
                    raise ValueError(f"No server files changed. Different binary or loader at {dest}. Use Custom and skip that package.")
                print("Keeping existing", rel)
                continue
            print("Edit", rel)
        changes.append(rel)
    return changes


def install(root, stage, changes):
    backup = Path(tempfile.mkdtemp(prefix=".wcs2-backup-", dir=root.parent))
    print("Backup and file list:", backup)
    created = []
    replaced = []
    directories = []
    for rel in changes:
        dest = safe(root, rel)
        if dest.exists():
            copy = backup / rel
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(dest, copy)
            if dest.stat().st_uid != os.geteuid():
                raise ValueError(f"Run as the owner of {dest}")
    (backup / "new-files.txt").write_text("".join(
        str(rel) + "\n" for rel in changes if not (backup / rel).exists()))
    try:
        for rel in changes:
            dest = safe(root, rel)
            for parent in reversed(dest.parents):
                if not parent.exists():
                    parent.mkdir()
                    directories.append(parent)
            if (backup / rel).exists():
                if dest.read_bytes() != (backup / rel).read_bytes():
                    raise ValueError(f"File changed during setup: {dest}")
                shutil.copymode(dest, stage / rel)
                original = stage.parent / "originals" / rel
                original.parent.mkdir(parents=True, exist_ok=True)
                os.link(dest, original)
                replaced.append(rel)
                os.replace(stage / rel, dest)
            else:
                os.link(stage / rel, dest)
                created.append(rel)
    except BaseException:
        print("Rolling back file changes...")
        failures = []

        def undo(action, *args):
            try:
                action(*args)
            except OSError as error:
                failures.append(str(error))

        for rel in reversed(created):
            undo(os.unlink, root / rel)
        for rel in reversed(replaced):
            undo(os.replace, stage.parent / "originals" / rel, root / rel)
        for directory in reversed(directories):
            undo(os.rmdir, directory)
        if failures:
            print("Rollback incomplete. Keep CS2 stopped. Recovery files:", backup)
            print(*failures, sep="\n")
        else:
            print("Rollback complete. Server files restored.")
        raise


def check_stopped(game):
    for proc in Path("/proc").glob("[0-9]*"):
        try:
            executable = os.readlink(proc / "exe").removesuffix(" (deleted)")
        except OSError:
            continue
        if executable == str(game / "bin/linuxsteamrt64/cs2"):
            raise ValueError(f"Stop CS2 (PID {proc.name}) before setup.")


def main():
    if sys.platform != "linux" or platform.machine() != "x86_64":
        raise ValueError("This installer requires Linux x86-64.")
    heading(1, "Locate server")
    print("Enter q to quit. Stop the CS2 server before installing.")
    game = choose_game()
    root = game / "csgo"
    print("Game directory:", game)
    if root.is_symlink() or root.stat().st_uid != os.geteuid():
        raise ValueError("Use the account that owns the csgo directory and a non-symlinked csgo path.")
    if not os.geteuid():
        print("Warning: running as root. A dedicated server account is recommended.")
    check_stopped(game)
    states = inspect(root)
    heading(2, "Verify components")
    selected = select(states, game)
    for name in selected:
        if states[name] == "Review":
            raise ValueError(f"Review this setting first or exclude it in Custom: {name}")
    for name, state in states.items():
        if name not in selected and state not in ("Configured", "Detected"):
            print(f"Warning: {name} [{state}] is outside your selection.")
    print("\nSelected for", game)
    for name in selected:
        print("  +", name)
    if not set(PACKAGES).issubset(selected):
        print("You are responsible for any dependencies you skipped.")
    print("Existing configurations are preserved except for selected registration edits.")
    if ask("Server stopped and ready to download? [y/N]").lower() not in ("y", "yes"):
        raise EOFError
    with tempfile.TemporaryDirectory(dir=game, prefix=".wcs2-stage-") as tmp:
        lock = os.open(game, os.O_RDONLY)
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        stage = Path(tmp) / "files"
        skipped = []
        planned = []
        for index, name in enumerate(selected, 1):
            print(f"\n  [{index}/{len(selected)}] {name}", flush=True)
            action = prepare(root, stage, name, states) if name in PACKAGES else "stage"
            if action == "skip":
                skipped.append(name)
            elif action == "stage":
                planned.append(name)
        changes = plan(root, stage, planned)
        if changes:
            heading(3, "Review changes")
            if panel(game, changes=changes) is None and ask(f"Apply {len(changes)} file changes? Type INSTALL to confirm:") != "INSTALL":
                raise EOFError
            check_stopped(game)
            install(root, stage, changes)
            print("Installation complete.")
        else:
            print("No files changed.")
        if skipped:
            print("Skipped packages requiring manual verification:", ", ".join(skipped))
    heading(4, "Verify installation")
    print("Start CS2 and check the server console:")
    print("  meta list\n  css_plugins list\n  wcs2_version\n  mm_extra_addons\n  wcs_hud_status\n  wcs_reload validate")
    print("Join the server and type !wcs to check Panorama.")


def interrupt(*_):
    raise KeyboardInterrupt


if __name__ == "__main__":
    try:
        signal.signal(signal.SIGHUP, interrupt)
        signal.signal(signal.SIGTERM, interrupt)
        if sys.version_info < (3, 9):
            raise ValueError("Python 3.9 or later is required.")
        with open("/dev/tty", "r") as sys.stdin:
            main()
    except (EOFError, KeyboardInterrupt):
        sys.exit("\nSetup cancelled.")
    except Exception as error:
        sys.exit(f"Setup failed: {error}")
