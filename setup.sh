#!/bin/sh
# WCS2 Linux bootstrap. Only the package manager may run with elevated privileges.
set -eu

fail() { printf 'WCS2 setup: %s\n' "$*" >&2; exit 1; }
[ "$(uname -sm)" = "Linux x86_64" ] || fail "A Linux x86-64 server is required."
if [ "${1:-}" != doctor ] && [ "${1:-}" != --help ]; then
    [ -t 0 ] && [ -t 1 ] || fail "Run from an interactive SSH terminal using the README command."
fi
command -v curl >/dev/null || fail "Install curl and ca-certificates first."

find_python() {
    for py in python3 python3.14 python3.13 python3.12 python3.11 python3.10 python3.9; do
        if command -v "$py" >/dev/null && "$py" -I -c 'import sys, fcntl, hashlib, tarfile, zipfile; sys.exit(sys.version_info < (3, 9))' 2>/dev/null; then
            return 0
        fi
    done
    return 1
}

printf '\n  WCS2   /   Linux x64   /   Preflight\n\n'
if ! find_python; then
    [ "${1:-}" != doctor ] || fail "Install Python 3.9+ before running diagnostics."
    pkg=python3
    if command -v apt-get >/dev/null; then manager=apt-get
    elif command -v dnf >/dev/null; then manager=dnf
    elif command -v pacman >/dev/null; then manager=pacman; pkg=python
    elif command -v zypper >/dev/null; then manager=zypper
    else fail "Install Python 3.9 or newer with your distribution's package manager and retry."
    fi
    elevate=
    if [ "$(id -u)" != 0 ]; then
        command -v sudo >/dev/null || fail "Ask the host administrator to install Python 3.9 or newer."
        elevate=sudo
    fi
    printf '  Python 3.9+ required. Install %s with %s%s? [y/N] ' "$pkg" "${elevate:+sudo }" "$manager"
    read -r answer || exit 1
    case "$answer" in y|Y|yes|YES|Yes) ;; *) fail "Cancelled before package installation." ;; esac
    case "$manager" in
        apt-get) $elevate apt-get update && $elevate apt-get install python3 || fail "Could not install Python." ;;
        pacman) $elevate pacman -S --needed python ;;
        *) $elevate "$manager" install "$pkg" ;;
    esac
    hash -r
    find_python || fail "Python is still unavailable or too old. Install Python 3.9+ and retry."
fi
printf '  Using %s as %s\n' "$("$py" -I --version)" "$(id -un)"
# The wizard is pinned to an immutable commit and verified by SHA-256
# before it runs, so a change on main never reaches installers unreviewed.
# The pinned commit is the reviewed state that contains the current
# setup.py (install journal, download/extraction limits, backup rotation);
# pinning the previous release tag instead would keep bootstrap users on
# the old wizard without those protections. Bump both values together
# whenever setup.py changes -- test_wizard_pin fails until the digest
# matches setup.py again -- and move the pin to the release tag when the
# next release ships this setup.py.
WIZARD_REF=5e2a64591c111f08bbc3706fd375f850b6b0f936
WIZARD_SHA256=aa6c74aef976a7a370918024c8469d4a108a78bdd5aa75a80f3563ac9e58dca2
wizard_file=$(mktemp "${TMPDIR:-/tmp}/wcs2-wizard.XXXXXX") || fail "Cannot create a temporary file."
trap 'rm -f "$wizard_file"' EXIT HUP INT TERM
curl --proto '=https' --proto-redir '=https' -fsSL --retry 2 --max-time 60 \
    --max-filesize 1048576 -o "$wizard_file" \
    "https://raw.githubusercontent.com/dAn0id/wcs2/$WIZARD_REF/setup.py" \
    || fail "Wizard download failed."
[ -s "$wizard_file" ] || fail "Empty wizard download."
"$py" -I -c 'import hashlib, sys
data = open(sys.argv[1], "rb").read()
sys.exit(hashlib.sha256(data).hexdigest() != sys.argv[2])' \
    "$wizard_file" "$WIZARD_SHA256" \
    || fail "Wizard SHA-256 mismatch for $WIZARD_REF. Refusing to run it."
wizard=$(cat "$wizard_file") || fail "Cannot read the downloaded wizard."
rm -f "$wizard_file"
trap - EXIT HUP INT TERM
exec "$py" -I -c "$wizard" "$@"
