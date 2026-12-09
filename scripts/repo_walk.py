#!/usr/bin/env python3
"""Single source of truth for which paths repository file walkers skip (issue #291).

Inside a git repository (including a linked worktree), git's ignore rules decide
which untracked directories and files walkers skip, queried once per walk via
``git ls-files --others --ignored --exclude-standard --directory -z``. The ``.git``
metadata entry is always skipped, and Unity-only walkers can also skip folders
whose name ends in ``~``.

Outside a git repository (for example, staged Unity validation copies or non-git
test fixtures), walkers fall back to ``FALLBACK_SKIPPED_DIRECTORY_NAMES``.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Iterator, Sequence

GIT_METADATA_DIR = ".git"
FALLBACK_SKIPPED_DIRECTORY_NAMES: frozenset[str] = frozenset(
    (".git", ".artifacts", ".venv", "bin", "obj", "node_modules", "__pycache__")
)


def _normalize_key(relative: str) -> str:
    """Normalize a slash-relative git path for membership checks."""
    return relative.lower() if sys.platform == "win32" else relative


def _is_same_directory(left: Path, right: Path) -> bool:
    """Return whether two paths resolve to the same directory."""
    try:
        return left.samefile(right)
    except OSError:
        return False


def _run_git(cwd: Path, arguments: Sequence[str]) -> subprocess.CompletedProcess[bytes] | None:
    """Run one read-only git query without taking optional locks."""
    git = shutil.which("git")
    if git is None:
        return None
    try:
        return subprocess.run(  # noqa: S603 - fixed read-only git queries.
            [git, "--no-optional-locks", "-C", str(cwd), *arguments],
            capture_output=True,
            check=False,
        )
    except OSError:
        return None


def _is_git_ignored_path(git_root: Path, relative: str) -> bool:
    """Return whether git's ignore rules match a repository-relative path."""
    completed = _run_git(git_root, ["check-ignore", "--quiet", "--", relative])
    return completed is not None and completed.returncode == 0


def _find_git_root(root: Path) -> Path | None:
    """Return the enclosing git top-level directory when ``root`` belongs to it.

    A non-git sandbox placed inside an ignored folder of an outer repository
    (for example ``.artifacts/``) must not inherit the outer repository's ignore
    rules, so strict subdirectories that the outer repository ignores fall back
    to non-git walking.
    """
    completed = _run_git(root, ["rev-parse", "--show-toplevel"])
    if completed is None or completed.returncode != 0:
        return None
    output = completed.stdout.decode("utf-8", errors="replace").strip()
    if not output:
        return None
    git_root = Path(output).resolve()
    resolved_root = root.resolve()
    if _is_same_directory(git_root, resolved_root):
        return git_root
    try:
        relative = resolved_root.relative_to(git_root).as_posix()
    except ValueError:
        return None
    if _is_git_ignored_path(git_root, relative):
        return None
    return git_root


def _git_ignored_entries(
    git_root: Path,
    start_relative: str,
) -> tuple[frozenset[str], frozenset[str]] | None:
    """Return ``(ignored_dirs, ignored_files)`` under ``start_relative`` in one git call."""
    arguments = [
        "ls-files",
        "--others",
        "--ignored",
        "--exclude-standard",
        "--directory",
        "-z",
    ]
    if start_relative:
        arguments.extend(["--", f":(literal){start_relative}"])
    completed = _run_git(git_root, arguments)
    if completed is None or completed.returncode != 0:
        return None
    ignored_dirs: set[str] = set()
    ignored_files: set[str] = set()
    for raw in completed.stdout.split(b"\0"):
        if not raw:
            continue
        decoded = raw.decode("utf-8", errors="replace")
        if decoded.endswith("/"):
            ignored_dirs.add(_normalize_key(decoded.rstrip("/")))
        else:
            ignored_files.add(_normalize_key(decoded))
    return frozenset(ignored_dirs), frozenset(ignored_files)


def _is_directory_ignored(relative: str, ignored_dirs: frozenset[str]) -> bool:
    """Return whether ``relative`` or any of its ancestor directories is ignored."""
    if not relative:
        return False
    parts = relative.split("/")
    for index in range(1, len(parts) + 1):
        if _normalize_key("/".join(parts[:index])) in ignored_dirs:
            return True
    return False


def _resolve_walk_context(repo_root: Path, start: Path | None) -> tuple[Path, Path]:
    """Return ``(walk_start, effective_root)`` preserving the caller's ``walk_start``."""
    walk_start = repo_root if start is None else start
    resolved_start = walk_start.resolve()
    resolved_root = repo_root.resolve()
    try:
        resolved_start.relative_to(resolved_root)
    except ValueError:
        return walk_start, walk_start
    return walk_start, repo_root


def _git_relative(path: Path, git_root: Path) -> str:
    """Return ``path`` relative to ``git_root`` using forward slashes, or empty at root."""
    resolved = path.resolve()
    if _is_same_directory(resolved, git_root):
        return ""
    return resolved.relative_to(git_root).as_posix()


def _join_relative(prefix: str, suffix: str) -> str:
    """Join two slash-relative path fragments."""
    if not prefix:
        return suffix
    if not suffix:
        return prefix
    return f"{prefix}/{suffix}"


