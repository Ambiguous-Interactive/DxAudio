#!/usr/bin/env python3
"""Repository file-walker contract tests (issue #291)."""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Sequence

sys.dont_write_bytecode = True

TESTS_DIR = Path(__file__).resolve().parent
SCRIPTS_DIR = TESTS_DIR.parent
sys.path.insert(0, str(SCRIPTS_DIR))

from _test_helpers import (  # noqa: E402 - helpers are imported after the bytecode policy is set.
    assert_exit_code,
    assert_true,
    failure_count,
    new_temp_root,
    remove_temp_root,
    run_cases,
    write_fixture_file,
)
from repo_walk import (  # noqa: E402 - local import after sys.path and bytecode setup.
    is_skipped_path,
    iter_files,
    walk_directories,
)


def _run_git(repo: Path, arguments: Sequence[str]) -> None:
    git = shutil.which("git")
    assert_true(git is not None, "git executable must be on PATH")
    assert git is not None
    env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
    completed = subprocess.run(
        [git, "-C", str(repo), *arguments],
        env=env,
        capture_output=True,
        text=True,
        check=False,
    )
    assert_exit_code(
        0, f"git {' '.join(arguments)} failed: {completed.stderr}", completed.returncode
    )


def _init_git_repo(root: Path) -> None:
    _run_git(root, ["init", "-q"])
    _run_git(root, ["config", "user.email", "agent@example.com"])
    _run_git(root, ["config", "user.name", "Agent"])


def _relatives(paths: Sequence[Path], root: Path) -> list[str]:
    return sorted(path.relative_to(root).as_posix() for path in paths)


def case_git_ignored_nested_worktree_and_files_are_skipped() -> None:
    root = new_temp_root(prefix="repo-walk-worktree-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", ".claude/\nworktrees/\n*.ignored.cs\n")
        write_fixture_file(root, "Runtime/Audio.cs", "// ok\n")
        write_fixture_file(root, ".net-tests/UnityHelpers.ruleset", "<RuleSet />\n")
        _run_git(root, ["add", "-A"])
        _run_git(root, ["commit", "-q", "-m", "base"])

        wt_dot = root / ".claude/worktrees/agent-1"
        wt_dot.parent.mkdir(parents=True)
        _run_git(root, ["worktree", "add", "-q", "-b", "wt-dot", str(wt_dot)])

        wt_plain = root / "worktrees/agent-2"
        wt_plain.parent.mkdir(parents=True)
        _run_git(root, ["worktree", "add", "-q", "-b", "wt-plain", str(wt_plain)])

        write_fixture_file(root, "Runtime/scratch.ignored.cs", "// ignored\n")

        skipped_files = _relatives(iter_files(root, skip_ignored_files=True), root)
        assert_true(
            skipped_files == [".gitignore", ".net-tests/UnityHelpers.ruleset", "Runtime/Audio.cs"],
            f"expected only non-ignored files, got: {skipped_files}",
        )

        kept_ignored_files = _relatives(iter_files(root, skip_ignored_files=False), root)
        assert_true(
            kept_ignored_files
            == [
                ".gitignore",
                ".net-tests/UnityHelpers.ruleset",
                "Runtime/Audio.cs",
                "Runtime/scratch.ignored.cs",
            ],
            f"ignored directories must stay pruned when ignored files are kept: {kept_ignored_files}",
        )
    finally:
        remove_temp_root(root)


def case_git_force_tracked_file_inside_ignored_directory_is_visited() -> None:
    root = new_temp_root(prefix="repo-walk-forced-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", "ignored_dir/\n")
        write_fixture_file(root, "ignored_dir/tracked.ruleset", "<RuleSet />\n")
        write_fixture_file(root, "ignored_dir/untracked_sub/drop.ruleset", "<RuleSet />\n")
        write_fixture_file(root, "ignored_dir/untracked.ruleset", "<RuleSet />\n")
        _run_git(root, ["add", ".gitignore"])
        _run_git(root, ["add", "-f", "ignored_dir/tracked.ruleset"])
        _run_git(root, ["commit", "-q", "-m", "force track"])

        found = _relatives(iter_files(root, suffixes=(".ruleset",), skip_ignored_files=True), root)
        assert_true(
            found == ["ignored_dir/tracked.ruleset"],
            f"force-tracked file must be visited while untracked siblings stay skipped: {found}",
        )
    finally:
        remove_temp_root(root)


