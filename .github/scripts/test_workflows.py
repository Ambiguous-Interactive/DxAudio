"""Test the workflow lint that CI and the gate share, and the shell that ci.yml steps run in."""

from __future__ import annotations

import os
import re
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CI = ROOT / ".github" / "workflows" / "ci.yml"

# The shape that failed CI on #255: the runner comes from a matrix, so actionlint reads PowerShell as bash.
PLANTED = """name: Planted
on: push
permissions:
  contents: read
jobs:
  lint:
    runs-on: ${{ matrix.os }}
    strategy:
      matrix:
        os: [ubuntu-latest, windows-latest]
    steps:
      - run: |
          $ErrorActionPreference = 'Stop'
          echo $GITHUB_SHA
"""

# actionlint runs pyflakes on a `shell: python` step only when pyflakes is on PATH.
PYTHON_STEP = """name: Python step
on: push
permissions:
  contents: read
jobs:
  lint:
    runs-on: ubuntu-latest
    steps:
      - shell: python
        run: print(undefined_name)
"""

# Python 3.14 accepts an unparenthesized list of exceptions. CI uses the 3.12 grammar.
NEWER_SYNTAX = PYTHON_STEP.replace(
    "print(undefined_name)",
    """|
          try:
              int('a')
          except ValueError, TypeError:
              pass""",
)

CLEAN = """name: Clean
on: push
permissions:
  contents: read
jobs:
  lint:
    runs-on: ubuntu-latest
    steps:
      - run: echo "$GITHUB_SHA"
"""


def lint(workflow: str) -> tuple[int, str]:
    """Run `npm run lint:workflows` on one workflow file, and return its exit code and output.

    actionlint finds shellcheck and pyflakes on PATH, and a runner image has its own shellcheck. Silent stubs of both
    go first on PATH here, and `uv run` puts the locked tools ahead of them, so only the locked tools can report.
    """
    npm = shutil.which("npm")
    assert npm is not None, "npm must be on PATH"
    with tempfile.TemporaryDirectory() as folder:
        stubs = Path(folder) / "stubs"
        stubs.mkdir()
        for name, report in (("shellcheck", "[]"), ("pyflakes", "")):
            (stubs / name).write_text(f"#!/bin/sh\nprintf '%s' '{report}'\n", encoding="utf-8")
            (stubs / name).chmod(0o755)
        path = Path(folder) / "workflow.yml"
        path.write_text(workflow, encoding="utf-8")
        completed = subprocess.run(
            [npm, "run", "--silent", "lint:workflows", "--", str(path)],
            cwd=ROOT,
            env={**os.environ, "PATH": f"{stubs}{os.pathsep}{os.environ['PATH']}"},
            stdin=subprocess.DEVNULL,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
    return completed.returncode, completed.stdout + completed.stderr


class WorkflowLintTests(unittest.TestCase):
    def test_a_bash_problem_fails_the_workflow_lint(self) -> None:
        exit_code, output = lint(PLANTED)
        assert exit_code == 1, output
        assert "SC2283" in output, output
        assert "[shellcheck]" in output, output

    def test_a_python_problem_fails_the_workflow_lint(self) -> None:
        exit_code, output = lint(PYTHON_STEP)
        assert exit_code == 1, output
        assert "undefined name" in output, output
        assert "[pyflakes]" in output, output

    def test_a_clean_workflow_passes_the_workflow_lint(self) -> None:
        exit_code, output = lint(CLEAN)
        assert exit_code == 0, output

    def test_pyflakes_uses_the_ci_grammar(self) -> None:
        exit_code, output = lint(NEWER_SYNTAX)
        assert exit_code == 1, output
        assert "[pyflakes]" in output, output
        assert "parenthesized" in output, output
        supported = NEWER_SYNTAX.replace("ValueError, TypeError", "(ValueError, TypeError)")
        exit_code, output = lint(supported)
        assert exit_code == 0, output

    def test_ci_runs_the_shared_workflow_lint(self) -> None:
        workflow = CI.read_text(encoding="utf-8")
        assert re.search(r"\n        run: npm run lint:workflows\n", workflow) is not None
        assert "raven-actions/actionlint" not in workflow


class CiShellTests(unittest.TestCase):
    def test_every_ci_step_fails_on_a_failed_command_anywhere_in_a_pipe(self) -> None:
        # Only a named bash adds pipefail, and any other shell key (a job default or a step, in block or flow style)
        # would override it. A comment line holds no key.
        workflow = CI.read_text(encoding="utf-8")
        assert re.search(r"(?m)^defaults:\n  run:\n    shell: bash\n", workflow) is not None
        keys = [line for line in workflow.splitlines() if not line.lstrip().startswith("#")]
        shells = re.findall(r"\bshell\s*:", "\n".join(keys))
        assert len(shells) == 1, f"ci.yml sets a shell {len(shells)} times"


if __name__ == "__main__":
    unittest.main()
