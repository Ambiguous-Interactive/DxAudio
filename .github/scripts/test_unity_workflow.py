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
CONCURRENT_STEP = "Run EditMode tests and build the WebGL player"
FLOOR_STEP = "Run EditMode tests with and without the optional integration"
FLOOR = "2021.3.45f1"
MODERN = "6000.5.2f1"
ARCHIVE_STEP = "Verify standalone player scripts with and without the optional integration"
IL2CPP_STEP = "Run the allocation tests in an IL2CPP player"
ANDROID_STEP = "Build an Android ARMv7 IL2CPP player"
CAPTURE_STEPS = {
    "Checkout graph capture baseline",
    "Capture graph canvas with batch graphics",
    "Upload graph canvas evidence",
}


def terms(condition: str) -> set[str]:
    """Split an expression at its top-level ANDs, as the central audit does. A top-level OR makes it one term."""
    text = " ".join(condition.split()).removeprefix("${{").removesuffix("}}").strip()
    found, depth, start = set(), 0, 0
    for index, char in enumerate(text):
        depth += {"(": 1, ")": -1}.get(char, 0)
        if depth == 0 and text.startswith("||", index):
            return {text}
        if depth == 0 and text.startswith("&&", index):
            found.add(text[start:index].strip())
            start = index + 2
    found.add(text[start:].strip())
    return found


def editor(job: dict) -> tuple[str, str]:
    gate = next(step["with"] for step in job["steps"] if step["name"] == "Require manually installed Unity editor")
    return gate["unity-version"], gate["provisioning-profile"]


def cadence_problems(workflow: dict) -> list[str]:
    problems = []
    if not {"pull_request", "push", "schedule", "workflow_dispatch"} <= set(workflow["on"]):
        problems.append("Unity workflow is missing a validation trigger")
    jobs = workflow["jobs"]
    licensed = [name for name, job in jobs.items() if "self-hosted" in job.get("runs-on", [])]
    if sorted(licensed) != ["unity-floor-tests", "unity-tests"]:
        problems.append(f"only the PR job and the floor job may hold a licensed seat: {licensed}")
        return problems
    # The gate checks only the editor: a missing Web module must fail the optional WebGL build, not the required job.
    if "strategy" in jobs["unity-tests"] or editor(jobs["unity-tests"]) != (MODERN, "EditorOnly"):
        problems.append("one non-matrix job must validate the normal PR editor, and only the editor")
    if editor(jobs["unity-floor-tests"]) != (FLOOR, "EditorOnly"):
        problems.append("the floor job must validate the oldest supported editor")
    # The floor runs only on the schedule and a manual dispatch.
    floor_guard = terms(jobs["unity-floor-tests"]["if"])
    for event in ("pull_request", "pull_request_target", "merge_group", "push"):
        if f"github.event_name != '{event}'" not in floor_guard:
            problems.append(f"the floor job must not run for {event}")
    for name in ("runner-preflight", "unity-tests", "unity-floor-tests"):
        condition = jobs[name]["if"]
        if "dependabot[bot]" not in condition or "github.event.pull_request.head.repo.full_name == github.repository" not in condition:
            problems.append(f"{name} must exclude revision sources without licensed credentials")
    return problems


def run_script(command: str, **results: str) -> int:
    return subprocess.run(["bash", "-e", "-c", command], env={**os.environ, **results}).returncode


class EnrollmentWorkflowTests(unittest.TestCase):
    def test_workflows_avoid_aliases_the_organization_audit_cannot_read(self):
        for path in WORKFLOW.parent.iterdir():
            if path.suffix in (".yml", ".yaml"):
                with self.subTest(workflow=path.name):
                    events = yaml.parse(path.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)
                    self.assertEqual([], [event.anchor for event in events if isinstance(event, yaml.AliasEvent)])

    def test_manual_build_and_publish_cover_the_same_paths(self):
        source = WORKFLOW.with_name("pages.yml").read_text(encoding="utf-8")
        triggers = yaml.load(source, Loader=yaml.BaseLoader)["on"]
        paths = triggers["pull_request"]["paths"]
        self.assertTrue(paths)
        self.assertEqual(paths, triggers["push"]["paths"])


