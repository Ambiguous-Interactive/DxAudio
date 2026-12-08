#!/usr/bin/env python3
"""Check or format the Markdown scope that CI and the gate resolve (issues #171, #302).

The scope step (``scripts/should_run_self_tests.py``) emits
``markdown-files=all`` or a comma-joined path list that already excludes
``.prettierignore`` trees. This script runs the pinned Prettier on exactly
that scope, so pull requests check only the changed Markdown while push
events and the gate check every Markdown file.

``all``, or no scope at all, checks every Markdown file that git lists:
tracked files and untracked files that are not ignored. Prettier's own
``**/*.md`` glob walks every folder, ignored ones such as ``.artifacts/``
included, before it drops ignored files: 4.8 s against 1.4 s for the same
40 files (#302). When git cannot list the files, the glob runs instead;
when git lists none, there is nothing to check and Prettier does not run.
Prettier applies ``.gitignore`` and ``.prettierignore`` to explicit paths
too, so both forms check the same tracked files. Only files that this
repository cannot commit as they are drop out: untracked files that a
nested ``.gitignore``, ``.git/info/exclude`` or a global excludes file
ignores, and files inside a nested repository or a submodule.
Prettier refuses a symbolic link named on its command line, and its glob
skips one and never enters a linked folder, so the listing skips a path
when the file or any folder above it is a link. A folder junction on
Windows counts as a link: Node's glob never entered one either.

The path list arrives as a single argument so neither default runner shell
(bash on Linux, PowerShell on Windows) has to split anything. ``--write``
formats in place instead of checking. Prettier runs through ``node``, not
the ``npx.cmd`` shim, so a long path list never meets the 8,191-character
limit of ``cmd.exe`` on Windows.

Launch with ``uv run scripts/markdown_check.py [--write] <scope>``; any
Python 3.9+ interpreter works.
"""

from __future__ import annotations

import shutil
import subprocess
import sys
from pathlib import Path, PurePosixPath
from typing import Callable, List, Optional, Sequence

from harness_scope import glob_pathspecs, is_link, listed_files

REPO_ROOT = Path(__file__).resolve().parent.parent
PRETTIER = REPO_ROOT / "node_modules" / "prettier" / "bin" / "prettier.cjs"
FULL_SWEEP_GLOB = "**/*.md"
WRITE_FLAG = "--write"


def regular_file(repo_root: Path, path: str) -> bool:
    """Return whether a listed path is a regular file reached through no symbolic link.

    A tracked path can sit under a folder that became a link in this
    working copy. ``--write`` would then change the link's target, which
    can lie outside the checkout.
    """
    relative = PurePosixPath(path)
    links = (part for part in (relative, *relative.parents) if part != PurePosixPath("."))
    return (repo_root / path).is_file() and not any(is_link(repo_root / part) for part in links)


def listed_markdown(repo_root: Path = REPO_ROOT) -> Optional[List[str]]:
    """Return the Markdown files git lists that are regular files on disk, or None when git cannot list them."""
    listed = listed_files(repo_root, *glob_pathspecs("md"))
    if listed is None:
        return None
    return [path for path in listed if regular_file(repo_root, path)]


def build_command(
    argv: Sequence[str], list_markdown: Callable[[], Optional[List[str]]] = listed_markdown
) -> Optional[List[str]]:
    """Return the Prettier command for the requested scope, or None when there is no file to check.

    Any ``all`` scope checks every listed Markdown file; a missing or empty
    scope does too. Otherwise exactly one comma-joined token is expected.
    Only a failed listing falls back to the glob: an empty listing is a
    real answer, and the glob would reach files that git leaves out.
    """
    mode = "--write" if WRITE_FLAG in argv else "--check"
    tokens = [token for token in argv if token != WRITE_FLAG and token.strip()]
    if len(tokens) > 1 and "all" not in tokens:
        raise SystemExit(f"markdown scope must be 'all' or one comma-joined token, got: {tokens}")
    paths = [] if "all" in tokens or not tokens else [path for path in tokens[0].split(",") if path]
    if not paths:
        listed = list_markdown()
        if listed is not None and not listed:
            return None
        paths = listed or [FULL_SWEEP_GLOB]
    return ["node", str(PRETTIER), mode, "--", *paths]


def main(argv: Sequence[str]) -> int:
    try:
        command = build_command(argv)
    except SystemExit as error:
        print(error, file=sys.stderr)
        return 2
    if command is None:
        print("markdown check: git lists no Markdown file, so there is nothing to check")
        return 0
    executable = shutil.which(command[0])
    if executable is None:
        print(f"markdown check cannot run: {command[0]} is not on PATH", file=sys.stderr)
        return 2
    completed = subprocess.run([executable, *command[1:]], cwd=str(REPO_ROOT), check=False)
    return completed.returncode


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
