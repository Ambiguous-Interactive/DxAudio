#!/usr/bin/env python3
"""Markdown check scope self-tests.

The Markdown check script must keep its contract: ``all`` (or nothing)
checks every Markdown file git lists and falls back to the glob when git
cannot list them, the comma-joined token selects exactly the named paths,
``--write`` formats instead of checking, and a missing ``node`` fails
closed. The command-building cases run in-process; the integration cases
drive real Prettier and skip with a notice where no local npm install
provides it (CI skips the npm steps when Markdown is untouched).
"""

from __future__ import annotations

import contextlib
import io
import os
import shutil
import subprocess
import sys
import unittest
from pathlib import Path
from typing import List, Optional
from unittest import mock

sys.dont_write_bytecode = True

from _test_helpers import assert_exit_code, new_temp_root, remove_temp_root

TESTS_DIR = Path(__file__).resolve().parent
SCRIPT_PATH = TESTS_DIR.parent / "markdown_check.py"
REPO_ROOT = TESTS_DIR.parent.parent
PRETTIER = str(REPO_ROOT / "node_modules" / "prettier" / "bin" / "prettier.cjs")
LISTED = ["README.md", "docs/guide.md"]


def prettier_available() -> bool:
    """Return whether node and the local npm install of Prettier are present."""
    return shutil.which("node") is not None and Path(PRETTIER).is_file()


sys.path.insert(0, str(SCRIPT_PATH.parent))
import markdown_check  # noqa: E402
from markdown_check import build_command, listed_markdown  # noqa: E402


def invoke(arguments: List[str], listed: Optional[List[str]] = LISTED) -> Optional[List[str]]:
    """Build the command in-process with a fixed git listing and return it (or the raised SystemExit)."""
    return build_command(arguments, lambda: listed)


def prettier(mode: str, *paths: str) -> List[str]:
    return ["node", PRETTIER, mode, "--", *paths]