def walk_directories(
    repo_root: Path,
    start: Path | None = None,
    *,
    skip_tilde_directories: bool = False,
    skip_dot_directories: bool = False,
    skip_ignored_files: bool = False,
) -> Iterator[tuple[Path, list[str], list[str]]]:
    """Walk ``start`` (default ``repo_root``), pruning skipped directories and files.

    Inside a git repository, git ignore rules and ``.git`` decide skipped
    directories; outside a git repository, ``FALLBACK_SKIPPED_DIRECTORY_NAMES``
    decides them. Optional ``skip_tilde_directories`` and ``skip_dot_directories``
    prune child directories matching Unity's ``~`` convention or leading ``.``.
    When ``skip_ignored_files`` is true inside a git repository, untracked
    gitignored files are also omitted from the yielded file list.
    """
    walk_start, effective_root = _resolve_walk_context(repo_root, start)
    if not walk_start.is_dir():
        return

    git_root = _find_git_root(effective_root)
    start_relative = ""
    ignored: tuple[frozenset[str], frozenset[str]] | None = None
    if git_root is not None:
        start_relative = _git_relative(walk_start, git_root)
        ignored = _git_ignored_entries(git_root, start_relative)

    if ignored is not None:
        ignored_dirs, ignored_files = ignored
        if _is_directory_ignored(start_relative, ignored_dirs):
            return
        for directory, subdirectories, names in os.walk(walk_start):
            current = Path(directory)
            rel_from_start = (
                "" if current == walk_start else current.relative_to(walk_start).as_posix()
            )
            dir_relative = _join_relative(start_relative, rel_from_start)
            subdirectories[:] = [
                name
                for name in sorted(subdirectories)
                if name != GIT_METADATA_DIR
                and not (skip_tilde_directories and name.endswith("~"))
                and not (skip_dot_directories and name.startswith("."))
                and _normalize_key(_join_relative(dir_relative, name)) not in ignored_dirs
            ]
            kept_names = sorted(names)
            if skip_ignored_files and ignored_files:
                kept_names = [
                    name
                    for name in kept_names
                    if _normalize_key(_join_relative(dir_relative, name)) not in ignored_files
                ]
            yield current, subdirectories, kept_names
        return

    for directory, subdirectories, names in os.walk(walk_start):
        subdirectories[:] = [
            name
            for name in sorted(subdirectories)
            if name not in FALLBACK_SKIPPED_DIRECTORY_NAMES
            and not (skip_tilde_directories and name.endswith("~"))
            and not (skip_dot_directories and name.startswith("."))
        ]
        yield Path(directory), subdirectories, sorted(names)


def iter_files(
    repo_root: Path,
    start: Path | None = None,
    *,
    suffixes: Sequence[str] = (),
    skip_tilde_directories: bool = False,
    skip_dot_directories: bool = False,
    skip_ignored_files: bool = True,
) -> list[Path]:
    """Return sorted matching files under ``start`` (default ``repo_root``)."""
    lowered_suffixes = tuple(suffix.lower() for suffix in suffixes)
    matched: list[Path] = []
    for directory, _, names in walk_directories(
        repo_root,
        start=start,
        skip_tilde_directories=skip_tilde_directories,
        skip_dot_directories=skip_dot_directories,
        skip_ignored_files=skip_ignored_files,
    ):
        matched.extend(
            directory / name
            for name in names
            if not lowered_suffixes or name.lower().endswith(lowered_suffixes)
        )
    return sorted(matched, key=str)


def is_skipped_path(
    repo_root: Path,
    path: Path,
    start: Path | None = None,
    *,
    skip_tilde_directories: bool = False,
    skip_dot_directories: bool = False,
    skip_ignored_files: bool = True,
) -> bool:
    """Return whether ``path`` would be skipped by ``walk_directories``."""
    walk_start, effective_root = _resolve_walk_context(repo_root, start)
    resolved_path = path.resolve()
    resolved_start = walk_start.resolve()
    try:
        relative_from_start = resolved_path.relative_to(resolved_start)
    except ValueError:
        return True

    parent_parts = relative_from_start.parts[:-1]
    if any(
        part == GIT_METADATA_DIR
        or (skip_tilde_directories and part.endswith("~"))
        or (skip_dot_directories and part.startswith("."))
        for part in parent_parts
    ):
        return True

    git_root = _find_git_root(effective_root)
    if git_root is None:
        return any(part in FALLBACK_SKIPPED_DIRECTORY_NAMES for part in parent_parts)

    start_relative = _git_relative(walk_start, git_root)
    ignored = _git_ignored_entries(git_root, start_relative)
    if ignored is None:
        return any(part in FALLBACK_SKIPPED_DIRECTORY_NAMES for part in parent_parts)
    ignored_dirs, ignored_files = ignored
    file_relative = _git_relative(resolved_path, git_root)
    parent_relative = file_relative.rpartition("/")[0]
    if _is_directory_ignored(parent_relative, ignored_dirs):
        return True
    return skip_ignored_files and _normalize_key(file_relative) in ignored_files