class UnityWorkflowTests(unittest.TestCase):
    def setUp(self):
        self.workflow = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)

    def test_cadence_and_planted_cadence_faults(self):
        self.assertEqual([], cadence_problems(self.workflow))
        for change in (
            lambda jobs: jobs.pop("unity-floor-tests"),
            lambda jobs: jobs["unity-tests"].update(strategy={"matrix": {"unity-version": [FLOOR, MODERN]}}),
            lambda jobs: jobs["unity-floor-tests"].update({"if": jobs["unity-floor-tests"]["if"].replace("github.event_name != 'push'", "true")}),
            lambda jobs: jobs["webgl-drive"].update({"runs-on": ["self-hosted", "Windows"]}),
            lambda jobs: jobs["unity-tests"]["steps"][1]["with"].update({"provisioning-profile": "WebGL"}),
        ):
            changed = copy.deepcopy(self.workflow)
            change(changed["jobs"])
            self.assertTrue(cadence_problems(changed))

    def test_licensed_jobs_preserve_their_step_budgets_and_cleanup(self):
        job = self.workflow["jobs"]["unity-tests"]
        steps = {step["name"]: step for step in job["steps"]}
        for name in ("Checkout graph capture baseline", "Capture graph canvas with batch graphics"):
            self.assertEqual(steps[name]["if"], "${{ inputs.capture_graphics }}")
        self.assertIn("!inputs.capture_graphics", steps[ARCHIVE_STEP]["if"])
        self.assertIn("steps.capture_graphics.outcome", steps["Upload graph canvas evidence"]["if"])
        for name, excluded_sets in (("unity-tests", (CAPTURE_STEPS, {ARCHIVE_STEP})), ("unity-floor-tests", (set(),))):
            job = self.workflow["jobs"][name]
            budget = int(job["timeout-minutes"])
            for excluded in excluded_sets:
                minutes = sum(int(step.get("timeout-minutes", budget)) for step in job["steps"] if step["name"] not in excluded)
                self.assertGreater(budget, minutes, name)
            self.assertEqual("Require confirmed Unity cleanup", job["steps"][-1]["name"], name)

    def test_classifier_can_reuse_a_verified_merge_with_read_only_access(self):
        classifier = self.workflow["jobs"]["change-classifier"]
        inputs = next(step["with"] for step in classifier["steps"] if step.get("id") == "classify")
        self.assertEqual("true", inputs.get("incremental-validation"))
        self.assertEqual("${{ github.token }}", inputs.get("github-token"))
        permissions = classifier.get("permissions", self.workflow["permissions"])
        self.assertEqual({"actions": "read", "contents": "read", "pull-requests": "read"}, permissions)

    def test_required_status_uses_real_job_outcomes(self):
        job = self.workflow["jobs"]["unity-ci-success"]
        self.assertEqual("Unity CI Success", job["name"])
        self.assertIn("always()", job["if"])
        self.assertCountEqual(["static-validation", "change-classifier", "runner-preflight", "unity-tests", "unity-cleanup"], job["needs"])
        steps = self.workflow["jobs"]["unity-tests"]["steps"]
        cleanup = next(index for index, step in enumerate(steps) if step["name"] == "Return Unity license")
        prior_steps = [step["name"] for step in steps[:cleanup - 1]]
        self.assertIn(ARCHIVE_STEP, prior_steps)
        self.assertIn(IL2CPP_STEP, prior_steps)
        self.assertIn("Capture graph canvas with batch graphics", prior_steps)
        # The central audit needs the cleanup gate last, so uploads run before the return.
        self.assertIn("Upload graph canvas evidence", prior_steps)
        self.assertEqual("Require confirmed Unity cleanup", steps[-1]["name"])
        late_head = steps[cleanup - 1]
        self.assertEqual("Require current PR head after Unity validation", late_head["name"])
        self.assertEqual("${{ github.event_name == 'pull_request' }}", late_head["if"])
        self.assertIn("/require-current-pr-head@", late_head["uses"])
        self.assertEqual("${{ github.event.pull_request.head.sha }}", late_head["with"]["expected-head-sha"])
        jobs = self.workflow["jobs"]
        classifier = jobs["change-classifier"]
        self.assertEqual("ubuntu-latest", classifier["runs-on"])
        self.assertEqual("${{ steps.classify.outputs.unity-required }}", classifier["outputs"]["unity-required"])
        classify = next(step for step in classifier["steps"] if step.get("id") == "classify")
        self.assertIn("/classify-unity-changes@", classify["uses"])
        self.assertEqual({"docs/**"}, set(classify["with"]["independent-paths"].splitlines()))
        licensed = jobs["unity-tests"]
        self.assertIn("change-classifier", licensed["needs"])
        self.assertIn("needs.change-classifier.outputs.unity-required == 'true'", terms(licensed["if"]))
        fallback = jobs["unity-cleanup"]
        self.assertEqual("ubuntu-latest", fallback["runs-on"])
        self.assertLessEqual({"always()", "needs.unity-tests.result != 'skipped'"}, terms(fallback["if"]))
        release, = fallback["steps"]
        self.assertEqual("always()", release["if"])
        self.assertIn("/release-build-lock@", release["uses"])
        acquire = next(step for step in steps if step.get("id") == "acquire_lock")
        suffix = acquire["with"]["holder-id-suffix"]
        self.assertEqual(release["with"]["holder-id-suffix"], suffix)
        self.assertEqual(release["with"]["holder-id"], "${{ github.repository }}:${{ github.run_id }}:unity-tests:" + suffix)
        self.assertEqual("${{ steps." + release["id"] + ".outputs.cleanup-result }}", fallback["outputs"]["cleanup-result"])
        gate, = job["steps"]
        self.assertIn("/require-unity-validation@", gate["uses"])
        for key, source in (
            ("static-validation-result", "static-validation"),
            ("classifier-result", "change-classifier"),
            ("preflight-result", "runner-preflight"),
            ("unity-result", "unity-tests"),
            ("fallback-result", "unity-cleanup"),
        ):
            self.assertEqual("${{ needs." + source + ".result }}", gate["with"][key])
        self.assertEqual("${{ needs.change-classifier.outputs.unity-required }}", gate["with"]["unity-required"])
        self.assertEqual("${{ needs.unity-cleanup.outputs.cleanup-result }}", gate["with"]["fallback-cleanup-result"])
        self.assertEqual(terms(jobs["runner-preflight"]["if"]), terms(gate["with"]["trusted-revision"]))