class MarkdownCheckScopeTests(unittest.TestCase):
    def test_all_and_missing_scopes_check_every_listed_file(self) -> None:
        for arguments in (["all"], [], [""], ["all", "README.md"], [",,"]):
            self.assertEqual(invoke(arguments), prettier("--check", *LISTED), arguments)

    def test_the_sweep_falls_back_to_the_glob_when_git_cannot_list(self) -> None:
        self.assertEqual(invoke(["all"], listed=None), prettier("--check", "**/*.md"))
        self.assertEqual(invoke(["--write"], listed=None), prettier("--write", "**/*.md"))

    def test_an_empty_listing_checks_nothing(self) -> None:
        # The glob would reach files git leaves out, such as ones .git/info/exclude names.
        self.assertIsNone(invoke(["all"], listed=[]))
        self.assertIsNone(invoke(["--write", "all"], listed=[]))
        self.assertEqual(invoke(["README.md"], listed=[]), prettier("--check", "README.md"))

    def test_the_comma_joined_token_selects_exactly_its_paths(self) -> None:
        self.assertEqual(invoke(["README.md,docs/other.md"]), prettier("--check", "README.md", "docs/other.md"))

    def test_write_formats_the_same_scope(self) -> None:
        self.assertEqual(invoke(["--write", "all"]), prettier("--write", *LISTED))
        self.assertEqual(invoke(["--write"]), prettier("--write", *LISTED))
        self.assertEqual(invoke(["--write", "README.md"]), prettier("--write", "README.md"))

    def test_multiple_tokens_are_rejected(self) -> None:
        with self.assertRaises(SystemExit):
            invoke(["README.md", "docs/guide.md"])

    def test_the_listing_names_the_repository_markdown_on_disk(self) -> None:
        listed = listed_markdown()
        if listed is None:
            print("    SKIP: git cannot list this checkout.")
            return
        self.assertIn("README.md", listed)
        self.assertIn("CHANGELOG.md", listed)
        for path in listed:
            self.assertTrue(path.endswith(".md"), path)
            self.assertTrue((REPO_ROOT / path).is_file(), path)
            self.assertFalse(path.startswith((".artifacts/", "node_modules/", "progress/")), path)

    def test_the_listing_skips_ignored_trees_and_symbolic_links(self) -> None:
        repo = new_temp_root(prefix="markdown-check-list-")
        try:
            git = ["git", "-C", str(repo)]
            subprocess.run([*git, "init", "-q"], check=True)
            (repo / ".gitignore").write_bytes(b"ignored/\n")
            (repo / "README.md").write_bytes(b"# Readme\n")
            subprocess.run([*git, "add", "-A"], check=True)
            (repo / "notes").mkdir()
            (repo / "notes" / "new.md").write_bytes(b"# New\n")
            (repo / "ignored").mkdir()
            (repo / "ignored" / "skip.md").write_bytes(b"# Skip\n")
            expected = ["README.md", "notes/new.md"]
            (repo / "docs").mkdir()
            (repo / "docs" / "a.md").write_bytes(b"# A\n")
            subprocess.run([*git, "add", "docs/a.md"], check=True)
            try:
                (repo / "link.md").symlink_to("README.md")
                # A tracked file under a folder that became a link: --write would change the link's target.
                outside = repo / "outside"
                outside.mkdir()
                (outside / "a.md").write_bytes(b"# A\n")
                (repo / "docs" / "a.md").unlink()
                (repo / "docs").rmdir()
                (repo / "docs").symlink_to("outside", target_is_directory=True)
                expected = ["README.md", "notes/new.md", "outside/a.md"]
            except OSError:
                print("    NOTE: this host cannot make a symbolic link; the link cases are not covered here.")
                expected = ["README.md", "docs/a.md", "notes/new.md"]
            self.assertEqual(listed_markdown(repo), expected)
        finally:
            remove_temp_root(repo)

    def test_nothing_to_check_passes_without_prettier(self) -> None:
        output = io.StringIO()
        with mock.patch.object(markdown_check, "build_command", return_value=None), contextlib.redirect_stdout(output):
            self.assertEqual(markdown_check.main(["all"]), 0)
        self.assertIn("nothing to check", output.getvalue())

    @unittest.skipUnless(sys.platform == "win32", "folder junctions exist only on Windows")
    def test_the_listing_skips_a_tracked_file_beyond_a_folder_junction(self) -> None:
        repo = new_temp_root(prefix="markdown-check-junction-")
        try:
            git = ["git", "-C", str(repo)]
            subprocess.run([*git, "init", "-q"], check=True)
            (repo / "README.md").write_bytes(b"# Readme\n")
            (repo / "docs").mkdir()
            (repo / "docs" / "a.md").write_bytes(b"# A\n")
            subprocess.run([*git, "add", "-A"], check=True)
            # The index still names docs/a.md after docs becomes a junction; --write would change the junction's target.
            outside = repo / "outside"
            outside.mkdir()
            (outside / "a.md").write_bytes(b"# A\n")
            (repo / "docs" / "a.md").unlink()
            (repo / "docs").rmdir()
            if sys.platform == "win32":
                import _winapi

                _winapi.CreateJunction(str(outside), str(repo / "docs"))
            self.assertEqual(listed_markdown(repo), ["README.md", "outside/a.md"])
        finally:
            # Remove the junction itself first, so the tree removal never reaches through it.
            with contextlib.suppress(OSError):
                os.rmdir(repo / "docs")
            remove_temp_root(repo)

    def test_a_missing_launcher_fails_closed(self) -> None:
        completed = subprocess.run(
            [sys.executable, str(SCRIPT_PATH), "README.md"],
            env={**os.environ, "PATH": ""},
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        self.assertEqual(completed.returncode, 2, "a missing launcher must fail closed with exit two")
        self.assertIn("is not on PATH", completed.stderr)

    def test_a_formatted_file_passes_through_real_prettier(self) -> None:
        if not prettier_available():
            print("    SKIP: prettier is required to drive the check.")
            return
        repo = new_temp_root(prefix="markdown-check-")
        try:
            target = repo / "formatted.md"
            # Bytes, not text mode: Windows text-mode writes translate \n to
            # \r\n, and prettier's default end-of-line is lf, so the fixture
            # would fail its own formatting check only on Windows.
            target.write_bytes(b"# Title\n\nA short paragraph.\n")
            completed = subprocess.run(
                [sys.executable, str(SCRIPT_PATH), str(target)],
                capture_output=True, text=True, encoding="utf-8", errors="replace", check=False,
            )
            assert_exit_code(0, f"formatted file must pass: {completed.stdout}{completed.stderr}", completed.returncode)
        finally:
            remove_temp_root(repo)

    def test_an_unformatted_file_fails_and_write_fixes_it_through_real_prettier(self) -> None:
        if not prettier_available():
            print("    SKIP: prettier is required to drive the check.")
            return
        repo = new_temp_root(prefix="markdown-check-")
        try:
            target = repo / "unformatted.md"
            # Byte-explicit for the same Windows reason as the formatted case:
            # the failure must come from the missing blank line, not from
            # platform newline translation.
            target.write_bytes(b"# Title\nText without a blank separator.\n")
            check = [sys.executable, str(SCRIPT_PATH), str(target)]
            completed = subprocess.run(check, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
            self.assertNotEqual(completed.returncode, 0, "an unformatted file must fail the check")
            written = subprocess.run(
                [sys.executable, str(SCRIPT_PATH), "--write", str(target)],
                capture_output=True, text=True, encoding="utf-8", errors="replace", check=False,
            )
            assert_exit_code(0, f"--write must format the file: {written.stdout}{written.stderr}", written.returncode)
            self.assertEqual(target.read_bytes(), b"# Title\n\nText without a blank separator.\n")
            completed = subprocess.run(check, capture_output=True, text=True, encoding="utf-8", errors="replace", check=False)
            assert_exit_code(0, f"the written file must pass: {completed.stdout}{completed.stderr}", completed.returncode)
        finally:
            remove_temp_root(repo)


if __name__ == "__main__":
    unittest.main()