def case_git_negated_ignore_rule_keeps_reincluded_files() -> None:
    root = new_temp_root(prefix="repo-walk-negated-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", "negated/*\n!negated/keep.cs\n!negated/keep_dir/\n")
        write_fixture_file(root, "negated/keep.cs", "// keep\n")
        write_fixture_file(root, "negated/keep_dir/nested.cs", "// keep\n")
        write_fixture_file(root, "negated/drop_dir/skip.cs", "// skip\n")
        write_fixture_file(root, "negated/drop.cs", "// skip\n")
        _run_git(root, ["add", ".gitignore"])
        _run_git(root, ["commit", "-q", "-m", "negated"])

        found = _relatives(iter_files(root, suffixes=(".cs",), skip_ignored_files=True), root)
        assert_true(
            found == ["negated/keep.cs", "negated/keep_dir/nested.cs"],
            f"negated entries must stay visible while ignored siblings are pruned: {found}",
        )
    finally:
        remove_temp_root(root)


def case_git_linked_worktree_as_repo_root_applies_ignore_rules() -> None:
    parent = new_temp_root(prefix="repo-walk-linked-")
    try:
        main_repo = parent / "main"
        main_repo.mkdir()
        _init_git_repo(main_repo)
        write_fixture_file(main_repo, ".gitignore", "scratch/\n")
        write_fixture_file(main_repo, "Runtime/Audio.cs", "// ok\n")
        _run_git(main_repo, ["add", "-A"])
        _run_git(main_repo, ["commit", "-q", "-m", "base"])

        linked = parent / "linked"
        _run_git(main_repo, ["worktree", "add", "-q", "-b", "linked-branch", str(linked)])
        write_fixture_file(linked, "scratch/ignored.cs", "// skip\n")

        found = _relatives(iter_files(linked, suffixes=(".cs",), skip_ignored_files=True), linked)
        assert_true(
            found == ["Runtime/Audio.cs"],
            f"a linked worktree root must apply git ignore rules: {found}",
        )
        all_files = _relatives(iter_files(linked, skip_ignored_files=True), linked)
        assert_true(
            ".git" not in all_files,
            f"linked worktree .git metadata file must be skipped: {all_files}",
        )
        assert_true(
            is_skipped_path(linked, linked / ".git"),
            "is_skipped_path must skip a linked worktree .git file",
        )
    finally:
        remove_temp_root(parent)


