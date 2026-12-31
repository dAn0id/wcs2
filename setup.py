#!/usr/bin/env python3
"""Interactive WCS2 installation for Linux x86-64. No third-party Python modules."""
import fcntl
import hashlib
import json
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
import time
import zipfile

CSS = "addons/counterstrikesharp/"
CFG = "cfg/multiaddonmanager/multiaddonmanager.cfg"
ITEM = "3861001356"
GH = "https://github.com/"
LATEST_URL = "https://api.github.com/repos/dAn0id/wcs2/releases/latest"
WCS2 = "WCS2 (latest stable)"
# Only dependencies are pinned. Resolve WCS2 once when its download is selected.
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
    WCS2: None,
}
OPTIONS = list(PACKAGES) + ["Register Metamod in gameinfo.gi", "MultiAddonManager / WCS2 " + ITEM]
# Hard bounds for downloads and extraction. Package hashes are pinned (or, for
# WCS2, taken from the release metadata), so these limits only matter for a
# compromised or misbehaving download source; they keep a bad archive from
# filling the disk before or during extraction. The largest legitimate
# package (CounterStrikeSharp with the .NET runtime) is far below these caps.
MAX_DOWNLOAD_BYTES = 256 << 20
MAX_ARCHIVE_ENTRIES = 20000
MAX_ENTRY_BYTES = 256 << 20
MAX_EXTRACTED_BYTES = 1 << 30
# Backups (.wcs2-backup-* next to the csgo directory) kept after a
# successful install; older ones are removed.
BACKUP_KEEP = 5


def ask(prompt):
    answer = input(prompt + " ").strip()
    if answer.lower() == "q":
        raise EOFError
    return answer


CS2_BINARY = "bin/linuxsteamrt64/cs2"


def running_games():
    for proc in Path("/proc").glob("[0-9]*/exe"):
        try:
            path = Path(os.readlink(proc).removesuffix(" (deleted)"))
        except OSError:
            continue
        if path.parts[-3:] == Path(CS2_BINARY).parts:
            yield path.parents[2], proc.parent.name


def search_roots():
    paths = [Path.cwd(), Path.home(), Path("/home"), Path("/srv"), Path("/opt"),
             Path("/var/lib/pterodactyl/volumes"), Path("/var/lib/pelican/volumes"),
             Path("/home/container"), Path("/games"), Path("/servers"),
             Path("/data"), Path("/steam"), Path("/var/games"), Path("/usr/local/games")]
    try:
        paths.extend(p for p in Path("/home").iterdir() if not p.is_symlink())
    except OSError:
        pass
    return [path for path in dict.fromkeys(paths) if path != Path("/")]


def find_servers(roots, running, seconds=6, limit=40000):
    """Prioritize known server layouts. Never follow directory links or descend into game content."""
    from collections import deque
    import time
    deadline = time.monotonic() + seconds
    queue = deque((path, 0) for path in dict.fromkeys([*running, *roots]))
    seen = set()
    found = []
    skip = {".git", ".cache", "node_modules", "Backups", "workshop", "logs", "lost+found"}
    preferred = {"game", "730", "cs2", "cs2server", "server", "serverfiles",
                 "counter-strike2", "steamapps", "common", "instances", ".ampdata",
                 "counter-strike global offensive", "counter-strike 2"}
    while queue and limit > 0 and time.monotonic() < deadline:
        path, depth = queue.popleft()
        if path in seen:
            continue
        seen.add(path)
        try:
            if path.is_symlink() or not path.is_dir():
                continue
            if (path.name == "game" or depth == 0) and (path / CS2_BINARY).is_file():
                if (path / "csgo/gameinfo.gi").is_file() and not (path / "csgo").is_symlink():
                    found.append(path.resolve(strict=True))
                continue
            if depth >= 10:
                continue
            with os.scandir(path) as entries:
                for entry in entries:
                    if limit <= 0 or time.monotonic() >= deadline:
                        break
                    limit -= 1
                    if (entry.name not in skip and not entry.name.startswith(".wcs2-")
                            and entry.is_dir(follow_symlinks=False)):
                        push = queue.appendleft if entry.name.lower() in preferred else queue.append
                        push((Path(entry.path), depth + 1))
        except (OSError, RuntimeError):
            continue
    return sorted(game for game in set(found) if all(ch.isprintable() for ch in str(game)))


def metadata_text(path):
    """Read bounded, regular files only. Discovery can run before dropping root."""
    import stat
    try:
        if path.resolve(strict=True) != path:
            return ""
        fd = os.open(path, os.O_RDONLY | os.O_NONBLOCK | os.O_NOFOLLOW)
        with os.fdopen(fd, "rb") as stream:
            if stat.S_ISREG(os.fstat(fd).st_mode):
                return stream.read(1024 * 1024).decode("utf-8-sig", errors="replace")
    except (OSError, RuntimeError):
        pass
    return ""


def game_port(value):
    text = str(value).strip()
    if re.fullmatch(r"[0-9]{1,5}", text) and 1 <= int(text) <= 65535:
        return str(int(text))
    return ""


def amp_details(game):
    import json
    if len(game.parents) < 3 or game.parents[2].parent.name != "instances":
        return "", ""
    text = metadata_text(game.parents[2] / "GenericModule.kvp")
    fields = dict(line.split("=", 1) for line in text.splitlines()
                  if line.startswith(("App.AppSettings=", "App.Ports=", "App.PrimaryApplicationPortRef=")))

    def parse(key):
        try:
            return json.loads(fields.get(key, ""))
        except (ValueError, RecursionError):
            return None

    settings = parse("App.AppSettings")
    name = settings.get("hostname") if isinstance(settings, dict) else None
    ports = parse("App.Ports")
    ref = fields.get("App.PrimaryApplicationPortRef") or "ServerPort"
    port = ""
    if isinstance(ports, list):
        for item in ports:
            if isinstance(item, dict) and item.get("Ref") == ref:
                port = game_port(item.get("Port"))
                break
    return name if isinstance(name, str) else "", port