class ConcurrentStepTests(unittest.TestCase):
    def setUp(self):
        self.jobs = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)["jobs"]
        self.steps = self.jobs["unity-tests"]["steps"]

    def test_both_integration_states_run_in_one_step(self):
        step = next(step for step in self.steps if step["name"] == CONCURRENT_STEP)
        self.assertEqual(
            'uv run --no-project scripts/unity/unity_validation.py concurrent --dxmessaging-version "3.3.0" --with-unity-helpers --webgl-build',
            step["run"],
        )
        floor = next(step for step in self.jobs["unity-floor-tests"]["steps"] if step["name"] == FLOOR_STEP)
        self.assertEqual(step["run"].removesuffix(" --webgl-build"), floor["run"])
        # The other Unity steps run the player, import, and capture checks, never EditMode again.
        for other in [*self.steps, *self.jobs["unity-floor-tests"]["steps"]]:
            for line in other.get("run", "").splitlines():
                if "unity_validation.py run" in line:
                    self.assertTrue(
                        any(
                            flag in line
                            for flag in ("--archive-smoke", "--integration-player-smoke", "--unity-import-archive", "--graph-canvas-capture", "--il2cpp-allocations", "--android-build")
                        ),
                        line,
                    )

    def test_the_step_limit_lets_the_command_stop_its_runs(self):
        # Each run is stopped in turn, and a stop can wait twice.
        for job, name, runs in (("unity-tests", CONCURRENT_STEP, 3), ("unity-floor-tests", FLOOR_STEP, 2)):
            step = next(step for step in self.jobs[job]["steps"] if step["name"] == name)
            needed = (
                unity_validation.ACTIVATION_SECONDS
                + unity_validation.CONCURRENT_SECONDS
                + runs * 2 * unity_validation.STOP_SECONDS
            )
            self.assertGreaterEqual(int(step["timeout-minutes"]) * 60, needed + 30, job)


