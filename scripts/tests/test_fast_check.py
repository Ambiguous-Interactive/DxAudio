#!/usr/bin/env python3
"""Fast-check plan self-tests (typed Python port of ``test-fast-check.ps1``, issue #171).

The plan drives every group the fast check can run, so each case pins one
classification against a fixture tree. Every case from the PowerShell
original is kept with the same assertions; only the driver language and the
mapped self-test subject's name (the ported ``test_fast_check.py``)
changed.
"""

from __future__ import annotations

import json
import os
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Dict, Sequence

sys.dont_write_bytecode = True

from _test_helpers import (
    assert_exit_code,
    assert_true,
    failure_count,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_case,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
FAST_CHECK_PATH = REPO_ROOT / "scripts" / "fast_check.py"
if str(TESTS_DIR.parent) not in sys.path:
    sys.path.insert(0, str(TESTS_DIR.parent))
import process_tree  # noqa: E402


def new_plan_repo() -> Path:
    """Create a committed fixture tree the plan can diff against."""
    repo = new_temp_root(prefix="fast-check-")
    _run_git(repo, ["init", "-q"])
    _run_git(repo, ["config", "user.email", "agent@example.com"])
    _run_git(repo, ["config", "user.name", "Agent"])
    write_fixture_file(repo, "README.md", "base\n")
    write_fixture_file(repo, "scripts/keep.js", "// base\n")
    _run_git(repo, ["add", "-A"])
    _run_git(repo, ["commit", "-q", "-m", "base"])
    return repo


def _run_git(repo: Path, arguments: Sequence[str]) -> None:
    completed = subprocess.run(
        ["git", "-C", str(repo), *arguments],
        capture_output=True,
        text=True,
        check=False,
    )
    assert_exit_code(0, f"git {' '.join(arguments)} failed: {completed.stderr}", completed.returncode)


def invoke_fast_check_plan(repo: Path, python: str, base: str = "") -> Dict[str, Any]:
    """Run the fast check's --plan against a fixture repo and parse the JSON."""
    arguments = [str(FAST_CHECK_PATH), "--plan", "--repo-root", str(repo)]
    if base:
        arguments.extend(["--base", base])
    completed = subprocess.run(
        [python, *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    output = (completed.stdout or "") + (completed.stderr or "")
    assert_exit_code(0, f"the plan must exit 0 (got {completed.returncode}): {output}", completed.returncode)
    return json.loads(output)


def case_bad_index_stops_the_fast_plan_and_ci_verdicts(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "guide.md", "# Changed\n")
        write_fixture_file(repo, "scripts/keep.js", "// changed\n")
        broken = repo / ".git" / "truncated-index"
        broken.write_bytes(b"truncated")
        for command in (
            [str(FAST_CHECK_PATH), "--plan", "--base", "HEAD"],
            [str(FAST_CHECK_PATH.with_name("should_run_self_tests.py")), "--ci-verdicts", "--base-sha", "HEAD"],
        ):
            result = subprocess.run(
                [python, *command, "--repo-root", str(repo)],
                env={**os.environ, "GIT_INDEX_FILE": str(broken)},
                capture_output=True,
                text=True,
                check=False,
            )
            assert_true(result.returncode != 0 and "git status" in result.stderr, f"failed scan emitted a plan: {result}")
            assert_true(not result.stdout.strip(), f"partial verdict: {result.stdout}")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["harness"] and plan["markdown"] == ["guide.md"], "the real index must still see the changes")
    finally:
        remove_temp_root(repo)


def case_plan_splits_groups_by_changed_path(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "Runtime/Foo.cs", "class Foo { }\n")
        write_fixture_file(repo, "docs/guide.md", "guide\n")
        write_fixture_file(repo, "scripts/new.js", "// new\n")
        write_fixture_file(repo, "package.json", "{}\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["schema"] == 1, f"the plan must carry schema 1, got {plan['schema']}")
        assert_true(
            "Runtime/Foo.cs" in plan["csharp"],
            f"the plan must list the C# file: {','.join(plan['csharp'])}",
        )
        assert_true(
            "docs/guide.md" in plan["markdown"],
            f"the plan must list the Markdown file: {','.join(plan['markdown'])}",
        )
        assert_true(plan["harness"], "a scripts change must plan the harness group")
        assert_true(plan["packaging"], "a Runtime change must plan the packaging group")
        assert_true(plan["assembly_warnings"], "a shipped C# change must plan the assembly warning group")
        # An unmapped scripts path and the shared manifest fail safe to the
        # full suite.
        assert_true(plan["self_tests"]["all"], "an unmapped surface change must select the full suite")
    finally:
        remove_temp_root(repo)


def case_plan_excludes_format_targets_through_links(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "Runtime/Target.cs", "class Real { }\n")
        try:
            (repo / "Runtime/Link.cs").symlink_to("Target.cs")
            (repo / "Linked.md").symlink_to("README.md")
        except OSError:
            if os.name != "nt":
                raise
            print("    SKIP: file links require Windows Developer Mode or symlink privilege.")
            return
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["csharp"] == ["Runtime/Target.cs"], f"unexpected C# targets: {plan['csharp']}")
        assert_true(not plan["markdown"], f"unexpected Markdown targets: {plan['markdown']}")
    finally:
        remove_temp_root(repo)


def case_plan_ignores_docs_only_trees(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "docs/guide.md", "guide\n")
        write_fixture_file(repo, "README.md", "changed\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(not plan["harness"], "a docs-only tree must skip the harness group")
        assert_true(not plan["packaging"], "a docs-only tree must skip the packaging group")
        assert_true(len(plan["csharp"]) == 0, "a docs-only tree must list no C# files")
        assert_true(not plan["csharp_sources"], "a docs-only tree must not select the C# checks")
        assert_true(not plan["assembly_warnings"], "a docs-only tree must not plan the assembly warning group")
    finally:
        remove_temp_root(repo)


def case_plan_covers_the_engine_free_warning_setting(python: str) -> None:
    repo = new_plan_repo()
    try:
        # The assembly warning policy also reads the engine-free project, so a
        # csproj edit must plan the step in the per-edit loop.
        write_fixture_file(repo, ".net-tests/DxAudio.Tests.csproj", "<Project />\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["assembly_warnings"], "an engine-free project change must plan the assembly warning group")
    finally:
        remove_temp_root(repo)


def case_plan_covers_untracked_and_working_tree_files(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "Runtime/Thing.cs", "class Thing { }\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(
            "Runtime/Thing.cs" in plan["csharp"],
            f"an untracked C# file must be planned: {','.join(plan['csharp'])}",
        )
        assert_true(plan["packaging"], "an untracked Runtime file must plan packaging")
    finally:
        remove_temp_root(repo)


def case_plan_covers_documentation_and_sample_changes(python: str) -> None:
    repo = new_plan_repo()
    try:
        # A sample scene edit can break a script reference without touching a
        # compiler, so the docs lint must be planned for it as well as for
        # Markdown.
        write_fixture_file(repo, "Samples~/Demo/Demo.unity", "%YAML 1.1\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["docs"], "a sample scene change must plan the docs lint")
        assert_true(len(plan["markdown"]) == 0, "a scene change is not a Markdown format target")

        # Deleting a script or its companion orphans the GUID a scene stores,
        # which is the same lint's other half.
        write_fixture_file(repo, "Runtime/Thing.cs", "class Thing { }\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(plan["docs"], "a script change must plan the docs lint")
    finally:
        remove_temp_root(repo)


def case_plan_skips_the_docs_group_for_unrelated_changes(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "docs/notes.txt", "notes\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(not plan["docs"], "a change outside docs, scenes and scripts cannot affect the docs lint")
    finally:
        remove_temp_root(repo)


def case_plan_falls_back_to_head_when_no_base_exists(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "CHANGELOG.md", "## [Unreleased]\n\n### Added\n\n- Something. (#1)\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(
            "CHANGELOG.md" in plan["markdown"],
            "a fixture without origin/main must still plan the working tree",
        )
    finally:
        remove_temp_root(repo)


# Deletions and rename old-paths show up in a git diff but no longer exist on
# disk; the plan must hand formatters only files that are actually there.
def case_plan_excludes_working_tree_deletions_from_format_groups(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "Runtime/Foo.cs", "class Foo { }\n")
        write_fixture_file(repo, "docs/guide.md", "guide\n")
        _run_git(repo, ["add", "-A"])
        _run_git(repo, ["commit", "-q", "-m", "add fixtures"])
        (repo / "Runtime/Foo.cs").unlink()
        (repo / "docs/guide.md").unlink()
        plan = invoke_fast_check_plan(repo, python)
        assert_true(len(plan["csharp"]) == 0, "a deleted C# file must not be a format target")
        assert_true(plan["csharp_sources"], "a deleted C# file must still select the checks of the whole tree")
        assert_true(len(plan["markdown"]) == 0, "a deleted Markdown file must not be a format target")
        assert_true(plan["packaging"], "a deleted Runtime file must still plan packaging")
    finally:
        remove_temp_root(repo)


def case_plan_excludes_committed_deletions_from_format_groups(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "Runtime/Foo.cs", "class Foo { }\n")
        write_fixture_file(repo, "docs/guide.md", "guide\n")
        _run_git(repo, ["add", "-A"])
        _run_git(repo, ["commit", "-q", "-m", "add fixtures"])
        (repo / "Runtime/Foo.cs").unlink()
        (repo / "docs/guide.md").unlink()
        _run_git(repo, ["add", "-A"])
        _run_git(repo, ["commit", "-q", "-m", "delete fixtures"])
        base = _git_output(repo, ["rev-parse", "HEAD~1"])
        plan = invoke_fast_check_plan(repo, python, base)
        assert_true(len(plan["csharp"]) == 0, "a committed C# deletion must not be a format target")
        assert_true(len(plan["markdown"]) == 0, "a committed Markdown deletion must not be a format target")
        assert_true(plan["packaging"], "a committed Runtime deletion must still plan packaging")
    finally:
        remove_temp_root(repo)


def case_plan_formats_only_the_existing_side_of_a_rename(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "docs/old.md", "guide\n")
        _run_git(repo, ["add", "-A"])
        _run_git(repo, ["commit", "-q", "-m", "add doc"])
        _run_git(repo, ["mv", "docs/old.md", "docs/new.md"])
        plan = invoke_fast_check_plan(repo, python)
        assert_true(
            "docs/new.md" in plan["markdown"],
            f"the new path of a rename must be a format target: {','.join(plan['markdown'])}",
        )
        assert_true(
            "docs/old.md" not in plan["markdown"],
            "the old path of a rename must not be a format target",
        )
    finally:
        remove_temp_root(repo)


# The migrated subject map must select the fast-check test for its own driver
# and fail safe whenever a mapped name is not part of the suite.
def case_plan_selects_the_mapped_self_test_subject(python: str) -> None:
    repo = new_plan_repo()
    try:
        write_fixture_file(repo, "scripts/tests/test_fast_check.py", "# changed\n")
        write_fixture_file(repo, "scripts/fast_check.py", "# changed\n")
        plan = invoke_fast_check_plan(repo, python)
        assert_true(not plan["self_tests"]["all"], "a mapped subject must not select the full suite")
        assert_true(
            ",".join(plan["self_tests"]["names"]) == "test_fast_check.py",
            f"the fast-check subject must select its test file, got: {','.join(plan['self_tests']['names'])}",
        )
    finally:
        remove_temp_root(repo)


def case_plan_pins_the_base_sha_in_the_contract(python: str) -> None:
    repo = new_plan_repo()
    try:
        _run_git(repo, ["commit", "-q", "--allow-empty", "-m", "second"])
        base = _git_output(repo, ["rev-parse", "HEAD~1"])
        plan = invoke_fast_check_plan(repo, python, base)
        assert_true(plan["base_sha"] == base, f"the plan must carry the resolved base, got {plan['base_sha']}")
    finally:
        remove_temp_root(repo)


def case_readers_wait_for_scheduled_formatters() -> None:
    import fast_check

    # A workflow or assembly change can select a reader without selecting
    # either formatter. Exercise both, each alone and neither (#485).
    # The second case only deletes C#: there is no file to format, but the checks of the whole tree run.
    for csharp, csharp_sources in ((("Runtime/A.cs", "Tests/PlayMode/B.cs"), True), ((), True), ((), False)):
        for markdown in (("README.md", "CHANGELOG.md", ".llm/references/RELEASING.md"), ()):
            plan = fast_check.FastCheckPlan(
                repo_root=REPO_ROOT, base_sha="HEAD", csharp=csharp, csharp_sources=csharp_sources, markdown=markdown,
                docs=True, harness=True, packaging=True, assembly_warnings=True, playmode_sources=True,
                release_surface=True, line_endings=True, self_tests_all=True, self_test_names=(),
            )
            quick, _ = fast_check.build_steps(plan)
            cs = {"csharp.format"} if csharp else set()
            md = {"markdown.format"} if markdown else set()
            scheduled = {step.name for step in quick if step.name.endswith(".format")}
            assert_true(scheduled == cs | md, f"expected formatters {cs | md}, got {scheduled}")
            expected = {
                "pack.npm-pack": cs | md,
                "csharp.playmode-sources": cs,
                "assembly.warnings": {"assembly.policy"} | cs,
                "release.secrets": md,
                "docs.links": md,
                "harness.skills-index": md,
            }
            if csharp:
                expected["csharp.format"] = {"csharp.sdk"}
            if csharp_sources:
                expected["csharp.source-checks"] = {"csharp.sdk"} | cs
            if markdown:
                expected["markdown.format"] = set()
                expected["markdown.changelog"] = md
            actual = {step.name: set(step.after) for step in quick if step.name in expected}
            assert_true(actual == expected, f"expected dependencies {expected}, got {actual}")
            checked = "csharp.source-checks" in {step.name for step in quick}
            assert_true(checked == csharp_sources, f"source checks scheduled: {checked}, for C# changes: {csharp_sources}")


# A fast-check step inherits a closed stdin so a tool that reads stdin never
# waits on the caller's open terminal or agent shell (#257).
def case_step_never_waits_on_callers_open_stdin(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="fast-check-stdin-")
    driver = "\n".join(
        [
            "import pathlib, sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import fast_check",
            "step = fast_check.CheckStep('fixture.stdin', 'reads stdin', (sys.executable, '-c', 'import sys; sys.stdin.read()'))",
            f"sys.exit(fast_check.Runner(pathlib.Path({str(temp_root)!r}), (('quick', (step,)),)).run())",
        ]
    )
    write_fixture_file(temp_root, "stdin-driver.py", driver + "\n")
    process = subprocess.Popen(
        [python, str(temp_root / "stdin-driver.py")],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )
    try:
        try:
            process.wait(timeout=20)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
            assert_true(False, "a fast-check step that reads stdin waited on the caller's open stdin")
            return
        output = process.stdout.read() if process.stdout else b""
        assert_exit_code(0, f"the stdin step must pass: {output!r}", process.returncode)
    finally:
        if process.stdin:
            process.stdin.close()
        if process.stdout:
            process.stdout.close()
        remove_temp_root(temp_root)


# A fast-check step whose grandchild holds stdout open must end at its time
# limit, kill the grandchild, and report which step ran too long (#257).
def case_step_stops_a_hung_grandchild_at_its_time_limit(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="fast-check-timeout-")
    pid_path = temp_root / "grandchild.pid"
    grandchild_path = temp_root / "grandchild.py"
    child_path = temp_root / "child.py"
    driver_path = temp_root / "timeout-driver.py"
    write_fixture_file(
        temp_root,
        "grandchild.py",
        "\n".join(
            [
                "import os, pathlib, sys, time",
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')",
                "print('grandchild-started', flush=True)",
                "time.sleep(60)",
            ]
        )
        + "\n",
    )
    write_fixture_file(
        temp_root,
        "child.py",
        "\n".join(
            [
                "import subprocess, sys",
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)",
            ]
        )
        + "\n",
    )
    step_timeout = 3.5 if os.name == "nt" else 1.5
    driver = "\n".join(
        [
            "import math, pathlib, sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import fast_check, process_tree",
            "process_tree.STOP_GRACE_SECONDS = 0.3",
            "plan = fast_check.FastCheckPlan(",
            f"    repo_root=pathlib.Path({str(temp_root)!r}), base_sha='0' * 40, csharp=('Runtime/A.cs',), csharp_sources=True, markdown=('README.md',),",
            "    docs=True, harness=True, packaging=True, assembly_warnings=True, playmode_sources=True,",
            "    release_surface=True, line_endings=True, self_tests_all=True, self_test_names=())",
            "quick, tests = fast_check.build_steps(plan)",
            "bad = [s.name for s in (*quick, *tests) if not (math.isfinite(s.timeout_seconds) and s.timeout_seconds > 0)]",
            "assert not bad, f'steps missing positive finite timeout: {bad}'",
            f"step = fast_check.CheckStep('fixture.hung', 'hung grandchild', (sys.executable, {str(child_path)!r}, {str(grandchild_path)!r}, {str(pid_path)!r}), timeout_seconds={step_timeout!r})",
            f"sys.exit(fast_check.Runner(pathlib.Path({str(temp_root)!r}), (('quick', (step,)),)).run())",
        ]
    )
    write_fixture_file(temp_root, "timeout-driver.py", driver + "\n")
    started = time.monotonic()
    try:
        completed = subprocess.run(
            [python, str(driver_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=25,
        )
        elapsed = time.monotonic() - started
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(1, f"a timed-out fast-check step must fail: {output}", completed.returncode)
        assert_true(elapsed < 20.0, f"the timed-out step waited too long ({elapsed:.2f}s): {output}")
        assert_true(
            "[fast-check] FAIL fixture.hung" in output,
            f"the console must name the timed-out step, got: {output}",
        )
        assert_true(
            f"step fixture.hung timed out after {step_timeout:g}s" in output,
            f"the console must report the timeout limit, got: {output}",
        )
        assert_true(
            "grandchild-started" in output,
            f"the partial output from the hung grandchild must be kept, got: {output}",
        )
        assert_true(pid_path.is_file(), "the grandchild fixture must have started before the timeout")
        grandchild_pid = int(pid_path.read_text(encoding="utf-8").strip())
        assert_true(
            process_tree.wait_for_process_exit(grandchild_pid, timeout_seconds=2.0),
            f"hung grandchild (pid {grandchild_pid}) stayed alive after timeout",
        )
    finally:
        remove_temp_root(temp_root)


def _git_output(repo: Path, arguments: Sequence[str]) -> str:
    completed = subprocess.run(
        ["git", "-C", str(repo), *arguments],
        capture_output=True,
        text=True,
        check=False,
    )
    assert_exit_code(0, f"git {' '.join(arguments)} failed: {completed.stderr}", completed.returncode)
    return (completed.stdout or "").strip()


def main() -> int:
    print("== Fast-check plan self-tests ==")

    # The fast check is typed Python executed through uv locally; the
    # self-tests only need a working interpreter because --plan executes
    # nothing.
    python = find_python()

    run_case("Plan_SplitsGroupsByChangedPath", lambda: case_plan_splits_groups_by_changed_path(python))
    run_case("Plan_BadIndexStopsFastPlanAndCI", lambda: case_bad_index_stops_the_fast_plan_and_ci_verdicts(python))
    run_case("Plan_ExcludesFormatTargetsThroughLinks", lambda: case_plan_excludes_format_targets_through_links(python))
    run_case("Plan_IgnoresDocsOnlyTrees", lambda: case_plan_ignores_docs_only_trees(python))
    run_case(
        "Plan_CoversTheEngineFreeWarningSetting",
        lambda: case_plan_covers_the_engine_free_warning_setting(python),
    )
    run_case(
        "Plan_CoversUntrackedAndWorkingTreeFiles",
        lambda: case_plan_covers_untracked_and_working_tree_files(python),
    )
    run_case("Plan_FallsBackToHeadWhenNoBaseExists", lambda: case_plan_falls_back_to_head_when_no_base_exists(python))
    run_case(
        "Plan_ExcludesWorkingTreeDeletionsFromFormatGroups",
        lambda: case_plan_excludes_working_tree_deletions_from_format_groups(python),
    )
    run_case(
        "Plan_ExcludesCommittedDeletionsFromFormatGroups",
        lambda: case_plan_excludes_committed_deletions_from_format_groups(python),
    )
    run_case(
        "Plan_FormatsOnlyTheExistingSideOfARename",
        lambda: case_plan_formats_only_the_existing_side_of_a_rename(python),
    )
    run_case("Plan_SelectsTheMappedSelfTestSubject", lambda: case_plan_selects_the_mapped_self_test_subject(python))
    run_case("Plan_PinsTheBaseShaInTheContract", lambda: case_plan_pins_the_base_sha_in_the_contract(python))
    run_case(
        "Plan_CoversDocumentationAndSampleChanges",
        lambda: case_plan_covers_documentation_and_sample_changes(python),
    )
    run_case(
        "Plan_SkipsTheDocsGroupForUnrelatedChanges",
        lambda: case_plan_skips_the_docs_group_for_unrelated_changes(python),
    )
    run_case("Step_ReadersWaitForScheduledFormatters", case_readers_wait_for_scheduled_formatters)
    run_case(
        "Step_NeverWaitsOnCallersOpenStdin",
        lambda: case_step_never_waits_on_callers_open_stdin(python),
    )
    run_case(
        "Step_StopsHungGrandchildAtItsTimeLimit",
        lambda: case_step_stops_a_hung_grandchild_at_its_time_limit(python),
    )

    failures = failure_count()
    if failures > 0:
        print(f"fast-check self-tests: {failures} failed")
        return 1
    print("fast-check self-tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
