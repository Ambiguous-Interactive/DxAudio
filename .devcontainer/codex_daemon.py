#!/usr/bin/env python3
"""Keep Codex's managed app-server daemon at least as new as the npm CLI.

The ``codex`` TUI does not run the agent itself. With the stable
``daemon_auto_start`` feature it attaches to a managed app-server daemon: a
second copy of Codex that Codex installs under
``$CODEX_HOME/packages/app-server-daemon`` and updates on its own. The daemon,
not the TUI, requests ``/models?client_version=<daemon version>``, so the model
picker offers only what the daemon's version supports.

``install_npm_tools.py`` refreshes the npm package and never touches that
daemon. ``~/.codex`` is the ``dxaudio-codex-home`` volume, so the daemon
package outlives restarts and rebuilds, and its updater runs only while the
container is up: five minutes after the daemon starts, then hourly. A Codex
release that lands while the container is stopped therefore leaves the next
start's first session on the previous daemon, which hides the newer models
until the updater restarts the daemon mid-session.

This step runs on every start, after the npm refresh:

1. ``codex app-server daemon update`` installs the production release and
   leaves the package unpinned, so the daemon's hourly updater keeps running.
2. When that fails, times out, installs nothing (a fresh volume reports
   ``unsupported``), or leaves the daemon older than the CLI,
   ``codex app-server daemon update --from-cli --yes`` copies the CLI's own
   package and pins it. The next start's production update unpins it. A
   daemon newer than the CLI stays, since the copy would downgrade it, and
   so does an equal one that can still update itself.

``codex app-server daemon version`` needs a running daemon, and none runs at
container start, so the step reads the ``installedVersion`` field of the
JSON report each update prints, or after a failed update the installed
binary's own ``--version``. A missing CLI or a failed alignment is a
warning, never a boot failure. Stdlib-only and typed, like the other
lifecycle scripts (issue #171).
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import TYPE_CHECKING, cast

if TYPE_CHECKING:
    from collections.abc import Sequence

COMMAND = "codex"
TIMEOUT_VARIABLE = "DXAUDIO_CODEX_DAEMON_UPDATE_TIMEOUT_SECONDS"
DEFAULT_UPDATE_TIMEOUT_SECONDS = 300
MAX_UPDATE_TIMEOUT_SECONDS = 3600
# The CLI copy is a local file copy; this bound only stops a wedged process.
PIN_TIMEOUT_SECONDS = 120
VERSION_PATTERN = re.compile(r"([0-9]+)\.([0-9]+)\.([0-9]+)([-+][0-9A-Za-z.-]+)?")
PRODUCTION_UPDATE: tuple[str, ...] = ()
PIN_FROM_CLI: tuple[str, ...] = ("--from-cli", "--yes")
UNSUPPORTED = "reported status unsupported"
# (major, minor, patch, 1 for a release or 0 for a prerelease, prerelease identifiers).
VersionKey = tuple[int, int, int, int, tuple[tuple[int, int, str], ...]]


def update_timeout() -> int:
    raw = os.environ.get(TIMEOUT_VARIABLE) or ""
    # At most four digits, so int() never meets Python's digit limit and the timeout stays in range.
    if re.fullmatch(r"[1-9][0-9]{0,3}", raw) is None or int(raw) > MAX_UPDATE_TIMEOUT_SECONDS:
        if raw:
            print(
                f"⚠️  {TIMEOUT_VARIABLE} must be a positive integer of at most {MAX_UPDATE_TIMEOUT_SECONDS}; "
                f"using {DEFAULT_UPDATE_TIMEOUT_SECONDS}s.",
                file=sys.stderr,
            )
        return DEFAULT_UPDATE_TIMEOUT_SECONDS
    return int(raw)


def version_key(text: str) -> VersionKey | None:
    """Return the SemVer precedence key of the first version in ``text``, if any.

    A release ranks above its prereleases (``0.177.3`` above ``0.177.3-rc.1``),
    numeric prerelease identifiers compare as numbers and rank below
    alphanumeric ones, and build metadata after ``+`` is ignored.
    """
    match = VERSION_PATTERN.search(text)
    if match is None:
        return None
    suffix = match.group(4) or ""
    prerelease = suffix[1:] if suffix.startswith("-") else ""
    try:
        identifiers = tuple(
            (0, int(part), "") if part.isdigit() else (1, 0, part)
            for part in prerelease.split(".")
            if prerelease
        )
        return (
            int(match.group(1)),
            int(match.group(2)),
            int(match.group(3)),
            0 if prerelease else 1,
            identifiers,
        )
    except ValueError:
        # A number past Python's int-string digit limit names no real release.
        return None


def clean_version(text: str) -> str:
    """Return the first version in ``text``, without any prefix, or an empty string when it names none."""
    match = VERSION_PATTERN.search(text)
    return match.group(0) if match is not None and version_key(text) is not None else ""


def probe_version(resolved: str) -> str:
    """Return the version a successful ``resolved --version`` prints on stdout, or an empty string.

    Like Codex itself, this ignores stderr and a failed run, whose messages can
    echo a release folder such as ``0.180.0-x86_64-unknown-linux-musl``.
    """
    try:
        completed = subprocess.run(  # noqa: S603 - resolved binary path with fixed flag.
            [resolved, "--version"],
            stdin=subprocess.DEVNULL,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=30,
        )
    except (OSError, subprocess.SubprocessError):
        return ""
    return "" if completed.returncode else clean_version(completed.stdout or "")


def installed_daemon_version() -> str:
    """Return the installed daemon package's own version, or an empty string when none is installed.

    Codex keeps a new daemon's package under
    ``$CODEX_HOME/packages/app-server-daemon/current``, with the binary in
    ``bin/`` or, for an older layout, beside it. A volume that predates that
    root still runs ``packages/standalone/current`` until an update migrates
    it. Only a failed update needs this, because a successful one reports the
    version itself.
    """
    try:
        configured = os.environ.get("CODEX_HOME", "")
        packages = (Path(configured) if configured else Path.home() / ".codex") / "packages"
        current = packages / "app-server-daemon" / "current"
        if not (current.is_symlink() or current.exists()):
            current = packages / "standalone" / "current"
        name = "codex.exe" if sys.platform == "win32" else "codex"
        for candidate in (current / "bin" / name, current / name):
            if candidate.is_file():
                return probe_version(str(candidate))
    except (OSError, RuntimeError):
        # An unreadable package folder or an unknown home reads as no daemon, so the CLI copy still runs.
        return ""
    return ""


def last_report(stdout: str) -> dict[str, object] | None:
    """Return the last JSON object line with a ``status`` the update printed, if any."""
    # Only newlines end a report: serde_json writes U+2028 and U+2029 inside strings unescaped.
    for line in reversed(stdout.split("\n")):
        candidate = line.strip()
        if not candidate.startswith("{"):
            continue
        try:
            parsed: object = json.loads(candidate)
        except (ValueError, RecursionError):
            continue
        if isinstance(parsed, dict) and "status" in parsed:
            return cast("dict[str, object]", parsed)
    return None


def run_update(resolved: str, arguments: Sequence[str], timeout: int) -> tuple[str, str]:
    """Run one daemon package update; return (installed version, failure reason)."""
    try:
        # stdin is closed so the update never waits on a confirmation prompt.
        completed = subprocess.run(  # noqa: S603 - resolved binary path with fixed subcommands.
            [resolved, "app-server", "daemon", "update", *arguments],
            stdin=subprocess.DEVNULL,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=timeout,
        )
    except subprocess.TimeoutExpired:
        return "", f"timed out after {timeout}s"
    except (OSError, subprocess.SubprocessError) as error:
        return "", f"could not run ({error})"
    if completed.returncode:
        return "", f"exited {completed.returncode}"
    report = last_report(completed.stdout or "")
    if report is None:
        return "", "printed no status report"
    status = report.get("status")
    installed = report.get("installedVersion")
    version = clean_version(installed) if isinstance(installed, str) else ""
    if status == "unsupported":
        # Codex still names the version already installed, though nothing was updated.
        return version, UNSUPPORTED
    if version:
        return version, ""
    return "", f"installed nothing (status {status if isinstance(status, str) else 'unknown'})"


def align() -> int:
    if sys.platform != "win32" and os.geteuid() == 0:
        print(
            "⚠️  Skipping the Codex daemon alignment for root; the daemon belongs to the container user's ~/.codex.",
            file=sys.stderr,
        )
        return 0
    resolved = shutil.which(COMMAND)
    if resolved is None:
        print(
            f"⚠️  Codex CLI ({COMMAND}) is not installed; skipping the daemon alignment. Run install_npm_tools.py or rebuild.",
            file=sys.stderr,
        )
        return 0
    cli = probe_version(resolved)
    cli_key = version_key(cli)
    if cli_key is None:
        print(
            f"⚠️  {COMMAND} --version gave no version; skipping the daemon alignment.",
            file=sys.stderr,
        )
        return 0
    installed, failure = run_update(resolved, PRODUCTION_UPDATE, update_timeout())
    if failure and not installed:
        # A failed update names no version, so read the installed daemon's own before the CLI copy can replace it.
        installed = installed_daemon_version()
    installed_key = version_key(installed)
    if not failure and installed_key is not None and cli_key <= installed_key:
        print(f"   Codex daemon {installed} (production updates on; CLI {cli}).")
        return 0
    # The CLI's copy would downgrade a newer daemon, and pinning an equal one stops its hourly updates. Only an
    # unsupported package, which cannot update itself, gains from the copy at the CLI's own version.
    if installed_key is not None and (
        cli_key < installed_key or (failure != UNSUPPORTED and cli_key == installed_key)
    ):
        print(
            f"   Codex daemon {installed} kept at or past CLI {cli}, though the production update {failure}."
        )
        return 0
    reason = failure or f"installed {installed}, older than CLI {cli}"
    pinned, pin_failure = run_update(resolved, PIN_FROM_CLI, PIN_TIMEOUT_SECONDS)
    pinned_key = version_key(pinned)
    if not pin_failure and pinned_key is not None and cli_key <= pinned_key:
        print(
            f"   Codex daemon pinned to CLI {pinned} because the production update {reason}; the next start retries production updates."
        )
        return 0
    pin_reason = pin_failure or f"installed {pinned}, older than CLI {cli}"
    # A timed-out production install keeps going in its own session and can finish while the copy runs.
    late = installed_daemon_version()
    late_key = version_key(late)
    if late_key is not None and cli_key <= late_key:
        print(
            f"   Codex daemon {late} is at or past CLI {cli}, though the production update {reason} and the CLI copy {pin_reason}."
        )
        return 0
    print(
        f"⚠️  Codex daemon alignment failed: the production update {reason}, and the CLI copy "
        f"{pin_reason}. The first session may run an older "
        f"daemon that hides newer models. Run '{COMMAND} app-server daemon update' to retry.",
        file=sys.stderr,
    )
    return 0


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Bring Codex's managed app-server daemon up to at least the installed CLI version."
    )
    parser.parse_args(argv)
    return align()


if __name__ == "__main__":
    sys.exit(main())