def server_details(game, pid):
    name, port = amp_details(game)
    cfg = metadata_text(game / "csgo/cfg/server.cfg")
    cfg_name = cfg_port = ""
    for line in cfg.splitlines():
        match = re.match(r'^\s*"?(hostname|hostport|port)"?\s+(?:"([^"]*)"|([^\s;"]+))', line, re.I)
        if match:
            value = match[2] if match[2] is not None else match[3]
            if match[1].lower() == "hostname":
                cfg_name = value
            else:
                cfg_port = game_port(value)
    name = name or cfg_name
    port = port or cfg_port
    if pid:
        proc = Path("/proc") / pid
        try:
            if os.readlink(proc / "exe").removesuffix(" (deleted)") == str(game / CS2_BINARY):
                args = metadata_text(proc / "cmdline").split("\0")
                for key, value in zip(args, args[1:]):
                    if key.lower() == "+hostname" and value and not value.startswith(("+", "-")):
                        name = value
                    elif key.lower() in ("-port", "+hostport", "+port"):
                        port = game_port(value) or port
        except OSError:
            pass
    name = "".join(ch for ch in name if ch.isprintable()).strip()[:160]
    return name or "Unknown server", port or "?"


def server_label(game, running):
    import pwd
    uid = (game / "csgo").stat().st_uid
    try:
        owner = pwd.getpwuid(uid).pw_name
    except KeyError:
        owner = str(uid)
    state = "RUNNING" if game in running else "WCS2" if (game / "csgo" / WCS_DIR / "WCS2.dll").is_file() else "CS2"
    name, port = server_details(game, running.get(game))
    return f"{state:<7}  :{port:<5}  {name}\n{owner}  {game}"


def choose_game():
    base = Path.cwd()
    for game in (base, base / "game"):
        if (game / "csgo/gameinfo.gi").is_file() and (game / CS2_BINARY).is_file():
            return game.resolve()
    while True:
        print("Looking for CS2 servers in common installation directories...", flush=True)
        running = dict(running_games())
        games = find_servers(search_roots(), running)
        labels = ["Enter a game path manually"]
        candidates = []
        for game in games:
            try:
                labels.append(server_label(game, running))
                candidates.append(game)
            except OSError:
                continue
        if candidates:
            choice = menu("Choose a CS2 server  /  status, port, name", labels, "SERVER SELECTION")
            if choice:
                game = candidates[choice - 1]
                print("Selected:", labels[choice])
                if game in running:
                    print("Stop this server in your manager before continuing.")
                    ask("Press Enter to scan again.")
                    continue
                if ask("Use this installation? [y/N]").lower() in ("y", "yes"):
                    return game
                continue
        else:
            print("No server found in the accessible search locations.")
        while True:
            raw = ask("CS2 game directory or server root (Enter to rescan):").strip("'\"")
            if not raw:
                break
            base = Path(raw).expanduser()
            for game in (base, base / "game"):
                if (game / "csgo/gameinfo.gi").is_file() and (game / CS2_BINARY).is_file():
                    return game.resolve()
            print("Expected csgo/gameinfo.gi and " + CS2_BINARY + " under game.")


def inspect(root, profile="preserve"):
    states = {}
    for name, markers in MARKERS.items():
        missing = []
        review = False
        for pattern in markers:
            try:
                candidates = list(root.glob(pattern)) if "*" in pattern else [root / pattern]
            except (ValueError, OSError) as error:
                review = True
                missing.append(pattern)
                print(f"  {pattern}: {error}")
                continue
            found = False
            for candidate in candidates:
                try:
                    if safe(root, candidate.relative_to(root)).is_file() \
                            and candidate.stat().st_size:
                        found = True
                except (ValueError, OSError) as error:
                    review = True
                    print(f"  {pattern}: {error}")
            if not found:
                missing.append(pattern)
        if review:
            states[name] = "Review"
        elif not missing:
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
            updated = configure(text, profile) if rel == CFG else transform(text)
            states[option] = "Configured" if updated == text else "Needs setup"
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


PROFILES = {
    "preserve": {"mm_addon_mount_download": 1},
    **{name: {
        "mm_extra_addons_timeout": 15,
        "mm_addon_connection_timeout": 60,
        "mm_addon_mount_download": 1,
        "mm_cache_clients_with_addons": int(name == "production"),
        "mm_cache_clients_duration": 3600 if name == "production" else 0,
        "mm_block_disconnect_messages": 1,
        "mm_addon_debug": int(name == "development"),
    } for name in ("production", "development")},
}


def configure(text, profile):
    commands = (line.split("//", 1)[0] for line in text.splitlines())
    if any(";" in line and (profile != "preserve" or
           re.search(r"\bmm_(?:(?:client_)?extra_addons|addon_mount_download)\b", line, re.I)) for line in commands):
        raise ValueError(f"Review compound commands in {CFG} before applying a profile.")
    text = workshop(text)
    for key, value in PROFILES[profile].items():
        lines = list(re.finditer(r'(?im)^[ \t]*"?' + key + r'\b[^\r\n]*', text))
        if not lines:
            nl = newline(text)
            text += (nl if text and not text.endswith("\n") else "") + f"{key} {value}" + nl
            continue
        allowed = r"(?:[01]|true|false)" if key == "mm_addon_mount_download" else r"[0-9]+(?:\.[0-9]+)?"
        match = re.fullmatch(r'([ \t]*\w+[ \t]+)("?)' + allowed + r'\2([ \t]*(?://.*)?)', lines[0][0], re.I)
        if len(lines) != 1 or not match:
            raise ValueError(f"Ambiguous {key} in {CFG}. Review it manually.")
        prefix, quote, suffix = match.groups()
        text = text[:lines[0].start()] + f"{prefix}{quote}{value}{quote}{suffix}" + text[lines[0].end():]
    return text


