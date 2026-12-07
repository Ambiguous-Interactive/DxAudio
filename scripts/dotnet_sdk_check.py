#!/usr/bin/env python3
"""Fail with one line when the dotnet on PATH cannot run the C# tools that the pinned SDK runs (#244).

``.net-tests/global.json`` pins the SDK with ``rollForward: disable``. The
C# tool steps (``dotnet tool restore`` and CSharpier) run at the repository
root, where dotnet picks its newest SDK unless a ``global.json`` above the
repository picks another. A tool package targets runtime major versions
(CSharpier 1.4.2 ships net10.0 and net11.0 builds that need the 10.0.0 and
11.0.0 releases, and roll forward to a newer major). So an SDK of an older
major fails the restore with a packaging error that names no SDK, and a
preview SDK of the first feature band, which ships a preview runtime, fails
CSharpier. This check runs before the tool steps in the gate and the fast
check, and names the versions and the fix instead. Any other SDK of the
pinned major or newer passes, so CI runner images need no exact SDK. A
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


def sdk_release(version: str | None) -> tuple[int, bool] | None:
    """Return an SDK version's major number, and whether it ships a preview runtime, or None for no version.

    Only the first feature band (x.0.1xx) of a major version ships previews of its runtime. A later band's preview
    runs on a released runtime.
    """
    match = re.match(r"(\d+)\.\d+\.(\d+)(-?)", version or "")
    if match is None:
        return None
    return int(match[1]), int(match[2]) // 100 == 1 and match[3] == "-"


def runs_the_tools(active: str | None, pinned: str) -> bool:
    """Return whether an SDK runs the C# tools: the pinned major or newer, with a released runtime."""
    floor = sdk_release(pinned)
    picked = sdk_release(active)
    return floor is not None and picked is not None and picked[0] >= floor[0] and not picked[1]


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
    release = sdk_release(active)
    if release is not None and release[1]:
        print(
            f"The dotnet on PATH ({dotnet}) picks preview SDK {active} at the repository root, and the C# tools "
            f"need a released runtime; .net-tests/global.json pins SDK {pinned}. Put a dotnet whose newest SDK is a "
            "release first on PATH."
        )
        return 1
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
