#!/usr/bin/env python3
"""Fail with one line when the dotnet on PATH cannot run the pinned .NET SDK (#244).

``.net-tests/global.json`` pins the SDK with ``rollForward: disable``. The
CSharpier tool package has builds only for net10.0 and later, so an older
SDK first on PATH fails ``dotnet tool restore`` with a packaging error that
names no SDK. Asked for its version inside ``.net-tests``, the dotnet on PATH
reports the pinned SDK or fails. The gate and the fast check run this check
before the C# tool steps, so a failure names both versions and the fix.
"""

from __future__ import annotations

import json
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


def main() -> int:
    pinned = pinned_version()
    dotnet = shutil.which("dotnet")
    if dotnet is None:
        print(f"No dotnet is on PATH, and .net-tests/global.json pins SDK {pinned}. {FIX}")
        return 1
    if selected_version(dotnet, GLOBAL_JSON.parent) == pinned:
        print(f"dotnet SDK {pinned} ({dotnet})")
        return 0
    # Outside .net-tests no global.json applies, so dotnet names the SDK that the tool steps get.
    active = selected_version(dotnet, REPO_ROOT) or "unknown"
    print(
        f"The dotnet on PATH ({dotnet}) runs SDK {active}, but .net-tests/global.json pins SDK {pinned}. {FIX}"
    )
    return 1


if __name__ == "__main__":
    sys.exit(main())
