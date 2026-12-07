#!/usr/bin/env python3
"""Fail with one line when the dotnet on PATH cannot run the pinned .NET SDK (#244).

``.net-tests/global.json`` pins the SDK with ``rollForward: disable``. The
CSharpier tool package has builds only for net10.0 and later, so an older
SDK first on PATH fails ``dotnet tool restore`` with a packaging error that
names no SDK. The check asks the dotnet on PATH for two SDKs: the one it
picks inside ``.net-tests``, which must be the pin, and the one it picks at
the repository root, where the tool steps run, which must be no older than
the pin. The gate and the fast check run it before the C# tool steps, so a
failure names the versions and the fix.
"""

from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

sys.dont_write_bytecode = True

REPO_ROOT = Path(__file__).resolve().parent.parent
GLOBAL_JSON = REPO_ROOT / ".net-tests" / "global.json"
FIX = "Rebuild the devcontainer, or install that SDK and put its dotnet first on PATH."


def pinned_version() -> str:
    """Return the SDK version that ``.net-tests/global.json`` pins."""
    document = json.loads(GLOBAL_JSON.read_text(encoding="utf-8"))
    return str(document["sdk"]["version"])


def selected_version(dotnet: str, directory: Path) -> str | None:
    """Return the SDK version that dotnet selects in a directory, or None when it selects none."""
    completed = subprocess.run(  # noqa: S603 - the program is the resolved dotnet, with fixed arguments.
        [dotnet, "--version"],
        cwd=directory,
        stdin=subprocess.DEVNULL,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    version = completed.stdout.strip()
    return version if completed.returncode == 0 and version else None


def release(version: str | None) -> tuple[int, int, int] | None:
    """Return the major, minor and patch numbers of an SDK version, without a preview label."""
    match = re.match(r"(\d+)\.(\d+)\.(\d+)", version or "")
    return None if match is None else (int(match[1]), int(match[2]), int(match[3]))


def main() -> int:
    pinned = pinned_version()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        print(f"No dotnet is on PATH, and .net-tests/global.json pins SDK {pinned}. {FIX}")
        return 1
    # Without a global.json, dotnet picks its newest SDK. A global.json above the repository can pick another one.
    active = selected_version(dotnet, REPO_ROOT)
    if selected_version(dotnet, GLOBAL_JSON.parent) != pinned:
        print(
            f"The dotnet on PATH ({dotnet}) runs SDK {active or 'unknown'}, "
            f"but .net-tests/global.json pins SDK {pinned}. {FIX}"
        )
        return 1
    floor = release(pinned)
    picked = release(active)
    if floor is None or picked is None or picked < floor:
        print(
            f"The dotnet on PATH ({dotnet}) has SDK {pinned}, which .net-tests/global.json pins, but picks SDK "
            f"{active or 'none'} at the repository root. Remove the global.json above the repository that picks it."
        )
        return 1
    print(f"dotnet SDK {pinned} ({dotnet}); SDK {active} at the repository root")
    return 0


if __name__ == "__main__":
    sys.exit(main())
