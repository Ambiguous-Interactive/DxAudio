#!/usr/bin/env python3
"""Single source of truth for which paths repository file walkers skip (issue #291).

Inside a git repository (including a linked worktree), git's ignore rules decide
which untracked directories and files walkers skip, queried once per walk via
``git ls-files --others --ignored --exclude-standard --directory -z`` and verified
against ``git check-ignore`` so an unignored directory containing only gitignored
files (such as a stray ``csc.rsp``) is not mistakenly pruned when callers inspect
ignored files. The ``.git`` metadata entry is always skipped, and Unity-only
walkers can also skip folders whose name ends in ``~``.

Outside a git repository (for example, staged Unity validation copies or non-git
test fixtures), walkers fall back to ``FALLBACK_SKIPPED_DIRECTORY_NAMES``.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Iterator, Sequence

GIT_METADATA_DIR = ".git"
FALLBACK_SKIPPED_DIRECTORY_NAMES: frozenset[str] = frozenset(
    (".git", ".artifacts", ".venv", "bin", "obj", "node_modules", "__pycache__")
)
_STRIPPED_GIT_ENV_VARS: frozenset[str] = frozenset(
    (
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_COMMON_DIR",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_LITERAL_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS",
        "GIT_GLOB_PATHSPECS",
        "GIT_ICASE_PATHSPECS",
    )
)


def _normalize_key(relative: str) -> str:
    """Normalize a slash-relative git path for membership checks."""
    return relative.lower() if sys.platform == "win32" else relative


def _logical_absolute(path: Path) -> Path:
    """Return an absolute path with ``.``/``..`` collapsed without dereferencing symlinks."""
    anchored = path if path.is_absolute() else Path.cwd() / path
    return Path(os.path.normpath(anchored))


def _logical_relative_to(path: Path, base: Path) -> Path | None:
    """Return ``path`` relative to ``base`` without dereferencing a leaf symlink."""
    logical_path = _logical_absolute(path)
    logical_base = _logical_absolute(base)
    try:
        return logical_path.relative_to(logical_base)
    except ValueError:
        pass
    resolved_base = base.resolve()
    candidate = (
        logical_path.resolve()
        if logical_path == logical_path.parent
        else logical_path.parent.resolve() / logical_path.name
    )
    try:
        return candidate.relative_to(resolved_base)
    except ValueError:
        return None


def _is_same_directory(left: Path, right: Path) -> bool:
    """Return whether two paths resolve to the same directory."""
    try:
        return left.samefile(right)
    except OSError:
        return False


def _git_env() -> dict[str, str]:
    """Return an environment stripped of git repo and pathspec override variables."""
    return {key: value for key, value in os.environ.items() if key not in _STRIPPED_GIT_ENV_VARS}


def _run_git(
    cwd: Path,
    arguments: Sequence[str],
    *,
    input_bytes: bytes | None = None,
) -> subprocess.CompletedProcess[bytes] | None:
    """Run one read-only git query without taking optional locks."""
    git = shutil.which("git")
    if git is None:
        return None
    try:
        return subprocess.run(  # noqa: S603 - fixed read-only git queries.
            [git, "--no-optional-locks", "-C", str(cwd), *arguments],
            input=input_bytes,
            capture_output=True,
            check=False,
            env=_git_env(),
        )
    except OSError:
        return None


def _find_git_root(root: Path) -> Path | None:
    """Return the enclosing git top-level directory when ``root`` belongs to it.

    A non-git sandbox placed inside an ignored folder of an outer repository
    (for example ``.artifacts/`` or a self-ignoring cache folder) must not
    inherit the outer repository's ignore rules, so strict subdirectories that
    the outer repository ignores fall back to non-git walking.
    """
    completed = _run_git(root, ["rev-parse", "--show-toplevel"])
    if completed is None or completed.returncode != 0:
        return None
    output = os.fsdecode(completed.stdout).strip()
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
    ignored = _git_ignored_entries(git_root, relative)
    if ignored is not None and _is_directory_ignored(relative, ignored[0]):
        return None
    return git_root


def _confirm_ignored_directories(
    git_root: Path,
    candidate_dirs: Sequence[str],
) -> frozenset[str] | None:
    """Keep only candidate directories that git's ignore rules actually match.

    ``git ls-files --directory`` collapses any untracked directory whose entire
    contents are gitignored (for example, an unignored folder holding only a
    gitignored ``csc.rsp``). Checking the trailing-slash form against
    ``git check-ignore`` keeps both directly ignored directories (``.claude/``)
    and self-ignoring cache directories (``.mypy_cache/``) pruned while leaving
    unignored folders visible when ``skip_ignored_files`` is false.
    """
    if not candidate_dirs:
        return frozenset()
    payload = b"".join(os.fsencode(entry) + b"\0" for entry in candidate_dirs)
    completed = _run_git(git_root, ["check-ignore", "--stdin", "-z"], input_bytes=payload)
    if completed is None or completed.returncode not in (0, 1):
        return None
    return frozenset(
        _normalize_key(os.fsdecode(raw).rstrip("/")) for raw in completed.stdout.split(b"\0") if raw
    )


def _git_ignored_entries(
    git_root: Path,
    start_relative: str,
) -> tuple[frozenset[str], frozenset[str]] | None:
    """Return ``(ignored_dirs, ignored_files)`` under ``start_relative``."""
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
    candidate_dirs: list[str] = []
    ignored_files: set[str] = set()
    for raw in completed.stdout.split(b"\0"):
        if not raw:
            continue
        decoded = os.fsdecode(raw)
        if decoded.endswith("/"):
            candidate_dirs.append(decoded)
        else:
            ignored_files.add(_normalize_key(decoded))
    ignored_dirs = _confirm_ignored_directories(git_root, candidate_dirs)
    if ignored_dirs is None:
        return None
    return ignored_dirs, frozenset(ignored_files)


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


@dataclass(frozen=True)
class SkipMatcher:
    """Reusable snapshot of skipped directories and files for one walk root."""

    walk_start: Path
    start_relative: str
    ignored_dirs: frozenset[str] | None
    ignored_files: frozenset[str]
    skip_tilde_directories: bool = False
    skip_dot_directories: bool = False
    skip_ignored_files: bool = True

    def walk(self) -> Iterator[tuple[Path, list[str], list[str]]]:
        """Walk ``walk_start``, pruning skipped directories and optional ignored files."""
        if not self.walk_start.is_dir():
            return

        if self.ignored_dirs is not None:
            if _is_directory_ignored(self.start_relative, self.ignored_dirs):
                return
            for directory, subdirectories, names in os.walk(self.walk_start):
                current = Path(directory)
                rel_from_start = (
                    ""
                    if current == self.walk_start
                    else current.relative_to(self.walk_start).as_posix()
                )
                dir_relative = _join_relative(self.start_relative, rel_from_start)
                subdirectories[:] = [
                    name
                    for name in sorted(subdirectories)
                    if name != GIT_METADATA_DIR
                    and not (self.skip_tilde_directories and name.endswith("~"))
                    and not (self.skip_dot_directories and name.startswith("."))
                    and _normalize_key(_join_relative(dir_relative, name)) not in self.ignored_dirs
                ]
                kept_names = [name for name in sorted(names) if name != GIT_METADATA_DIR]
                if self.skip_ignored_files and self.ignored_files:
                    kept_names = [
                        name
                        for name in kept_names
                        if _normalize_key(_join_relative(dir_relative, name))
                        not in self.ignored_files
                    ]
                yield current, subdirectories, kept_names
            return

        for directory, subdirectories, names in os.walk(self.walk_start):
            subdirectories[:] = [
                name
                for name in sorted(subdirectories)
                if name not in FALLBACK_SKIPPED_DIRECTORY_NAMES
                and not (self.skip_tilde_directories and name.endswith("~"))
                and not (self.skip_dot_directories and name.startswith("."))
            ]
            yield (
                Path(directory),
                subdirectories,
                [name for name in sorted(names) if name != GIT_METADATA_DIR],
            )

    def is_skipped(self, path: Path) -> bool:
        """Return whether ``path`` (file, symlink, or directory) is skipped by ``walk()``."""
        if not self.walk_start.is_dir():
            return True
        relative_from_start = _logical_relative_to(path, self.walk_start)
        if relative_from_start is None:
            return True

        is_directory = not path.is_symlink() and path.is_dir()
        parts = () if relative_from_start == Path() else relative_from_start.parts
        if GIT_METADATA_DIR in parts:
            return True
        ancestor = self.walk_start
        for part in parts[:-1]:
            ancestor = ancestor / part
            if ancestor.is_symlink():
                return True
        checked_dir_parts = parts if is_directory else parts[:-1]
        if any(
            (self.skip_tilde_directories and part.endswith("~"))
            or (self.skip_dot_directories and part.startswith("."))
            for part in checked_dir_parts
        ):
            return True

        if self.ignored_dirs is None:
            return any(part in FALLBACK_SKIPPED_DIRECTORY_NAMES for part in checked_dir_parts)

        rel_posix = "" if not parts else relative_from_start.as_posix()
        full_relative = _join_relative(self.start_relative, rel_posix)
        if is_directory:
            return _is_directory_ignored(full_relative, self.ignored_dirs)
        parent_relative = full_relative.rpartition("/")[0]
        if _is_directory_ignored(parent_relative, self.ignored_dirs):
            return True
        return self.skip_ignored_files and _normalize_key(full_relative) in self.ignored_files


def build_skip_matcher(
    repo_root: Path,
    start: Path | None = None,
    *,
    skip_tilde_directories: bool = False,
    skip_dot_directories: bool = False,
    skip_ignored_files: bool = True,
) -> SkipMatcher:
    """Build a reusable ``SkipMatcher`` for ``start`` (default ``repo_root``)."""
    walk_start, effective_root = _resolve_walk_context(repo_root, start)
    git_root = _find_git_root(effective_root) if walk_start.is_dir() else None
    start_relative = ""
    ignored: tuple[frozenset[str], frozenset[str]] | None = None
    if git_root is not None:
        start_relative = _git_relative(walk_start, git_root)
        ignored = _git_ignored_entries(git_root, start_relative)
    return SkipMatcher(
        walk_start=walk_start,
        start_relative=start_relative,
        ignored_dirs=None if ignored is None else ignored[0],
        ignored_files=frozenset() if ignored is None else ignored[1],
        skip_tilde_directories=skip_tilde_directories,
        skip_dot_directories=skip_dot_directories,
        skip_ignored_files=skip_ignored_files,
    )


def walk_directories(
    repo_root: Path,
    start: Path | None = None,
    *,
    skip_tilde_directories: bool = False,
    skip_dot_directories: bool = False,
    skip_ignored_files: bool = False,
) -> Iterator[tuple[Path, list[str], list[str]]]:
    """Walk ``start`` (default ``repo_root``), pruning skipped directories and files."""
    matcher = build_skip_matcher(
        repo_root,
        start=start,
        skip_tilde_directories=skip_tilde_directories,
        skip_dot_directories=skip_dot_directories,
        skip_ignored_files=skip_ignored_files,
    )
    yield from matcher.walk()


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
            path
            for name in names
            if (not lowered_suffixes or name.lower().endswith(lowered_suffixes))
            and (path := directory / name).is_file()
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
    """Return whether ``path`` (file, symlink, or directory) would be skipped."""
    matcher = build_skip_matcher(
        repo_root,
        start=start,
        skip_tilde_directories=skip_tilde_directories,
        skip_dot_directories=skip_dot_directories,
        skip_ignored_files=skip_ignored_files,
    )
    return matcher.is_skipped(path)