class OtherLaneTests(unittest.TestCase):
    def setUp(self):
        self.jobs = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)["jobs"]

    def test_the_floor_aggregate_accepts_a_skip_only_when_the_lane_is_not_selected(self):
        job = self.jobs["unity-floor-success"]
        self.assertIn("always()", job["if"])
        self.assertCountEqual(["runner-preflight", "unity-floor-tests"], job["needs"])
        step = job["steps"][0]
        # The selection is exactly the terms that keep the lane off pull requests and pushes.
        guard = {term for term in terms(self.jobs["unity-floor-tests"]["if"]) if "dependabot" not in term}
        self.assertEqual(guard, terms(step["env"]["LANE_SELECTED"]))
        for preflight, floor, selected, fork, expected in (
            ("success", "success", "true", "false", 0),
            ("success", "failure", "true", "false", 1),
            ("success", "skipped", "true", "false", 1),
            ("success", "skipped", "false", "false", 0),
            ("success", "success", "false", "false", 1),
            ("failure", "skipped", "false", "false", 1),
            ("skipped", "skipped", "false", "true", 0),
            ("success", "skipped", "", "false", 1),
        ):
            with self.subTest(preflight=preflight, floor=floor, selected=selected, fork=fork):
                results = {
                    "RUNNER_PREFLIGHT_RESULT": preflight,
                    "UNITY_TESTS_RESULT": floor,
                    "LANE_SELECTED": selected,
                    "FORK_PR": fork,
                    "DEPENDABOT_PR": "false",
                }
                self.assertEqual(expected, run_script(step["run"], **results))

    def test_the_il2cpp_allocation_lane_runs_nightly_and_on_a_dispatch(self):
        dispatch = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)["on"]["workflow_dispatch"]
        self.assertEqual({"type": "boolean", "default": "false"}, {key: dispatch["inputs"]["il2cpp_player"][key] for key in ("type", "default")})
        steps = self.jobs["unity-tests"]["steps"]
        names = [step["name"] for step in steps]
        step = steps[names.index(IL2CPP_STEP)]
        # The nightly run and an explicit request pay its licensed time; a pull request or a push does not (#259).
        self.assertEqual("${{ github.event_name == 'schedule' || inputs.il2cpp_player }}", step["if"])
        self.assertEqual("uv run --no-project scripts/unity/unity_validation.py run --il2cpp-allocations --label il2cpp", step["run"])
        self.assertLess(names.index("Require acquired Unity lock"), names.index(IL2CPP_STEP))
        self.assertLess(names.index(IL2CPP_STEP), names.index("Return Unity license"))
        self.assertEqual(MODERN, step["env"]["UNITY_VERSION"])
        # The command stops the editor and then the player, and prints their errors, before the step limit ends the job.
        needed = unity_validation.IL2CPP_BUILD.seconds + unity_validation.ALLOCATION_RUN_SECONDS + 4 * unity_validation.STOP_SECONDS + 60
        self.assertGreaterEqual(int(step["timeout-minutes"]) * 60, needed)

    def test_the_android_build_runs_only_on_a_dispatch_that_asks_for_it(self):
        dispatch = yaml.load(WORKFLOW.read_text(encoding="utf-8"), Loader=yaml.BaseLoader)["on"]["workflow_dispatch"]
        self.assertEqual({"type": "boolean", "default": "false"}, {key: dispatch["inputs"]["android_player"][key] for key in ("type", "default")})
        steps = self.jobs["unity-tests"]["steps"]
        names = [step["name"] for step in steps]
        step = steps[names.index(ANDROID_STEP)]
        # No schedule, pull request, or push pays its licensed time (#259); a dispatch asks for it.
        self.assertEqual("${{ inputs.android_player }}", step["if"])
        self.assertEqual("uv run --no-project scripts/unity/unity_validation.py run --android-build --label android", step["run"])
        self.assertLess(names.index("Require acquired Unity lock"), names.index(ANDROID_STEP))
        self.assertLess(names.index(ANDROID_STEP), names.index("Return Unity license"))
        self.assertEqual(MODERN, step["env"]["UNITY_VERSION"])
        # The command stops the editor and prints its build errors before the step limit ends the job.
        needed = unity_validation.ANDROID_BUILD.seconds + 2 * unity_validation.STOP_SECONDS + 60
        self.assertGreaterEqual(int(step["timeout-minutes"]) * 60, needed)

    def test_the_drive_uploads_only_the_report_even_on_failure(self):
        steps = self.jobs["webgl-drive"]["steps"]
        upload = next(step for step in steps if step["name"] == "Upload the drive report")
        report = "${{ runner.temp }}/webgl-drive/webgl-drive-report.json"
        self.assertEqual(report, upload["with"]["path"])
        self.assertEqual("warn", upload["with"]["if-no-files-found"])
        self.assertEqual({"always()", "steps.drive.outcome != ''", "steps.drive.outcome != 'skipped'"}, terms(upload["if"]))
        tail = next(step for step in steps if step["name"] == "Report the drive log tail")
        self.assertIn(report, tail["run"])

    def test_the_webgl_lane_drives_the_build_of_the_licensed_job(self):
        steps = self.jobs["unity-tests"]["steps"]
        names = [step["name"] for step in steps]
        upload = steps[names.index("Upload the WebGL build")]
        # An upload error must not turn the required check red; the drive then fails the optional lane.
        self.assertEqual("true", upload["continue-on-error"])
        self.assertLess(names.index(CONCURRENT_STEP), names.index("Upload the WebGL build"))
        self.assertLess(names.index("Upload the WebGL build"), names.index("Return Unity license"))
        self.assertEqual("${{ !cancelled() && steps.run_unity.outputs.webgl == 'success' }}", upload["if"])
        label = unity_validation.run_name(MODERN, "webgl")
        self.assertEqual(f"${{{{ runner.temp }}}}/dxaudio-results-{label}/webgl-build", upload["with"]["path"])
        self.assertEqual("${{ steps.run_unity.outputs.webgl }}", self.jobs["unity-tests"]["outputs"]["webgl"])
        drive = self.jobs["webgl-drive"]
        self.assertEqual("unity-tests", drive["needs"])
        # A good build is driven even when an EditMode run failed.
        self.assertLessEqual({"!cancelled()", "needs.unity-tests.outputs.webgl == 'success'"}, terms(drive["if"]))
        download = next(step for step in drive["steps"] if step["name"] == "Download the WebGL build")
        self.assertEqual(upload["with"]["name"], download["with"]["name"])
        aggregate = self.jobs["webgl-ci-success"]
        self.assertCountEqual(["change-classifier", "runner-preflight", "unity-tests", "webgl-drive"], aggregate["needs"])
        command = aggregate["steps"][0]["run"]
        # An EditMode failure leaves this lane green; a missing build output (the step never ran) does not.
        for unity, build, drive_result, fork, expected in (
            ("success", "success", "success", "false", 0),
            ("failure", "success", "success", "false", 0),
            ("success", "failure", "skipped", "false", 1),
            ("failure", "", "skipped", "false", 1),
            ("success", "success", "failure", "false", 1),
            ("skipped", "", "skipped", "true", 0),
            ("success", "success", "success", "true", 1),
        ):
            with self.subTest(unity=unity, build=build, drive=drive_result, fork=fork):
                results = {
                    "RUNNER_PREFLIGHT_RESULT": "skipped" if fork == "true" else "success",
                    "UNITY_TESTS_RESULT": unity,
                    "CLASSIFIER_RESULT": "success",
                    "UNITY_REQUIRED": "true",
                    "WEBGL_BUILD_RESULT": build,
                    "WEBGL_DRIVE_RESULT": drive_result,
                    "FORK_PR": fork,
                    "DEPENDABOT_PR": "false",
                }
                self.assertEqual(expected, run_script(command, **results))

    def test_webgl_skips_only_after_a_successful_negative_classification(self):
        step = self.jobs["webgl-ci-success"]["steps"][0]
        self.assertEqual("${{ needs.change-classifier.outputs.unity-required }}", step["env"]["UNITY_REQUIRED"])
        self.assertEqual("${{ needs.change-classifier.result }}", step["env"]["CLASSIFIER_RESULT"])
        values = {
            "FORK_PR": "false",
            "DEPENDABOT_PR": "false",
            "RUNNER_PREFLIGHT_RESULT": "success",
            "CLASSIFIER_RESULT": "success",
            "UNITY_REQUIRED": "false",
            "UNITY_TESTS_RESULT": "skipped",
            "WEBGL_BUILD_RESULT": "",
            "WEBGL_DRIVE_RESULT": "skipped",
        }
        self.assertEqual(0, run_script(step["run"], **values))
        for key, value in (
            ("CLASSIFIER_RESULT", "failure"),
            ("RUNNER_PREFLIGHT_RESULT", "failure"),
            ("UNITY_REQUIRED", ""),
            ("UNITY_REQUIRED", "true"),
            ("UNITY_TESTS_RESULT", "cancelled"),
            ("WEBGL_BUILD_RESULT", "failure"),
            ("WEBGL_DRIVE_RESULT", "success"),
        ):
            with self.subTest(key=key):
                self.assertNotEqual(0, run_script(step["run"], **{**values, key: value}))


if __name__ == "__main__":
    unittest.main()
