#!/usr/bin/env python3
"""Fail with one line when the dotnet on PATH runs an SDK of an older major version than the pin (#244).

``.net-tests/global.json`` pins the SDK with ``rollForward: disable``. The
C# tool steps (``dotnet tool restore`` and CSharpier) run at the repository
root, where dotnet picks its newest SDK unless a ``global.json`` above the
repository picks another. A tool package targets an SDK major version
(CSharpier 1.4.2 ships net10.0 and net11.0 builds that roll forward to a
newer major), so an SDK of an older major fails the restore with a packaging
error that names no SDK. This check runs before the tool steps in the gate
and the fast check, and names the versions and the fix instead. Any SDK of
the pinned major or newer passes, except a preview of the pinned major,
whose runtime is older than the release the tools need. So CI runner images
need no exact SDK. A
missing pinned SDK still fails the analysis, which builds under global.json,
and dotnet's error there names the pinned SDK and that file.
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


def major(version: str | None) -> int | None:
    """Return the major version number of an SDK version, or None when there is none."""
    match = re.match(r"(\d+)\.", version or "")
    return None if match is None else int(match[1])


def runs_the_tools(active: str | None, pinned: str) -> bool:
    """Return whether an SDK runs the C# tools: a newer major, or a release of the pinned major."""
    floor = major(pinned)
    picked = major(active)
    if floor is None or picked is None or active is None:
        return False
    return picked > floor or (picked == floor and "-" not in active)


def main() -> int:
    pinned = pinned_version()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        print(f"No dotnet is on PATH, and .net-tests/global.json pins SDK {pinned}. {FIX}")
        return 1
    active = selected_version(dotnet, REPO_ROOT)
    if runs_the_tools(active, pinned):
        print(
            f"dotnet SDK {active} ({dotnet}) runs the C# tools; .net-tests/global.json pins SDK {pinned}"
        )
        return 0
    # A dotnet that has the pinned SDK but picks an older one at the root follows a global.json above the repository.
    if selected_version(dotnet, GLOBAL_JSON.parent) == pinned:
        print(
            f"The dotnet on PATH ({dotnet}) has SDK {pinned}, which .net-tests/global.json pins, but picks SDK "
            f"{active or 'none'} at the repository root. Remove the global.json above the repository that picks it."
        )
        return 1
    print(
        f"The dotnet on PATH ({dotnet}) runs SDK {active or 'unknown'}, "
        f"but .net-tests/global.json pins SDK {pinned}. {FIX}"
    )
    return 1


if __name__ == "__main__":
    sys.exit(main())