def choose_profile():
    return list(PROFILES)[menu("Choose settings shared by ALL addons on this server", [
        "Preserve     Enable mount downloads, keep other settings",
        "Production   Cache clients for 1 hour, debug off",
        "Development  No client cache, debug on",
    ], "MULTIADDONMANAGER")]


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


def stable_package(release):
    if (not isinstance(release, dict) or release.get("draft") is not False
            or release.get("prerelease") is not False
            or not isinstance(release.get("assets"), list)):
        raise ValueError("Expected a stable WCS2 GitHub release.")
    tag = release.get("tag_name")
    if not isinstance(tag, str) or not re.fullmatch(r"v[0-9]+[.][0-9]+[.][0-9]+", tag):
        raise ValueError("Invalid stable WCS2 release tag.")
    filename = f"WCS2-{tag}-linux-x64.zip"
    url = f"{GH}dAn0id/wcs2/releases/download/{tag}/{filename}"
    matches = [a for a in release["assets"] if isinstance(a, dict) and a.get("name") == filename]
    if len(matches) != 1:
        raise ValueError(f"Expected exactly one {filename}. Retry after the release finishes.")
    asset = matches[0]
    digest = asset.get("digest")
    size = asset.get("size")
    if (asset.get("browser_download_url") != url or asset.get("state") != "uploaded"
            or type(size) is not int or not 0 < size <= 128 << 20
            or not isinstance(digest, str) or not re.fullmatch(r"sha256:[0-9a-f]{64}", digest)):
        raise ValueError(f"Invalid WCS2 archive metadata or SHA-256 for {filename}.")
    return url, digest.removeprefix("sha256:"), CSS + "plugins/"


def latest_wcs2():
    print("Looking up the latest stable WCS2 Linux release ...", flush=True)
    try:
        data = subprocess.run(["curl", "-q", "-fsS", "--proto", "=https", "--retry", "2",
                               "--connect-timeout", "10", "--max-time", "20",
                               "--max-filesize", "1048576", LATEST_URL], check=True,
                              stdout=subprocess.PIPE).stdout
        release = json.loads(data)
    except (subprocess.CalledProcessError, ValueError) as error:
        raise ValueError("Cannot read the latest WCS2 release. Check api.github.com access "
                         "and GitHub rate limits, then retry.") from error
    return stable_package(release)


def unpack(name, stage):
    url, digest, prefix = latest_wcs2() if name == WCS2 else PACKAGES[name]
    print("Downloading and verifying", url.rsplit("/", 1)[-1] if name == WCS2 else name, flush=True)
    package = stage.parent / "download"
    try:
        subprocess.run(["curl", "-q", "-fsSL", "--proto", "=https", "--retry", "3",
                        "--connect-timeout", "15", "--max-time", "300",
                        "--max-filesize", str(MAX_DOWNLOAD_BYTES),
                        "-o", str(package), url], check=True)
    except subprocess.CalledProcessError as error:
        raise ValueError(f"Download failed for {name} (curl exit {error.returncode}). "
                         f"Packages over {MAX_DOWNLOAD_BYTES >> 20} MiB are refused.") from error
    hasher = hashlib.sha256()
    with package.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1 << 20), b""):
            hasher.update(chunk)
    if hasher.hexdigest() != digest:
        raise ValueError("SHA-256 mismatch for " + name)

    entries = 0
    extracted = 0

    def count_entry():
        nonlocal entries
        entries += 1
        if entries > MAX_ARCHIVE_ENTRIES:
            raise ValueError(f"Archive for {name} has more than {MAX_ARCHIVE_ENTRIES} entries.")

    def save(path, source, declared):
        nonlocal extracted
        if name == OPTIONS[0] and Path(path) not in MM:
            source.close()
            return
        if prefix == CSS and not path.startswith("shared/CS2MenuManager/"):
            source.close()
            return
        if path.startswith("/") or ".." in Path(path).parts:
            raise ValueError("Unsafe archive path")
        if declared < 0 or declared > MAX_ENTRY_BYTES:
            raise ValueError(f"Archive entry {path} exceeds the {MAX_ENTRY_BYTES >> 20} MiB limit.")
        if extracted + declared > MAX_EXTRACTED_BYTES:
            raise ValueError(f"Archive for {name} extracts to more than "
                             f"{MAX_EXTRACTED_BYTES >> 20} MiB.")
        target = stage / prefix / path
        target.parent.mkdir(parents=True, exist_ok=True)
        written = 0
        with source, target.open("xb") as out:
            while True:
                chunk = source.read(1 << 20)
                if not chunk:
                    break
                written += len(chunk)
                # The declared size is checked above; count the actual bytes
                # too so a lying header cannot bypass the limits.
                if written > MAX_ENTRY_BYTES or extracted + written > MAX_EXTRACTED_BYTES:
                    raise ValueError(f"Archive entry {path} exceeds the extraction limits.")
                out.write(chunk)
        extracted += written

    if url.endswith(".zip"):
        with zipfile.ZipFile(package) as archive:
            for entry in archive.infolist():
                count_entry()
                if not entry.is_dir():
                    save(entry.filename, archive.open(entry), entry.file_size)
    else:
        with tarfile.open(package) as archive:
            for entry in archive:
                count_entry()
                if entry.isfile():
                    save(entry.name, archive.extractfile(entry), entry.size)
    package.unlink()


