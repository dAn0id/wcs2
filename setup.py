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
    "WCS2 3.0.0": (
        GH + "dAn0id/wcs2/releases/download/v3.0.0/WCS2-v3.0.0-linux-x64.zip",
        "9047c5b2807930da0eab00e0a62022ab065e2332241f75da406a77d6a623a010", CSS + "plugins/"),
}
OPTIONS = list(PACKAGES) + ["Register Metamod in gameinfo.gi", "Enable Panorama Workshop item " + ITEM]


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


def select():
    for number, name in enumerate(OPTIONS, 1):
        print(f"  {number}. {name}")
    while True:
        mode = ask("\n[1] Recommended (all)   [2] Custom   [q] Quit   [1]:")
        if mode in ("", "1"):
            return OPTIONS
        if mode == "2":
            ids = ask("Enter component numbers, e.g. 3,5:").replace(",", " ").split()
            if ids and set(ids) <= set(map(str, range(1, len(OPTIONS) + 1))):
                return [name for i, name in enumerate(OPTIONS, 1) if str(i) in ids]
        print("Invalid selection. Please try again.")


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
    key = "mm_client_extra_addons"
    lines = list(re.finditer(r"(?im)^[ \t]*" + key + r"\b[^\r\n]*", text))
    if not lines:
        return text + (newline(text) if text and not text.endswith("\n") else "") + key + ' "' + ITEM + '"' + newline(text)
    match = re.fullmatch(r'([ \t]*\w+[ \t]+)("[\d, \t]*"|[\d,]+)([ \t]*(?://.*)?)', lines[0][0])
    if len(lines) != 1 or not match:
        raise ValueError("Ambiguous mm_client_extra_addons in " + CFG + ". Review it manually.")
    ids = [v.strip() for v in match[2].strip('"').split(",") if v.strip()]
    if ITEM in ids:
        return text
    return (text[:lines[0].start()] + match[1] + '"' + ",".join(ids + [ITEM]) +
            '"' + match[3] + text[lines[0].end():])


MM = tuple(Path("addons/metamod/bin/linuxsteamrt64") / file
           for file in ("libserver.so", "metamod.2.cs2.so"))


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
    for option, rel, transform in [(OPTIONS[5], "gameinfo.gi", register), (OPTIONS[6], CFG, workshop)]:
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


def main():
    if sys.platform != "linux" or platform.machine() != "x86_64":
        raise ValueError("This installer requires Linux x86-64.")
    print("\n=== WCS2 Setup | Linux x64 ===\nEnter q to quit. Stop the CS2 server before installing.")
    game = choose_game()
    root = game / "csgo"
    print("Game directory:", game)
    if root.is_symlink() or root.stat().st_uid != os.geteuid():
        raise ValueError("Use the account that owns the csgo directory and a non-symlinked csgo path.")
    if not os.geteuid():
        print("Warning: running as root. A dedicated server account is recommended.")
    selected = select()
    print("\nSelected for", game)
    for name in selected:
        print("  +", name)
    if selected != OPTIONS:
        print("You are responsible for any dependencies you skipped.")
    print("Existing configurations are preserved except for selected registration edits.")
    if ask("Server stopped and ready to download? [y/N]").lower() not in ("y", "yes"):
        raise EOFError
    with tempfile.TemporaryDirectory(dir=game, prefix=".wcs2-stage-") as tmp:
        lock = os.open(game, os.O_RDONLY)
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        stage = Path(tmp) / "files"
        for name in selected:
            if name in PACKAGES:
                unpack(name, stage)
        changes = plan(root, stage, selected)
        if changes:
            if ask(f"Apply {len(changes)} file changes? Type INSTALL to confirm:") != "INSTALL":
                raise EOFError
            install(root, stage, changes)
            print("Installation complete.")
        else:
            print("Already up to date. No files changed.")
    print("Start CS2 and check the server console:")
    print("  meta list\n  css_plugins list\n  wcs2_version\n  wcs_hud_status\n  wcs_reload validate")
    print("Join the server and type !wcs to check Panorama.")


def interrupt(*_):
    raise KeyboardInterrupt


if __name__ == "__main__":
    try:
        signal.signal(signal.SIGHUP, interrupt)
        signal.signal(signal.SIGTERM, interrupt)
        with open("/dev/tty", "r") as sys.stdin:
            main()
    except (EOFError, KeyboardInterrupt):
        sys.exit("\nSetup cancelled.")
    except Exception as error:
        sys.exit(f"Setup failed: {error}")