def case_git_ignored_start_directory_yields_nothing() -> None:
    root = new_temp_root(prefix="repo-walk-ignored-start-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", "ignored_parent/\n")
        write_fixture_file(root, "ignored_parent/child/File.cs", "// skip\n")
        _run_git(root, ["add", ".gitignore"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        visited = list(walk_directories(root, start=root / "ignored_parent/child"))
        assert_true(
            visited == [], f"walking inside an ignored ancestor must yield nothing: {visited}"
        )
    finally:
        remove_temp_root(root)


def case_tilde_and_dot_options_prune_children_not_start_root() -> None:
    root = new_temp_root(prefix="repo-walk-options-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, "Generator~/Tool.cs", "// gen\n")
        write_fixture_file(root, "Runtime/Core.cs", "// core\n")
        write_fixture_file(root, "Runtime/Samples~/Demo.cs", "// tilde\n")
        write_fixture_file(root, ".llm/context.md", "# context\n")
        write_fixture_file(root, ".llm/.hidden/secret.md", "# hidden\n")
        _run_git(root, ["add", "-A"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        no_tilde = _relatives(
            iter_files(root, suffixes=(".cs",), skip_tilde_directories=True), root
        )
        assert_true(no_tilde == ["Runtime/Core.cs"], f"tilde children must be skipped: {no_tilde}")

        explicit_tilde = _relatives(
            iter_files(root, start=root / "Generator~", suffixes=(".cs",)), root
        )
        assert_true(
            explicit_tilde == ["Generator~/Tool.cs"],
            f"explicit tilde start root must still be walked: {explicit_tilde}",
        )

        llm_docs = _relatives(
            iter_files(root, start=root / ".llm", suffixes=(".md",), skip_dot_directories=True),
            root,
        )
        assert_true(
            llm_docs == [".llm/context.md"],
            f"dot start root must be walked while dot children are pruned: {llm_docs}",
        )
    finally:
        remove_temp_root(root)


def case_non_git_fallback_and_ignored_outer_sandbox_skip_build_dirs() -> None:
    root = new_temp_root(prefix="repo-walk-fallback-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", ".artifacts/\n")
        _run_git(root, ["add", ".gitignore"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        sandbox = root / ".artifacts/sandbox"
        write_fixture_file(sandbox, "Runtime/Audio.cs", "// ok\n")
        write_fixture_file(sandbox, ".git/stale.cs", "// skip\n")
        write_fixture_file(sandbox, "bin/Gen.cs", "// skip\n")
        write_fixture_file(sandbox, "obj/Gen.cs", "// skip\n")
        write_fixture_file(sandbox, "node_modules/pkg/Skip.cs", "// skip\n")
        write_fixture_file(sandbox, "Samples~/Skip.cs", "// skip\n")

        found = _relatives(
            iter_files(sandbox, suffixes=(".cs",), skip_tilde_directories=True), sandbox
        )
        assert_true(
            found == ["Runtime/Audio.cs"],
            f"sandbox inside an outer ignored directory must fall back cleanly: {found}",
        )

        self_ignoring = root / ".self_cache"
        write_fixture_file(self_ignoring, ".gitignore", "*\n")
        write_fixture_file(self_ignoring, "Runtime/Audio.cs", "// ok\n")
        write_fixture_file(self_ignoring, "obj/Skip.cs", "// skip\n")
        cache_found = _relatives(iter_files(self_ignoring, suffixes=(".cs",)), self_ignoring)
        assert_true(
            cache_found == ["Runtime/Audio.cs"],
            f"self-ignoring folder walked as root must fall back cleanly: {cache_found}",
        )
    finally:
        remove_temp_root(root)


def case_is_skipped_path_matches_walk_rule() -> None:
    root = new_temp_root(prefix="repo-walk-single-path-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", ".net-tests/**/obj/\nignored.cs\n")
        write_fixture_file(root, ".net-tests/Real.cs", "// real\n")
        write_fixture_file(root, ".net-tests/obj/Debug/Gen.cs", "// gen\n")
        write_fixture_file(root, "ignored.cs", "// ignored\n")
        _run_git(root, ["add", ".gitignore", ".net-tests/Real.cs"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        assert_true(
            not is_skipped_path(root, root / ".net-tests/Real.cs", start=root / ".net-tests"),
            "tracked file must not be skipped",
        )
        assert_true(
            is_skipped_path(root, root / ".net-tests/obj/Debug/Gen.cs", start=root / ".net-tests"),
            "ignored build output must be skipped",
        )
        assert_true(
            is_skipped_path(root, root / "ignored.cs", skip_ignored_files=True),
            "ignored file must be skipped when skip_ignored_files=True",
        )
        assert_true(
            not is_skipped_path(root, root / "ignored.cs", skip_ignored_files=False),
            "ignored file in non-ignored dir must stay visible when skip_ignored_files=False",
        )
        assert_true(
            is_skipped_path(root, root / "Missing/Foo.cs", start=root / "Missing"),
            "paths under a missing start directory must be skipped",
        )
    finally:
        remove_temp_root(root)


def case_git_unignored_dir_with_only_gitignored_file_stays_visible() -> None:
    root = new_temp_root(prefix="repo-walk-only-ignored-file-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", "**/csc.rsp\n")
        _run_git(root, ["add", ".gitignore"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        write_fixture_file(root, "Extra/Sub/csc.rsp", "-nowarn:0618\n")
        write_fixture_file(root, ".mypy_cache/.gitignore", "*\n")
        write_fixture_file(root, ".mypy_cache/3.14/cached.rsp", "-nowarn:0618\n")

        kept = _relatives(iter_files(root, suffixes=(".rsp",), skip_ignored_files=False), root)
        assert_true(
            kept == ["Extra/Sub/csc.rsp"],
            f"unignored folder holding only csc.rsp must stay visible while self-ignoring cache is pruned: {kept}",
        )
        skipped = _relatives(iter_files(root, suffixes=(".rsp",), skip_ignored_files=True), root)
        assert_true(
            skipped == [],
            f"gitignored file must still be omitted when skip_ignored_files=True: {skipped}",
        )
        assert_true(
            not is_skipped_path(root, root / "Extra/Sub/csc.rsp", skip_ignored_files=False),
            "is_skipped_path must agree with walk_directories for unignored parent folder",
        )
    finally:
        remove_temp_root(root)


def case_is_skipped_path_handles_directories_and_symlinks() -> None:
    root = new_temp_root(prefix="repo-walk-dir-symlink-")
    outside = new_temp_root(prefix="repo-walk-outside-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", ".claude/\n")
        write_fixture_file(root, "Runtime/Audio.cs", "// ok\n")
        write_fixture_file(outside, "External.cs", "// ext\n")
        _run_git(root, ["add", "-A"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        (root / ".claude").mkdir()
        assert_true(is_skipped_path(root, root / ".git"), ".git directory must be skipped")
        assert_true(is_skipped_path(root, root / ".claude"), "ignored directory must be skipped")
        assert_true(
            not is_skipped_path(root, root / "Runtime"),
            "non-ignored directory must not be skipped",
        )

        ignored_link = root / ".claude/link.cs"
        external_link = root / "Runtime/external.cs"
        external_dir_link = root / "Runtime/ext_dir"
        dangling_link = root / "Runtime/dangling.cs"
        try:
            ignored_link.symlink_to(root / "Runtime/Audio.cs")
            external_link.symlink_to(outside / "External.cs")
            external_dir_link.symlink_to(outside, target_is_directory=True)
            dangling_link.symlink_to(outside / "Missing.cs")
        except OSError:
            return

        assert_true(
            is_skipped_path(root, ignored_link),
            "symlink inside an ignored directory must stay skipped",
        )
        assert_true(
            not is_skipped_path(root, external_link),
            "symlink in a non-ignored directory pointing outside must match os.walk",
        )
        assert_true(
            is_skipped_path(root, external_dir_link / "External.cs"),
            "descendant of a directory symlink below walk_start must be skipped to match os.walk",
        )
        walked_cs = _relatives(iter_files(root, suffixes=(".cs",)), root)
        assert_true(
            "Runtime/dangling.cs" not in walked_cs,
            f"dangling symlinks must be omitted by iter_files: {walked_cs}",
        )
    finally:
        remove_temp_root(root)
        remove_temp_root(outside)


def case_git_env_overrides_do_not_break_ignore_queries() -> None:
    root = new_temp_root(prefix="repo-walk-env-")
    try:
        _init_git_repo(root)
        write_fixture_file(root, ".gitignore", "Runtime/scratch/\n")
        write_fixture_file(root, "Runtime/Audio.cs", "// ok\n")
        write_fixture_file(root, "Runtime/scratch/Tmp.cs", "// skip\n")
        _run_git(root, ["add", ".gitignore", "Runtime/Audio.cs"])
        _run_git(root, ["commit", "-q", "-m", "init"])

        env = dict(os.environ)
        env["GIT_DIR"] = str(root / "missing-git-dir")
        env["GIT_LITERAL_PATHSPECS"] = "1"
        env["GIT_ICASE_PATHSPECS"] = "1"
        probe = (
            "import sys; from pathlib import Path; "
            f"sys.path.insert(0, {str(SCRIPTS_DIR)!r}); "
            "from repo_walk import iter_files; "
            f"root = Path({str(root)!r}); "
            "print('\\n'.join(p.relative_to(root).as_posix() "
            "for p in iter_files(root, start=root / 'Runtime', suffixes=('.cs',), "
            "skip_ignored_files=True)))"
        )
        completed = subprocess.run(
            [sys.executable, "-c", probe],
            capture_output=True,
            text=True,
            env=env,
            check=False,
        )
        assert_exit_code(0, f"env override probe failed: {completed.stderr}", completed.returncode)
        found = [line for line in completed.stdout.splitlines() if line]
        assert_true(
            found == ["Runtime/Audio.cs"],
            f"inherited GIT_DIR / GIT_LITERAL_PATHSPECS must not break ignore rules: {found}",
        )
    finally:
        remove_temp_root(root)


def case_walkers_share_one_skip_rule_without_local_copies() -> None:
    walker_scripts = (
        "sync_compiler_policy.py",
        "lint_assembly_warnings.py",
        "lint_playmode_sources.py",
        "lint_allocation_counters.py",
        "lint_csharp_null_assertions.py",
        "lint_csharp_usings.py",
        "lint_atomic_state.py",
        "lint_enum_defaults.py",
        "lint_file_lengths.py",
    )
    for name in walker_scripts:
        text = (SCRIPTS_DIR / name).read_text(encoding="utf-8")
        assert_true(
            "from repo_walk import" in text,
            f"{name} must import the shared walker from repo_walk.py",
        )
        assert_true(
            "SKIPPED_DIRECTORY_NAMES" not in text,
            f"{name} must not define or import its own SKIPPED_DIRECTORY_NAMES copy",
        )
        assert_true(
            "BUILD_OUTPUT" not in text,
            f"{name} must not define its own BUILD_OUTPUT skip list",
        )


def main() -> int:
    print("== Repository walker contract tests ==")
    run_cases(
        [
            (
                "Git_IgnoredNestedWorktreeAndFilesSkipped",
                case_git_ignored_nested_worktree_and_files_are_skipped,
            ),
            (
                "Git_ForceTrackedFileInsideIgnoredDirectoryVisited",
                case_git_force_tracked_file_inside_ignored_directory_is_visited,
            ),
            (
                "Git_NegatedIgnoreRuleKeepsReincludedFiles",
                case_git_negated_ignore_rule_keeps_reincluded_files,
            ),
            (
                "Git_LinkedWorktreeAsRepoRootAppliesIgnoreRules",
                case_git_linked_worktree_as_repo_root_applies_ignore_rules,
            ),
            (
                "Git_IgnoredStartDirectoryYieldsNothing",
                case_git_ignored_start_directory_yields_nothing,
            ),
            (
                "Options_TildeAndDotPruneChildrenOnly",
                case_tilde_and_dot_options_prune_children_not_start_root,
            ),
            (
                "Fallback_NonGitAndIgnoredOuterSandboxSkipBuildDirs",
                case_non_git_fallback_and_ignored_outer_sandbox_skip_build_dirs,
            ),
            ("SinglePath_IsSkippedPathMatchesWalkRule", case_is_skipped_path_matches_walk_rule),
            (
                "Git_UnignoredDirWithOnlyGitignoredFileStaysVisible",
                case_git_unignored_dir_with_only_gitignored_file_stays_visible,
            ),
            (
                "SinglePath_HandlesDirectoriesAndSymlinks",
                case_is_skipped_path_handles_directories_and_symlinks,
            ),
            (
                "Git_EnvOverridesDoNotBreakIgnoreQueries",
                case_git_env_overrides_do_not_break_ignore_queries,
            ),
            (
                "SingleSource_WalkersShareOneSkipRule",
                case_walkers_share_one_skip_rule_without_local_copies,
            ),
        ]
    )
    failures = failure_count()
    if failures > 0:
        print(f"repository walker contract tests: {failures} failed")
        return 1
    print("repository walker contract tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
