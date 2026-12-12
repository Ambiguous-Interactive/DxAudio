#!/usr/bin/env python3
"""Format the C# and project files git lists without following links."""

from __future__ import annotations

import subprocess
import sys
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Iterator, Sequence
    from pathlib import Path

sys.dont_write_bytecode = True

from harness_scope import REPO_ROOT, glob_pathspecs, listed_files, regular_file  # noqa: E402 - disable bytecode first

# Review these types when CSharpier or the overrides in .csharpierrc change.
EXTENSIONS = ("cs", "csx", "csproj", "props", "targets", "xml", "config", "slnx", "xaml", "axaml")
FORMAT = ("dotnet", "tool", "run", "csharpier", "--", "format")
# Leave room below Windows' 32,767 UTF-16 units for the launcher and tool path.
ARGUMENT_LIMIT = 24000


def batches(paths: Sequence[str]) -> Iterator[list[str]]:
    batch: list[str] = []
    size = 0
    for path in paths:
        # A filename starting with - or @ must stay a path, even at the repository root.
        argument = "./" + path
        quoted = subprocess.list2cmdline([argument])
        units = len(quoted.encode("utf-16-le", errors="surrogatepass")) // 2 + 1
        if batch and size + units > ARGUMENT_LIMIT:
            yield batch
            batch = []
            size = 0
        batch.append(argument)
        size += units
    if batch:
        yield batch


def main(root: Path = REPO_ROOT) -> int:
    listed = listed_files(root, *glob_pathspecs(*EXTENSIONS, ignore_case=True))
    if listed is None:
        print("CSharpier needs a git file list to avoid writing through links.", file=sys.stderr)
        return 1
    files = [path for path in listed if regular_file(root, path)]
    for batch in batches(files):
        result = subprocess.run([*FORMAT, *batch], cwd=root, check=False)  # noqa: S603 - fixed tool and relative paths
        if result.returncode:
            return result.returncode
    return 0


if __name__ == "__main__":
    sys.exit(main())