def safe(root, rel):
    path = root / rel
    if path.resolve() != path:
        raise ValueError(f"Refusing a symbolic link at {path}")
    if path.exists() and not path.is_file():
        raise ValueError(f"Expected a regular file at {path}")
    return path


def plan(root, stage, selected, profile="preserve"):
    edits = {}
    for option, rel, transform in REGISTRATIONS:
        if option in selected:
            dest = safe(root, rel)
            source = stage / rel
            old = dest if dest.exists() else source
            data = old.read_bytes() if old.exists() else b""
            source.parent.mkdir(parents=True, exist_ok=True)
            text = data.decode("utf-8-sig")
            updated = configure(text, profile) if rel == CFG else transform(text)
            source.write_bytes(updated.encode(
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
        if rel == Path(CFG) and OPTIONS[6] not in selected:
            continue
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


JOURNAL_NAME = "install-journal.json"


def fsync_file(path):
    """Flush file data and metadata to disk. Best effort."""
    try:
        fd = os.open(path, os.O_RDONLY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)
    except OSError:
        pass


def fsync_dir(path):
    """Flush a directory so renames inside it survive power loss. Best effort."""
    try:
        fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(fd)
        finally:
            os.close(fd)
    except OSError:
        pass


def write_journal(backup, journal):
    """Atomically write the install journal inside the backup directory.

    Written to a temp file, fsynced, then renamed over the journal so a
    crash mid-write cannot leave a torn journal behind.
    """
    tmp = backup / (JOURNAL_NAME + ".tmp")
    tmp.write_text(json.dumps(journal, indent=2) + "\n")
    fsync_file(tmp)
    os.replace(tmp, backup / JOURNAL_NAME)
    fsync_dir(backup)


def read_journal(backup):
    journal = json.loads((backup / JOURNAL_NAME).read_text())
    if (not isinstance(journal, dict) or journal.get("version") != 1
            or journal.get("state") not in ("installing", "committed", "rolled-back")
            or not isinstance(journal.get("root"), str)
            or not isinstance(journal.get("changes"), list)
            or not all(isinstance(change, list) and len(change) == 2
                       and isinstance(change[0], str) and isinstance(change[1], bool)
                       for change in journal["changes"])):
        raise ValueError(f"Unsupported install journal in {backup}")
    return journal


def recover_interrupted(root):
    """Roll back an install that was killed or lost power mid-way (H6).

    Backup directories whose journal still says "installing" describe a
    partial install: restore every replaced file from its backup copy and
    remove every file the install created. Committed and rolled-back
    journals are finished installs and stay untouched, as do legacy backup
    directories without a journal (complete and interrupted installs cannot
    be told apart there, so they remain a manual recovery aid only).
    Returns the recovered backup directories; raises ValueError if a
    rollback could not be completed, leaving its journal at "installing"
    so the next run retries.
    """
    recovered = []
    if not root.parent.is_dir():
        return recovered
    for backup in sorted(root.parent.glob(".wcs2-backup-*")):
        if backup.is_symlink() or not backup.is_dir():
            continue
        if not (backup / JOURNAL_NAME).is_file():
            continue
        try:
            journal = read_journal(backup)
        except (OSError, ValueError) as error:
            print(f"Warning: unreadable install journal in {backup}: {error}")
            continue
        if journal["root"] != str(root.resolve()) or journal["state"] != "installing":
            continue
        print(f"Recovering interrupted install from {backup} ...")
        failures = []
        for rel, existed in reversed(journal["changes"]):
            try:
                dest = safe(root, rel)
                if existed:
                    copy = backup / rel
                    if copy.is_file():
                        dest.parent.mkdir(parents=True, exist_ok=True)
                        tmp = dest.parent / (dest.name + ".wcs2recover.tmp")
                        shutil.copy2(copy, tmp)
                        fsync_file(tmp)
                        os.replace(tmp, dest)
                        fsync_dir(dest.parent)
                    elif not dest.exists():
                        failures.append(f"Both {dest} and its backup {copy} are missing")
                    # Backup copy missing but destination present: the
                    # install died before replacing this file, so the
                    # destination is still the original.
                elif dest.exists() or dest.is_symlink():
                    dest.unlink()
                    fsync_dir(dest.parent)
            except (OSError, ValueError) as error:
                failures.append(str(error))
        for rel in reversed(journal.get("directories", [])):
            try:
                (root / rel).rmdir()
            except OSError:
                pass  # Only removes directories the install created empty.
        if failures:
            print("Recovery incomplete. Keep CS2 stopped. Recovery files:", backup)
            print(*failures, sep="\n")
            raise ValueError(f"Could not roll back interrupted install in {backup}")
        journal["state"] = "rolled-back"
        write_journal(backup, journal)
        print("Interrupted install rolled back. Server files restored.")
        recovered.append(backup)
    return recovered


def rotate_backups(directory, keep=BACKUP_KEEP, protect=None):
    """Keep the newest `keep` .wcs2-backup-* directories, remove the rest.

    Only real directories directly inside `directory` are considered; a
    symlinked backup name is left alone so rotation can never delete through
    a link. `protect` (the backup just created) is never removed.
    """
    candidates = []
    try:
        for path in directory.iterdir():
            if (path.name.startswith(".wcs2-backup-")
                    and not path.is_symlink() and path.is_dir()):
                candidates.append((path.stat().st_mtime, path.name, path))
    except OSError:
        return
    candidates.sort(reverse=True)
    candidates = [path for _, _, path in candidates]
    for stale in candidates[keep:]:
        if protect is not None and stale == protect:
            continue
        try:
            shutil.rmtree(stale)
            print("Removed old backup:", stale)
        except OSError as error:
            print(f"Could not remove old backup {stale}: {error}")


def read_regular(path):
    """Read a file without following a final-component symlink (TOCTOU)."""
    import stat
    fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    with os.fdopen(fd, "rb") as stream:
        if not stat.S_ISREG(os.fstat(fd).st_mode):
            raise ValueError(f"Expected a regular file at {path}")
        return stream.read()


def install(root, stage, changes):
    # A previous setup run may have been killed mid-install; restore the
    # consistent pre-install state before planning anything on top of it.
    recover_interrupted(root)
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
            import stat
            fd = os.open(dest, os.O_RDONLY | os.O_NOFOLLOW)
            with os.fdopen(fd, "rb") as source, copy.open("xb") as out:
                info = os.fstat(fd)
                if not stat.S_ISREG(info.st_mode):
                    raise ValueError(f"Expected a regular file at {dest}")
                shutil.copyfileobj(source, out)
                os.fchmod(out.fileno(), stat.S_IMODE(info.st_mode))
                out.flush()
                os.fsync(out.fileno())
            fsync_dir(copy.parent)
            if info.st_uid != os.geteuid():
                raise ValueError(f"Run as the owner of {dest}")
    new_files = backup / "new-files.txt"
    new_files.write_text("".join(
        str(rel) + "\n" for rel in changes if not (backup / rel).exists()))
    fsync_file(new_files)
    # Journal the full plan and fsync it before the first destination is
    # touched, so a kill or power loss from here on is recoverable by
    # recover_interrupted() instead of leaving a silent version mix.
    planned_directories = []
    for rel in changes:
        for parent in (root / rel).parents:
            if parent == root or parent.exists():
                break
            planned_directories.append(str(parent.relative_to(root)))
    journal = {
        "version": 1,
        "root": str(root.resolve()),
        "state": "installing",
        "started": time.time(),
        "changes": [[str(rel), (backup / rel).exists()] for rel in changes],
        "directories": sorted(set(planned_directories)),
    }
    write_journal(backup, journal)
    try:
        for rel in changes:
            dest = safe(root, rel)
            for parent in reversed(dest.parents):
                if not parent.exists():
                    parent.mkdir()
                    fsync_dir(parent.parent)
                    directories.append(parent)
            # Re-validate after creating parents and immediately before the
            # write: safe() rejects any symlink component, so a directory
            # swapped for a link since the backup phase aborts the install
            # instead of redirecting the write. A swap in the remaining
            # instant before os.replace/os.link by someone who can already
            # write to the csgo tree cannot be fully excluded without
            # dir_fd-relative operations throughout; the flock is advisory.
            dest = safe(root, rel)
            if (backup / rel).exists():
                if read_regular(dest) != (backup / rel).read_bytes():
                    raise ValueError(f"File changed during setup: {dest}")
                shutil.copymode(dest, stage / rel)
                original = stage.parent / "originals" / rel
                original.parent.mkdir(parents=True, exist_ok=True)
                os.link(dest, original)
                if not os.path.samestat(dest.stat(), original.stat()):
                    raise ValueError(f"File changed during setup: {dest}")
                replaced.append(rel)
                # Staged bytes durable before the name points at them, then
                # the rename itself durable via the directory fsync.
                fsync_file(stage / rel)
                os.replace(stage / rel, dest)
                fsync_dir(dest.parent)
            else:
                fsync_file(stage / rel)
                # os.link fails rather than overwriting if dest appeared.
                os.link(stage / rel, dest)
                fsync_dir(dest.parent)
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
            # Leave the journal at "installing": the next setup run (or
            # recover_interrupted) retries the rollback from the backups.
            print("Rollback incomplete. Keep CS2 stopped. Recovery files:", backup)
            print(*failures, sep="\n")
        else:
            journal["state"] = "rolled-back"
            try:
                write_journal(backup, journal)
            except OSError:
                pass  # Recovery replaying a finished rollback is a no-op.
            print("Rollback complete. Server files restored.")
        raise
    # All files landed. Only now may the journal stop describing a partial
    # install; the backup directory itself is retained for manual recovery.
    journal["state"] = "committed"
    write_journal(backup, journal)
    # Only rotate after a successful install: a failed run keeps its backup
    # (and all older ones) for recovery. recover_interrupted() at the start
    # of install() has already dealt with any older "installing" journal,
    # so rotation cannot delete a backup recovery still needs.
    rotate_backups(root.parent, protect=backup)


def check_stopped(game):
    for active, pid in running_games():
        if active == game:
            raise ValueError(f"Stop CS2 (PID {pid}) before setup.")


def assume_owner(game):
    import pwd
    root = game / "csgo"
    if root.is_symlink() or not root.is_dir():
        raise ValueError("Expected a real csgo directory.")
    target = root.stat()
    owner = pwd.getpwuid(target.st_uid)
    print(f"Server owner: {owner.pw_name} (UID {owner.pw_uid})")
    if not owner.pw_uid:
        raise ValueError("The csgo directory belongs to root. Assign it to a dedicated account first.")
    if os.geteuid() != owner.pw_uid:
        if os.geteuid():
            raise ValueError(f"Run setup as {owner.pw_name} or use sudo sh for the launcher.")
        if ask(f"Continue as {owner.pw_name}? [y/N]").lower() not in ("y", "yes"):
            raise EOFError
        os.initgroups(owner.pw_name, owner.pw_gid)
        os.setgid(owner.pw_gid)
        os.setuid(owner.pw_uid)
        terminal_env = {k: os.environ[k] for k in ("TERM", "NO_COLOR") if k in os.environ}
        os.environ.clear()
        os.environ.update(terminal_env)
        os.environ.update(HOME=owner.pw_dir, USER=owner.pw_name, LOGNAME=owner.pw_name,
                          PATH="/usr/local/bin:/usr/bin:/bin", LANG="C.UTF-8")
        os.umask(0o022)
        tempfile.tempdir = None
    if (os.getuid() != owner.pw_uid or os.geteuid() != owner.pw_uid or root.resolve() != root or
            not os.path.samestat(root.stat(), target) or not os.access(game, os.W_OK)):
        raise ValueError("Check the server owner's access to the game directory.")
    os.chdir(game)


def menu(title, labels, section="ADMIN ACCESS"):
    """Choose one entry. The first entry is the safe default."""
    c = terminal()

    def draw(win):
        pos = 0
        if hasattr(c, "set_escdelay"):
            c.set_escdelay(120)
        while True:
            h, w = win.getmaxyx()
            if h < 10 or w < 60:
                return None
            win.erase()
            width = min(w - 4, 92)
            left = (w - width) // 2
            win.addnstr(1, left, "WCS2    /    " + section, width, c.A_BOLD)
            win.addnstr(3, left, title, width, c.A_BOLD)
            lines = 2 if section == "SERVER SELECTION" else 1
            count = (h - 7) // lines
            start = max(0, pos - count + 1)
            for i, label in enumerate(labels[start:start + count]):
                active = start + i == pos
                main, _, detail = label.partition("\n")
                row = 5 + i * lines
                if len(main) > width - 3:
                    main = main[:width - 6] + "..."
                win.addnstr(row, left, ((" > " if active else "   ") + main).ljust(width),
                            width, c.A_REVERSE if active else c.A_NORMAL)
                if detail:
                    if len(detail) > width - 3:
                        detail = detail[:12] + "..." + detail[-(width - 18):]
                    win.addnstr(row + 1, left, "   " + detail, width, c.A_DIM)
            win.addnstr(h - 2, left, "Up/Down   Enter select   Esc/Q back", width)
            win.refresh()
            key = win.getch()
            if key in (27, ord("q"), ord("Q")):
                if section == "SERVER SELECTION":
                    raise EOFError
                return 0
            if key in (10, 13, c.KEY_ENTER):
                return pos
            if key in (c.KEY_DOWN, 9, c.KEY_UP):
                pos = (pos + (-1 if key == c.KEY_UP else 1)) % len(labels)

    if c:
        try:
            choice = c.wrapper(draw)
            if choice is not None:
                return choice
        except c.error:
            pass
    print("\n" + title)
    for i, label in enumerate(labels):
        print(f"  {i}  " + label.replace("\n", "\n     "))
    while True:
        raw = ask("Choice [0]:") or "0"
        if raw in map(str, range(len(labels))):
            return int(raw)


ADMIN_FILE = Path(CSS + "configs/admins.json")
WCS_DIR = Path(CSS + "plugins/WCS2")
FLAGS = ("@wcs/admin", "@css/root")


def valid_id(value):
    return bool(re.fullmatch("[0-9]{17}", value) and
                76561197960265728 < int(value) < 76561197960265728 + 2**32)


def admin_data(data, identity, flags):
    import json

    def unique(pairs):
        obj = dict(pairs)
        if len(obj) != len(pairs):
            raise ValueError("Duplicate JSON keys in admins.json. Resolve them manually.")
        return obj

    if not valid_id(identity) or flags not in (FLAGS, FLAGS[:1]):
        raise ValueError("Invalid SteamID64 or role.")
    admins = json.loads(data.decode("utf-8-sig"), object_pairs_hook=unique)
    if not isinstance(admins, dict) or not all(isinstance(a, dict) for a in admins.values()):
        raise ValueError("Unexpected admins.json format.")
    matches = [a for a in admins.values() if str(a.get("identity")) == identity]
    key = "WCS2 " + identity
    if len(matches) > 1 or (not matches and key in admins):
        raise ValueError("Conflicting admin records. Review admins.json manually.")
    entry = matches[0] if matches else admins.setdefault(key, {"identity": identity})
    current = entry.setdefault("flags", [])
    if not isinstance(current, list) or not all(isinstance(f, str) for f in current):
        raise ValueError("Invalid admin flags.")
    if all(flag in current for flag in flags):
        return data
    current.extend(flag for flag in flags if flag not in current)
    return (json.dumps(admins, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode()


def recent_players(root, since):
    import sqlite3
    from contextlib import closing
    db = safe(root, WCS_DIR / "data/wcs2.sqlite")
    if not db.exists():
        return []
    with closing(sqlite3.connect(db.as_uri() + "?mode=ro", uri=True)) as connection:
        connection.execute("PRAGMA trusted_schema=OFF")
        rows = connection.execute("SELECT steamid, name FROM players WHERE lastconnect >= ? "
                                  "ORDER BY lastconnect DESC LIMIT 100", (since,))
        return [(str(sid), "".join(ch for ch in str(name) if ch.isprintable())[:32])
                for sid, name in rows if valid_id(str(sid))]


def stopped_instance(listing, instance):
    for section in re.split(r"(?m)^Instance ID", listing):
        fields = {}
        for line in section.splitlines():
            key, sep, value = line.replace(chr(0x2502), "|").partition("|")
            if sep:
                fields[key.strip()] = value.strip()
        if (fields.get("Instance Name") == instance.name and fields.get("Running") == "No"
                and fields.get("Data Path") == str(instance)):
            return True
    return False


def discover(game):
    import time
    since = int(time.time())
    choices = ["Back", "Start and stop CS2 yourself (any server manager)"]
    instance = game.parent.parent.parent
    amp = Path("/usr/bin/ampinstmgr")
    if (instance.parent == Path.home() / ".ampdata/instances" and
            re.fullmatch(r"[a-zA-Z0-9_]+", instance.name) and amp.is_file() and
            (instance / "AMPConfig.conf").is_file() and
            "AMP.AppStartupMode=StartApplication" in (instance / "AMPConfig.conf").read_text().splitlines()):
        choices.append(f"Start and stop AMP instance {instance.name} (must be stopped)")
    choice = menu("How should CS2 start for player discovery?", choices)
    if not choice:
        return None
    check_stopped(game)
    if choice == 2:
        listing = subprocess.check_output([amp, "-l"], text=True)
        if not stopped_instance(listing, instance):
            raise ValueError("Cannot confirm AMP instance is stopped. Use manual startup.")
        subprocess.run([amp, "-s", instance.name], check=True)
    else:
        print("Start CS2 with your usual server manager.")
    try:
        ask("Join this server, wait for !wcs to work, disconnect, then press Enter.")
    finally:
        if choice == 2:
            subprocess.run([amp, "-q", instance.name], check=True)
    if choice == 1:
        ask("Stop CS2 in your server manager, then press Enter.")
    check_stopped(game)
    players = recent_players(game / "csgo", since)
    if not players:
        print("No new profiles in data/wcs2.sqlite. Use SteamID64 for custom databases.")
        return None
    index = menu("Verify your SteamID64. Names can be impersonated.",
                 ["Back"] + [sid + "   " + name for sid, name in players])
    return players[index - 1][0] if index else None


def configure_admin(game):
    root = game / "csgo"
    if not safe(root, CSS + "api/CounterStrikeSharp.API.dll").exists():
        return False
    while True:
        choices = ["Skip admin setup", "Enter my SteamID64"]
        if safe(root, WCS_DIR / "WCS2.dll").exists():
            choices.append("Identify me by joining this server")
        source = menu("Add administrator permissions", choices)
        if not source:
            return False
        identity = ask("Your 17-digit SteamID64:") if source == 1 else discover(game)
        if not identity:
            continue
        if not valid_id(identity):
            print("Invalid SteamID64.")
            continue
        role = menu("Grant access to " + identity, ["Back", "WCS Admin only",
                    "CounterStrikeSharp Root + WCS Admin (full access)"])
        if role:
            break
    flags = FLAGS if role == 2 else FLAGS[:1]
    path = safe(root, ADMIN_FILE)
    before = path.read_bytes() if path.exists() else b"{}"
    updated = admin_data(before, identity, flags)
    if before == updated:
        print("Already authorized.")
        return True
    check_stopped(game)
    if (safe(root, ADMIN_FILE).read_bytes() if path.exists() else b"{}") != before:
        raise ValueError("admins.json changed. Retry admin setup.")
    with tempfile.TemporaryDirectory(dir=game, prefix=".wcs2-admin-") as tmp:
        stage = Path(tmp) / "files"
        dest = stage / ADMIN_FILE
        dest.parent.mkdir(parents=True)
        dest.write_bytes(updated)
        install(root, stage, [ADMIN_FILE])
    print(f"Admin access saved for {identity} ({', '.join(flags)}).")
    return True


def join_hint(admin):
    if admin:
        print("Join the server and type !wcsadmin to check your admin access.")
    else:
        print("Join the server and type !wcs to check Panorama.")


def download_status(output):
    """Keep the last event per Workshop ID. A retry is not proof of completion."""
    states = {}
    errors = 0
    for line in output.splitlines():
        if re.search(r"Failed to lookup (?:the )?(?:signature|vtable)|Failed to load (?:plugin|addon)", line, re.I):
            errors += 1
            continue
        if "[MultiAddonManager]" not in line:
            continue
        event = re.search(r"Addon download for (\d+) failed to start|"
                          r"Addon download started for (\d+)|Addon (\d+) downloaded successfully", line, re.I)
        if event:
            if event[1]:
                states[event[1]] = "failed"
            elif event[2]:
                states[event[2]] = "started"
            else:
                states[event[3]] = "completed"
        elif re.search("failed|panic", line, re.I):
            errors += 1
    return states, errors


def mounted(output):
    return bool(re.search(r"\[MultiAddonManager\] Adding search path: .*/" + ITEM +
                          r"(?:/" + ITEM + r"(?:_dir)?\.vpk)?[ \t\r]*$", output, re.M))


def doctor(game, profile=None, console=None):
    """Read-only installation checks. No account switch, package changes or service calls."""
    root = game / "csgo"
    checks = []
    for option, state in inspect(root).items():
        checks.append((state in ("Configured", "Detected"), f"{option} [{state}]"))
    try:
        text = safe(root, CFG).read_bytes().decode("utf-8-sig")
        # Check shared settings independently of the WCS2 registration above.
        normalized = workshop(text)
        checks.append((configure(normalized, "preserve") == normalized, "mm_addon_mount_download 1"))
        matched = next((name for name in ("production", "development")
                        if configure(normalized, name) == normalized), "custom")
        checks.append((profile in (None, "preserve", matched),
                       f"Shared settings: {matched} (expected {profile or 'any'})"))
    except (OSError, ValueError):
        checks.append((False, "Review " + CFG))
    if console:
        import stat
        if not stat.S_ISREG(console.stat().st_mode):
            raise ValueError("Supply a regular console log file.")
        with console.open("rb") as stream:
            stream.seek(max(0, console.stat().st_size - 4 * 1024 * 1024))
            output = stream.read().decode("utf-8", "replace")
        states, errors = download_status(output)
        for item, status in states.items():
            print(f"INFO  Workshop {item}: last download event: {status}")
        checks.append((mounted(output), f"WCS2 {ITEM} search path in supplied log"))
        checks.append((not errors and "failed" not in states.values(),
                       "No unresolved download, loader or signature failures in supplied log"))
    else:
        print("INFO  Supply --console-log FILE for Workshop mount and retry checks.")
    for passed, label in checks:
        print("OK    " if passed else "FAIL  ", label)
    print("Verify wcs_hud_status and !wcs in game. Steam controls the delivered version.")
    print("Download on mount does not guarantee a map reload for installed add-ons.")
    return 0 if all(passed for passed, _ in checks) else 1


def main():
    import argparse
    parser = argparse.ArgumentParser(prog="setup.sh")
    parser.add_argument("command", nargs="?", choices=["install", "doctor"], default="install")
    parser.add_argument("--game", type=Path, help="CS2 game directory or server root")
    parser.add_argument("--profile", choices=PROFILES, type=str.lower,
                        help="Shared MultiAddonManager settings (default: preserve)")
    parser.add_argument("--console-log", type=Path, help="Current CS2 console log for doctor")
    args = parser.parse_args()
    if args.game or args.command == "doctor":
        base = (args.game or Path.cwd()).expanduser().resolve()
        args.game = next((g for g in (base, base / "game")
                          if (g / CS2_BINARY).is_file() and (g / "csgo/gameinfo.gi").is_file()), None)
        if not args.game or (args.game / "csgo").is_symlink():
            parser.error("Pass --game /path/to/game with a real csgo directory.")
    if args.command == "doctor":
        sys.exit(doctor(args.game, args.profile, args.console_log))
    if args.console_log:
        parser.error("--console-log is only valid for doctor")
    with open("/dev/tty", "r") as sys.stdin:
        install_wizard(args)


def install_wizard(args):
    if sys.platform != "linux" or platform.machine() != "x86_64":
        raise ValueError("This installer requires Linux x86-64.")
    heading(1, "Locate server")
    print("Enter q to quit. Stop the CS2 server before installing.")
    game = args.game or choose_game()
    root = game / "csgo"
    print("Game directory:", game)
    assume_owner(game)
    lock = os.open(game, os.O_RDONLY)
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    check_stopped(game)
    # Roll back a setup run that was killed mid-install before inspecting
    # or changing anything, so component detection sees consistent files.
    recover_interrupted(root)
    try:
        css_detected = safe(root, CSS + "api/CounterStrikeSharp.API.dll").exists()
    except (ValueError, OSError):
        css_detected = False  # inspect() below reports the component as Review.
    if css_detected:
        if menu("CounterStrikeSharp detected", ["Continue package setup", "Admin setup only"]):
            if configure_admin(game):
                print("Start CS2 to activate admin access.")
                join_hint(True)
            return
    heading(2, "Verify components")
    profile = args.profile or choose_profile()
    states = inspect(root, profile)
    selected = select(states, game)
    if OPTIONS[6] in selected:
        print(f"MultiAddonManager: {profile.title()} (shared by all add-ons)")
        print(f"Register WCS2 {ITEM} once in mm_extra_addons. Keep other IDs.")
        for key, value in PROFILES[profile].items():
            print(f"  {key} {value}")
    elif states[OPTIONS[6]] == "Configured":
        print(f"MultiAddonManager: already configured for {profile.title()}.")
    else:
        print("MultiAddonManager configuration skipped. No profile will be applied.")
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
    print("Existing configurations are preserved except for selected registrations and shared profile settings.")
    if ask("Server stopped and ready to download? [y/N]").lower() not in ("y", "yes"):
        raise EOFError
    with tempfile.TemporaryDirectory(dir=game, prefix=".wcs2-stage-") as tmp:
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
        cfg = safe(root, CFG) if OPTIONS[6] in planned else None
        original_cfg = cfg.read_bytes() if cfg and cfg.exists() else None
        changes = plan(root, stage, planned, profile)
        if changes:
            heading(3, "Review changes")
            if panel(game, changes=changes) is None and ask(f"Apply {len(changes)} file changes? Type INSTALL to confirm:") != "INSTALL":
                raise EOFError
            check_stopped(game)
            if cfg and (safe(root, CFG).read_bytes() if cfg.exists() else None) != original_cfg:
                raise ValueError(f"{CFG} changed during review. Run setup again.")
            install(root, stage, changes)
            print("Installation complete.")
        else:
            print("No files changed.")
        if skipped:
            print("Skipped packages requiring manual verification:", ", ".join(skipped))
    heading(4, "Admin access and verification")
    admin = False
    try:
        admin = configure_admin(game)
    except (EOFError, KeyboardInterrupt):
        print("Admin setup cancelled. Installed packages are retained.")
    except Exception as error:
        print(f"Admin setup failed: {error}. Packages retained. Rerun setup for admin access.")
    if Path(CFG) in changes:
        print("Restart CS2 after mount changes. Steam controls the delivered version.")
        print("A download request does not guarantee a map reload for installed add-ons.")
    print("Start CS2 and check the server console:")
    print("  meta list\n  css_plugins list\n  wcs2_version\n  mm_extra_addons\n  wcs_hud_status\n  wcs_reload validate")
    join_hint(admin)


def interrupt(*_):
    raise KeyboardInterrupt


if __name__ == "__main__":
    try:
        signal.signal(signal.SIGHUP, interrupt)
        signal.signal(signal.SIGTERM, interrupt)
        if sys.version_info < (3, 9):
            raise ValueError("Python 3.9 or later is required.")
        main()
    except (EOFError, KeyboardInterrupt):
        sys.exit("\nSetup cancelled.")
    except Exception as error:
        sys.exit(f"Setup failed: {error}")
