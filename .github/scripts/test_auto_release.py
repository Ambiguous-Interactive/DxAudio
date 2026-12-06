"""Regression tests for version decisions and release artifacts."""

# Keep these tests runnable with the standard library on release runners.
# ruff: noqa: PT027

import io
import json
import re
import tarfile
import tempfile
import unittest
from contextlib import redirect_stdout
from datetime import UTC, date, datetime, timedelta
from email.message import Message
from pathlib import Path
from unittest.mock import patch
from urllib.error import HTTPError, URLError

import auto_release
import release_assets
from auto_release import (
    NPM_LISTING_GRACE,
    WORKFLOWS,
    WorkflowRun,
    candidate_head,
    candidates,
    classify,
    dispatch,
    plan,
    prepare,
    promote,
    release_edits,
    required_statuses,
    rotate,
)
from package_check import ROOT
from release_assets import (
    NPM_LISTING_WAIT,
    NPM_PENDING,
    build_unitypackage,
    github_release,
    npm_integrity,
    publish_npm,
    read_member,
)


class ReleaseDecisionTests(unittest.TestCase):
    def test_release_policy(self) -> None:
        for current, notes, expected in (
            ("0.3.0", "", None),
            ("0.3.0", "### Fixed\n\n- Fix a bug.\n", "0.3.1"),
            ("0.3.0", "### Fixed\n\n- Fix a bug.\n\n### Added\n\n- Add a feature.\n", "0.4.0"),
            ("0.3.0", "### Changed\n\n- **Breaking:** Rename an API.\n", "0.4.0"),
            ("1.7.2", "### Removed\n\n- Remove an API.\n", "2.0.0"),
            ("1.7.2", "### Deprecated\n\n- Deprecate an API.\n", "1.8.0"),
        ):
            with self.subTest(current=current, notes=notes):
                assert expected == classify(current, notes)[0]

    def test_unknown_sections_and_prerelease_baselines_fail(self) -> None:
        for current, notes in (
            ("1.0.0", "### Misc\n- Change something."),
            ("1.0.0-rc.1", "### Fixed\n- Fix a bug."),
        ):
            with self.subTest(current=current, notes=notes), self.assertRaises(ValueError):
                classify(current, notes)

    def test_package_changes_without_notes_skip_the_release(self) -> None:
        # Tests and refactors ship without notes, so they must not fail reconciliation (#289).
        changelog = "# Changelog\n\n## [Unreleased]\n\n## [0.6.0] - 2026-12-06\n"
        files = "Editor/DspAssetBaker.cs\nTests/Editor/Core/SfxSelectionTests.cs"
        for changed, expected in (
            (
                files,
                f"No release notes. The next release with notes ships these changes since v0.6.0:\n{files}\n",
            ),
            ("", "No release notes\n"),
        ):
            output = io.StringIO()
            with (
                self.subTest(changed=changed),
                patch("auto_release.git", side_effect=[changelog, changed]) as git,
                redirect_stdout(output),
            ):
                assert plan("base", "0.6.0", date(2026, 12, 6)) is None
                assert git.call_args_list[1].args[:4] == (
                    "diff",
                    "--name-only",
                    "v0.6.0^{commit}",
                    "base",
                )
                assert output.getvalue() == expected

    def test_rotate_keeps_notes_and_history(self) -> None:
        source = "# Changelog\n\n## [Unreleased]\n\n### Added\n\n- Add a feature.\n\n## [0.3.0] - 2026-11-15\n"
        result = rotate(source, "0.4.0", date(2026, 11, 22))
        assert "## [Unreleased]\n\n## [0.4.0] - 2026-11-22\n\n### Added" in result
        assert result.endswith("## [0.3.0] - 2026-11-15\n")

    def test_release_edits_bump_every_public_pin(self) -> None:
        pins = {
            "README.md": 2,
            "Documentation~/install.md": 2,
            "docs/images/brand/dxaudio-banner.svg": 1,
            "docs/images/brand/dxaudio-banner-light.svg": 1,
        }
        paths = ("package.json", ".llm/context.md", *pins)
        base = {path: (ROOT / path).read_text(encoding="utf-8") for path in paths}
        version = json.loads(base["package.json"])["version"]
        candidate = "99.1.2"

        def show(command: str, ref: str) -> str:
            assert command == "show"
            return base[ref.removeprefix("base:")].strip()

        with patch("auto_release.git", side_effect=show):
            edits = release_edits("base", version, candidate, "new notes\n")

        for path, count in pins.items():
            with self.subTest(path=path):
                assert edits[path].count(candidate) == count
                assert edits[path].replace(candidate, version) == base[path]


