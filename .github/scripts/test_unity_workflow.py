"""Test DxAudio's actual Unity schedule and required status decision."""

import copy
import os
import subprocess
import sys
import unittest
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts" / "unity"))

import unity_validation  # noqa: E402 - the script folder is on the path only from here.


WORKFLOW = ROOT / ".github" / "workflows" / "unity-tests.yml"
CONCURRENT_STEP = "Run EditMode tests with and without the optional integration"
FLOOR = "2021.3.45f1"
MODERN = "6000.5.2f1"
ARCHIVE_STEP = "Verify standalone player scripts with and without the optional integration"
CAPTURE_STEPS = {
    "Checkout graph capture baseline",
    "Capture graph canvas with batch graphics",
    "Upload graph canvas evidence",
}


def cadence_problems(workflow: dict) -> list[str]:
    problems = []
    if not {"pull_request", "push", "schedule", "workflow_dispatch"} <= set(workflow["on"]):
        problems.append("Unity workflow is missing a validation trigger")
    jobs = workflow["jobs"]
    matrix = jobs["unity-tests"]["strategy"]["matrix"]
    if set(matrix["unity-version"]) != {FLOOR, MODERN}:
        problems.append("Unity matrix must include the floor and normal PR editor")
    excludes = matrix.get("exclude", [])
    expected = f"${{{{ (github.event_name == 'pull_request' || github.event_name == 'push') && '{FLOOR}' || '' }}}}"
    if excludes != [{"unity-version": expected}]:
        problems.append("only PR and push runs may exclude the floor editor")
    for name in ("runner-preflight", "unity-tests"):
        condition = jobs[name]["if"]
        if "dependabot[bot]" not in condition or "github.event.pull_request.head.repo.full_name == github.repository" not in condition:
            problems.append(f"{name} must exclude revision sources without licensed credentials")
    return problems


class UnityWorkflowTests(unittest.TestCase):
    def setUp(self):
        self.workflow = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)

    def test_cadence_and_planted_missing_floor(self):
        self.assertEqual([], cadence_problems(self.workflow))
        changed = copy.deepcopy(self.workflow)
        changed["jobs"]["unity-tests"]["strategy"]["matrix"]["unity-version"].remove(FLOOR)
        self.assertTrue(cadence_problems(changed))

    def test_licensed_job_preserves_its_step_budgets_and_cleanup(self):
        job = self.workflow["jobs"]["unity-tests"]
        budget = int(job["timeout-minutes"])
        steps = {step["name"]: step for step in job["steps"]}
        capture_if = "${{ inputs.capture_graphics && matrix.unity-version == '6000.5.2f1' }}"
        for name in ("Checkout graph capture baseline", "Capture graph canvas with batch graphics"):
            self.assertEqual(steps[name]["if"], capture_if)
        self.assertIn("!inputs.capture_graphics || matrix.unity-version != '6000.5.2f1'", steps[ARCHIVE_STEP]["if"])
        self.assertIn("steps.capture_graphics.outcome", steps["Upload graph canvas evidence"]["if"])
        for excluded in (CAPTURE_STEPS, {ARCHIVE_STEP}):
            minutes = sum(int(step.get("timeout-minutes", budget)) for step in job["steps"] if step["name"] not in excluded)
            self.assertGreater(budget, minutes)

    def test_required_status_uses_real_job_outcomes(self):
        job = self.workflow["jobs"]["unity-ci-success"]
        self.assertEqual("Unity CI Success", job["name"])
        self.assertIn("always()", job["if"])
        self.assertCountEqual(["runner-preflight", "unity-tests"], job["needs"])
        steps = self.workflow["jobs"]["unity-tests"]["steps"]
        cleanup = next(index for index, step in enumerate(steps) if step["name"] == "Return Unity license")
        prior_steps = [step["name"] for step in steps[:cleanup - 1]]
        self.assertIn(ARCHIVE_STEP, prior_steps)
        self.assertIn("Capture graph canvas with batch graphics", prior_steps)
        # The central audit needs the cleanup gate last, so uploads run before the return.
        self.assertIn("Upload graph canvas evidence", prior_steps)
        self.assertEqual("Require confirmed Unity cleanup", steps[-1]["name"])
        late_head = steps[cleanup - 1]
        self.assertEqual("Require current PR head after Unity validation", late_head["name"])
        self.assertEqual("${{ github.event_name == 'pull_request' }}", late_head["if"])
        self.assertIn("/require-current-pr-head@", late_head["uses"])
        self.assertEqual("${{ github.event.pull_request.head.sha }}", late_head["with"]["expected-head-sha"])
        command = next(step["run"] for step in job["steps"] if step["name"] == "Verify Unity CI result shape")
        for preflight, unity, fork, dependabot, expected in (
            ("success", "success", "false", "false", 0),
            ("success", "failure", "false", "false", 1),
            ("failure", "skipped", "false", "false", 1),
            ("success", "skipped", "false", "false", 1),
            ("success", "cancelled", "false", "false", 1),
            ("skipped", "skipped", "true", "false", 0),
            ("skipped", "skipped", "false", "true", 0),
            ("success", "skipped", "true", "false", 1),
        ):
            with self.subTest(preflight=preflight, unity=unity, fork=fork, dependabot=dependabot):
                environment = {
                    **os.environ,
                    "RUNNER_PREFLIGHT_RESULT": preflight,
                    "UNITY_TESTS_RESULT": unity,
                    "FORK_PR": fork,
                    "DEPENDABOT_PR": dependabot,
                }
                result = subprocess.run(["bash", "-e", "-c", command], env=environment)
                self.assertEqual(expected, result.returncode)


class ConcurrentStepTests(unittest.TestCase):
    def setUp(self):
        workflow = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)
        self.steps = workflow["jobs"]["unity-tests"]["steps"]

    def test_both_integration_states_run_in_one_step(self):
        step = next(step for step in self.steps if step["name"] == CONCURRENT_STEP)
        self.assertIn(
            'unity_validation.py concurrent --dxmessaging-version "3.3.0" --with-unity-helpers',
            step["run"],
        )
        # The other Unity steps run the player, import, and capture checks, never EditMode again.
        for other in self.steps:
            for line in other.get("run", "").splitlines():
                if "unity_validation.py run" in line:
                    self.assertTrue(
                        any(flag in line for flag in ("--archive-smoke", "--integration-player-smoke", "--unity-import-archive", "--graph-canvas-capture")),
                        line,
                    )

    def test_the_step_limit_lets_the_command_stop_its_runs(self):
        step = next(step for step in self.steps if step["name"] == CONCURRENT_STEP)
        # Each run is stopped in turn, and a stop can wait twice.
        needed = (
            unity_validation.ACTIVATION_SECONDS
            + unity_validation.CONCURRENT_SECONDS
            + 2 * 2 * unity_validation.STOP_SECONDS
        )
        self.assertGreaterEqual(int(step["timeout-minutes"]) * 60, needed + 30)


if __name__ == "__main__":
    unittest.main()
