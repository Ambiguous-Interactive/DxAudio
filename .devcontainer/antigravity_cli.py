#!/usr/bin/env python3
"""Refresh the native Antigravity CLI (``agy``) as the container user.

The Dockerfile bakes the vendor manifest's latest checksum-verified payload
into the user-owned ``~/.local/bin`` prefix. The binary ships its own updater,
so this lifecycle step refreshes through ``agy update`` instead of npm: an
update failure keeps the installed copy, and a missing copy means the image
predates the bake (a warning with the remediation, never a boot failure).
Stdlib-only and typed, like the other lifecycle scripts (issue #171).
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Sequence

COMMAND = "agy"
DEFAULT_UPDATE_TIMEOUT_SECONDS = 300
VERSION_PATTERN = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+([-+][0-9A-Za-z.-]+)?")


def update_timeout() -> int:
    raw = os.environ.get("DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS") or ""
    if re.fullmatch(r"[1-9][0-9]*", raw) is None:
        if raw:
            print(
                f"⚠️  DXAUDIO_ANTIGRAVITY_UPDATE_TIMEOUT_SECONDS must be a positive integer; using {DEFAULT_UPDATE_TIMEOUT_SECONDS}s.",
                file=sys.stderr,
            )
        return DEFAULT_UPDATE_TIMEOUT_SECONDS
    return int(raw)


def probe_version(resolved: str) -> str:
    try:
        completed = subprocess.run(  # noqa: S603 - resolved binary path with fixed flag.
            [resolved, "--version"],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=30,
        )
    except (OSError, subprocess.SubprocessError):
        return ""
    match = VERSION_PATTERN.search((completed.stdout or "") + (completed.stderr or ""))
    return match.group(0) if match else ""


def refresh() -> int:
    if sys.platform != "win32" and os.geteuid() == 0:
        print(
            "⚠️  Skipping the Antigravity CLI updater for root; the baked copy lives in the user prefix.",
            file=sys.stderr,
        )
        return 0
    resolved = shutil.which(COMMAND)
    if resolved is None:
        print(
            f"⚠️  antigravity CLI ({COMMAND}) is not installed; rebuild the image to bake it.",
            file=sys.stderr,
        )
        return 0
    installed = probe_version(resolved)
    # Capture the updater's download chatter; a failure names the remediation
    # instead of replaying its output into the lifecycle log.
    try:
        completed = subprocess.run(  # noqa: S603 - resolved binary path with fixed subcommand.
            [resolved, "update"],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=update_timeout(),
        )
    except (OSError, subprocess.SubprocessError) as error:
        print(
            f"⚠️  antigravity CLI update failed ({error}); keeping {installed or 'the installed copy'}. Run '{COMMAND} update' to see the error.",
            file=sys.stderr,
        )
        return 0
    current = probe_version(resolved)
    if completed.returncode:
        print(
            f"⚠️  antigravity CLI update failed; keeping {current or installed or 'the installed copy'}. Run '{COMMAND} update' to see the error.",
            file=sys.stderr,
        )
        return 0
    if installed and current and installed != current:
        print(f"   antigravity CLI updated {installed} -> {current}.")
    elif installed and not current:
        print(
            f"⚠️  antigravity CLI stopped reporting a version after update (was {installed}). Run '{COMMAND} --version' to inspect it.",
            file=sys.stderr,
        )
    elif current:
        print(f"   antigravity CLI {current} is current.")
    else:
        print("   antigravity CLI is current.")
    return 0


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Refresh the native Antigravity CLI through its own updater."
    )
    parser.parse_args(argv)
    return refresh()


if __name__ == "__main__":
    sys.exit(main())