class PromotionTests(unittest.TestCase):
    repository = "Ambiguous-Interactive/DxAudio"
    sha = "a" * 40
    base = "b" * 40
    branch = f"release-verify/v0.4.0-{base}"

    def run_data(self, conclusion: str | None, status: str = "completed") -> WorkflowRun:
        return {
            "id": 17,
            "status": status,
            "conclusion": conclusion,
            "event": "workflow_dispatch",
            "head_sha": self.sha,
            "head_branch": self.branch,
            "head_repository": {"full_name": self.repository},
            "html_url": "https://example.com/run",
            "updated_at": "2026-12-06T12:00:00Z",
        }

    def api_response(self, path: str, **_kwargs: object) -> object:
        if path.startswith("actions/runs/"):
            return [
                {
                    "jobs": [
                        {
                            "name": context,
                            "head_sha": self.sha,
                            "conclusion": "success",
                            "html_url": "https://example.com/gate",
                        }
                        for context in ("Build and package safety", "Unity CI Success")
                    ]
                }
            ]
        if path.startswith("pulls?"):
            return []
        if path == "pulls":
            return {"html_url": "https://example.com/pull"}
        return {"workflow_runs": []}

    def test_dispatch_accepts_a_response_without_a_run_url(self) -> None:
        with (
            patch("auto_release.api", return_value=None) as api,
            patch("auto_release.summary") as summary,
        ):
            dispatch("ci.yml", self.branch)
        api.assert_called_once_with(
            "actions/workflows/ci.yml/dispatches", method="POST", body={"ref": self.branch}
        )
        summary.assert_called_once_with(f"Dispatched ci.yml on {self.branch}.")

    def test_reconciliation_uses_only_an_existing_candidate(self) -> None:
        for existing in (None, self.sha):
            with (
                self.subTest(candidate=existing),
                patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
                patch("auto_release.release_edits", return_value={}),
                patch("auto_release.ref_sha", side_effect=[None, existing]),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.candidates", return_value={}),
                patch("auto_release.git") as git,
                patch("auto_release.summary"),
                patch("auto_release.promote") as promote,
            ):
                prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
            git.assert_not_called()
            if existing:
                promote.assert_called_once_with(
                    self.branch, existing, retry=False, dispatch_missing=True
                )
            else:
                promote.assert_not_called()

    def test_reconciliation_fails_while_an_older_candidate_is_unpublished(self) -> None:
        stale = f"release-verify/v0.4.0-{'c' * 40}"
        shipped = f"release-verify/v0.3.0-{'d' * 40}"
        for others, fails in (
            ({}, False),
            ({shipped: "0.3.0"}, False),
            ({stale: "0.4.0", shipped: "0.3.0"}, True),
        ):
            with (
                self.subTest(others=others),
                patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
                patch("auto_release.release_edits", return_value={}),
                patch("auto_release.ref_sha", return_value=None),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.candidates", return_value=others),
                patch("auto_release.api") as api,
                patch("auto_release.git") as git,
                patch("auto_release.summary") as summary,
                patch("auto_release.promote") as promote,
            ):
                if fails:
                    with self.assertRaisesRegex(ValueError, rf"behind main: {stale}\. .*prepare"):
                        prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
                else:
                    prepare(self.base, "0.3.0", preview=False, create=False, retry=False)
                    summary.assert_called_with(
                        "No release candidate is pending for the current main commit."
                    )
            api.assert_not_called()
            git.assert_not_called()
            promote.assert_not_called()

    def test_candidates_lists_only_release_candidate_branches(self) -> None:
        refs = [
            {"ref": f"refs/heads/{name}", "object": {"sha": self.sha}}
            for name in (self.branch, "release-verify/notes", f"release-verify/v1.2-{self.base}")
        ]
        with patch("auto_release.api", return_value=refs) as api:
            assert candidates() == {self.branch: "0.4.0"}
        api.assert_called_once_with("git/matching-refs/heads/release-verify/")

    def test_prepare_deletes_the_candidates_it_replaces(self) -> None:
        stale = f"release-verify/v0.4.0-{'c' * 40}"
        shipped = f"release-verify/v0.3.0-{'d' * 40}"
        calls: list[str] = []

        def api(path: str, **_kwargs: object) -> None:
            calls.append(path)

        def git(*_args: str) -> str:
            calls.append("git")
            return self.sha

        with (
            patch("auto_release.plan", return_value=("0.4.0", "Minor bump", "notes")),
            patch("auto_release.release_edits", return_value={}),
            patch("auto_release.ref_sha", return_value=None),
            patch("auto_release.registry", return_value=None),
            patch(
                "auto_release.candidates",
                return_value={stale: "0.4.0", self.branch: "0.4.0", shipped: "0.3.0"},
            ),
            patch("auto_release.api", side_effect=api),
            patch("auto_release.git", side_effect=git),
            patch("auto_release.summary"),
            patch("auto_release.promote") as promote,
        ):
            prepare(self.base, "0.3.0", preview=False, create=True)
        deleted = [f"git/refs/heads/{name}" for name in (stale, shipped)]
        assert calls == ["git", "git", "git", *deleted]
        promote.assert_called_once_with(self.branch, self.sha, retry=True, dispatch_missing=True)

    def test_a_merged_pull_request_stands_in_for_its_deleted_branch(self) -> None:
        unmerged = {"html_url": "u", "merged_at": None, "head": {"sha": self.base}}
        merged = {"html_url": "m", "merged_at": "2026-12-06T12:00:00Z", "head": {"sha": self.sha}}
        for branch_sha, pulls, expected in (
            (self.sha, None, self.sha),
            (None, [unmerged, merged], self.sha),
            (None, [unmerged], None),
            (None, [], None),
        ):
            with (
                self.subTest(branch=branch_sha, pulls=pulls),
                patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
                patch("auto_release.ref_sha", return_value=branch_sha),
                patch("auto_release.api", return_value=pulls) as api,
            ):
                assert candidate_head(self.branch) == expected
            if pulls is None:
                api.assert_not_called()
            else:
                api.assert_called_once_with(
                    "pulls?head=Ambiguous-Interactive%3A"
                    + self.branch.replace("/", "%2F")
                    + "&base=main&state=closed"
                )

    def test_resume_finishes_a_release_after_github_deletes_its_branch(self) -> None:
        def git(*args: str) -> str:
            return {"origin/main": self.sha, f"{self.sha}^": self.base}.get(args[-1], self.sha)

        for merged_at in ("2026-12-06T12:00:00Z", None):
            pull = {"html_url": "p", "merged_at": merged_at, "head": {"sha": self.sha}}

            def api(path: str, pull: object = pull, **_kwargs: object) -> object:
                return [pull] if path.startswith("pulls?") else None

            with (
                self.subTest(merged=bool(merged_at)),
                patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
                patch("sys.argv", ["auto_release.py", "resume"]),
                patch("auto_release.git", side_effect=git),
                patch("auto_release.read_version", return_value="0.4.0"),
                patch("auto_release.ref_sha", return_value=None),
                patch("auto_release.registry", return_value=None),
                patch("auto_release.api", side_effect=api),
                patch("auto_release.promote") as promote,
            ):
                if merged_at:
                    auto_release.main()
                    promote.assert_called_once_with(
                        self.branch, self.sha, retry=True, dispatch_missing=True
                    )
                else:
                    with self.assertRaisesRegex(ValueError, "manual release workflow"):
                        auto_release.main()
                    promote.assert_not_called()

    def test_promotion_resumes_after_github_deletes_the_merged_branch(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        refs = {f"heads/{self.branch}": None, "heads/main": self.sha, "tags/v0.4.0": None}
        merged = {"html_url": "p", "merged_at": "2026-12-06T12:00:00Z", "head": {"sha": self.sha}}

        def git(*args: str) -> str:
            return f"{self.sha} {self.base}" if args[0] == "rev-list" else self.sha

        def api(path: str, **_kwargs: object) -> object:
            if path.startswith("pulls?"):
                return [merged]
            return {"workflow_runs": []}

        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", side_effect=refs.__getitem__),
            patch("auto_release.git", side_effect=git),
            patch("auto_release.validation_runs", return_value=checks),
            patch("auto_release.api", side_effect=api) as api_call,
            patch("auto_release.dispatch") as dispatch,
            patch("auto_release.summary"),
        ):
            promote(self.branch, self.sha, retry=True)
        api_call.assert_any_call(
            "git/refs", method="POST", body={"ref": "refs/tags/v0.4.0", "sha": self.sha}
        )
        assert all(call.args[0] != "git/refs/heads/main" for call in api_call.call_args_list)
        dispatch.assert_called_once_with("release.yml", "v0.4.0", {"expected_sha": self.sha})

    def test_reconciliation_finishes_a_release_once_npm_lists_it(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        listed = {"version": "0.4.0", "dist": {"integrity": "sha512-x"}}
        late = NPM_LISTING_GRACE + 1
        errors = {
            "npm": "npm has not listed 0.4.0",
            "release": r"Release failure for v0\.4\.0: https://example\.com/release\. .*resume",
        }
        for npm, age, conclusion, release, outcome in (
            (listed, 600, "success", None, "dispatch"),
            (listed, late, "success", None, "dispatch"),
            (None, 600, "success", None, "wait"),
            (None, late, "success", None, "npm"),
            # A failed Release fails reconciliation with its link; only resume re-runs it (#265).
            (listed, 600, "failure", None, "release"),
            (listed, 600, "failure", None, "rerun"),
            (listed, 600, None, None, "wait"),
            (listed, 600, "success", {"draft": False}, "idle"),
        ):
            run = {
                "id": 23,
                "head_branch": "v0.4.0",
                "html_url": "https://example.com/release",
                "status": "completed" if conclusion else "in_progress",
                "conclusion": conclusion,
                "updated_at": "2026-12-06T12:00:00Z",
            }
            now = datetime(2026, 12, 6, 12, 0, tzinfo=UTC) + timedelta(seconds=age)
            paths: list[str] = []

            def api(
                path: str,
                run: object = run,
                release: object = release,
                paths: list[str] = paths,
                **_kwargs: object,
            ) -> object:
                paths.append(path)
                return release if path.startswith("releases/tags/") else {"workflow_runs": [run]}

            with (
                self.subTest(outcome=outcome, age=age, conclusion=conclusion),
                patch.dict(
                    "os.environ",
                    {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
                ),
                patch("auto_release.verify_edits"),
                patch("auto_release.read_version", return_value="0.4.0"),
                patch("auto_release.ref_sha", return_value=self.sha),
                patch("auto_release.git", side_effect=[f"{self.sha} {self.base}", self.sha]),
                patch("auto_release.validation_runs", return_value=checks),
                patch("auto_release.api", side_effect=api),
                patch("auto_release.registry", return_value=npm),
                patch("auto_release.utc_now", return_value=now),
                patch("auto_release.dispatch") as dispatch,
                patch("auto_release.summary"),
            ):
                retry = outcome == "rerun"
                if outcome in errors:
                    with self.assertRaisesRegex(ValueError, errors[outcome]):
                        promote(self.branch, self.sha, retry=retry, dispatch_missing=True)
                else:
                    promote(self.branch, self.sha, retry=retry, dispatch_missing=True)
                if outcome == "dispatch":
                    dispatch.assert_called_once_with(
                        "release.yml", "v0.4.0", {"expected_sha": self.sha}
                    )
                else:
                    dispatch.assert_not_called()
                assert ("actions/runs/23/rerun" in paths) == retry

    def test_reconciliation_routes_a_draft_release_to_promotion(self) -> None:
        def git(*args: str) -> str:
            return {"origin/main": self.sha, f"{self.sha}^": self.base}.get(args[-1], self.sha)

        listed = {"version": "0.4.0", "dist": {"integrity": "sha512-x"}}
        # GitHub answers 404 when asked for a draft release by its tag.
        with (
            patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
            patch("sys.argv", ["auto_release.py", "reconcile"]),
            patch("auto_release.git", side_effect=git),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", return_value=self.sha),
            patch("auto_release.registry", return_value=listed),
            patch("auto_release.api", return_value=None),
            patch("auto_release.promote") as promote,
        ):
            auto_release.main()
        promote.assert_called_once_with(self.branch, self.sha, retry=False, dispatch_missing=True)

    def test_main_advances_only_through_an_open_pull_request(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        query = (
            "pulls?head=Ambiguous-Interactive%3A"
            + self.branch.replace("/", "%2F")
            + "&base=main&state=open"
        )
        for existing in ([], [{"html_url": "https://example.com/pull/1"}]):
            calls: list[tuple[str, str]] = []

            def respond(
                path: str,
                *,
                method: str = "GET",
                existing: list[dict[str, str]] = existing,
                calls: list[tuple[str, str]] = calls,
                **_kwargs: object,
            ) -> object:
                calls.append((method, path))
                if path == query:
                    return existing
                if path == "pulls":
                    return {"html_url": "https://example.com/pull/2"}
                return self.api_response(path)

            with (
                self.subTest(existing=bool(existing)),
                patch.dict(
                    "os.environ",
                    {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
                ),
                patch("auto_release.verify_edits"),
                patch("auto_release.read_version", return_value="0.4.0"),
                patch("auto_release.ref_sha", side_effect=[self.sha, self.base, None]),
                patch("auto_release.git", return_value=f"{self.sha} {self.base}"),
                patch("auto_release.validation_runs", return_value=checks),
                patch("auto_release.api", side_effect=respond) as api,
                patch("auto_release.dispatch"),
                patch("auto_release.summary"),
            ):
                promote(self.branch, self.sha, retry=False)
            order = [call for call in calls if call[1].startswith(("pulls", "git/refs/heads/main"))]
            opened = [] if existing else [("POST", "pulls")]
            assert order == [("GET", query), *opened, ("PATCH", "git/refs/heads/main")]
            if not existing:
                api.assert_any_call(
                    "pulls",
                    method="POST",
                    body={
                        "title": "Release v0.4.0",
                        "head": self.branch,
                        "base": "main",
                        "body": f"Validated release commit {self.sha}. "
                        "The weekly release workflow fast-forwards main to it.",
                    },
                )

    def test_cannot_tag_until_every_check_passes(self) -> None:
        # A failed check fails reconciliation with its link until resume re-runs it (#265).
        for status, conclusion, retry in (
            (None, None, False),
            ("in_progress", None, False),
            ("completed", "failure", False),
            ("completed", "cancelled", False),
            ("completed", "skipped", False),
            ("completed", "failure", True),
            ("completed", "success", False),
        ):
            with self.subTest(status=status, conclusion=conclusion, retry=retry):
                checks: dict[str, WorkflowRun | None] = dict.fromkeys(
                    WORKFLOWS, self.run_data("success")
                )
                unity = self.run_data(conclusion, status or "completed")
                unity["id"] = 29
                unity["html_url"] = "https://example.com/unity"
                checks["unity-tests.yml"] = unity if status else None
                failed = status == "completed" and conclusion != "success"
                with (
                    patch.dict(
                        "os.environ",
                        {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
                    ),
                    patch("auto_release.verify_edits"),
                    patch("auto_release.read_version", return_value="0.4.0"),
                    patch("auto_release.ref_sha", side_effect=[self.sha, self.base, None]),
                    patch("auto_release.git", return_value=f"{self.sha} {self.base}"),
                    patch("auto_release.validation_runs", return_value=checks),
                    patch("auto_release.api", side_effect=self.api_response) as api,
                    patch("auto_release.dispatch") as dispatch,
                    patch("auto_release.summary"),
                ):
                    if failed and not retry:
                        error = (
                            rf"{self.sha}: unity-tests\.yml {conclusion}: "
                            r"https://example\.com/unity\. .*resume"
                        )
                        with self.assertRaisesRegex(ValueError, error):
                            promote(self.branch, self.sha, retry=False)
                    else:
                        promote(self.branch, self.sha, retry=retry)
                if conclusion == "success":
                    api.assert_any_call(
                        f"statuses/{self.sha}",
                        method="POST",
                        body={
                            "context": "Build and package safety",
                            "state": "success",
                            "target_url": "https://example.com/gate",
                        },
                    )
                    api.assert_any_call(
                        "git/refs/heads/main",
                        method="PATCH",
                        body={"sha": self.sha, "force": False},
                    )
                    api.assert_any_call(
                        "git/refs", method="POST", body={"ref": "refs/tags/v0.4.0", "sha": self.sha}
                    )
                    dispatch.assert_called_once_with(
                        "release.yml", "v0.4.0", {"expected_sha": self.sha}
                    )
                elif retry:
                    api.assert_called_once_with("actions/runs/29/rerun", method="POST")
                    dispatch.assert_not_called()
                else:
                    api.assert_not_called()
                    dispatch.assert_not_called()

    def test_a_failed_check_fails_after_the_missing_checks_start(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        checks["ci.yml"] = self.run_data("failure")
        checks["doc-links.yml"] = None
        with (
            patch.dict("os.environ", {"GITHUB_REPOSITORY": self.repository}),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", side_effect=[self.sha, self.base]),
            patch("auto_release.git", return_value=f"{self.sha} {self.base}"),
            patch("auto_release.validation_runs", return_value=checks),
            patch("auto_release.api") as api,
            patch("auto_release.dispatch") as dispatch,
            patch("auto_release.summary"),
            self.assertRaisesRegex(ValueError, r"ci\.yml failure: https://example\.com/run\. "),
        ):
            promote(self.branch, self.sha, retry=False, dispatch_missing=True)
        dispatch.assert_called_once_with("doc-links.yml", self.branch)
        api.assert_not_called()

    def test_required_job_must_succeed_on_the_candidate_sha(self) -> None:
        runs: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        for job_sha, conclusion in ((self.base, "success"), (self.sha, "skipped")):
            with self.subTest(sha=job_sha, conclusion=conclusion):
                job = {
                    "name": "Build and package safety",
                    "head_sha": job_sha,
                    "conclusion": conclusion,
                    "html_url": "https://example.com/gate",
                }
                with (
                    patch("auto_release.api", return_value=[{"jobs": [job]}]),
                    self.assertRaisesRegex(ValueError, "no successful Build and package safety"),
                ):
                    required_statuses(runs, self.sha)

    def test_conflicting_tag_blocks_the_main_update(self) -> None:
        checks = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", side_effect=[self.sha, self.base, "wrong-tag"]),
            patch("auto_release.git", side_effect=[f"{self.sha} {self.base}", "wrong-tag"]),
            patch("auto_release.validation_runs", return_value=checks),
            patch("auto_release.api") as api,
            patch("auto_release.summary"),
            self.assertRaisesRegex(ValueError, "points to a different commit"),
        ):
            promote(self.branch, self.sha, retry=False)
        api.assert_not_called()

    def test_retry_preserves_existing_tag_and_does_not_dispatch_twice(self) -> None:
        checks: dict[str, WorkflowRun | None] = dict.fromkeys(WORKFLOWS, self.run_data("success"))
        with (
            patch.dict(
                "os.environ",
                {"GITHUB_REPOSITORY": self.repository, "AUTO_RELEASE_VALIDATE_ONLY": ""},
            ),
            patch("auto_release.verify_edits"),
            patch("auto_release.read_version", return_value="0.4.0"),
            patch("auto_release.ref_sha", return_value=self.sha),
            patch("auto_release.git", side_effect=[f"{self.sha} {self.base}", self.sha]),
            patch("auto_release.validation_runs", return_value=checks),
            patch(
                "auto_release.api",
                return_value={
                    "workflow_runs": [{"head_branch": "v0.4.0", "status": "in_progress"}]
                },
            ) as api,
            patch("auto_release.dispatch") as dispatch,
            patch("auto_release.summary"),
        ):
            promote(self.branch, self.sha, retry=True)
            api.assert_called_once()
            dispatch.assert_not_called()


class ArchiveTests(unittest.TestCase):
    def test_missing_tag_prevents_draft_creation(self) -> None:
        archive = Path("example.tgz")
        with (
            patch("release_assets.api", side_effect=[[], None]) as api,
            self.assertRaisesRegex(ValueError, "Missing Git tag"),
        ):
            github_release("stage", "v0.4.0", archive, False)
        assert api.call_count == 2

    def test_new_draft_uploads_to_the_returned_release_id(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            folder = Path(scratch)
            tarball = folder / "example.tgz"
            (folder / "notes.md").write_text("Release notes", encoding="utf-8")
            for suffix in (".tgz", ".tgz.sha256", ".unitypackage", ".unitypackage.sha256"):
                tarball.with_suffix(suffix).write_bytes(b"archive bytes")
            with (
                patch(
                    "release_assets.api",
                    side_effect=[
                        [],
                        {"object": {"sha": "a" * 40}},
                        {"id": 42, "tag_name": "v0.4.0", "draft": True},
                        [],
                    ],
                ) as api,
                patch("release_assets.run", return_value="a" * 40),
                patch("release_assets.upload_asset") as upload,
                patch("release_assets.verify_asset"),
            ):
                github_release("stage", "v0.4.0", tarball, False)
            assert [call.args[0] for call in upload.call_args_list] == [42, 42, 42, 42]
            api.assert_any_call("releases/42/assets?per_page=100", paginate=True)
            assert api.call_count == 4

    def test_existing_npm_version_requires_matching_bytes(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            archive = Path(scratch) / "archive.tgz"
            archive.write_bytes(b"validated archive")
            for digest in ("unexpected digest", npm_integrity(archive)):
                with (
                    self.subTest(digest=digest),
                    patch("release_assets.registry", return_value={"dist": {"integrity": digest}}),
                    patch("release_assets.run") as publish,
                ):
                    if digest == npm_integrity(archive):
                        publish_npm("0.4.0", archive, False)
                    else:
                        with self.assertRaisesRegex(ValueError, "npm integrity mismatch"):
                            publish_npm("0.4.0", archive, False)
                    publish.assert_not_called()

    def test_an_unlisted_npm_version_leaves_the_release_pending(self) -> None:
        workflow = (ROOT / ".github/workflows/release.yml").read_text(encoding="utf-8")
        assert f'if [ "$npm_status" = {NPM_PENDING} ]; then' in workflow
        argv = ["release_assets.py", "npm", "archive.tgz", "--tag", "v0.4.0"]
        for listed in (True, False):
            with (
                self.subTest(listed=listed),
                patch("sys.argv", argv),
                patch("release_assets.publish_npm", return_value=listed),
                patch("builtins.print"),
            ):
                if listed:
                    release_assets.main()
                else:
                    with self.assertRaises(SystemExit) as stop:
                        release_assets.main()
                    assert stop.exception.code == NPM_PENDING

    def test_release_job_outlasts_the_npm_listing_wait(self) -> None:
        workflow = (ROOT / ".github/workflows/release.yml").read_text(encoding="utf-8")
        limits = re.findall(r"(?m)^\s+timeout-minutes: (\d+)$", workflow)
        assert len(limits) == 1
        # Run 47426107800 spent about 100 s before the publish step; leave room for that and finalize.
        needed = NPM_LISTING_WAIT + 180
        allowed = int(limits[0]) * 60
        assert needed <= allowed

    def test_new_npm_version_can_take_minutes_to_appear(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            archive = Path(scratch) / "archive.tgz"
            archive.write_bytes(b"validated archive")
            published = {"version": "0.4.0", "dist": {"integrity": npm_integrity(archive)}}
            elapsed = 0.0
            visible_after = 0

            failures: dict[float, OSError] = {
                10: URLError("registry read timed out"),
                20: HTTPError("https://registry.npmjs.org", 503, "busy", Message(), None),
            }

            def registry(version: str) -> object:
                if version != "latest" and elapsed in failures:
                    raise failures[elapsed]
                return published if version == "latest" or visible_after <= elapsed else None

            def monotonic() -> float:
                return elapsed

            def sleep(seconds: float) -> None:
                nonlocal elapsed
                elapsed += seconds

            # npm listed 0.2.1 76 s after publish and 0.5.0 310 s after it (release run 47426107800).
            for visible_after, listed in ((76, True), (NPM_LISTING_WAIT, True), (310, False)):
                elapsed = 0.0
                with (
                    self.subTest(visible_after=visible_after),
                    patch("release_assets.registry", side_effect=registry),
                    patch("release_assets.run") as publish,
                    patch("release_assets.time.monotonic", side_effect=monotonic),
                    patch("release_assets.time.sleep", side_effect=sleep),
                    patch("builtins.print") as log,
                ):
                    assert publish_npm("0.4.0", archive, False) == listed
                    if listed:
                        delay = -(-visible_after // 10) * 10
                        assert elapsed == delay
                        log.assert_called_once_with(
                            f"npm listed com.wallstop-studios.dxaudio@0.4.0 {delay} s after publish."
                        )
                    else:
                        assert elapsed == NPM_LISTING_WAIT
                        log.assert_not_called()
                    publish.assert_called_once_with(
                        "npm", "publish", str(archive), "--access", "public"
                    )

            # A refused read is a defect, not a delay.
            elapsed = 0.0
            failures = {10: HTTPError("https://registry.npmjs.org", 403, "no", Message(), None)}
            with (
                patch("release_assets.registry", side_effect=registry),
                patch("release_assets.run"),
                patch("release_assets.time.monotonic", side_effect=monotonic),
                patch("release_assets.time.sleep", side_effect=sleep),
                self.assertRaises(HTTPError),
            ):
                publish_npm("0.4.0", archive, False)

    def test_unity_archive_is_deterministic_and_preserves_guid(self) -> None:
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            source = root / "package.tgz"
            guid = "a" * 32
            with tarfile.open(source, "w:gz") as archive:
                entries = {
                    "package/package.json": b"{}",
                    "package/package.json.meta": f"fileFormatVersion: 2\nguid: {guid}\n".encode(),
                    "package/Samples~/demo.txt": b"sample",
                }
                for name, data in entries.items():
                    member = tarfile.TarInfo(name)
                    member.size = len(data)
                    archive.addfile(member, io.BytesIO(data))
            first = root / "first.unitypackage"
            second = root / "second.unitypackage"
            build_unitypackage(source, first)
            build_unitypackage(source, second)
            assert first.read_bytes() == second.read_bytes()
            assert npm_integrity(source).startswith("sha512-")
            with tarfile.open(first) as archive:
                assert [
                    f"{guid}/asset",
                    f"{guid}/asset.meta",
                    f"{guid}/pathname",
                ] == archive.getnames()
                assert (
                    read_member(archive, f"{guid}/pathname")
                    == b"Packages/com.wallstop-studios.dxaudio/package.json"
                )


if __name__ == "__main__":
    unittest.main()
